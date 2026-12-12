const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');
const EMPTY='00000000-0000-0000-0000-000000000000';

test('Runtime collection editing uses shared session datasets and stable keys',async({server},testInfo)=>{
  test.setTimeout(600_000);
  const {createCollectionsGallery}=await import('../../docs/examples/create-collections-gallery.mjs');
  const g=await createCollectionsGallery(server.url,bearer,{editable:true});
  const mcp=g.mcp,c=g.controls;
  const call=async(name,args)=>(await mcp.call(name,args)).structuredContent;
  const apply=async(screen,events=[],previous=null,extra={})=>{
    const args={screenId:g.screens[screen],revision:g.revision,events,
      ...(previous?{sessionId:previous.sessionId,sessionVersion:previous.sessionVersion,operationId:randomUUID()}:{}),...extra};
    const result=await call('simulate_preview',args);
    expect(result.simulationStatus,JSON.stringify(result.diagnostics)).toBe('Completed');
    return result;
  };
  const discover=(screen,extra={})=>apply(screen,[],null,{collectionRepeaterId:g.owners[screen],...extra});
  const inspect=async(state,repeaterId,extra={})=>(await call('discover_preview_collections',{sessionId:state.sessionId,sessionVersion:state.sessionVersion,repeaterId,...extra})).inspection;
  const record=async(state,owner,itemKey)=>(await inspect(state,owner,{itemKey})).records[0].fields;
  const occurrence=(state,key,nodeId)=>state.collection.items.find(x=>x.itemKey===key&&x.nodeId===nodeId).occurrenceId;
  const address=(repeaterId,itemKey,nodeId)=>({repeaterId,itemKey,nodeId});
  const event=(collectionAddress,type,value)=>({nodeId:EMPTY,collectionAddress,event:type,...(value===undefined?{}:{value,hasValue:true})});
  const click=nodeId=>({nodeId,event:'Click'});
  const gridOwner=g.owners.grid;
  let grid=await discover('grid');
  const independent=await discover('grid');
  const bob=address(gridOwner,'n:102',c.grid.edit);
  const bobId=occurrence(grid,'n:102',c.grid.name);
  grid=await apply('grid',[event(bob,'Click')],grid);
  let surface=grid.overlayInstances[0].id;
  grid=await apply('grid',[{nodeId:c.overlay.input,targetSurfaceId:surface,event:'Change',value:'Cancelled',hasValue:true}],grid);
  grid=await apply('grid',[{...click(c.overlay.close),targetSurfaceId:surface}],grid);
  expect((await record(grid,gridOwner,'n:102')).name).toBe('Bob Martin');
  grid=await apply('grid',[event(bob,'Click')],grid);
  surface=grid.overlayInstances[0].id;
  grid=await apply('grid',[{nodeId:c.overlay.input,targetSurfaceId:surface,event:'Change',value:'Aaron Martin',hasValue:true}],grid);
  grid=await apply('grid',[{...click(c.overlay.save),targetSurfaceId:surface}],grid,{collectionRepeaterId:gridOwner});
  expect(grid.overlayInstances).toHaveLength(0);
  expect((await record(grid,gridOwner,'n:102')).name).toBe('Aaron Martin');
  expect((await record(independent,gridOwner,'n:102')).name).toBe('Bob Martin');
  expect(occurrence(grid,'n:102',c.grid.name)).toBe(bobId);
  const layout=await call('get_screen_layout',{screenId:g.screens.grid,revision:g.revision,previewSessionId:grid.sessionId,previewSessionVersion:grid.sessionVersion,limit:100});
  expect(layout.renderNodes.some(n=>n.id===bobId&&n.properties.text.value==='Aaron Martin')).toBe(true);
  // Add, retry identical operation, select across all pages, delete, reset.
  const args={screenId:g.screens.grid,revision:g.revision,sessionId:grid.sessionId,sessionVersion:grid.sessionVersion,operationId:randomUUID(),events:[click(c.grid.add)],collectionRepeaterId:gridOwner};
  grid=await call('simulate_preview',args);
  expect(grid.simulationStatus).toBe('Completed');
  expect(grid.collection.sourceCount).toBe(5);
  const replay=await call('simulate_preview',args);
  expect(replay.sessionVersion).toBe(grid.sessionVersion);
  expect(replay.collection.sourceCount).toBe(5);
  grid=await apply('grid',[{nodeId:gridOwner,event:'SelectAllCollectionItems'}],grid,{collectionRepeaterId:gridOwner});
  grid=await apply('grid',[click(c.grid.remove)],grid,{collectionRepeaterId:gridOwner});
  expect(grid.collection.sourceCount).toBe(0);
  expect(grid.collection.selectedCount).toBe(0);
  grid=await apply('grid',[click(c.grid.reset)],grid,{collectionRepeaterId:gridOwner,includeImage:true});
  expect(grid.collection.sourceCount).toBe(4);
  expect((await record(grid,gridOwner,'n:102')).name).toBe('Bob Martin');

  let catalog=await discover('catalog');
  catalog=await apply('catalog',[click(c.catalog.repr),click(c.catalog.mutate)],catalog,{collectionRepeaterId:g.owners.catalog});
  const product=await record(catalog,g.owners.catalog,'s:p1');
  expect(product.price).toBe('€01');
  expect(product.category).toBe('Office');
  expect(product.image.assetId).toBe(c.catalog.assets.p2);
  expect(catalog.collection.items[0].itemKey).toBe('s:p1');

  let explorer=await discover('explorer');
  const src=occurrence(explorer,'s:src',c.explorer.files),other=occurrence(explorer,'s:tests',c.explorer.files);
  explorer=await apply('explorer',[event(address(src,'s:main',c.explorer.fileRename),'Submit','Renamed.cs')],explorer);
  expect((await record(explorer,src,'s:main')).name).toBe('Renamed.cs');
  expect((await record(explorer,other,'s:main')).name).toBe('Tests.cs');
  explorer=await apply('explorer',[event(address(g.owners.explorer,'s:src',c.explorer.addFile),'Click')],explorer);
  expect((await inspect(explorer,src)).collection.sourceCount).toBe(3);
  explorer=await apply('explorer',[event(address(g.owners.explorer,'s:src',c.explorer.removeFolder),'Click')],explorer,{collectionRepeaterId:g.owners.explorer});
  expect(explorer.collection.sourceCount).toBe(1);
  expect((await record(explorer,other,'s:main')).name).toBe('Tests.cs');

  let grouped=await discover('grouped');
  grouped=await apply('grouped',[click(c.grouped.changeStatus)],grouped);
  expect((await record(grouped,g.owners.grouped,'s:a')).status).toBe('Closed');
  const groups=(await inspect(grouped,g.owners.grouped,{groupsOnly:true})).groups;
  expect(groups.find(group=>group.label==='Closed').itemCount).toBe(3);
  expect(groups.find(group=>group.label==='Open').itemCount).toBe(3);

  let board=await discover('kanban');
  const todo=occurrence(board,'s:todo',c.kanban.cards),doing=occurrence(board,'s:doing',c.kanban.cards);
  board=await apply('kanban',[event(address(todo,'n:2',c.kanban.move),'Click')],board);
  expect((await inspect(board,todo)).collection.sourceCount).toBe(1);
  expect((await record(board,doing,'n:2')).title).toBe('Prepare fixtures');
  board=await apply('kanban',[event(address(g.owners.kanban,'s:doing',c.kanban.addCard),'Click')],board);
  expect((await inspect(board,doing)).collection.sourceCount).toBe(3);

  let forms=await discover('forms');
  const a=address(g.owners.forms,'s:a',c.forms.input),b=address(g.owners.forms,'s:b',c.forms.input);
  expect((await record(forms,g.owners.forms,'s:a')).name).toBe('Alpha');
  forms=await apply('forms',[event(a,'Submit','Edited Alpha'),event(b,'Submit','Edited Beta')],forms);
  expect((await record(forms,g.owners.forms,'s:a')).name).toBe('Edited Alpha');
  expect((await record(forms,g.owners.forms,'s:b')).name).toBe('Edited Beta');
  expect((await call('get_document',{})).revision).toBe(g.revision);
});
