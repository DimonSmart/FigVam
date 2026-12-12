const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');
const {performance}=require('node:perf_hooks');
const fs=require('node:fs/promises');

const EMPTY='00000000-0000-0000-0000-000000000000';
test('Discovery response benchmark: identical collection gallery tasks',async({server})=>{
  test.skip(process.env.FIGVAM_DISCOVERY_BENCHMARK!=='1','Isolated before/after benchmark');
  test.setTimeout(900_000);
  const candidate=process.env.FIGVAM_DISCOVERY_CANDIDATE==='1';
  const {createCollectionsGallery}=await import('../../docs/examples/create-collections-gallery.mjs');
  const g=await createCollectionsGallery(server.url,bearer,{editable:true});
  const mcp=g.mcp,c=g.controls;
  const raw=async(name,args)=>(await mcp.call(name,args));
  const read=async(name,args)=>(await raw(name,args)).structuredContent;
  const dateId=randomUUID(),tabId=randomUUID();
  await read('create_node',{parentId:g.templates.forms,nodeId:dateId,kind:'DatePicker',name:'Appointment',properties:{width:190,height:38,value:'2026-12-10'}});
  await read('create_node',{parentId:g.templates.forms,nodeId:tabId,kind:'TabControl',name:'Repeated tabs',properties:{width:300,height:110}});
  const revision=(await read('get_document',{})).revision;
  const mode=(name,extra={})=>candidate?{responseMode:name,...extra}:extra;
  const start=async(screen,extra={})=>read('simulate_preview',{screenId:g.screens[screen],revision,events:[],...mode('Full'),...extra});
  const address=(repeaterId,itemKey,nodeId)=>({repeaterId,itemKey,nodeId});
  const action=(collectionAddress,event,value)=>({nodeId:EMPTY,collectionAddress,event,...(value===undefined?{}:{value,hasValue:true})});
  const click=nodeId=>({nodeId,event:'Click'});
  const change=(nodeId,value)=>({nodeId,event:'Change',value,hasValue:true});
  const sessionArgs=state=>({sessionId:state.sessionId,sessionVersion:state.sessionVersion});
  const collection=async(state,repeaterId,extra={})=>(await read('discover_preview_collections',{...sessionArgs(state),repeaterId,...extra})).inspection;
  let sample=null;
  const measured=async(name,args)=>{
    const start=performance.now();
    const result=await raw(name,args);
    const elapsed=performance.now()-start;
    const json=JSON.stringify({...result,content:result.content.filter(part=>part.type!=='image')});
    const pngBytes=result.content.filter(part=>part.type==='image').reduce((n,p)=>n+Buffer.from(p.data,'base64').length,0);
    sample.push({tool:name,elapsedMs:elapsed,json,pngBytes});
    return result.structuredContent;
  };
  const apply=async(screen,state,events,responseMode='Summary',extra={})=>{
    const result=await measured('simulate_preview',{screenId:g.screens[screen],revision,...sessionArgs(state),operationId:randomUUID(),events,...mode(responseMode,extra)});
    expect(result.simulationStatus).toBe('Completed');
    return result;
  };
  const occurrence=(state,key,source)=>state.collection.items.find(x=>x.itemKey===key&&x.nodeId===source).occurrenceId;
  const tasks=[
    ['DataGrid checkbox',async()=>{
      const s=await start('grid');
      const n=await apply('grid',s,[action(address(g.owners.grid,'n:102',c.grid.check),'Click')]);
      expect((await collection(n,g.owners.grid)).collection.selectedCount).toBe(1);
    }],
    ['Catalog sort and filter',async()=>{
      const s=await start('catalog');
      const n=await apply('catalog',s,[click(c.catalog.sort),change(c.catalog.search,'Compact keyboard')]);
      expect((await collection(n,g.owners.catalog)).collection.filteredCount).toBe(1);
    }],
    ['Find nested file',async()=>{
      const s=await start('explorer');
      const parent=(await measured('discover_preview_collections',{...sessionArgs(s),repeaterId:g.owners.explorer,itemKey:'s:src'})).inspection;
      const child=parent.controls.find(x=>x.nodeId===c.explorer.files).occurrenceId;
      const record=(await measured('discover_preview_collections',{...sessionArgs(s),repeaterId:child,itemKey:'s:main'})).inspection;
      expect(record.records[0].fields.name).toBe('Program.cs');
    }],
    ['Collapse issue group',async()=>{
      const s=await start('grouped');
      const groups=await collection(s,g.owners.grouped,{groupsOnly:true});
      const key=groups.groups[0].key;
      const detail=await collection(s,g.owners.grouped,{groupKey:key});
      const id=detail.controls.find(x=>x.nodeId===c.grouped.expand).occurrenceId;
      const n=await apply('grouped',s,[click(id)]);
      expect((await collection(n,g.owners.grouped,{groupKey:key})).group.isExpanded).toBe(false);
    }],
    ['Expand accordion',async()=>{
      const s=await start('settings');
      const n=await apply('settings',s,[action(address(g.owners.settings,'s:account',c.settings.sectionToggle),'Click')]);
      expect((await collection(n,g.owners.settings,{itemKey:'s:account'})).records[0].key).toBe('s:account');
    }],
    ['Edit runtime record',async()=>{
      const s=await start('forms');
      const n=await apply('forms',s,[action(address(g.owners.forms,'s:a',c.forms.input),'Submit','Edited Alpha')],'Changes');
      expect((await collection(n,g.owners.forms,{itemKey:'s:a'})).records[0].fields.name).toBe('Edited Alpha');
    }],
    ['Open Select',async()=>{
      const s=await start('forms',{collectionRepeaterId:g.owners.forms,collectionLimit:128});
      const id=occurrence(s,'s:a',c.forms.select);
      const n=await apply('forms',s,[click(id)],'Inspection',{effectiveNodeIds:[id],...(candidate?{includeSurfaces:true,includeFunctionalParts:false}:{})});
      expect(n.overlaySurfaces.some(x=>x.contentSource==='ControlTemplatePart')).toBe(true);
    }],
    ['Open DatePicker',async()=>{
      const s=await start('forms',{collectionRepeaterId:g.owners.forms,collectionLimit:128});
      const id=occurrence(s,'s:a',dateId);
      const n=await apply('forms',s,[click(id)],'Inspection',{effectiveNodeIds:[id],...(candidate?{includeSurfaces:true,includeFunctionalParts:false}:{})});
      expect(n.overlaySurfaces.some(x=>x.dynamicRole==='CalendarDay')).toBe(true);
    }],
    ['Switch repeated TabControl',async()=>{
      const s=await start('forms',{collectionRepeaterId:g.owners.forms,collectionLimit:128});
      const id=occurrence(s,'s:a',tabId);
      const header=s.functionalParts.find(p=>p.nodeId===id&&p.role==='Header'&&!p.selected);
      expect(header).toBeTruthy();
      await apply('forms',s,[{nodeId:id,event:'Click',role:'Header',tabId:header.tabId}]);
    }],
    ['Scroll collection container',async()=>{
      const s=await start('scroll');
      await apply('scroll',s,[{nodeId:c.scroll.host,event:'ScrollTo',pointX:0,pointY:180}]);
    }],
    ['Overlay geometry',async()=>{
      const s=await start('grid');
      const n=await apply('grid',s,[action(address(g.owners.grid,'n:102',c.grid.edit),'Click')],'Changes');
      const surface=candidate?n.changes.find(x=>x.kind==='OverlayOpened').surfaceId:n.overlayInstances[0].id;
      const layout=await measured('get_screen_layout',{...(candidate?{}:{screenId:g.screens.editOverlay}),revision,
        previewSessionId:n.sessionId,previewSessionVersion:n.sessionVersion,previewSurfaceId:surface,nodeId:c.overlay.input,includeRenderNodes:false});
      expect(layout.boxes).toHaveLength(1);
    }],
    ['Insert and remove records',async()=>{
      const s=await start('grid');
      let n=await apply('grid',s,[click(c.grid.add)],'Changes');
      expect((await collection(n,g.owners.grid)).collection.sourceCount).toBe(5);
      n=await apply('grid',n,[{nodeId:g.owners.grid,event:'SelectAllCollectionItems'},click(c.grid.remove)],'Changes');
      expect((await collection(n,g.owners.grid)).collection.sourceCount).toBe(0);
    }],
    ['PNG separately',async()=>{
      const s=await start('grid');
      await measured('render_screen',{screenId:g.screens.grid,revision,previewSessionId:s.sessionId,previewSessionVersion:s.sessionVersion});
      expect(sample[0].pngBytes).toBeGreaterThan(0);
    }]
  ];
  const reports=[];
  for(const [name,run] of tasks){
    const samples=[];
    for(let i=0;i<22;i++){
      sample=[];
      await run();
      if(i>=2)samples.push(sample);
    }
    reports.push({name,samples});
  }
  await fs.writeFile(process.env.FIGVAM_DISCOVERY_OUTPUT,JSON.stringify({candidate,reports}));
});
