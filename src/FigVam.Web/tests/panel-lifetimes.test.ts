import { describe, expect, it, vi } from 'vitest';
import type { ApiClient } from '../src/api/api-client';
import { createComponents, createComponentsModel } from '../src/features/components/components';
import { createDatasets, createDatasetsModel } from '../src/features/datasets/datasets';
import { createStyles, createStyleModels } from '../src/features/styles/styles';

const context=()=>({documentId:'doc',documentRole:'Owner',revision:1,catalogRevision:1,token:'session',generation:1,navigationEpoch:1});
function datasetDependencies(){
  return {getContext:context,pageSize:10,isActive:()=>true,openUsage:vi.fn(),startRequest:()=>({signal:new AbortController().signal,current:1}),
    synchronizeConfirmation:vi.fn(async(_signal:AbortSignal,_revision:number,_current:()=>boolean)=>true),
    refreshWorkspace:vi.fn(async(_signal:AbortSignal,_current:()=>boolean)=>true),
    run:vi.fn(async(_retry:()=>Promise<unknown>,work:(signal:AbortSignal,current:()=>boolean)=>Promise<unknown>)=>work(new AbortController().signal,()=>true))};
}
function client(fn:(...args:Parameters<ApiClient>)=>Promise<unknown>):ApiClient{
  return Object.assign(fn,{readPng:async()=>new Blob()});
}
describe('independent panel lifetimes',()=>{
  it('reloads only the selected style usages when node references change',async()=>{
    const ctx=context(),models=createStyleModels();
    const panel=vi.spyOn(models.panel,'publish'),usage=vi.spyOn(models.usage,'publish');
    let pendingSignal:AbortSignal|null|undefined,finish!:()=>void;
    const request=client(async(path,_options,signal)=>{
      const revision=Number(new URL(path,'http://localhost').searchParams.get('revision'));
      if(revision===1){
        pendingSignal=signal;
        await new Promise<void>(resolve=>{finish=resolve;});
      }
      return {revision,offset:0,total:1,items:[{kind:'nodeProperty',ownerId:`node-${revision}`}]};
    });
    const styles=createStyles({models,request,getContext:()=>ctx,getTokens:()=>[],selectLayer:vi.fn(),
      startRequest:datasetDependencies().startRequest,readPages:vi.fn()});
    const catalog=[{id:'style',name:'Style',type:0,fields:{},basedOnStyleId:null}];
    styles.apply(catalog);
    panel.mock.lastCall?.[0]?.select('style');
    ctx.revision=2;
    styles.apply(catalog,true);
    expect(pendingSignal?.aborted).toBe(true);
    finish();
    await vi.waitFor(()=>expect(usage.mock.lastCall?.[0]?.usages).toEqual([expect.objectContaining({ownerId:'node-2'})]));
  });
  it('refreshes component references at the current revision, preserving selection and automatic paging',async()=>{
    const ctx={...context()},model=createComponentsModel(),publish=vi.spyOn(model,'publish');
    const paths:string[]=[];
    const request=client(async path=>{
      paths.push(path);
      if(path.includes('/references?')){
        const offset=Number(new URL(path,'http://localhost').searchParams.get('offset'));
        return {items:[{usageKey:'instance:'+offset,definitionId:'chosen',kind:'Instance',nodeId:`node-${ctx.revision}-${offset}`,nodeName:'Node',chain:[]}],total:2,directTotal:2,indirectTotal:0,affectedScreenCount:1};
      }
      if(path.includes('/components/chosen?'))return {component:{id:'chosen',name:'Chosen',description:'',rootNodeId:'root',parameters:[],slots:[],variants:[]}};
      return {items:[{id:'chosen',name:'Chosen'}],total:1};
    });
    const components=createComponents({model,request,pageSize:10,getContext:()=>ctx});
    await components.load();
    publish.mock.lastCall?.[0]?.select('chosen');
      await vi.waitFor(()=>expect(publish.mock.lastCall?.[0]?.state.component?.id).toBe('chosen'));
      expect(publish.mock.lastCall?.[0]?.state.usages).toEqual([]);
      publish.mock.lastCall?.[0]?.showUsages();
    await vi.waitFor(()=>expect(publish.mock.lastCall?.[0]?.state.usages.map(u=>u.nodeId)).toEqual(['node-1-0','node-1-1']));
    expect(paths.some(path=>path.includes('/references?')&&path.includes('offset=1'))).toBe(true);
    ctx.revision=2;
    components.refresh();
    await vi.waitFor(()=>expect(publish.mock.lastCall?.[0]?.state).toMatchObject({selection:'chosen',usages:[{nodeId:'node-2-0'},{nodeId:'node-2-1'}]}));
    expect(paths.some(path=>path.includes('/references?')&&path.includes('revision=2')&&path.includes('offset=1'))).toBe(true);
  });
  it('discards component reads after revision, selection, or document changes',async()=>{
    const ctx={...context()},model=createComponentsModel(),publish=vi.spyOn(model,'publish');
    let finish:((value:unknown)=>void)|undefined;
    const request=client(async path=>{
      if(path.includes('/references?'))return new Promise(resolve=>{finish=resolve;});
      if(path.includes('/components/chosen?'))return {component:{id:'chosen',name:'Chosen',description:'',rootNodeId:'root',parameters:[],slots:[],variants:[]}};
      return {items:[{id:'chosen',name:'Chosen'}],total:1};
    });
    const components=createComponents({model,request,pageSize:10,getContext:()=>ctx});
    for(const change of [()=>{ctx.revision++;},()=>{publish.mock.lastCall?.[0]?.search('');},()=>{ctx.documentId='other';components.reset();}]){
      components.reset();
      await components.load();
      publish.mock.lastCall?.[0]?.select('chosen');
      await vi.waitFor(()=>expect(publish.mock.lastCall?.[0]?.state.component?.id).toBe('chosen'));
      expect(publish.mock.lastCall?.[0]?.state.usages).toEqual([]);
      publish.mock.lastCall?.[0]?.showUsages();
      await vi.waitFor(()=>expect(finish).toBeTypeOf('function'));
      const resolve=finish; finish=undefined;
      change(); resolve?.({items:[{usageKey:'instance:stale',definitionId:'chosen',kind:'Instance',nodeId:'stale',nodeName:'Stale',chain:[]}],total:1,directTotal:1,indirectTotal:0,affectedScreenCount:1});
      await new Promise(resolve=>setTimeout(resolve,0));
      expect(publish.mock.lastCall?.[0]?.state.usages.some(u=>u.nodeId==='stale')).toBeFalsy();
    }
  });
  it('cancels only superseded panel reads, and aborts both on document reset',async()=>{
    const reads:{path:string;signal:AbortSignal|null|undefined;finish:(value:unknown)=>void}[]=[];
    const request=client((path,_options,signal)=>new Promise(resolve=>reads.push({path,signal,finish:resolve})));
    const components=createComponents({model:createComponentsModel(),request,pageSize:10,getContext:context});
    const datasets=createDatasets({model:createDatasetsModel(),request,...datasetDependencies()});
    const first=components.load(),other=datasets.load(),second=components.load();
    expect(reads).toHaveLength(3);
    expect(reads[0]?.signal?.aborted).toBe(true);
    expect(reads[1]?.signal?.aborted).toBe(false);
    expect(reads[2]?.signal?.aborted).toBe(false);
    components.reset();datasets.reset();
    expect(reads[1]?.signal?.aborted).toBe(true);
    expect(reads[2]?.signal?.aborted).toBe(true);
    reads.forEach(read=>read.finish({items:[],total:0}));
    await Promise.all([first,other,second]);
  });
  it('retries dataset reads through the foreground workspace refresh, not command synchronization',async()=>{
    const model=createDatasetsModel(),publish=vi.spyOn(model,'publish');
    const dependencies=datasetDependencies();
    createDatasets({model,request:client(async()=>({items:[],total:0})),...dependencies});
    publish.mock.lastCall?.[0]?.reload();
    await vi.waitFor(()=>expect(dependencies.refreshWorkspace).toHaveBeenCalledOnce());
    expect(dependencies.refreshWorkspace).toHaveBeenCalledWith(expect.any(AbortSignal),expect.any(Function));
    expect(dependencies.synchronizeConfirmation).not.toHaveBeenCalled();
    const retry=dependencies.run.mock.lastCall?.[0];
    expect(retry).toBeDefined();
    await retry?.();
    expect(dependencies.refreshWorkspace).toHaveBeenCalledTimes(2);
  });
  it('preserves a dataset selected after a create command was submitted',async()=>{
    const model=createDatasetsModel(),publish=vi.spyOn(model,'publish');
    let finish!: (value:unknown)=>void;
    let commandId='';
    const request=client(async(path,options)=>{
      if(options?.method==='POST'){
        commandId=JSON.parse(String(options.body)).commandId as string;
        return new Promise(resolve=>{finish=resolve;});
      }
      if(path.includes('/fixture?'))return {fixtureJson:'[]'};
      if(path.includes('/datasets/existing?'))return {dataset:{name:'Existing'}};
      return {items:[{id:'existing',name:'Existing'}],total:1};
    });
    const dependencies=datasetDependencies();
    const datasets=createDatasets({model,request,...dependencies});
    await datasets.load();
    publish.mock.lastCall?.[0]?.create('New dataset',false,'[]');
    publish.mock.lastCall?.[0]?.select('existing');
    expect(commandId).not.toBe('');
    finish({status:'ACCEPTED',documentId:'doc',commandId,revision:1,pageId:null,screenId:null,nodeId:null,versionId:null,affectedIds:[]});
    await vi.waitFor(()=>expect(publish.mock.lastCall?.[0]?.busy).toBe(false));
    expect(dependencies.synchronizeConfirmation).toHaveBeenCalledOnce();
    expect(dependencies.synchronizeConfirmation).toHaveBeenCalledWith(expect.any(AbortSignal),1,expect.any(Function));
    expect(dependencies.refreshWorkspace).not.toHaveBeenCalled();
    expect(publish.mock.lastCall?.[0]?.state.selection).toBe('existing');
  });
});
