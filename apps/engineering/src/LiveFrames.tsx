import {useEffect,useState} from "react";
import type {CanPort,ConnectionPort,Scope} from "@autotest/contracts";

type Props={scope:Scope;can:CanPort;connection:ConnectionPort;onOpen:()=>void};

// This view observes the same session as the editor, without owning any tasks.
export function LiveFrames({scope,can,connection,onOpen}:Props){
 const [link,setLink]=useState(()=>connection.get(scope));
 const [latest,setLatest]=useState(()=>can.frameStats(scope).latestSequence);
 const [expanded,setExpanded]=useState(false);
 useEffect(()=>{
   const off=connection.subscribe(scope,setLink);
   let pending=can.frameStats(scope).latestSequence;
   const detach=can.subscribe(scope,frame=>{pending=frame.sequence});
   const timer=setInterval(()=>setLatest(pending),150);
   return ()=>{clearInterval(timer);off();detach()};
 },[scope,connection,can]);
 const count=expanded?6:1;
 const frames=can.queryFrames(scope,Math.max(0,latest-count),count);
 return <aside className="live-frames" aria-label="测试期间 CAN 观察">
  <button type="button" aria-expanded={expanded} onClick={()=>setExpanded(x=>!x)}>{expanded?"收起":"展开"} CAN 观察</button>
  <span className={link.state==="connected"?"is-online":""}>{link.channel?.name??"未连接"}{link.state==="lost"?" · 已断开":""}</span>
  <div>{frames.slice().reverse().map(f=><code key={f.id}>{f.channel}　{f.direction.toUpperCase()}　0x{f.canId.toString(16).toUpperCase()}　{f.data.map(n=>n.toString(16).padStart(2,"0")).join(" ").toUpperCase()}</code>)}</div>
  <button type="button" onClick={onOpen}>打开收发</button>
 </aside>
}
