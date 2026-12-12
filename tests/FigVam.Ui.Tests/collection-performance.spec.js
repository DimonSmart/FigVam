const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');
const {performance}=require('node:perf_hooks');
const fs=require('node:fs/promises');

test('W6 benchmark: existing scalar collection binding, layout and PNG latency',async({server})=>{
  test.skip(process.env.FIGVAM_W6_COLLECTION_BENCHMARK!=='1','Isolated before/after benchmark');
  test.setTimeout(300_000);
  const {connection}=await import('../../docs/examples/create-collections-gallery.mjs');
  const reports=[];
  const path=(name,expectedType)=>({path:[{type:'property',name}],operation:'Value',expectedType});
  const sample=async(fn)=>{
    const times=[];
    for(let i=0;i<8;i++){
      const start=performance.now();
      await fn();
      if(i>=2)times.push(performance.now()-start);
    }
    const sorted=times.sort((a,b)=>a-b);
    return {medianMs:(sorted[2]+sorted[3])/2,p95Ms:sorted[sorted.length-1],samplesMs:times};
  };
  for(const count of [100,1000]){
    const mcp=await connection(server.url,bearer,randomUUID());
    const revision=(await mcp.call('get_document')).structuredContent.revision;
    const pageId=randomUUID(),screenId=randomUUID(),owner=randomUUID(),template=randomUUID(),empty=randomUUID(),datasetId=randomUUID();
    const rows=Array.from({length:count},(_,i)=>({id:i,name:'Record '+i}));
    const commands=[
      ['create_page',{pageId,name:'Benchmark'}],
      ['create_screen',{pageId,screenId,name:'Collection benchmark',width:960,height:640}],
      ['create_node',{parentId:screenId,nodeId:owner,kind:'Frame',name:'Collection',properties:{width:920,height:600,layout:'Vertical',gap:2}}],
      ['create_node',{parentId:owner,nodeId:template,kind:'Text',name:'Template',properties:{width:900,height:24,text:'Record'}}],
      ['create_node',{parentId:owner,nodeId:empty,kind:'Text',name:'Empty',properties:{width:900,height:24,text:'Empty'}}],
      ['create_dataset',{datasetId,name:'Records',fixtureJson:JSON.stringify({rows})}],
      ['set_repeater',{nodeId:owner,repeater:{datasetId,items:path('rows','Array'),templateNodeId:template,emptyViewNodeId:empty,itemKey:'id',
        bindings:[{nodeId:template,property:'text',binding:path('name','String')}]}}]
    ];
    const saved=(await mcp.call('execute_batch',{expectedRevision:revision,operations:commands.map(([command,args],i)=>({id:'s'+i,command,arguments:args}))})).structuredContent;
    const r=saved.revision;
    expect(r).toBe(revision+1);
    const session=(await mcp.call('simulate_preview',{...(process.env.FIGVAM_W6_CANDIDATE==='baseline'?{}:{responseMode:'Full'}),screenId,revision:r,events:[],collectionRepeaterId:owner})).structuredContent;
    expect(session.simulationStatus).toBe('Completed');
    expect(session.collection.sourceCount).toBe(count);
    const args={screenId,revision:r,previewSessionId:session.sessionId,previewSessionVersion:session.sessionVersion};
    const bindings=await sample(async()=>{
      const result=(await mcp.call('evaluate_repeater',{nodeId:owner,revision:r,limit:1})).structuredContent;
      expect(result.total).toBe(count);
      expect(result.diagnostic??null).toBeNull();
    });
    const layout=await sample(async()=>{
      const result=(await mcp.call('get_screen_layout',{...args,limit:1,includeRenderNodes:false})).structuredContent;
      expect(result.total).toBeGreaterThanOrEqual(count);
      expect(result.diagnostics??[]).toEqual([]);
    });
    const png=await sample(async()=>{
      const result=await mcp.call('render_screen',args);
      expect(result.content.some(p=>p.type==='image'&&p.data.length>0)).toBe(true);
    });
    reports.push({count,bindings,layout,png});
  }
  const report={method:'MCP round-trip latency; evaluation, projection+layout, PNG pipeline incl. transfer; Release; 2 warm-ups, 6 samples',reports};
  console.log(JSON.stringify(report));
  if(process.env.FIGVAM_W6_COLLECTION_OUTPUT)await fs.writeFile(process.env.FIGVAM_W6_COLLECTION_OUTPUT,JSON.stringify(report,null,2));
});
