import { describe,expect,it } from 'vitest';
import { VisualWorkQueue } from '../src/canvas/component-visual-queue';
const tick=async()=>{for(let i=0;i<8;i++)await Promise.resolve();};
describe('component visual work',()=>{
  it('deduplicates requests and does not cancel other subscribers',async()=>{
    const q=new VisualWorkQueue<number>();let calls=0;let release!:(n:number)=>void;
    const run=()=>{calls++;return new Promise<number>(r=>release=r);};
    const a=new AbortController(),b=new AbortController();
    const first=q.enqueue('x',1,a.signal,run),second=q.enqueue('x',3,b.signal,run);
    const failure=expect(first).rejects.toMatchObject({name:'AbortError'});
    await tick();a.abort();await failure;release(42);
    expect(await second).toBe(42);expect(calls).toBe(1);
  });
  it('bounds concurrency and promotes selected jobs ahead of near-visible ones',async()=>{
    const q=new VisualWorkQueue<string>(1),signal=new AbortController().signal;
    const order:string[]=[];let release!:()=>void;
    const a=q.enqueue('a',1,signal,async()=>{order.push('a');await new Promise<void>(r=>release=r);return 'a';});
    const b=q.enqueue('b',0,signal,async()=>{order.push('b');return 'b';});
    const c=q.enqueue('c',1,signal,async()=>{order.push('c');return 'c';});
    const promoted=q.enqueue('b',3,signal,async()=>{throw Error('duplicate');});
    await tick();expect(order).toEqual(['a']);release();await Promise.all([a,b,c,promoted]);expect(order).toEqual(['a','b','c']);
  });
  it('does not release a running slot before cancelled work settles',async()=>{
    const q=new VisualWorkQueue<number>(2),a=new AbortController(),b=new AbortController();
    let releaseA!:(n:number)=>void,releaseB!:(n:number)=>void,started=0;
    const first=q.enqueue('a',1,a.signal,()=>new Promise<number>(r=>releaseA=r));
    const second=q.enqueue('b',1,b.signal,()=>new Promise<number>(r=>releaseB=r));
    const failure=expect(first).rejects.toMatchObject({name:'AbortError'});
    const third=q.enqueue('c',1,new AbortController().signal,async()=>{started++;return 3;});
    await tick();a.abort();await failure;await tick();expect(started).toBe(0);
    releaseA(1);expect(await third).toBe(3);expect(started).toBe(1);
    releaseB(2);expect(await second).toBe(2);
  });
  it('cancels work when its last consumer leaves and allows a new request',async()=>{
    const q=new VisualWorkQueue<number>(1),a=new AbortController();
    let jobSignal:AbortSignal|undefined;
    const first=q.enqueue('x',1,a.signal,signal=>{jobSignal=signal;return new Promise((_,reject)=>signal.addEventListener('abort',()=>reject(new DOMException('Cancelled','AbortError'))));});
    const failure=expect(first).rejects.toMatchObject({name:'AbortError'});
    await tick();a.abort();await failure;expect(jobSignal?.aborted).toBe(true);
    expect(await q.enqueue('x',1,new AbortController().signal,async()=>7)).toBe(7);
  });
});
