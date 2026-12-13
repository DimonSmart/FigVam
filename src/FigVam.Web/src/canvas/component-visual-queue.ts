// Bounded, priority-ordered work shared by consumers of the same key.
// Cancellation belongs to subscribers; only the last subscriber cancels the job.
interface Subscriber<T>{resolve(value:T):void;reject(error:unknown):void;priority:number;dispose():void}
interface Entry<T>{key:string;controller:AbortController;run(signal:AbortSignal):Promise<T>;subscribers:Set<Subscriber<T>>;started:boolean}
const cancelled=()=>new DOMException('Cancelled','AbortError');
export class VisualWorkQueue<T>{
  private readonly entries=new Map<string,Entry<T>>();
  private running=0;
  constructor(private readonly limit=2){}
  enqueue(key:string,priority:number,signal:AbortSignal,run:(signal:AbortSignal)=>Promise<T>):Promise<T>{
    if(signal.aborted)return Promise.reject(cancelled());
    let entry=this.entries.get(key);
    if(!entry){entry={key,controller:new AbortController(),run,subscribers:new Set(),started:false};this.entries.set(key,entry);}
    const job=entry;
    return new Promise((resolve,reject)=>{
      const abort=()=>{job.subscribers.delete(subscriber);subscriber.dispose();reject(cancelled());if(!job.subscribers.size)this.cancel(job);};
      const subscriber:Subscriber<T>={resolve,reject,priority,dispose:()=>signal.removeEventListener('abort',abort)};
      job.subscribers.add(subscriber);signal.addEventListener('abort',abort,{once:true});
      this.pump();
    });
  }
  private cancel(job:Entry<T>){
    if(this.entries.get(job.key)===job)this.entries.delete(job.key);
    job.controller.abort();
  }
  private pump(){
    while(this.running<this.limit){
      let next:Entry<T>|undefined,priority=-Infinity;
      for(const entry of this.entries.values()){
        if(entry.started||!entry.subscribers.size)continue;
        const p=Math.max(...Array.from(entry.subscribers,s=>s.priority));
        if(p>priority){next=entry;priority=p;}
      }
      if(!next)return;
      const job=next;job.started=true;this.running++;
      void Promise.resolve().then(()=>{job.controller.signal.throwIfAborted();return job.run(job.controller.signal);})
        .then(value=>{for(const s of job.subscribers){s.dispose();s.resolve(value);}},
              error=>{for(const s of job.subscribers){s.dispose();s.reject(error);}})
        .finally(()=>{job.subscribers.clear();if(this.entries.get(job.key)===job)this.entries.delete(job.key);this.running--;this.pump();});
    }
  }
}
