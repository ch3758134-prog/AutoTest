import {useEffect,useMemo,useRef,useState} from "react";
import {App as AntdApp,Button,Select,Tag} from "antd";
import {Group,Panel,Separator} from "react-resizable-panels";
import type {BenchPort,CanPort,ConnectionPort,DbcDocument,DefinitionPort,EventPort,Scope,SendFrameInput,VirtualChannel} from "@autotest/contracts";
import type {CapabilityContext} from "./registry.js";
import {SectionTitle} from "@autotest/ui";
import {CanTransmit} from "./CanTransmit.js";
import {CanMonitor} from "./CanMonitor.js";
import {viewStorage} from "./viewStorage.js";
import {EnvironmentTrial} from "./EnvironmentTrial.js";
import "./can.css";

type Props={
 context?:CapabilityContext;
 scope:Scope;can:CanPort;connection:ConnectionPort;events:EventPort;
 trial?:CapabilityContext["canTrial"];bench?:BenchPort;definitions?:DefinitionPort;pinned?:readonly DbcDocument[]|undefined;
 addStep?:CapabilityContext["addToTest"];
 frameFocus?:CapabilityContext["frameFocus"];
 onAddToTest?:((frame:SendFrameInput,name:string)=>void)|undefined;
};

function Station({scope,bench,addStep,connected}:{scope:Scope;bench:BenchPort;addStep:Props["addStep"];connected:boolean}){
 const {message}=AntdApp.useApp();
 const [state,show]=useState(()=>bench.get(scope));
 useEffect(()=>bench.subscribe(scope,show),[scope,bench]);
 const operate=async(op:Parameters<BenchPort["operate"]>[1],args:Record<string,unknown>)=>{
  const r=await bench.operate(scope,op,args);
  if(!r.ok)message.error(r.error.message);
 };
 const mask=Number(state.keys);
 const keys=Array.from({length:20},(_,i)=>i);
 const pressed=keys.filter(i=>mask&(1<<i)).map(i=>"K"+(i+1)).join(" + ");
 return <section className="can-pane can-station" aria-label="工位控制">
  <div className="can-tools"><h3>工位控制</h3><span className="space"/><small>虚拟</small></div>
  <div className="can-keys">
   <div className="can-pair">{(state.fixtures as boolean[]).map((value,i)=>
    <button key={i} aria-pressed={value} onClick={()=>void operate("fixture",{index:i,enabled:!value})}>夹具 {i+1}<small>{value?"已压紧":"已释放"}</small></button>)}</div>
   <button aria-pressed={!!state.ign} onClick={()=>void operate("ign",{enabled:!state.ign})}>IGN　{state.ign?"ON":"OFF"}</button>
   <div className="can-sub"><strong>按键</strong><small>{connected?"CAN1 · 0x321":"未连接"}</small></div>
   <div className="can-pad">{keys.map(i=><button key={i} aria-pressed={!!(mask&(1<<i))} onClick={()=>void operate("key",{mask:mask^(1<<i)})}>
    K{i+1}{i<2&&<small>{i===0?"左电机":"右电机"}</small>}
   </button>)}</div>
   <button disabled={!mask} onClick={()=>void operate("key",{mask:0})}>释放全部按键</button>
   {addStep&&<button title={pressed||"释放全部按键"} onClick={()=>addStep("bench.key",{mask},pressed?"按下 "+pressed:"释放全部按键")}>{mask?"当前按键":"释放按键"}加入测试</button>}
   <div className="can-sub"><strong>指示灯</strong></div>
   <div className="can-lights">{(state.leds as boolean[]).map((on,i)=><button key={i} aria-label={"LED "+(i+1)} aria-pressed={on} onClick={()=>void operate("led",{index:i,enabled:!on})}>{i+1}</button>)}</div>
  </div>
 </section>;
}

function readLayout(scope:Scope,key:string){
 try{return JSON.parse(viewStorage(scope).getItem(key)??"null") as Record<string,number>|null}catch{return null}
}

