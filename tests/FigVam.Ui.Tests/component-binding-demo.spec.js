const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');
const EMPTY='00000000-0000-0000-0000-000000000000';

test('StoryCard parameter bindings and control reset use one real Preview session',async({server})=>{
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
});
