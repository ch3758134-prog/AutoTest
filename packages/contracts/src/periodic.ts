import type {SendFrameInput,TestStep,PeriodicTask,Id} from "./index.js";

// Project data contains the frame and interval only. Task identities belong to a live session.
export type EnvironmentFrame=SendFrameInput&{intervalMs:number};
export function environmentFrames(input:TestStep["input"]):readonly EnvironmentFrame[]|undefined{
 const list=input.frames;
 if(!Array.isArray(list)||!list.length||list.length>128)return;
 const result:EnvironmentFrame[]=[];
 for(const row of list){
  if(!row||typeof row!=="object")return;
  const {canId,extended,channel,data,intervalMs}=row;
  if(typeof extended!=="boolean"||(channel!=="CAN0"&&channel!=="CAN1")||
   !Number.isInteger(canId)||canId<0||canId>(extended?0x1fffffff:0x7ff)||
   !Number.isSafeInteger(intervalMs)||intervalMs<10||intervalMs>2147483647||
   !Array.isArray(data)||data.length<1||data.length>8||
   !data.every(v=>Number.isInteger(v)&&v>=0&&v<=255))return;
  result.push({canId,extended,channel,data:[...data],intervalMs});
 }
 return result;
}
export function environmentStep(tasks:readonly PeriodicTask[],children:readonly TestStep[],id:Id):TestStep{
 const frames=tasks.map(t=>({...t.frame,data:[...t.frame.data],intervalMs:t.intervalMs}));
 return {id,kind:"can.periodic",name:"环境报文",input:{frames},children};
}
export function frameKey(f:SendFrameInput){
 return [f.channel,f.extended?"扩":"标",f.canId.toString(16).toUpperCase()].join(" / ");
}
