import {environmentFrames,type DemoProject,type TestStep,type EnvironmentFrame} from "@autotest/contracts";
import React,{useEffect,useRef,useState} from "react";
import {App as AntdApp,Dropdown,Select} from "antd";
import type {CanPort,DbcDocument,EventPort,PeriodicTask,Scope,SendFrameInput} from "@autotest/contracts";
import type {CanStepTrial} from "./registry.js";
import {viewStorage} from "./viewStorage.js";
import {canFields} from "./canFields.js";
import {CanSignals,hex,bytes} from "./CanSignals.js";

type FrameDraft={id:string;name:string;channel:"CAN0"|"CAN1";canId:string;extended:boolean;data:string;periodMs:number};
const initialFrames:FrameDraft[]=[{id:"frame-default",name:"状态请求",channel:"CAN1",canId:"18FF5027",extended:true,data:"00 20 00 32 00 00 00 00",periodMs:100}];
import {parseCanFields as frameFor} from "./canFields.js";
const frameDraftKey=(scope:Scope)=>`autotest.can.frame-drafts.v1.${scope.app}`;
type FrameDraftState={drafts:FrameDraft[];selected:string;checked?:string[]};
function readFrameDraftState(scope:Scope,key:string):FrameDraftState{
 try{
  const value=JSON.parse(viewStorage(scope).getItem(key)??"null") as Partial<FrameDraftState>|null;
  if(!value||!Array.isArray(value.drafts)||value.drafts.length<1||value.drafts.length>128)return{drafts:initialFrames,selected:initialFrames[0]!.id};
  const valid=value.drafts.every(item=>!!item&&typeof item.id==="string"&&!!item.id.trim()&&typeof item.name==="string"&&(item.channel==="CAN0"||item.channel==="CAN1")&&typeof item.canId==="string"&&typeof item.extended==="boolean"&&typeof item.data==="string"&&Number.isFinite(item.periodMs));
  if(!valid||new Set(value.drafts.map(item=>item.id)).size!==value.drafts.length)return{drafts:initialFrames,selected:initialFrames[0]!.id};
  const drafts=value.drafts as FrameDraft[];
  return{drafts,checked:Array.isArray(value.checked)?value.checked.filter(id=>drafts.some(d=>d.id===id)):[],selected:typeof value.selected==="string"&&drafts.some(item=>item.id===value.selected)?value.selected:drafts[0]!.id};
 }catch{return{drafts:initialFrames,selected:initialFrames[0]!.id}}
}