export function CanWorkbench({context,scope,can,connection,events,trial,bench,definitions,pinned,addStep,frameFocus,onAddToTest}:Props){
 const {message}=AntdApp.useApp();
 const [link,setLink]=useState(()=>connection.get(scope));
 const [station,choose]=useState(link.channel?.name);
 const [available,offer]=useState<readonly VirtualChannel[]>([]);
 const [busy,working]=useState(false);
 const [library,load]=useState<readonly DbcDocument[]>([]);
 const [choice,pick]=useState<string>();
 const [hidden,hide]=useState<"tx"|"rx"|"bench"|null>(null);
 const [narrow,resize]=useState(false);
 const root=useRef<HTMLDivElement>(null);
 const tx=useRef<{copy:(frame:SendFrameInput)=>void}>(null);
 const connected=link.state==="connected";
 const docs=useMemo(()=>[...pinned??[],...library.filter(d=>!pinned?.some(p=>p.id===d.id))],[pinned,library]);
 const dbc=choice===undefined?(pinned?.[0]??(docs.length===1?docs[0]:undefined)):docs.find(d=>d.id===choice);
 const withBench=!!bench&&(narrow?hidden==="bench":hidden!=="bench");
 const showTx=hidden!=="tx",showRx=hidden!=="rx";
 const layoutKey="autotest.ui.can.panels.v3."+scope.app+"."+[showTx,withBench,showRx].map(Number).join("");
 const layout=useMemo(()=>readLayout(scope,layoutKey)??undefined,[scope,layoutKey]);
 useEffect(()=>{
  if(!root.current)return;
  const observer=new ResizeObserver(entries=>{const w=entries[0]?.contentRect.width;if(w)resize(w<1050)});
  observer.observe(root.current);
  return ()=>observer.disconnect();
 },[]);
 useEffect(()=>{
  const off=connection.subscribe(scope,s=>{setLink(s);if(s.channel)choose(s.channel.name)});
  let active=true;
  void connection.enumerate(scope).then(r=>{if(active&&r.ok)offer(r.value)});
  void definitions?.list(scope).then(r=>{if(active&&r.ok)load(r.value)});
  return ()=>{active=false;off()};
 },[connection,scope,definitions]);
 const connect=async()=>{
  working(true);
  try{
   if(connected){const r=await connection.disconnect(scope);if(!r.ok)message.error(r.error.message);return}
   let list=available;
   if(!list.length){const r=await connection.enumerate(scope);if(!r.ok){message.error(r.error.message);return}list=r.value;offer(list)}
   const channel=list.find(x=>x.name===station)??list[0];
   if(!channel){message.error("没有可连接的虚拟工位通道");return}
   const r=await connection.connect(scope,channel.id);if(!r.ok)message.error(r.error.message);
  }finally{working(false)}
 };
 const focus=(part:typeof hidden)=>hide(hidden===part?null:part);
 const copy=(frame:SendFrameInput)=>{
  if(!showTx)hide(null);
  tx.current?.copy(frame);
 };
 return <div className="workspace can-workspace" ref={root}>
  <div className="can-top">
   <SectionTitle title="CAN 收发"/>
   <Select aria-label="虚拟工位通道" disabled={connected} value={station||available[0]?.name||null} placeholder="选择虚拟工位" style={{width:300}} onChange={choose}
    options={available.map(x=>({value:x.name,label:x.name+" · CAN0 "+x.can0Kbit+" / CAN1 "+x.can1Kbit+" kbit/s"}))}/>
   <Button loading={busy} type={connected?"default":"primary"} onClick={()=>void connect()}>{connected?"断开工位":"连接虚拟工位"}</Button>
   <Tag color={connected?"green":link.state==="lost"?"red":"default"}>{connected?"已连接 "+link.channel?.name:link.state==="lost"?"连接丢失 · "+link.message:"未连接"}</Tag>
   {docs.length>0&&<Select aria-label="收发辅助 DBC" style={{width:190}} value={dbc?.id??""} onChange={pick}
    options={[{value:"",label:"不使用 DBC"},...docs.map(d=>({value:d.id,label:(pinned?.includes(d)?"工程 · ":"")+d.name+" r"+d.revision}))]}/>}
   <span className="space"/>
   <div className="can-visibility">{bench&&<button aria-pressed={withBench} onClick={()=>focus("bench")}>工位控制</button>}
    <button aria-pressed={showTx} onClick={()=>focus("tx")}>发送</button>
    <button aria-pressed={showRx} onClick={()=>focus("rx")}>监控</button>
   </div>
  </div>
  <Group className={"can-split"+(narrow?" compact":"")} orientation="horizontal" {...(layout?{defaultLayout:layout}:{})}
    onLayoutChanged={value=>{try{if(Object.keys(value).length===Number(showTx)+Number(showRx)+Number(withBench))viewStorage(scope).setItem(layoutKey,JSON.stringify(value))}catch{/* session only */}}}>
   <Panel id="send" className="can-panel" defaultSize="42%" minSize={narrow?"35%":"390px"} hidden={!showTx}>
    <CanTransmit project={context?.project} onGroup={addStep} trial={trial} scope={scope} can={can} events={events} connected={connected} document={dbc} onAddToTest={onAddToTest} ref={tx}/>
   </Panel>
   {showTx&&<Separator className="can-divider" aria-label="调整发送区宽度"/>}
   {withBench&&<Panel id="station" className="can-panel" defaultSize="16%" minSize="164px" maxSize="330px">
    <Station scope={scope} bench={bench!} connected={connected} addStep={addStep}/>
   </Panel>}
   {withBench&&showRx&&<Separator className="can-divider" aria-label="调整监控区宽度"/>}
   <Panel id="observe" className="can-panel" defaultSize="42%" minSize={narrow?"35%":"390px"} hidden={!showRx}>
    <CanMonitor scope={scope} can={can} connected={connected} document={dbc} frameFocus={frameFocus} copy={copy}>
     {context?.project&&context.addSequenceToTest&&<EnvironmentTrial key={context.project.projectId+"/"+context.project.updatedAt} project={context.project} context={context} connected={connected}/>}
    </CanMonitor>
   </Panel>
  </Group>
 </div>;
}
