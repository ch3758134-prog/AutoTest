import {useState} from "react";
import {decodeDbcMessage,type DbcDocument,type SendFrameInput} from "@autotest/contracts";

export const hex=(id:number)=>id.toString(16).toUpperCase();
export const bytes=(data:readonly number[])=>data.map(n=>hex(n).padStart(2,"0")).join(" ");

export function CanSignals({frame,document}:{frame:SendFrameInput;document:DbcDocument|undefined}){
 const [expanded,expand]=useState(false);
 const message=document?.messages.find(m=>m.canId===frame.canId&&m.extended===frame.extended);
 if(!message)return null;
 const result=decodeDbcMessage(message,{...frame,id:message.id,sequence:0,at:0,direction:"tx",dlc:frame.data.length});
 return <div className="can-signals">
  <strong>{message.name}</strong>
  {!result.ok?<span className="can-warning">{result.error.message}</span>:
    message.signals.slice(0,expanded?undefined:2).map(s=><span key={s.id}>{s.name} <b>{Number(result.value[s.name]?.toPrecision(10))} {s.unit}</b></span>)}
  {result.ok&&message.signals.length>2&&<button onClick={()=>expand(!expanded)}>{expanded?"收起":"全部 "+message.signals.length}</button>}
 </div>;
}
