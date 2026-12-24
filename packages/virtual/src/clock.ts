export type VirtualTimerHandle=number;
export interface VirtualClock{
  now():number;
  setTimeout(callback:()=>void|Promise<void>,delayMs:number):VirtualTimerHandle;
  setInterval(callback:()=>void|Promise<void>,intervalMs:number):VirtualTimerHandle;
  clearTimeout(handle:VirtualTimerHandle):void;
  clearInterval(handle:VirtualTimerHandle):void;
  advanceBy?(milliseconds:number):Promise<void>;
  advanceToNext?(maximumMilliseconds?:number):Promise<boolean>;
  pendingCount?():number;
}
type Scheduled={id:number;at:number;period?:number;callback:()=>void|Promise<void>;order:number};

export function createWallClock():VirtualClock{return{
  now:()=>Date.now(),
  setTimeout:(fn,ms)=>globalThis.setTimeout(()=>{void fn()},Math.max(0,ms)) as unknown as number,
  setInterval:(fn,ms)=>globalThis.setInterval(()=>{void fn()},Math.max(1,ms)) as unknown as number,
  clearTimeout:handle=>globalThis.clearTimeout(handle as unknown as ReturnType<typeof setTimeout>),
  clearInterval:handle=>globalThis.clearInterval(handle as unknown as ReturnType<typeof setInterval>)
};}

/** A deterministic scheduler for isolated module tests. Advancing time runs due work in stable due-time / registration order. */
export class ManualClock implements VirtualClock{
  private current:number;
  private nextId=0;
  private order=0;
  private tasks=new Map<number,Scheduled>();
  constructor(startAt=0){this.current=startAt;}
  now(){return this.current;}
  setTimeout(callback:()=>void|Promise<void>,delayMs:number){return this.schedule(callback,Math.max(0,delayMs));}
  setInterval(callback:()=>void|Promise<void>,intervalMs:number){const period=Math.max(1,intervalMs);return this.schedule(callback,period,period);}
  clearTimeout(handle:VirtualTimerHandle){this.tasks.delete(handle);}
  clearInterval(handle:VirtualTimerHandle){this.tasks.delete(handle);}
  pendingCount(){return this.tasks.size;}
  private schedule(callback:()=>void|Promise<void>,delayMs:number,period?:number){const id=++this.nextId;this.tasks.set(id,{id,at:this.current+delayMs,...(period?{period}:{}),callback,order:++this.order});return id;}
  async advanceBy(milliseconds:number){
    if(!Number.isFinite(milliseconds)||milliseconds<0)throw new RangeError("Virtual time advance must be a finite non-negative number");
    const target=this.current+milliseconds;let callbacks=0;
    while(true){
      const next=[...this.tasks.values()].filter(x=>x.at<=target).sort((a,b)=>a.at-b.at||a.order-b.order)[0];
      if(!next)break;
      if(++callbacks>100_000)throw new Error("Virtual clock exceeded 100000 callbacks in one advance");
      this.current=next.at;
      if(next.period)this.tasks.set(next.id,{...next,at:next.at+next.period,order:++this.order});else this.tasks.delete(next.id);
      try{const result=next.callback();if(result instanceof Promise)void result.catch(()=>undefined)}catch{/* service owns and reports callback failures */}
      await this.flushMicrotasks();
    }
    this.current=target;
    await this.flushMicrotasks();
  }
  async advanceToNext(maximumMilliseconds=Number.POSITIVE_INFINITY){
    const next=[...this.tasks.values()].sort((a,b)=>a.at-b.at||a.order-b.order)[0];
    if(!next||next.at-this.current>maximumMilliseconds)return false;
    await this.advanceBy(Math.max(0,next.at-this.current));return true;
  }
  private async flushMicrotasks(){for(let i=0;i<24;i++)await Promise.resolve();}
}
