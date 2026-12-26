import {useEffect,useState} from "react";
import {CanMonitor} from "@autotest/features";
import type {CanPort,ConnectionPort,DbcDocument,Scope,SendFrameInput} from "@autotest/contracts";

type Props={
 scope:Scope;can:CanPort;connection:ConnectionPort;onOpen:()=>void;
 document:DbcDocument|undefined;
 request:SendFrameInput|undefined;
 onResponse:(data:readonly number[])=>void;
};

function Latest({can,scope}:{can:CanPort;scope:Scope}){
 const [latest,setLatest]=useState(()=>can.frameStats(scope).latestSequence);
 useEffect(()=>{
  let pending=can.frameStats(scope).latestSequence;
  const detach=can.subscribe(scope,frame=>{pending=frame.sequence});
  const timer=setInterval(()=>setLatest(pending),150);
  return ()=>{clearInterval(timer);detach()};
 },[scope,can]);
 const f=can.queryFrames(scope,Math.max(0,latest-1),1)[0];
 return <div>{f&&<code>{f.channel}　{f.direction.toUpperCase()}　0x{f.canId.toString(16).toUpperCase()}　{f.data.map(n=>n.toString(16).padStart(2,"0")).join(" ").toUpperCase()}</code>}</div>;
}

// Only the view changes. The scoped port continues to acquire frames.
export function LiveFrames({scope,can,connection,onOpen,document,request,onResponse}:Props){
 const [link,setLink]=useState(()=>connection.get(scope));
 const [expanded,setExpanded]=useState(()=>{
  try{return localStorage.getItem("can.test.docked")==="yes"}catch{return false}
 });
 useEffect(()=>connection.subscribe(scope,setLink),[scope,connection]);
 const toggle=()=>{
  setExpanded(!expanded);
  try{localStorage.setItem("can.test.docked",expanded?"no":"yes")}catch{/* view only */}
 };
 return <aside className={expanded?"can-dock":"can-strip"} aria-label="测试期间 CAN 观察">
  <div className="live-frames">
   <button type="button" aria-expanded={expanded} onClick={toggle}>{expanded?"收起":"展开"} CAN 观察</button>
   <span className={link.state==="connected"?"is-online":""}>{link.channel?.name??"未连接"}{link.state==="lost"?" · 已断开":""}</span>
   {!expanded&&<Latest can={can} scope={scope}/>}
   <button type="button" onClick={onOpen}>打开收发</button>
  </div>
  {expanded&&<div className="can-workspace can-watch">
   <CanMonitor scope={scope} can={can} connected={link.state==="connected"} document={document} request={request} onResponse={onResponse}/>
  </div>}
 </aside>;
}
