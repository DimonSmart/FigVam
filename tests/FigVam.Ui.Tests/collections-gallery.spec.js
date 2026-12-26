const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');
const EMPTY='00000000-0000-0000-0000-000000000000';

test('Collection gallery is authored through MCP and preserves keyed state across transports',async({server,page},testInfo)=>{
  test.setTimeout(600_000);
  const {createCollectionsGallery}=await import('../../docs/examples/create-collections-gallery.mjs');
  const g=await createCollectionsGallery(server.url,bearer);
  const mcp=g.mcp,c=g.controls;
  const simulate=async(screenId,events=[],previous=null,extra={})=>{
    const result=(await mcp.call('simulate_preview',{responseMode:'Full',screenId,revision:g.revision,events,
      ...(previous?{sessionId:previous.sessionId,sessionVersion:previous.sessionVersion,operationId:randomUUID()}:{}),...extra})).structuredContent;
    expect(result.simulationStatus,JSON.stringify(result.diagnostics)).toBe('Completed');
    return result;
  };
  const discover=(key,extra={})=>simulate(g.screens[key],[],null,{collectionRepeaterId:g.owners[key],...extra});
  const occurrence=(result,key,nodeId)=>result.collection.items.find(x=>x.itemKey===key&&x.nodeId===nodeId).occurrenceId;
  const address=(repeaterId,itemKey,nodeId)=>({repeaterId,itemKey,nodeId});
  const interact=(address,event,value)=>({nodeId:EMPTY,collectionAddress:address,event,...(value===undefined?{}:{value,hasValue:true})});
  const grid=await discover('grid');
  expect(grid.collection.sourceCount).toBe(4);
  expect(grid.collection.filteredCount).toBe(4);
  expect(grid.collection.visibleCount).toBe(3);
  const bob=address(g.owners.grid,'n:102',c.grid.edit);
  const edit=await simulate(g.screens.grid,[interact(bob,'Click')],grid);
  expect(edit.variables[g.variables.chosen].string).toBe('Bob Martin');
  expect(edit.overlayInstances).toHaveLength(1);
  const closed=await simulate(g.screens.grid,[{nodeId:edit.overlayInstances[0].id,event:'CloseOverlay'}],edit);
  expect(closed.overlayInstances).toHaveLength(0);
  const selected=await simulate(g.screens.grid,[{nodeId:g.owners.grid,event:'SelectAllCollectionItems'}],closed,{collectionRepeaterId:g.owners.grid});
  expect(selected.collection.selectedCount).toBe(4);

  // FV-707: use the exact discovered CollectionView wire representation,
  // including string enums nested inside search fields and sort bindings.
  const readGridView=async(session)=>(await mcp.call('discover_preview_collections',{
    sessionId:session.sessionId,sessionVersion:session.sessionVersion,repeaterId:g.owners.grid
  })).structuredContent.inspection.view;
  const authoredView=await readGridView(selected);
  expect(authoredView.selection).toBe('Multiple');
  expect(authoredView.searchFields.length).toBeGreaterThan(0);
  expect(authoredView.sort.length).toBeGreaterThan(0);
  const updatedView={...authoredView,pageSize:2,pageIndex:1};
  const changed=await simulate(g.screens.grid,[{nodeId:g.owners.grid,event:'SetCollectionView',
    value:JSON.stringify(updatedView)}],selected,{collectionRepeaterId:g.owners.grid});
  expect(await readGridView(changed)).toEqual(updatedView);
  expect(changed.collection.visibleCount).toBe(2);
  expect(changed.collection.selectedCount).toBe(4);
  const restored=await simulate(g.screens.grid,[{nodeId:g.owners.grid,event:'SetCollectionView',hasValue:true}],
    changed,{collectionRepeaterId:g.owners.grid});
  expect(await readGridView(restored)).toEqual(authoredView);
  // FV-705 acceptance: only authored Click/Change events are used below.
  const gridEvents=async(events,previous)=>simulate(g.screens.grid,events,previous,{collectionRepeaterId:g.owners.grid});
  const authored=await discover('grid');
  const rowCheck=address(g.owners.grid,'n:102',c.grid.check);
  const one=await gridEvents([interact(rowCheck,'Click')],authored);
  expect(one.collection.selectedCount).toBe(1);
  const headerPart=one.functionalParts.find(p=>p.nodeId===c.grid.all&&p.role==='ClickSurface');
  expect(headerPart).toBeTruthy();
  const pageSelected=await gridEvents([{nodeId:c.grid.all,event:'Click'}],one);
  expect(pageSelected.collection.selectedCount).toBe(3);
  const page2=await gridEvents([{nodeId:c.grid.next,event:'Click'}],pageSelected);
  expect(page2.collection.pageIndex).toBe(1);
  expect(page2.collection.items.every(x=>x.itemKey==='n:104')).toBe(true);
  const back=await gridEvents([{nodeId:c.grid.previous,event:'Click'}],page2);
  expect(back.collection.pageIndex).toBe(0);
  const sorted=await gridEvents([{nodeId:c.grid.sortName,event:'Click'}],back);
  expect(sorted.collection.items[0].itemKey).toBe('n:104');
  expect(sorted.collection.selectedCount).toBe(3);
  const searched=await gridEvents([{nodeId:c.grid.search,event:'Change',value:'Bob',hasValue:true}],sorted);
  expect(searched.collection.filteredCount).toBe(1);
  expect(searched.collection.selectedCount).toBe(3);
  const emptyGrid=await gridEvents([{nodeId:c.grid.search,event:'Change',value:'not found',hasValue:true}],searched);
  expect(emptyGrid.collection.visibleCount).toBe(0);
  const resetSearch=await gridEvents([{nodeId:c.grid.search,event:'Change',value:'',hasValue:true}],emptyGrid);
  expect(resetSearch.collection.filteredCount).toBe(4);
  const activeFiltered=await gridEvents([{nodeId:c.grid.activeOnly,event:'Click'}],resetSearch);
  expect(activeFiltered.collection.filteredCount).toBe(3);
  const activeRestored=await gridEvents([{nodeId:c.grid.activeOnly,event:'Click'}],activeFiltered);
  expect(activeRestored.collection.filteredCount).toBe(4);
  const resized=await gridEvents([{nodeId:c.grid.pageSize,event:'Change',value:'2',hasValue:true}],activeRestored);
  expect(resized.collection.visibleCount).toBe(2);
  const cleared=await gridEvents([{nodeId:c.grid.clear,event:'Click'}],resized);
  expect(cleared.collection.selectedCount).toBe(0);
  expect((await mcp.call('get_document')).structuredContent.revision).toBe(g.revision);
  // The other gallery screens are real collection projections, not static row copies.
  for(const key of ['catalog','explorer','kanban','settings','forms','scroll']){
    const result=await discover(key);
    expect(result.collection.sourceCount).toBeGreaterThan(0);
    expect(result.collection.visibleCount).toBeGreaterThan(0);
  }

  const inspectGroup=async(session,repeaterId,extra={})=>(await mcp.call('discover_preview_collections',{
    sessionId:session.sessionId,sessionVersion:session.sessionVersion,repeaterId,...extra})).structuredContent;
  const grouped=await discover('grouped');
  const groupOwner=g.owners.grouped;
  const groupList=await inspectGroup(grouped,groupOwner,{groupsOnly:true});
  expect(groupList.inspection.groups.map(x=>[x.label,x.itemCount,x.pageItemCount])).toEqual([['Open',4,3],['Closed',2,0]]);
  expect(groupList.inspection.collection.pageCount).toBe(2);
  const openKey=groupList.inspection.groups[0].key;
  const groupDetails=async(session,owner=groupOwner,key=openKey)=>inspectGroup(session,owner,{groupKey:key});
  const headerDetail=await groupDetails(grouped);
  expect(headerDetail.inspection.records.map(x=>x.key)).toEqual(['s:a','s:b','s:c']);
  const headerId=(detail,source)=>detail.inspection.controls.find(x=>x.nodeId===source).occurrenceId;
  const expandId=headerId(headerDetail,c.grouped.expand),selectId=headerId(headerDetail,c.grouped.all);
  expect(headerDetail.functionalParts.some(p=>p.nodeId===expandId)).toBe(true);
  const groupedEvents=(events,previous)=>simulate(g.screens.grouped,events,previous,{collectionRepeaterId:groupOwner});
  const noteId=occurrence(grouped,'s:a',c.grouped.note);
  const draft=await groupedEvents([{nodeId:noteId,event:'Change',value:'Retained draft',hasValue:true}],grouped);
  const allGroup=await groupedEvents([{nodeId:selectId,event:'Click'}],draft);
  expect(allGroup.collection.selectedCount).toBe(4);
  expect((await groupDetails(allGroup)).inspection.group.selectedCount).toBe(4);
  const collapsed=await groupedEvents([{nodeId:expandId,event:'Click'}],allGroup);
  expect(collapsed.collection.visibleCount).toBe(0);
  expect(collapsed.collection.filteredCount).toBe(6);
  expect((await groupDetails(collapsed)).inspection.group.isExpanded).toBe(false);
  const expanded=await groupedEvents([{nodeId:expandId,event:'Click'}],collapsed);
  expect(expanded.collection.visibleCount).toBe(3);
  expect(occurrence(expanded,'s:a',c.grouped.note)).toBe(noteId);
  expect(expanded.collection.items.find(x=>x.occurrenceId===noteId).value).toBe('Retained draft');
  const continued=await groupedEvents([{nodeId:c.grouped.next,event:'Click'}],expanded);
  expect(continued.collection.pageIndex).toBe(1);
  const continuation=await groupDetails(continued);
  expect(continuation.inspection.group.isContinuation).toBe(true);
  expect(continuation.inspection.group.pageItemCount).toBe(1);
  expect(continuation.inspection.records.map(x=>x.key)).toEqual(['s:d']);
  expect(headerId(continuation,c.grouped.expand)).toBe(expandId);
  const filtered=await groupedEvents([{nodeId:c.grouped.search,event:'Change',value:'Publish',hasValue:true}],continued);
  expect(filtered.collection.filteredCount).toBe(1);
  expect(filtered.collection.selectedCount).toBe(4);
  const groupReset=await groupedEvents([{nodeId:c.grouped.search,event:'Change',value:'',hasValue:true}],filtered);
  expect(groupReset.collection.filteredCount).toBe(6);
  const hiddenGroup=await groupedEvents([{nodeId:expandId,event:'Click'}],groupReset);
  const hiddenByFilter=await groupedEvents([{nodeId:c.grouped.search,event:'Change',value:'Publish',hasValue:true}],hiddenGroup);
  expect(hiddenByFilter.collection.filteredCount).toBe(1);
  const hiddenRestored=await groupedEvents([{nodeId:c.grouped.search,event:'Change',value:'',hasValue:true}],hiddenByFilter);
  expect((await groupDetails(hiddenRestored)).inspection.group.isExpanded).toBe(false);
  const groupOpened=await groupedEvents([{nodeId:c.grouped.expandAll,event:'Click'}],hiddenRestored);
  expect(groupOpened.collection.visibleCount).toBe(3);
  const groupCleared=await groupedEvents([{nodeId:selectId,event:'Click'}],groupOpened);
  expect(groupCleared.collection.selectedCount).toBe(0);
  const nested=await discover('nested');
  const childA=occurrence(nested,'s:alpha',c.nested.child.owner);
  const childB=occurrence(nested,'s:beta',c.nested.child.owner);
  expect(childA).not.toBe(childB);
  const nestedA=await inspectGroup(nested,childA,{groupsOnly:true});
  const nestedB=await inspectGroup(nested,childB,{groupsOnly:true});
  const nestedKey=nestedA.inspection.groups[0].key;
  expect(nestedB.inspection.groups[0].key).toBe(nestedKey);
  const nestedHeader=await groupDetails(nested,childA,nestedKey);
  const toggleA=headerId(nestedHeader,c.nested.child.expand);
  const nestedCollapsed=await simulate(g.screens.nested,[{nodeId:toggleA,event:'Click'}],nested);
  expect((await groupDetails(nestedCollapsed,childA,nestedKey)).inspection.group.isExpanded).toBe(false);
  expect((await groupDetails(nestedCollapsed,childB,nestedKey)).inspection.group.isExpanded).toBe(true);
  const catalog=await discover('catalog');
  const catalogOwner=g.owners.catalog;
  expect(catalog.collection.sourceCount).toBe(8);
  const liveLayout=async(screenId,session)=>(await mcp.call('get_screen_layout',{includeRenderNodes:true,
    screenId,revision:g.revision,previewSessionId:session.sessionId,previewSessionVersion:session.sessionVersion,limit:100
  })).structuredContent;
  const catalogLayout=await liveLayout(g.screens.catalog,catalog);
  const visibleImages=catalogLayout.renderNodes.filter(n=>n.kind==='Image');
  expect(visibleImages).toHaveLength(2);
  // One template; runtime references must differ and survive sorting and filtering.
  const actualAsset=n=>n.properties.asset.assetId;
  expect(visibleImages.map(actualAsset).sort()).toEqual([c.catalog.assets.p1,c.catalog.assets.p4].sort());
  const productDetail=await simulate(g.screens.catalog,[interact(address(catalogOwner,'s:p1',c.catalog.cardButton),'Click')],catalog);
  expect(productDetail.variables[c.catalog.chosenProduct].string).toBe('Compact keyboard');
  expect(productDetail.overlayInstances).toHaveLength(1);
  const catalogClosed=await simulate(g.screens.catalog,[{nodeId:productDetail.overlayInstances[0].id,event:'CloseOverlay'}],productDetail,{collectionRepeaterId:catalogOwner});
  const marked=await simulate(g.screens.catalog,[interact(address(catalogOwner,'s:p1',c.catalog.favorite),'Click')],catalogClosed,{collectionRepeaterId:catalogOwner});
  expect(marked.collection.selectedCount).toBe(1);
  const catalogSorted=await simulate(g.screens.catalog,[{nodeId:c.catalog.sort,event:'Click'}],marked,{collectionRepeaterId:catalogOwner});
  expect(catalogSorted.collection.selectedCount).toBe(1);
  const sortedImages=(await liveLayout(g.screens.catalog,catalogSorted)).renderNodes.filter(n=>n.kind==='Image');
  expect(sortedImages.map(actualAsset).sort()).toEqual([c.catalog.assets.p2,c.catalog.assets.p8].sort());
  const catalogFiltered=await simulate(g.screens.catalog,[{nodeId:c.catalog.search,event:'Change',value:'Compact keyboard',hasValue:true}],catalogSorted,{collectionRepeaterId:catalogOwner});
  expect(catalogFiltered.collection.visibleCount).toBe(1);
  expect(catalogFiltered.collection.selectedCount).toBe(1);
  expect((await liveLayout(g.screens.catalog,catalogFiltered)).renderNodes.filter(n=>n.kind==='Image').map(actualAsset)).toEqual([c.catalog.assets.p1]);

  // Both item-bound and behavior-bound visibility collapse geometry.
  {
  const accordion=await discover('settings');
  const accordionLayout=await liveLayout(g.screens.settings,accordion);
  const sectionRows=layout=>layout.renderNodes.filter(n=>n.name==='settings record template')
    .map(n=>layout.boxes.find(b=>b.objectId===n.id)).sort((a,b)=>a.bounds.y-b.bounds.y);
  const initialSections=sectionRows(accordionLayout);
  expect(initialSections).toHaveLength(3);
  expect(initialSections[0].bounds.height).toBeGreaterThan(initialSections[1].bounds.height);
  expect(initialSections[0].bounds.height).toBe(initialSections[2].bounds.height);
  const toggleAddress=address(g.owners.settings,'s:account',c.settings.sectionToggle);
  const draftAddress=address(g.owners.settings,'s:account',c.settings.sectionInput);
  const expanded=await simulate(g.screens.settings,[interact(toggleAddress,'Click')],accordion,{collectionRepeaterId:g.owners.settings});
  const expandedSections=sectionRows(await liveLayout(g.screens.settings,expanded));
  expect(expandedSections[0].bounds.height).toBeGreaterThan(initialSections[0].bounds.height);
  expect(expandedSections[1].bounds.y).toBeGreaterThan(initialSections[1].bounds.y);
  const drafted=await simulate(g.screens.settings,[interact(draftAddress,'Change','saved draft')],expanded,{collectionRepeaterId:g.owners.settings});
  const folded=await simulate(g.screens.settings,[interact(toggleAddress,'Click')],drafted,{collectionRepeaterId:g.owners.settings});
  expect(sectionRows(await liveLayout(g.screens.settings,folded)).map(b=>b.bounds)).toEqual(initialSections.map(b=>b.bounds));
  const reopened=await simulate(g.screens.settings,[interact(toggleAddress,'Click')],folded,{collectionRepeaterId:g.owners.settings});
  expect(occurrence(reopened,'s:account',c.settings.sectionInput)).toBe(occurrence(expanded,'s:account',c.settings.sectionInput));
  expect(reopened.functionalParts.find(p=>p.nodeId===occurrence(reopened,'s:account',c.settings.sectionInput)&&p.role==='InputEditor').hasValue).toBe(true);
  }

  const forms=await discover('forms'),a=address(g.owners.forms,'s:a',c.forms.input),b=address(g.owners.forms,'s:b',c.forms.input);
  const aId=occurrence(forms,'s:a',c.forms.input),bId=occurrence(forms,'s:b',c.forms.input);
  expect(aId).not.toBe(bId);
  const inspectMcp=async(extra={})=>(await mcp.call('discover_preview_collections',{
    sessionId:forms.sessionId,sessionVersion:forms.sessionVersion,...extra})).structuredContent;
  const overview=await inspectMcp();
  expect(overview.inspection.collections.map(x=>x.repeaterId)).toEqual([g.owners.forms]);
  expect(overview.functionalParts).toHaveLength(0);
  const records=await inspectMcp({repeaterId:g.owners.forms,limit:1});
  expect(records.inspection.total).toBe(2);
  expect(records.inspection.records.map(x=>x.key)).toEqual(['s:a']);
  expect(records.inspection.controls).toHaveLength(0);
  expect(records.functionalParts).toHaveLength(0);
  const nextRecord=await inspectMcp({repeaterId:g.owners.forms,offset:1,limit:1});
  expect(nextRecord.inspection.records.map(x=>x.key)).toEqual(['s:b']);
  const detail=await inspectMcp({repeaterId:g.owners.forms,itemKey:'s:b',functionalPartLimit:64});
  expect(detail.inspection.controls.some(x=>x.occurrenceId===bId)).toBe(true);
  expect(detail.inspection.controls.some(x=>x.occurrenceId===aId)).toBe(false);
  expect(detail.functionalParts.some(x=>x.nodeId===bId&&x.role==='InputEditor')).toBe(true);
  expect(detail.functionalParts.some(x=>x.nodeId===aId)).toBe(false);
  expect(detail.sessionVersion).toBe(forms.sessionVersion);
  const edited=await simulate(g.screens.forms,[interact(a,'Change','first draft'),interact(b,'Change','second draft')],forms,{collectionRepeaterId:g.owners.forms});
  expect(edited.functionalParts.find(p=>p.nodeId===aId&&p.role==='InputEditor').hasValue).toBe(true);
  expect(edited.functionalParts.find(p=>p.nodeId===bId&&p.role==='InputEditor').hasValue).toBe(true);
  const second=await simulate(g.screens.forms,[{nodeId:g.owners.forms,event:'SetCollectionView',value:JSON.stringify({pageIndex:1,pageSize:2,selection:2})}],edited,{collectionRepeaterId:g.owners.forms});
  expect(second.collection.items.every(x=>x.itemKey==='s:c')).toBe(true);
  const returned=await simulate(g.screens.forms,[{nodeId:g.owners.forms,event:'SetCollectionView',hasValue:true}],second,{collectionRepeaterId:g.owners.forms});
  expect(occurrence(returned,'s:a',c.forms.input)).toBe(aId);
  expect(returned.functionalParts.find(p=>p.nodeId===aId&&p.role==='InputEditor').hasValue).toBe(true);

  // The HTTP session accepts the same semantic address and retains operation idempotency.
  const base=new URL('/api/v1/documents/'+g.documentId+'/preview/sessions',server.url);
  const headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
  const start=await fetch(base,{method:'POST',headers,body:JSON.stringify({revision:g.revision,selection:{
    screenId:g.screens.forms,variantId:null,datasetId:null,theme:0,viewport:{width:960,height:640}}})});
  expect(start.ok,await start.clone().text()).toBe(true);
  const session=await start.json();
  const operation={operationId:randomUUID(),expectedVersion:session.version,operation:0,interactions:[interact(a,'Change','first draft'),interact(b,'Change','second draft')]};
  const post=()=>fetch(base+'/'+session.sessionId+'/interact',{method:'POST',headers,body:JSON.stringify(operation)});
  const first=await post();expect(first.ok,await first.clone().text()).toBe(true);
  const http=await first.json();
  expect(http.preview.session.values[aId]).toBe('first draft');
  expect(http.preview.session.values[bId]).toBe('second draft');
  const retry=await post();expect(retry.ok,await retry.clone().text()).toBe(true);
  expect((await retry.json()).version).toBe(http.version);
  const inspect=await fetch(base+'/'+session.sessionId+'/collections?version='+http.version+'&repeaterId='+g.owners.forms+'&itemKey=s%3Aa',{headers});
  expect(inspect.ok,await inspect.clone().text()).toBe(true);
  const inspection=await inspect.json();
  expect(inspection.controls.find(x=>x.occurrenceId===aId).value).toBe('first draft');
  expect(inspection.collection.sourceCount).toBe(3);
  await fetch(base+'/'+session.sessionId,{method:'DELETE',headers});
  // Replay authored collection operations via HTTP, including duplicate operation IDs.
  async function httpSession(screenId) {
    const response=await fetch(base,{method:'POST',headers,body:JSON.stringify({revision:g.revision,selection:{
      screenId,variantId:null,datasetId:null,theme:0,viewport:{width:960,height:640}}})});
    expect(response.ok,await response.clone().text()).toBe(true);
    return response.json();
  }
  async function httpApply(current,interactions,operation=0,replay=false){
    const command={operationId:randomUUID(),expectedVersion:current.version,operation,interactions};
    const request=()=>fetch(base+'/'+current.sessionId+'/interact',{method:'POST',headers,body:JSON.stringify(command)});
    const response=await request();expect(response.ok,await response.clone().text()).toBe(true);
    const next=await response.json();
    if(replay){const again=await request();expect(again.ok,await again.clone().text()).toBe(true);expect((await again.json()).version).toBe(next.version);}
    return next;
  }
  async function httpInspect(current,repeaterId,extra={}){
    const query=new URLSearchParams({version:String(current.version),repeaterId,...extra});
    const response=await fetch(base+'/'+current.sessionId+'/collections?'+query,{headers});
    expect(response.ok,await response.clone().text()).toBe(true);
    return response.json();
  }
  let httpGrid=await httpSession(g.screens.grid);
  httpGrid=await httpApply(httpGrid,[interact(rowCheck,'Click')],0,true);
  expect((await httpInspect(httpGrid,g.owners.grid)).collection.selectedCount).toBe(one.collection.selectedCount);
  httpGrid=await httpApply(httpGrid,[{nodeId:c.grid.all,event:'Click'}]);
  expect((await httpInspect(httpGrid,g.owners.grid)).collection.selectedCount).toBe(pageSelected.collection.selectedCount);
  httpGrid=await httpApply(httpGrid,[{nodeId:c.grid.next,event:'Click'}],0,true);
  expect((await httpInspect(httpGrid,g.owners.grid)).collection.pageIndex).toBe(page2.collection.pageIndex);
  httpGrid=await httpApply(httpGrid,[],2);
  const httpReset=await httpInspect(httpGrid,g.owners.grid);
  expect(httpReset.collection.pageIndex).toBe(0);
  expect(httpReset.collection.selectedCount).toBe(0);
  await fetch(base+'/'+httpGrid.sessionId,{method:'DELETE',headers});
  let httpGroup=await httpSession(g.screens.grouped);
  httpGroup=await httpApply(httpGroup,[{nodeId:expandId,event:'Click'}],0,true);
  const httpCollapsed=await httpInspect(httpGroup,groupOwner,{groupKey:openKey});
  expect(httpCollapsed.group.isExpanded).toBe(false);
  expect(httpCollapsed.collection.visibleCount).toBe(collapsed.collection.visibleCount);
  // A successful interaction is insufficient: the revision/version-pinned HTTP
  // layout must project precisely the same expanded/collapsed occurrences.
  async function httpGroupLayout(current){
    const query=new URLSearchParams({revision:String(g.revision),previewWidth:'960',previewHeight:'640',
      previewSessionId:current.sessionId,previewSessionVersion:String(current.version),limit:'100'});
    const url=server.url+'/api/v1/documents/'+g.documentId+'/screens/'+g.screens.grouped+'/layout?'+query;
    const response=await fetch(url,{headers});
    expect(response.ok,await response.clone().text()).toBe(true);
    return response.json();
  }
  const collapsedLayout=await httpGroupLayout(httpGroup);
  expect(collapsedLayout.boxes.some(b=>b.objectId===expandId)).toBe(true);
  expect(collapsedLayout.boxes.some(b=>b.objectId===noteId)).toBe(false);
  httpGroup=await httpApply(httpGroup,[{nodeId:expandId,event:'Click'}]);
  const expandedLayout=await httpGroupLayout(httpGroup);
  expect(expandedLayout.boxes.some(b=>b.objectId===expandId)).toBe(true);
  expect(expandedLayout.boxes.some(b=>b.objectId===noteId)).toBe(true);
  await fetch(base+'/'+httpGroup.sessionId,{method:'DELETE',headers});

  // Browser preview renders the same deterministic occurrence IDs and keeps local values separate.
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+g.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select[data-screen-id="'+g.screens.forms+'"]').click();
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const root=page.locator('#preview-viewport');
  const firstInput=root.locator('[data-visual-node="'+aId+'"] input');
  const secondInput=root.locator('[data-visual-node="'+bId+'"] input');
  await firstInput.fill('first draft');await firstInput.press('Tab');
  await secondInput.fill('second draft');await secondInput.press('Tab');
  await expect(firstInput).toHaveValue('first draft');
  await expect(secondInput).toHaveValue('second draft');
  await page.locator('#preview-more').click();
  await page.getByRole('menuitem',{name:'Инспектор состояния',exact:true}).click();
  const inspector=page.locator('#preview-collection-inspector');
  await inspector.locator('summary').click();
  await inspector.getByRole('button',{name:'Advanced Form List',exact:false}).count().then(async count=>{
    // Names come from the authored repeater, not the screen.
    if(count===1)await inspector.getByRole('button',{name:'Advanced Form List',exact:false}).click();
    else await inspector.locator('p button').first().click();
  });
  await inspector.getByRole('button',{name:'s:a',exact:true}).click();
  await expect(inspector.getByText('first draft',{exact:true})).toBeVisible();
  await inspector.getByRole('button',{name:'К записям'}).click();
  await inspector.getByRole('button',{name:'Следующая страница данных'}).click();
  await expect(inspector.getByRole('button',{name:'s:c',exact:true})).toBeVisible();
  await inspector.getByRole('button',{name:'Предыдущая страница данных'}).click();
  await expect(firstInput).toHaveValue('first draft');
  await page.getByRole('button',{name:'Закрыть инспектор состояния'}).click();
  await root.screenshot({path:testInfo.outputPath('collections-gallery.png')});
  // Author-controlled browser events, not inspector operations.
  async function showScreen(id){
    await page.locator('#close-preview').click({timeout:10_000});
    await page.locator('#screens .screen-select[data-screen-id="'+id+'"]').click();
    await page.getByRole('button',{name:'Preview',exact:true}).click();
  }
  await showScreen(g.screens.grid);
  await expect(root.getByText('Alice Rivera',{exact:true})).toBeVisible();
  const headerCheck=root.getByRole('checkbox',{name:'Select page',exact:true});
  const rowChecks=root.getByRole('checkbox',{name:'Select record',exact:true});
  await expect(headerCheck).toHaveAttribute('aria-checked','false');
  await rowChecks.nth(1).click();
  await expect(headerCheck).toHaveAttribute('aria-checked','mixed');
  await expect(root.getByText('1 selected · 4 records',{exact:true})).toBeVisible();
  await root.screenshot({path:testInfo.outputPath('wave7b-grid-partial-selection.png')});
  await headerCheck.click();
  await expect(headerCheck).toHaveAttribute('aria-checked','true');
  await expect(root.getByText('3 selected · 4 records',{exact:true})).toBeVisible();
  await root.getByRole('button',{name:'Next',exact:true}).click();
  await expect(root.getByText('Daniel Soto',{exact:true})).toBeVisible();
  await expect(root.getByText('Alice Rivera',{exact:true})).toHaveCount(0);
  await root.screenshot({path:testInfo.outputPath('wave7b-grid-page.png')});
  await root.getByRole('button',{name:'Previous',exact:true}).click();
  await expect(root.getByText('Alice Rivera',{exact:true})).toBeVisible();
  await root.getByRole('button',{name:'Name · Ascending',exact:true}).click();
  await expect(root.getByRole('button',{name:'Name · Descending',exact:true})).toBeVisible();
  const gridSearch=root.getByRole('textbox',{name:'Search users'});
  await gridSearch.fill('not found');await gridSearch.press('Tab');
  await expect(root.getByText('No matching records',{exact:true})).toBeVisible();
  await expect(root.getByText('0 / 0',{exact:true})).toBeVisible();
  await expect(root.getByRole('button',{name:'Next',exact:true})).toBeDisabled();
  await expect(root.getByRole('button',{name:'Previous',exact:true})).toBeDisabled();
  await root.screenshot({path:testInfo.outputPath('wave7b-grid-empty.png')});
  await gridSearch.fill('Bob');await gridSearch.press('Tab');
  await expect(root.getByText('Bob Martin',{exact:true})).toBeVisible();
  await expect(root.getByText('Alice Rivera',{exact:true})).toHaveCount(0);
  await root.getByRole('button',{name:'Clear selection',exact:true}).click();
  await expect(root.getByText('0 selected · 1 records',{exact:true})).toBeVisible();
  await showScreen(g.screens.grouped);
  await expect(root.getByText('Review requirements',{exact:true})).toBeVisible();
  await root.screenshot({path:testInfo.outputPath('wave7b-groups-expanded.png')});
  const groupCheckbox=root.getByRole('checkbox',{name:'Select group',exact:true});
  await root.getByRole('checkbox',{name:'Select issue',exact:true}).first().click();
  await expect(groupCheckbox).toHaveAttribute('aria-checked','mixed');
  await groupCheckbox.click();
  await expect(groupCheckbox).toHaveAttribute('aria-checked','true');
  await expect(root.getByText('4 / 4',{exact:true})).toBeVisible();
  await root.screenshot({path:testInfo.outputPath('wave7b-groups-selected.png')});
  await root.getByRole('button',{name:'Collapse',exact:true}).click();
  await expect(root.getByText('Review requirements',{exact:true})).toHaveCount(0);
  await root.screenshot({path:testInfo.outputPath('wave7b-groups-collapsed.png')});
  await root.getByRole('button',{name:'Expand',exact:true}).click();
  await expect(root.getByText('Review requirements',{exact:true})).toBeVisible();
  await showScreen(g.screens.catalog);
  await expect(root.getByText('Compact keyboard',{exact:true})).toBeVisible();
  const favoriteId=occurrence(catalog,'s:p1',c.catalog.favorite);
  const favorite=root.locator('[data-visual-node="'+favoriteId+'"]').getByRole('checkbox',{name:'Favorite'});
  await favorite.click();await expect(favorite).toHaveAttribute('aria-checked','true');
  await root.getByRole('button',{name:'Sort name',exact:true}).click();
  await expect(root.getByText('USB-C hub',{exact:true})).toBeVisible();
  await expect(root.getByText('Compact keyboard',{exact:true})).toHaveCount(0);
  for(let pageIndex=0;pageIndex<3;pageIndex++)await root.getByRole('button',{name:'Next',exact:true}).click();
  await expect(root.getByText('Compact keyboard',{exact:true})).toBeVisible();
  await expect(root.getByText('USB-C hub',{exact:true})).toHaveCount(0);
  await expect(root.getByRole('button',{name:'Next',exact:true})).toBeDisabled();
  await expect(favorite).toHaveAttribute('aria-checked','true');
  await root.screenshot({path:testInfo.outputPath('wave7b-catalog.png')});
  await showScreen(g.screens.nested);
  await expect(root.getByText('Alpha issue',{exact:true})).toBeVisible();
  await expect(root.getByText('Beta issue',{exact:true})).toBeVisible();
  await root.screenshot({path:testInfo.outputPath('wave7b-nested.png')});
  await root.getByRole('button',{name:'Collapse',exact:true}).first().click();
  await expect(root.getByText('Alpha issue',{exact:true})).toHaveCount(0);
  await expect(root.getByText('Beta issue',{exact:true})).toBeVisible();
  await root.screenshot({path:testInfo.outputPath('wave7b-nested-independent.png')});

  // Sticky must be painted at the same viewport coordinates in both renderers.
  const stickyArgs={screenId:g.screens.scroll,revision:g.revision,
    events:[{nodeId:c.scroll.host,event:'ScrollTo',pointX:0,pointY:180}],includeImage:true};
  const stickyCapture=await mcp.call('simulate_preview',{...stickyArgs,responseMode:'Full'});
  const stickySession=stickyCapture.structuredContent;
  expect(stickySession.simulationStatus,JSON.stringify(stickySession.diagnostics)).toBe('Completed');
  const stickyLayout=(await mcp.call('get_screen_layout',{includeRenderNodes:true,
    screenId:g.screens.scroll,revision:g.revision,
    previewSessionId:stickySession.sessionId,previewSessionVersion:stickySession.sessionVersion
  })).structuredContent;
  const stickyBox=stickyLayout.boxes.find(box=>box.objectId===c.scroll.sticky);
  expect(stickyBox).toBeTruthy();
  expect(stickyBox.stickyOffsetY).toBeGreaterThan(0);
  const expected=stickyBox.viewportBounds;
  expect(expected).toBeTruthy();
  const png=stickyCapture.content.find(part=>part.type==='image');
  expect(png?.data).toBeTruthy();
  const rgba=await page.evaluate(async({data,x,y})=>{
    const image=new Image();image.src='data:image/png;base64,'+data;await image.decode();
    const canvas=document.createElement('canvas');canvas.width=image.width;canvas.height=image.height;
    const ctx=canvas.getContext('2d');ctx.drawImage(image,0,0);
    return Array.from(ctx.getImageData(x,y,1,1).data);
  },{data:png.data,x:Math.floor(expected.x+4),y:Math.floor(expected.y+4)});
  expect(rgba).toEqual([220,231,245,255]);
  await require('node:fs/promises').writeFile(testInfo.outputPath('sticky-scrolled-mcp.png'),Buffer.from(png.data,'base64'));
  // Keep the authenticated editor session and navigate through Design mode.
  await page.locator('#close-preview').click({timeout:10_000});
  const scrollScreen=page.locator('#screens .screen-select[data-screen-id="'+g.screens.scroll+'"]');
  await scrollScreen.click({timeout:10_000});
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const scrollRoot=page.locator('#preview-viewport .preview-screen[data-preview-instance=""]');
  const scrollHost=scrollRoot.locator('[data-visual-node="'+c.scroll.host+'"] > .visual-children[data-scroll-container]');
  const sticky=scrollRoot.locator('[data-visual-node="'+c.scroll.sticky+'"]');
  await expect(sticky).toBeVisible();
  await expect(root).toHaveAttribute('data-preview-session-id',/^[0-9a-f-]{36}$/i);
  await expect(scrollHost).toHaveAttribute('data-scroll-offset-y','0');
  expect(await scrollHost.evaluate(el=>el.scrollHeight-el.clientHeight)).toBeGreaterThanOrEqual(180);
  await scrollRoot.screenshot({path:testInfo.outputPath('sticky-before-browser.png')});
  const scrollCommit=page.waitForResponse(response=>{
    const request=response.request();
    if(request.method()!=='POST'||!new URL(response.url()).pathname.endsWith('/interact'))return false;
    return request.postDataJSON()?.interactions?.some(event=>event.nodeId===c.scroll.host&&event.event==='ScrollTo'&&event.pointY===180);
  },{timeout:20_000});
  expect(await scrollHost.evaluate(el=>{el.scrollTop=180;return el.scrollTop;})).toBe(180);
  const scrollResponse=await scrollCommit;
  expect(scrollResponse.ok(),await scrollResponse.text()).toBe(true);
  await expect.poll(()=>scrollHost.evaluate(el=>Number(el.dataset.scrollOffsetY)),{timeout:20_000}).toBe(180);
  await expect.poll(()=>sticky.evaluate(el=>{
    const a=el.getBoundingClientRect(),b=el.closest('.preview-screen').getBoundingClientRect();
    return {x:Math.round(a.x-b.x),y:Math.round(a.y-b.y)};
  })).toEqual({x:Math.round(expected.x),y:Math.round(expected.y)});
  await expect.poll(()=>sticky.evaluate(el=>{
    const b=el.getBoundingClientRect();
    const hit=document.elementFromPoint(b.x+4,b.y+4);
    return !!hit&&el.contains(hit);
  })).toBe(true);
  await scrollRoot.screenshot({path:testInfo.outputPath('sticky-scrolled-browser.png')});

  expect((await mcp.call('get_document')).structuredContent.revision).toBe(g.revision);
});
