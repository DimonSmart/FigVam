const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');
const EMPTY='00000000-0000-0000-0000-000000000000';

test('StoryCard parameter bindings and control reset use one real Preview session',async({server,request})=>{
  test.setTimeout(240_000);
  const {createComponentBindingDemo}=await import('../../docs/examples/create-component-binding-demo.mjs');
  const g=await createComponentBindingDemo(server.url,bearer);
  const simulate=async(events=[],prior=null,extra={})=>{
    const result=(await g.mcp.call('simulate_preview',{screenId:g.screen,revision:g.revision,responseMode:'Full',
      events,collectionRepeaterId:g.owner,...(prior?{sessionId:prior.sessionId,sessionVersion:prior.sessionVersion,operationId:randomUUID()}:{}),...extra})).structuredContent;
    expect(result.simulationStatus,JSON.stringify(result.diagnostics)).toBe('Completed');
    return result;
  };
  const effective=(result,nodeId,property)=>result.effectiveProperties.find(n=>n.occurrenceId===nodeId)?.[property];
  const click=nodeId=>({nodeId,event:'Click'});
  const change=value=>({nodeId:g.input,event:'Change',value,hasValue:true});
  const select=itemKey=>({nodeId:EMPTY,collectionAddress:{repeaterId:g.owner,itemKey,nodeId:g.choose},event:'Click'});
  const first=await simulate();
  const occurrence=(key,nodeId)=>first.collection.items.find(x=>x.itemKey===key&&x.nodeId===nodeId)?.occurrenceId;
  const one=occurrence('s:one',g.title),two=occurrence('s:two',g.title);
  expect(one).toBeTruthy();expect(two).toBeTruthy();expect(one).not.toBe(two);
  const selected=await simulate([select('s:one')],first,{effectiveNodeIds:[one,two,g.input]});
  expect(effective(selected,one,'text')).toBe('Compiler update');
  expect(effective(selected,two,'text')).toBe('Local AI');
  expect(effective(selected,g.input,'value')).toBe('Compiler update');
  const edited=await simulate([change('Unsaved edit')],selected,{effectiveNodeIds:[g.input]});
  expect(effective(edited,g.input,'value')).toBe('Unsaved edit');
  const cancelled=await simulate([click(g.cancel)],edited,{effectiveNodeIds:[g.input]});
  expect(effective(cancelled,g.input,'value')).toBe('Compiler update');
  const switched=await simulate([change('Another edit'),select('s:two')],cancelled,{effectiveNodeIds:[g.input]});
  expect(effective(switched,g.input,'value')).toBe('Local AI');
  const saved=await simulate([change('Updated AI'),click(g.save)],switched,{effectiveNodeIds:[one,two,g.input]});
  expect(effective(saved,one,'text')).toBe('Compiler update');
  expect(effective(saved,two,'text')).toBe('Updated AI');
  expect(effective(saved,g.input,'value')).toBe('Updated AI');
  let sessionVersion=saved.sessionVersion;
  for(const [width,height] of [[800,600],[1920,1080]]){
    const changed=(await g.mcp.call('manage_preview_session',{sessionId:saved.sessionId,sessionVersion,operationId:randomUUID(),
      operation:'SetPresentation',theme:'Light',width,height})).structuredContent;
    sessionVersion=changed.sessionVersion;
    const rendered=await g.mcp.call('render_screen',{screenId:g.screen,revision:g.revision,previewSessionId:saved.sessionId,previewSessionVersion:sessionVersion});
    const png=Buffer.from(rendered.content.find(p=>p.type==='image').data,'base64');
    expect(png.readUInt32BE(16)).toBe(width);expect(png.readUInt32BE(20)).toBe(height);
  }
  await g.mcp.call('manage_preview_session',{sessionId:saved.sessionId,operation:'Close'});

  // Authored bindings and runtime occurrences are separate contracts.
  const key='parameter:'+g.titleParam;
  const root=server.url+'/api/v1/documents/'+g.documentId;
  const headers={Authorization:'Bearer '+bearer};
  const getBinding=async revision=>{
    const response=await request.get(root+'/behavior/bindings/'+g.anchor+'?revision='+revision,{headers});
    expect(response.ok(),await response.text()).toBeTruthy();
    return response.json();
  };
  const discover=(await g.mcp.call('get_property_binding',{nodeId:g.anchor,revision:g.revision})).structuredContent;
  expect(discover.supportedParameters[key].id).toBe(g.titleParam);
  expect(discover.bindings[key].type).toBe('itemValue');
  expect((await getBinding(g.revision)).bindings[key].type).toBe('itemValue');
  const origin=selected.effectiveProperties.find(n=>n.occurrenceId===one).propertyProvenance.text.sources;
  expect(origin.some(s=>s.parameterId===g.titleParam&&s.detail.includes('resolution=binding')&&s.detail.includes('s:one'))).toBe(true);
  expect((await g.mcp.call('get_document')).structuredContent.revision).toBe(g.revision);
  const removed=(await g.mcp.call('remove_property_binding',{nodeId:g.anchor,property:key,expectedRevision:g.revision})).structuredContent;
  expect(removed.revision).toBe(g.revision+1);
  g.revision=removed.revision;
  expect((await getBinding(g.revision)).bindings[key]).toBeUndefined();
  const fallback=await simulate([],null,{effectiveNodeIds:[one,two]});
  expect(effective(fallback,one,'text')).toBe('Untitled story');
  expect(effective(fallback,two,'text')).toBe('Untitled story');
  await g.mcp.call('manage_preview_session',{sessionId:fallback.sessionId,operation:'Close'});
  const history=async operation=>{
    const response=await request.post(root+'/commands/'+operation,{headers,data:{commandId:randomUUID()}});
    expect(response.ok(),await response.text()).toBeTruthy();
    g.revision=(await response.json()).revision;
  };
  await history('undo');
  expect((await getBinding(g.revision)).bindings[key].type).toBe('itemValue');
  await history('redo');
  expect((await getBinding(g.revision)).bindings[key]).toBeUndefined();
  await history('undo');
  expect((await getBinding(g.revision)).bindings[key].type).toBe('itemValue');
  const revised=(await g.mcp.call('set_node_properties',{nodeId:g.title,properties:{fontSize:24},expectedRevision:g.revision})).structuredContent;
  expect(revised.revision).toBe(g.revision+1);
  g.revision=revised.revision;
  const refreshed=await simulate([],null,{effectiveNodeIds:[one,two]});
  for(const [id,title] of [[one,'Compiler update'],[two,'Local AI']]){
    const node=refreshed.effectiveProperties.find(n=>n.occurrenceId===id);
    expect(node.text).toBe(title);
    expect(node.effectiveProperties.fontSize.value).toBe(24);
  }
  await g.mcp.call('manage_preview_session',{sessionId:refreshed.sessionId,operation:'Close'});
});