// Loading frames never sends or overwrites a draft. The example only uses the virtual station.
const sample:readonly EnvironmentFrame[]=[
 {channel:"CAN1",extended:true,canId:0x18ff5027,data:[0,32,0,50,0,0,0,0],intervalMs:100},
 {channel:"CAN1",extended:true,canId:0x18fff327,data:[5,1,34,65,0,0,0,0],intervalMs:65},
 {channel:"CAN1",extended:false,canId:0x7b0,data:[255,238,0,0,0,0,0,0],intervalMs:80}
];
function availableGroups(project:DemoProject|undefined){
 const items=[{label:"双电机示例 · 3 条",frames:sample}];
 function collect(steps:readonly TestStep[],name:string){
  for(const step of steps){
   const frames=step.kind==="can.periodic"&&environmentFrames(step.input);
   if(frames)items.push({label:name+" / "+step.name+" · "+frames.length+" 条",frames});
   if(step.children)collect(step.children,name);
   step.branches?.forEach(b=>collect(b.children,name));
  }
 }
 project?.cases.forEach(c=>collect(c.steps,c.name));
 return items;
}
type Props={
 project?:DemoProject|undefined;
 trial?:CanStepTrial|undefined;scope:Scope;can:CanPort;events:EventPort;connected:boolean;
 document:DbcDocument|undefined;
 onGroup?:import("./registry.js").CapabilityContext["addToTest"];
 onAddToTest?:((frame:SendFrameInput,name:string)=>void)|undefined;
 ref:React.Ref<{copy:(frame:SendFrameInput)=>void}>;
};
const validPeriod=(value:number)=>Number.isSafeInteger(value)&&value>=10&&value<=2147483647;
function changed(task:PeriodicTask,draft:FrameDraft){
 const f=frameFor(draft);
 return !f||f.canId!==task.frame.canId||f.channel!==task.frame.channel||f.extended!==task.frame.extended||
   bytes(f.data)!==bytes(task.frame.data)||draft.periodMs!==task.intervalMs;
}
const invalid="请检查 CAN ID 格式、帧类型与 1–8 个十六进制数据字节";
const confirmFrame=(d:FrameDraft)=>d.name.trim()||"0x"+d.canId;
export function CanTransmit({ref,project,scope,can,events,trial,connected,document:dbc,onGroup,onAddToTest}:Props){
 const {message:toast}=AntdApp.useApp();
 const key=frameDraftKey(scope);
 const [{drafts,selected,checked:storedSelection},setState]=useState(()=>{
  const state=readFrameDraftState(scope,key);
  if(!trial||state.drafts.some(d=>d.id===trial.draftId)||state.drafts.length>=128)return state;
  const d={id:trial.draftId,name:trial.name,periodMs:100,...canFields({...trial.frame})};
  return {drafts:[...state.drafts,d],selected:d.id};
 });
 useEffect(()=>{
  if(trial&&!drafts.some(d=>d.id===trial.draftId)&&drafts.length>=128)toast.warning("发送区已满，未复制步骤");
 },[trial]);
 const [checked,check]=useState<string[]>(storedSelection??[]);
 const [tasks,setTasks]=useState(()=>can.periodicTasks(scope));
 const [busy,busySet]=useState(false);
 const [sent,sentSet]=useState<Record<string,number>>({});
 const list=useRef<HTMLDivElement>(null);
 const active=drafts.find(x=>x.id===selected)??drafts[0]!;
 const parsed=frameFor(active);
 useEffect(()=>{
  list.current?.querySelector(".picked")?.scrollIntoView?.({block:"nearest"});
 },[selected]);
 const byDraft=new Map(tasks.map(t=>[t.sourceDraftId,t]));
 const current=byDraft.get(active.id);
 const chosen=drafts.filter(d=>checked.includes(d.id));
 const startable=chosen.filter(d=>!byDraft.has(d.id));
 const stoppable=chosen.flatMap(d=>byDraft.get(d.id)??[]);
 const groups=React.useMemo(()=>availableGroups(project),[project]);
 const loadGroup=(frames:readonly EnvironmentFrame[])=>{
  const next=[...drafts],ids:string[]=[];
  for(const f of frames){
   const fields=canFields({...f});
   let row=drafts.find(d=>{
    if(ids.includes(d.id)||d.periodMs!==f.intervalMs)return false;
    const parsed=frameFor(d);
    return parsed&&parsed.canId===f.canId&&parsed.channel===f.channel&&parsed.extended===f.extended&&bytes(parsed.data)===fields.data;
   });
   if(!row){
    row={id:"frame-"+crypto.randomUUID(),name:"环境 "+hex(f.canId),...fields,periodMs:f.intervalMs};
    next.push(row);
   }
   ids.push(row.id);
  }
  if(next.length>128){toast.warning("发送列表最多 128 帧，请先移除不用的帧");return}
  setState({drafts:next,selected:ids[0]!});check(ids);
  requestAnimationFrame(()=>list.current?.querySelector("input:checked")?.closest("td")?.scrollIntoView({block:"nearest"}));
 };
 const addGroup=()=>{
  const frames=chosen.map(d=>{
   const task=byDraft.get(d.id);
   return {...(task?.frame??frameFor(d)),intervalMs:task?.intervalMs??d.periodMs};
  });
  if(!environmentFrames({frames})){toast.warning("检查勾选帧的 ID、数据和周期，最短 10 ms");return}
  onGroup?.("can.periodic",{frames},"环境报文");
 };
 const orphaned=tasks.filter(t=>!drafts.some(d=>t.sourceDraftId===d.id));
 useEffect(()=>{
  try{viewStorage(scope).setItem(key,JSON.stringify({drafts,selected,checked}))}
  catch{toast.warning({key:"can-store",content:"无法保存发送列表，关闭页面后草稿可能丢失"})}
 },[scope,key,drafts,selected,checked,toast]);
 useEffect(()=>events.subscribe(scope,["can.periodic.started","can.periodic.stopped","can.periodic.interrupted","can.periodic.stop-all"],
  ()=>setTasks(can.periodicTasks(scope))),[can,scope,events]);
 const select=(id:string)=>setState(s=>({...s,selected:id}));
 const edit=(patch:Partial<FrameDraft>)=>setState(s=>({...s,drafts:s.drafts.map(d=>d.id===active.id?{...d,...patch}:d)}));
 const append=(data:Omit<FrameDraft,"id">)=>{
  if(drafts.length>=128){toast.warning("已有 128 帧，请先删除不用的帧");return}
  const next={...data,id:"frame-"+crypto.randomUUID()};
  setState(s=>({drafts:[...s.drafts,next],selected:next.id}));
  requestAnimationFrame(()=>{if(list.current)list.current.scrollTop=list.current.scrollHeight});
 };
 React.useImperativeHandle(ref,()=>({copy:f=>append({...canFields({...f}),periodMs:100,name:"取自 0x"+hex(f.canId)})}));
 const remove=()=>{
  const next=drafts.filter(d=>d.id!==active.id);
  setState({drafts:next,selected:(next[drafts.indexOf(active)]??next.at(-1)!).id});
  check(checked.filter(id=>id!==active.id));
 };
 const once=async(d:FrameDraft)=>{
  const frame=frameFor(d);
  if(!frame){select(d.id);toast.error(invalid);return}
  const r=await can.sendOnce(scope,frame);
  if(!r.ok){toast.error(r.error.message);return}
  sentSet(prev=>({...prev,[d.id]:(prev[d.id]??0)+1}));
  return true;
 };
 const onceEach=async()=>{
  const bad=chosen.find(d=>!frameFor(d));
  if(bad){select(bad.id);toast.error(confirmFrame(bad)+" · "+invalid);return}
  busySet(true);
  try{for(const d of chosen)if(!await once(d))break}finally{busySet(false)}
 };
 const stop=async(group:readonly PeriodicTask[])=>{
  for(const task of group){
   const r=await can.stopPeriodic(scope,task.taskId);
   if(!r.ok){toast.error(r.error.message);return false}
  }
  return true;
 };
 const start=async(group:FrameDraft[],restart?:PeriodicTask)=>{
  for(const d of group){
   if(!frameFor(d)||!validPeriod(d.periodMs)){
    select(d.id);toast.error(confirmFrame(d)+" · "+(!frameFor(d)?invalid:"周期须为至少 10 ms 的整数"));return;
   }
  }
  busySet(true);
  try{
   if(restart&&!await stop([restart]))return;
   for(const d of group){
    const r=await can.startPeriodic(scope,frameFor(d)!,d.periodMs,d.id);
    if(!r.ok){toast.error(confirmFrame(d)+" 未启动 · "+r.error.message);return}
   }
  }finally{setTasks(can.periodicTasks(scope));busySet(false)}
 };
 return <section className="can-pane can-out" aria-label="发送列表">
  <div className="can-tools">
   <h3>发送 <small>{drafts.length}</small></h3>
   <button className="accent" onClick={()=>append({name:"发送帧 "+(drafts.length+1),channel:active.channel,extended:false,canId:"7E0",data:"22 F1 90",periodMs:100})}>新增帧</button>
   <span className="space"/>
   <button disabled={!chosen.length||busy||!connected} onClick={()=>void onceEach()}>单发勾选</button>
   <button disabled={busy||!connected||!startable.length} onClick={()=>void start(startable)}>启动勾选{startable.length?" "+startable.length:""}</button>
   <button disabled={!stoppable.length||busy} onClick={()=>void stop(stoppable)}>停止勾选</button>
   {scope.app==="module-lab"&&<button className="danger" disabled={!tasks.length||busy} aria-label="停止全部周期" onClick={async()=>{const r=await can.stopAll(scope);if(!r.ok)toast.error(r.error.message)}}>全部停止</button>}
  </div>
  <div className="can-list" ref={list}>
   <table><thead><tr>
    <th><input type="checkbox" aria-label="勾选全部周期帧" checked={chosen.length===drafts.length} ref={n=>{if(n)n.indeterminate=chosen.length>0&&chosen.length<drafts.length}} onChange={e=>check(e.target.checked?drafts.map(d=>d.id):[])}/></th>
    <th>通道 / ID</th><th>DATA · HEX</th><th>周期 ms</th><th>操作</th>
   </tr></thead>
   <tbody>{drafts.map(d=>{
    const task=byDraft.get(d.id),dirty=task&&changed(task,d),frame=task?.frame??frameFor(d);
    const isSelected=d.id===active.id;
    return <tr key={d.id} className={isSelected?"picked":""} aria-selected={isSelected} onClick={()=>select(d.id)}>
     <td onClick={e=>e.stopPropagation()}><input type="checkbox" aria-label={"勾选 "+confirmFrame(d)} checked={checked.includes(d.id)} onChange={e=>check(e.target.checked?[...checked,d.id]:checked.filter(id=>id!==d.id))}/></td>
     <td><button className="pick" aria-label={"编辑 "+confirmFrame(d)} title={confirmFrame(d)}><code>{frame?"0x"+hex(frame.canId):d.canId||"—"}</code>
      <small>{frame?.channel??d.channel} · {(frame?.extended??d.extended)?"扩":"标"}{frame?" · "+frame.data.length+"B":""}</small></button></td>
     <td><code title={frame?bytes(frame.data):d.data}>{frame?bytes(frame.data):d.data||"—"}</code><small className={dirty||!frame?"can-warning":""}>{dirty?"运行旧值 · 待应用":!frame?"请检查 ID / DATA":d.name}{sent[d.id]?" · 单发 "+sent[d.id]:""}</small></td>
     <td className={task?"running":""}>{task?.intervalMs??d.periodMs}{task&&<small>● 发送中</small>}</td>
     <td><div className="inline">
      <button aria-label={isSelected?"单次发送当前帧":"单发 "+confirmFrame(d)} title={dirty?"单发编辑区的新值":"发送一次"} disabled={!connected} onClick={()=>void once(d)}>单发</button>
      {task?<button className="danger" aria-label={"停止此任务 "+confirmFrame(d)} disabled={busy} onClick={()=>void stop([task])}>停止</button>:
       <button aria-label={isSelected?"启动当前帧周期":"启动周期 "+confirmFrame(d)} disabled={busy||!connected} onClick={()=>void start([d])}>周期</button>}
     </div></td>
    </tr>;
   })}</tbody></table>
   {orphaned.map(t=><div className="can-tools" key={t.taskId}>{t.ownerRunId&&<b>用例</b>}{t.frame.channel} · 0x{hex(t.frame.canId)} · {bytes(t.frame.data)} · {t.intervalMs} ms<button className="danger" onClick={()=>void stop([t])}>停止此任务</button></div>)}
  </div>
  <div className="can-editor">
   <div className="can-tools">
    <strong>编辑第 {drafts.indexOf(active)+1} 帧</strong>
    <button onClick={()=>append({...active,name:confirmFrame(active)+" 副本"})}>复制</button>
    <button disabled={!!current||drafts.length===1||active.id===trial?.draftId} title={current?"请先停止此帧周期":active.id===trial?.draftId?"正在试调当前步骤":""} onClick={remove}>删除</button>
    <span className="space"/>
    {trial?.draftId===active.id?<button className="accent" title={trial.name} onClick={()=>parsed?trial.stage(parsed):toast.error(invalid)}>写回步骤草稿</button>:onAddToTest&&<button aria-label="将当前帧加入测试" onClick={()=>parsed?onAddToTest(parsed,confirmFrame(active)):toast.error(invalid)}>单发加入测试</button>}
   </div>
   <div className="can-inputs">
    <label>名称<input aria-label={active.name+" 帧名称"} value={active.name} onChange={e=>edit({name:e.target.value})}/></label>
    <label>通道<select aria-label={active.name+" CAN 通道"} value={active.channel} onChange={e=>edit({channel:e.target.value==="CAN0"?"CAN0":"CAN1"})}><option>CAN0</option><option>CAN1</option></select></label>
    <label>ID · HEX<input aria-label={active.name+" CAN ID"} value={active.canId} onChange={e=>edit({canId:e.target.value})}/></label>
    <label>格式<button role="switch" aria-label={active.name+" 扩展帧"} aria-checked={active.extended} onClick={()=>edit({extended:!active.extended})}>{active.extended?"扩展帧":"标准帧"}</button></label>
    <label>周期 ms<input aria-label={active.name+" 周期 ms"} inputMode="numeric" value={active.periodMs||""} aria-invalid={!validPeriod(active.periodMs)} onChange={e=>{if(/^\d{0,10}$/.test(e.target.value))edit({periodMs:Number(e.target.value)})}}/></label>
    <label className="can-data">DATA · HEX　 DLC {parsed?.data.length??"—"}<input aria-invalid={!parsed} aria-label={active.name+" DATA (HEX)"} value={active.data} onChange={e=>edit({data:e.target.value})}/></label>
    {dbc&&<label className="dbc-pick">从 DBC 填入<Select size="small" aria-label="按 ID、报文或信号查找" placeholder="ID / 报文 / 信号" value={null} showSearch={{optionFilterProp:"search"}} options={dbc.messages.map(m=>({value:m.id,label:"0x"+hex(m.canId)+" "+m.name,search:[hex(m.canId),m.name,...m.signals.map(s=>s.name)].join(" ")}))} onChange={id=>{
     const m=dbc.messages.find(m=>m.id===id);
     if(!m||m.dlc<1||m.dlc>8)return void toast.error("该报文 DLC 不在 1–8 范围内");
     edit({name:m.name,canId:hex(m.canId),extended:m.extended,data:bytes(Array.from({length:m.dlc},(_,i)=>parsed?.data[i]??0)),periodMs:m.cycleMs??active.periodMs});
    }}/></label>}
   </div>
   {parsed&&<CanSignals frame={parsed} document={dbc}/>}
   {current&&changed(current,active)&&<div className="can-tools can-warning">周期仍用表中旧值<button onClick={()=>edit({...canFields({...current.frame}),periodMs:current.intervalMs})}>还原</button><button className="accent" disabled={busy} onClick={()=>void start([active],current)}>应用并重启</button></div>}
  </div>
  <footer>{onGroup&&<Dropdown trigger={["click"]} menu={{items:groups.map((g,i)=>({label:g.label,key:String(i)})),onClick:({key})=>loadGroup(groups[Number(key)]!.frames)}}>
   <button disabled={busy} title="载入并勾选，保留其他发送行">载入周期组</button>
  </Dropdown>}{tasks.length?<strong className="running">周期发送中 · {tasks.length}</strong>:<span>当前没有运行周期任务</span>}{onGroup&&!!chosen.length&&<button disabled={busy} title="插入周期组，运行中的帧采用实际发送值，组内步骤结束后自动停发" onClick={addGroup}>周期加入测试</button>}<span>{chosen.length?"已勾选 "+chosen.length+" 帧":"勾选可批量启停"}</span></footer>
 </section>;
}
