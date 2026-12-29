import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ApiClient } from '../src/api/api-client';
import { ApiError } from '../src/api/api-client';
import { createNodeEditQueue, draft, scopeKey, type Context, type Target, type Operation, type Automatic, type Draft } from '../src/features/editor/node-edit-queue';

const initial: Target = { documentId: 'document', documentRole: 'Editor', screen: 'screen', nodeId: 'node',
  revision: 1, navigationEpoch: 1, selectionIntent: 1, token: 'token', theme: 'Light', variantId: null };
const key = scopeKey(initial)!;
function deferred<T>() { let resolve!: (value: T) => void; const promise = new Promise<T>(r=>resolve=r); return { promise, resolve }; }
function setup() {
  vi.useFakeTimers();
  let context: Context = { ...initial };
  const request = Object.assign(vi.fn<ApiClient>(), { readPng: vi.fn<ApiClient['readPng']>() });
  const acknowledge = (body: {commandId:string;nodeId:string}, revision: number) => ({ status:'ACCEPTED', documentId:'document', commandId:body.commandId,
    revision, nodeId:body.nodeId, screenId:null, pageId:null, versionId:null, affectedIds:[] });
  request.mockImplementation(async (_path, options) => acknowledge(JSON.parse(String(options?.body)), (context.revision??1)+1));
  const synchronize = vi.fn(async (revision:number) => { context={...context,revision}; return true; });
  const previewProperties=vi.fn(),selectCommandResult=vi.fn(),refresh=vi.fn();
  const prepareAutomatic=vi.fn((state:Draft, entry:Automatic, current:Context):Operation|{error:string}|null=>({key:scopeKey(entry.target)!,
    command:'set-node-properties', state:'ready', draft:state, documentId:entry.target.documentId, screen:entry.target.screen, sent:new Map(entry.fields), auto:true,
    body:{commandId:crypto.randomUUID(),nodeId:entry.target.nodeId,expectedRevision:current.revision,properties:Object.fromEntries([...entry.fields].map(([n,v])=>[n,v.value]))}}));
  const queue=createNodeEditQueue({request,getContext:()=>context,prepareAutomatic,synchronize,selectCommandResult,previewProperties,
    closeInaccessibleDocument:vi.fn(),isModelReady:()=>true,updateControls:vi.fn(),render:vi.fn(),refresh});
  const state=draft();
  function edit(value:string, immediate=false, previewOnly=false) {
    state.values.set('text',value);
    queue.schedule(state,{...initial,revision:context.revision??1},'text',{raw:value,value:{type:'string',value}},immediate,previewOnly);
  }
  return {queue,state,request,previewProperties,synchronize,selectCommandResult,prepareAutomatic,acknowledge,edit,
    navigate:(patch:Partial<Context>)=>{context={...context,...patch};}};
}
afterEach(()=>vi.useRealTimers());

describe('node edit queue',()=>{
  it('debounces edits and never submits a color-preview-only draft on blur',async()=>{
    const {queue,edit,state,request,previewProperties}=setup();
    edit('first');await vi.advanceTimersByTimeAsync(300);edit('latest');await vi.advanceTimersByTimeAsync(499);
    expect(request).not.toHaveBeenCalled();await vi.advanceTimersByTimeAsync(1);
    expect(request).toHaveBeenCalledTimes(1);expect(state.values.size).toBe(0);
    edit('preview',false,true);queue.finishApply(state);await vi.advanceTimersByTimeAsync(10000);
    expect(request).toHaveBeenCalledTimes(1);expect(previewProperties).toHaveBeenLastCalledWith(expect.objectContaining({nodeId:'node'}),{text:{type:'string',value:'preview'}});
    queue.commitField(state,'text');await vi.advanceTimersByTimeAsync(0);expect(request).toHaveBeenCalledTimes(2);
    queue.clear();
  });
  it('preserves a newer draft while an earlier immutable command is awaiting acknowledgement',async()=>{
    const {queue,edit,state,request,acknowledge}=setup();const pending=deferred<unknown>();request.mockReturnValueOnce(pending.promise);
    edit('first',true);await vi.advanceTimersByTimeAsync(0);const firstBody=JSON.parse(String(request.mock.calls[0]?.[1]?.body));
    edit('second',true);await vi.advanceTimersByTimeAsync(0);expect(request).toHaveBeenCalledTimes(1);
    pending.resolve(acknowledge(firstBody,2));await queue.getOperation(key)?.completion;
    expect(state.values.get('text')).toBe('second');expect(queue.getAutomatic(state)?.target.revision).toBe(2);
    await vi.advanceTimersByTimeAsync(1);const secondBody=JSON.parse(String(request.mock.calls[1]?.[1]?.body));
    expect(secondBody.commandId).not.toBe(firstBody.commandId);expect(secondBody.expectedRevision).toBe(2);expect(state.values.size).toBe(0);queue.clear();
  });
  it('retries an uncertain command with the exact same serialized payload',async()=>{
    const {queue,state,edit,request}=setup();request.mockRejectedValueOnce(new Error('Lost acknowledgement'));
    edit('value',true);await vi.advanceTimersByTimeAsync(0);expect(queue.getOperation(key)?.state).toBe('uncertain');
    expect(await queue.flushDrafts(()=>state.values.size>0)).toBe('uncertain');const payload=request.mock.calls[0]?.[1]?.body;
    queue.retry(state);await queue.getOperation(key)?.completion;
    expect(request.mock.calls[1]?.[1]?.body).toBe(payload);expect(state.values.size).toBe(0);queue.clear();
  });
  it('retries synchronization without resending a confirmed command',async()=>{
    const {queue,state,edit,request,synchronize}=setup();synchronize.mockResolvedValueOnce(false);
    edit('value',true);await vi.advanceTimersByTimeAsync(0);expect(queue.getOperation(key)?.state).toBe('sync');
    queue.retry(state);await queue.getOperation(key)?.completion;
    expect(request).toHaveBeenCalledTimes(1);expect(synchronize).toHaveBeenCalledTimes(2);expect(state.values.size).toBe(0);queue.clear();
  });
  it('does not silently retry rejected edits and clears the speculative preview',async()=>{
    const {queue,state,edit,request,previewProperties}=setup();request.mockRejectedValueOnce(new ApiError(400,{code:'INVALID_PROPERTY'}));
    edit('invalid',true);await vi.advanceTimersByTimeAsync(0);expect(queue.getOperation(key)).toBeUndefined();
    expect(queue.getAutomatic(state)?.rejected).toBe(true);expect(previewProperties).toHaveBeenLastCalledWith(expect.anything(),{});
    await vi.advanceTimersByTimeAsync(5000);expect(request).toHaveBeenCalledTimes(1);expect(await queue.flushDrafts(()=>state.values.size>0)).toBe('unsaved');queue.clear();
  });
  it('cancels the timer and discards captured edits when the document is closed',async()=>{
    const {queue,state,edit,request}=setup();edit('draft');queue.clearDocument('document');await vi.advanceTimersByTimeAsync(1000);
    expect(request).not.toHaveBeenCalled();expect(queue.getAutomatic(state)).toBeUndefined();expect(queue.hasAutomatic('document')).toBe(false);queue.clear();
  });
});
