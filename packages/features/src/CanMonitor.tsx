import {useEffect,useMemo,useState} from "react";
import {App as AntdApp} from "antd";
import type {CanFrame,CanPort,DbcDocument,Scope,SendFrameInput} from "@autotest/contracts";
import {bytes,hex,CanSignals} from "./CanSignals.js";
import {viewStorage} from "./viewStorage.js";

type Row=SendFrameInput&{at:number;direction:CanFrame["direction"];sequence?:number;count?:number};
type Props={
 children?:import("react").ReactNode;
 can:CanPort;scope:Scope;connected:boolean;document:DbcDocument|undefined;
 frameFocus?:{sequence:number;requestId:number}|undefined;
 copy?:(frame:SendFrameInput)=>void;
 request?:SendFrameInput|undefined;
 onResponse?:(data:readonly number[])=>void;
};
const keyOf=(r:Row)=>[r.channel,r.direction,r.extended,r.canId].join("/");
const clock=(at:number)=>new Date(at).toTimeString().slice(0,8)+"."+String(at%1000).padStart(3,"0");
const pageSize=50;
function readPrefs(scope:Scope){
 try{return JSON.parse(viewStorage(scope).getItem("can.observe.filters")??"{}")??{}}catch{return {}}
}
export function CanMonitor({children,can,scope,connected,frameFocus,copy,document,request,onResponse}:Props){
 const {message}=AntdApp.useApp();
 const prefs=useMemo(()=>readPrefs(scope),[scope]);
 const [filter,search]=useState<string>(typeof prefs.filter==="string"?prefs.filter:"");
 const [direction,direct]=useState<string>(["tx","rx"].includes(prefs.direction)?prefs.direction:"");
 const [channel,tune]=useState<string>(["CAN0","CAN1"].includes(prefs.channel)?prefs.channel:"");
 const [aggregate,group]=useState(prefs.aggregate===true);
 const [stats,refresh]=useState(()=>can.frameStats(scope));
 const [after,clear]=useState(0);
 const [pause,freeze]=useState<number>();
 const [history,seek]=useState<number[]>([]);
 const [focus,locate]=useState<number>();
 const [selected,select]=useState<Row>();
 const [page,turn]=useState(0);
 const browsing=history.length>0;
 const through=browsing?0:pause??stats.latestSequence;
 const first=history.at(-1)??0;
 useEffect(()=>{
  try{viewStorage(scope).setItem("can.observe.filters",JSON.stringify({aggregate,filter,direction,channel}))}catch{/* session only */}
 },[aggregate,filter,direction,channel,scope]);
 useEffect(()=>{
  let dirty=true;
  const off=can.subscribe(scope,()=>{dirty=true});
  const timer=setInterval(()=>{if(dirty){refresh(can.frameStats(scope));dirty=false}},120);
  return ()=>{clearInterval(timer);off()};
 },[scope,can]);
 const reset=()=>{search("");direct("");tune("");turn(0)};
 const live=()=>{seek([]);freeze(undefined);locate(undefined);turn(0);select(undefined)};
 useEffect(()=>{
  if(!frameFocus)return;
  const row=can.queryFrames(scope,frameFocus.sequence-1,1)[0];
  if(row?.sequence!==frameFocus.sequence){message.warning("原始帧 #"+frameFocus.sequence+" 已不在当前保留区间");return}
  reset();freeze(undefined);seek([row.sequence-1]);locate(row.sequence);select(row);
 },[frameFocus?.requestId,scope,can,message]);
 const source=useMemo<readonly Row[]>(()=>{
  if(browsing)return can.queryFrames(scope,first,500);
  if(aggregate)return can.queryAggregates(scope,after,through).map(r=>({...r,data:r.lastData,at:r.lastAt}));
  return [...can.queryFrames(scope,Math.max(after,through-1000),1000)].filter(r=>r.sequence<=through).reverse();
 },[can,scope,aggregate,browsing,first,through,after]);
 const visible=useMemo(()=>{
  const q=filter.trim().replace(/^0x/i,"").replace(/\s/g,"").toUpperCase();
  return source.filter(f=>(!channel||f.channel===channel)&&(!direction||direction===f.direction)&&
   (!q||hex(f.canId).includes(q)||bytes(f.data).replace(/ /g,"").includes(q)));
 },[source,channel,direction,filter]);
 const last=source.at(-1)?.sequence??stats.latestSequence;
 const current=Math.min(page,Math.max(0,Math.ceil(visible.length/pageSize)-1));
 const snapshot=browsing||pause!==undefined;
 const pinned=(r:Row)=>!!children&&r.channel==="CAN1"&&r.direction==="rx"&&r.canId===0x321&&!r.extended;
 const ordered=aggregate&&!browsing&&children?[...visible.filter(pinned),...visible.filter(r=>!pinned(r))]:visible;
 const rows=ordered.slice(current*pageSize,(current+1)*pageSize);
 const grouped=aggregate&&!browsing;
 const matches=request&&selected?.direction==="rx"&&selected.channel===request.channel&&selected.extended===request.extended&&selected.canId===request.canId;
 return <section className="can-pane can-in" aria-label="实时监控">
  <div className="can-tools">
   <h3>{browsing?"历史批次 "+history.length:"实时监控"}</h3>
   {browsing?<><button disabled={history.length===1} onClick={()=>{seek(history.slice(0,-1));turn(0);select(undefined)}}>上一批历史</button>
     <button disabled={last>=stats.latestSequence} onClick={()=>{seek([...history,last]);turn(0);select(undefined)}}>下一批历史</button>
     <button className="accent" onClick={live}>返回实时</button></>:<>
    <div className="can-mode" role="switch" tabIndex={0} aria-label="按 ID 聚合" aria-checked={aggregate}
     onKeyDown={e=>{if(e.key===" "||e.key==="Enter"){e.preventDefault();group(!aggregate);turn(0)}}}
     onClick={e=>{const el=e.target as HTMLElement;group(el.dataset.mode?el.dataset.mode==="id":!aggregate);turn(0)}}><span data-mode="raw" className={!aggregate?"active":""}>逐帧</span><span data-mode="id" className={aggregate?"active":""}>按 ID</span></div>
    <span className="space"/>
    <button className={snapshot?"accent":""} onClick={()=>{freeze(snapshot?undefined:stats.latestSequence);turn(0)}}>{snapshot?"恢复观察":"暂停观察"}</button>
    <button aria-label="清空显示窗" title="清空显示及计数，保留原始历史" onClick={()=>{clear(can.frameStats(scope).latestSequence);select(undefined);turn(0)}}>清屏</button>
    <button aria-label="查看原始历史" onClick={()=>{seek([0]);turn(0);select(undefined);freeze(undefined)}}>历史</button>
   </>}
  </div>
  <div className="can-tools can-filter">
   <input type="search" aria-label="筛选 CAN 帧" placeholder="ID / DATA" value={filter} onChange={e=>{search(e.target.value);turn(0)}}/>
   <select aria-label="监控通道" value={channel} onChange={e=>{tune(e.target.value);turn(0)}}><option value="">全部通道</option><option>CAN0</option><option>CAN1</option></select>
   <select aria-label="监控方向" value={direction} onChange={e=>{direct(e.target.value);turn(0)}}><option value="">收发</option><option value="rx">RX</option><option value="tx">TX</option></select>
   <button disabled={!filter&&!channel&&!direction} onClick={reset}>重置</button>
  </div>
  <div className="can-list">
   <table>
    <thead><tr><th>时间</th><th>通道</th><th>方向</th><th>ID</th><th>DLC</th><th>DATA · HEX</th>{grouped&&<th>计数</th>}</tr></thead>
    <tbody>{rows.map(r=><tr key={r.sequence??keyOf(r)} tabIndex={0}
     className={r.sequence===focus&&!!focus?"frame-focused":selected&&keyOf(selected)===keyOf(r)&&r.sequence===selected.sequence?"picked":pinned(r)?"trial-feedback":""}
     onClick={()=>select(r)} onKeyDown={e=>{if(e.key==="Enter")select(r)}} title={copy?"选中可查看信号或复制到发送区":"选中查看这条报文"}>
      <td>{clock(r.at)}</td><td>{r.channel}</td><td><b className={r.direction}>{r.direction.toUpperCase()}</b></td>
      <td title={r.extended?"扩展帧":"标准帧"}>0x{hex(r.canId)}{r.extended&&<sup>扩</sup>}</td>
      <td>{r.data.length}</td><td>{bytes(r.data)}</td>{grouped&&<td>{r.count}</td>}
     </tr>)}</tbody>
   </table>
   {!visible.length&&<div className="empty">{filter||channel||direction?"没有匹配的报文":connected?"等待报文":"连接工位后显示实时收发"}</div>}
  </div>
  {selected&&<div className="can-detail">
   <div className="can-tools"><strong>{selected.sequence?"原始帧 #"+selected.sequence:"选中快照"}</strong>
    <span>{clock(selected.at)}</span><span className="space"/>
    {copy&&<button className="accent" onClick={()=>copy(selected)}>复制到发送区</button>}
    {request&&onResponse&&<button className="accent" disabled={!matches} title={matches?"仅填入当前步骤草稿":"选中与此步骤同通道、ID 和帧格式的 RX"} onClick={()=>onResponse(selected.data)}>填为期望响应</button>}
    <button aria-label="关闭报文详情" onClick={()=>select(undefined)}>×</button></div>
   <code>{selected.channel}　{selected.direction.toUpperCase()}　0x{hex(selected.canId)} {selected.extended?"扩展":"标准"}　{bytes(selected.data)}</code>
   <CanSignals frame={selected} document={document}/>
  </div>}
  {children}
  <footer><span>{focus?"已定位原始帧 #"+focus:pause!==undefined?"显示已暂停":browsing?"原始历史":grouped?"按 CAN ID 聚合":"原始收发记录"} · {visible.length} {grouped?"组":"帧"}</span>
   {visible.length>pageSize&&<span><button aria-label="上一页" disabled={!current} onClick={()=>turn(current-1)}>‹</button> {current+1}/{Math.ceil(visible.length/pageSize)} <button aria-label="下一页" disabled={(current+1)*pageSize>=visible.length} onClick={()=>{if(!snapshot)freeze(through);turn(current+1)}}>›</button></span>}
   <span title={"保留 "+stats.retained+" 帧"}>累计 {stats.total.toLocaleString()} 帧</span></footer>
 </section>;
}
