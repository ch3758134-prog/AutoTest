import React,{useEffect,useMemo,useRef,useState}from"react";
import { App as AntdApp,Button,Input,InputNumber,Select,Space,Switch,Table,Tag,Typography } from "antd";
import { Group,Panel,Separator } from "react-resizable-panels";
import type { CanFrame,CanPort,ConnectionPort,EventPort,Id,PeriodicTask,Scope,SendFrameInput,VirtualChannel } from "@autotest/contracts";
import { Notice,SectionTitle } from "@autotest/ui";

type FrameDraft={id:string;name:string;channel:"CAN0"|"CAN1";canId:string;extended:boolean;data:string;periodMs:number};
const initialFrames:FrameDraft[]=[{id:"frame-default",name:"状态请求",channel:"CAN1",canId:"18FF5027",extended:true,data:"00 20 00 32 00 00 00 00",periodMs:100}];
const hexBytes=(text:string):number[]|undefined=>{const parts=text.trim().split(/[\s,]+/).filter(Boolean);if(!parts.length||parts.length>8||parts.some(x=>!/^(?:0x)?[0-9a-f]{1,2}$/i.test(x)))return;const values=parts.map(x=>Number.parseInt(x.replace(/^0x/i,""),16));return values.every(x=>Number.isInteger(x)&&x>=0&&x<=255)?values:undefined};
const layoutKey=(scope:Scope)=>`autotest.ui.layout.can.${scope.app}.${scope.instanceId}`;
const frameDraftKey=(scope:Scope)=>`autotest.can.frame-drafts.v1.${scope.app}`;
type FrameDraftState={drafts:FrameDraft[];selected:string};
function readFrameDraftState(key:string):FrameDraftState{
 try{
  const value=JSON.parse(localStorage.getItem(key)??"null") as Partial<FrameDraftState>|null;
  if(!value||!Array.isArray(value.drafts)||value.drafts.length<1||value.drafts.length>128)return{drafts:initialFrames,selected:initialFrames[0]!.id};
  const valid=value.drafts.every(item=>!!item&&typeof item.id==="string"&&!!item.id.trim()&&typeof item.name==="string"&&!!item.name.trim()&&(item.channel==="CAN0"||item.channel==="CAN1")&&typeof item.canId==="string"&&typeof item.extended==="boolean"&&typeof item.data==="string"&&Number.isFinite(item.periodMs)&&Number(item.periodMs)>=10);
  if(!valid||new Set(value.drafts.map(item=>item.id)).size!==value.drafts.length)return{drafts:initialFrames,selected:initialFrames[0]!.id};
  const drafts=value.drafts as FrameDraft[];
  return{drafts,selected:typeof value.selected==="string"&&drafts.some(item=>item.id===value.selected)?value.selected:drafts[0]!.id};
 }catch{return{drafts:initialFrames,selected:initialFrames[0]!.id}}
}

export function CanWorkbench({scope,can,connection,events,frameFocus}:{scope:Scope;can:CanPort;connection:ConnectionPort;events:EventPort;frameFocus?:{sequence:number;requestId:number}|undefined}) {
  const {message:toast}=AntdApp.useApp();
  const [connected,setConnected]=useState(connection.get(scope).state==="connected");
  const [connectionState,setConnectionState]=useState(connection.get(scope));
  const [channelName,setChannelName]=useState(connection.get(scope).channel?.name??"");
  const [available,setAvailable]=useState<readonly VirtualChannel[]>([]);
  const [frameStats,setFrameStats]=useState(()=>can.frameStats(scope));
  const [frames,setFrames]=useState<readonly CanFrame[]>(()=>{const latest=can.frameStats(scope).latestSequence;return can.queryFrames(scope,Math.max(0,latest-500),500);});
  const [tasks,setTasks]=useState<readonly PeriodicTask[]>(can.periodicTasks(scope));
  const [historyMode,setHistoryMode]=useState(false),[historyPages,setHistoryPages]=useState<readonly (readonly CanFrame[])[]>([]),[historyPage,setHistoryPage]=useState(0);
  const pendingFrames=useRef<CanFrame[]>([]);
  const draftKey=frameDraftKey(scope);
  const [frameDraftState,setFrameDraftState]=useState<FrameDraftState>(()=>readFrameDraftState(draftKey));
  const drafts=frameDraftState.drafts,selected=frameDraftState.selected;
  const setDrafts:React.Dispatch<React.SetStateAction<FrameDraft[]>>=action=>setFrameDraftState(current=>({...current,drafts:typeof action==="function"?action(current.drafts):action}));
  const setSelected:React.Dispatch<React.SetStateAction<string>>=action=>setFrameDraftState(current=>({...current,selected:typeof action==="function"?action(current.selected):action}));
  const [filter,setFilter]=useState("");
  const [paused,setPaused]=useState(false);
  const [frozen,setFrozen]=useState<readonly CanFrame[]>([]);
  const [displayAfter,setDisplayAfter]=useState(0);
  const [showAggregate,setShowAggregate]=useState(false);
  const [connectionBusy,setConnectionBusy]=useState(false);
  const [focusedFrameSequence,setFocusedFrameSequence]=useState<number>();
  useEffect(()=>{try{localStorage.setItem(draftKey,JSON.stringify(frameDraftState))}catch{/* Keep current frame editing available if browser storage is unavailable. */}},[draftKey,frameDraftState]);
  useEffect(()=>{if(!drafts.some(value=>value.id===selected))setSelected(drafts[0]?.id??"")},[drafts,selected]);
  const savedLayout=useMemo(()=>{try{const value=localStorage.getItem(layoutKey(scope));return value?JSON.parse(value) as Record<string,number>:{send:53,observe:47};}catch{return{send:53,observe:47};}},[scope]);
  const active=drafts.find(x=>x.id===selected)??drafts[0]!;
  const received=historyMode?historyPages[historyPage]??[]:paused?frozen:frames;
  const visible=useMemo(()=>received.filter(f=>(historyMode||f.sequence>displayAfter)&&(!filter||f.canId.toString(16).toLowerCase().includes(filter.toLowerCase().replace(/^0x/,""))||f.data.map(x=>x.toString(16).padStart(2,"0")).join(" ").toLowerCase().includes(filter.toLowerCase()))),[received,filter,displayAfter,historyMode]);
  const aggregates=useMemo(()=>can.queryAggregates(scope).filter(x=>!filter||x.canId.toString(16).toLowerCase().includes(filter.toLowerCase().replace(/^0x/,""))),[can,scope,frames,filter]);
  useEffect(()=>{
    const stateOff=connection.subscribe(scope,s=>{setConnectionState(s);setConnected(s.state==="connected");setChannelName(s.channel?.name??"")});
    pendingFrames.current=[];
    const frameOff=can.subscribe(scope,f=>pendingFrames.current.push(f));
    const flushId=window.setInterval(()=>{const batch=pendingFrames.current;if(!batch.length)return;pendingFrames.current=[];setFrames(x=>[...x,...batch].slice(-2000));setFrameStats(can.frameStats(scope));},100);
    const taskOff=events.subscribe<unknown>(scope,["can.periodic.started","can.periodic.stopped","can.periodic.interrupted","can.periodic.stop-all"],()=>setTasks(can.periodicTasks(scope)));
    const load=async()=>{const r=await connection.enumerate(scope);if(r.ok)setAvailable(r.value);};
    void load();
    return()=>{window.clearInterval(flushId);pendingFrames.current=[];stateOff();frameOff();taskOff();};
  },[scope,connection,can,events]);
  useEffect(()=>{
    if(!frameFocus)return;
    const frame=can.queryFrames(scope,Math.max(0,frameFocus.sequence-1),1).find(value=>value.sequence===frameFocus.sequence);
    if(!frame){toast.warning(`原始帧 #${frameFocus.sequence} 已不在当前保留区间`);return;}
    setHistoryMode(true);setHistoryPages([[frame]]);setHistoryPage(0);setPaused(false);setFilter("");setFocusedFrameSequence(frame.sequence);setFrameStats(can.frameStats(scope));
  },[frameFocus?.requestId,scope,can,toast]);
  const refreshTasks=()=>setTasks(can.periodicTasks(scope));
  const showHistory=()=>{const first=can.queryFrames(scope,0,500);setHistoryPages([first]);setHistoryPage(0);setHistoryMode(true);setPaused(false);};
  const moveHistory=async(delta:-1|1)=>{if(delta<0){setHistoryPage(index=>Math.max(0,index-1));return;}if(historyPage<historyPages.length-1){setHistoryPage(index=>index+1);return;}const current=historyPages[historyPage]??[];const next=can.queryFrames(scope,current.at(-1)?.sequence??0,500);if(!next.length){toast.info("当前虚拟原始帧缓存已到末尾");setFrameStats(can.frameStats(scope));return;}setHistoryPages(pages=>[...pages,next]);setHistoryPage(index=>index+1);};
  const connect=async()=>{setConnectionBusy(true);try{if(connected){const r=await connection.disconnect(scope);if(!r.ok)toast.error(r.error.message);refreshTasks();return;}let list=available;if(!list.length){const found=await connection.enumerate(scope);if(!found.ok){toast.error(found.error.message);return;}list=found.value;setAvailable(list);}if(!list.length){toast.error("没有可连接的虚拟工位通道");return;}const chosen=list.find(x=>x.name===channelName)??list[0]!;const r=await connection.connect(scope,chosen.id);if(!r.ok)toast.error(r.error.message);else{setChannelName(r.value.channel?.name??chosen.name);toast.success(`已连接 ${chosen.name}`);}}finally{setConnectionBusy(false);}};
  const update=(id:string,patch:Partial<FrameDraft>)=>setDrafts(xs=>xs.map(x=>x.id===id?{...x,...patch}:x));
  const frameFor=(draft:FrameDraft):SendFrameInput|undefined=>{const rawId=draft.canId.replace(/^0x/i,"");if(!/^[0-9a-f]+$/i.test(rawId))return;const canId=Number.parseInt(rawId,16),data=hexBytes(draft.data),max=draft.extended?0x1fffffff:0x7ff;if(!Number.isInteger(canId)||canId<0||canId>max||!data)return;return{channel:draft.channel,canId,extended:draft.extended,data};};
  const send=async(draft=active)=>{const frame=frameFor(draft);if(!frame){toast.error("请检查 CAN ID 格式、帧类型与 1–8 个十六进制数据字节");return;}const result=await can.sendOnce(scope,frame);if(!result.ok){toast.error(result.error.message);return;}toast.success(`虚拟发送已受理 ${result.value.commandId}`);};
  const startPeriodic=async(draft=active)=>{const frame=frameFor(draft);if(!frame){toast.error("请先修正 CAN ID 或 DATA");return;}const r=await can.startPeriodic(scope,frame,draft.periodMs);if(r.ok){setTasks(can.periodicTasks(scope));toast.success(`周期任务已启动 ${r.value.taskId}`)}else toast.error(r.error.message)};
  const frameColumns=[{title:"名称",dataIndex:"name",render:(_:unknown,row:FrameDraft)=><Input size="small" aria-label={`${row.name} 帧名称`} value={row.name} onChange={e=>update(row.id,{name:e.target.value})}/>},{title:"通道",dataIndex:"channel",render:(_:unknown,row:FrameDraft)=><Select size="small" aria-label={`${row.name} CAN 通道`} value={row.channel} onChange={v=>update(row.id,{channel:v})} options={[{value:"CAN0",label:"CAN0"},{value:"CAN1",label:"CAN1"}]}/>},{title:"ID",dataIndex:"canId",render:(_:unknown,row:FrameDraft)=><Input size="small" aria-label={`${row.name} CAN ID`} value={row.canId} onChange={e=>update(row.id,{canId:e.target.value})}/>},{title:"格式",dataIndex:"extended",render:(_:unknown,row:FrameDraft)=><Switch size="small" checked={row.extended} onChange={v=>update(row.id,{extended:v})}/>},{title:"DATA (HEX)",dataIndex:"data",render:(_:unknown,row:FrameDraft)=><Input size="small" aria-label={`${row.name} DATA (HEX)`} value={row.data} onChange={e=>update(row.id,{data:e.target.value})}/>},{title:"周期 ms",dataIndex:"periodMs",width:100,render:(_:unknown,row:FrameDraft)=><InputNumber size="small" min={10} value={row.periodMs} onChange={v=>update(row.id,{periodMs:v??100})}/>},{title:"操作",render:(_:unknown,row:FrameDraft)=><Space><Button size="small" onClick={()=>void send(row)}>单发</Button><Button size="small" onClick={()=>void startPeriodic(row)}>周期</Button><Button size="small" onClick={()=>setDrafts(xs=>[...xs,{...row,id:`frame-${crypto.randomUUID()}`,name:`${row.name} 副本`}])}>复制</Button><Button size="small" danger disabled={drafts.length===1} onClick={()=>{setDrafts(xs=>xs.filter(x=>x.id!==row.id));if(selected===row.id)setSelected(drafts.find(x=>x.id!==row.id)?.id??"")}}>删除</Button></Space>}];
  const frameColumnsRx=[{title:"时间",dataIndex:"at",width:112,render:(v:number)=>new Date(v).toLocaleTimeString()},{title:"通道",dataIndex:"channel",width:70},{title:"方向",dataIndex:"direction",width:68,render:(v:string)=>v==="tx"?<Tag color="blue">TX</Tag>:<Tag color="green">RX</Tag>},{title:"ID",dataIndex:"canId",width:92,render:(v:number)=>`0x${v.toString(16).toUpperCase()}`},{title:"格式",dataIndex:"extended",width:68,render:(v:boolean)=>v?"扩展":"标准"},{title:"DLC",dataIndex:"dlc",width:48},{title:"DATA (HEX)",dataIndex:"data",render:(v:readonly number[])=>v.map(x=>x.toString(16).padStart(2,"0")).join(" ").toUpperCase()}];
  return <div className="workspace can-workspace">
    <div className="toolbar-main"><SectionTitle title="CAN 收发与观察" sub="直接编辑发送帧、运行周期任务，并在同一空间观察原始报文与聚合。关闭观察不影响运行任务。"/><Space wrap><Select aria-label="虚拟工位通道" value={channelName} placeholder="选择虚拟工位" style={{width:180}} onChange={setChannelName} options={available.map(x=>({value:x.name,label:`${x.name} · CAN0 ${x.can0Kbit} / CAN1 ${x.can1Kbit} kbit/s`}))}/><Tag color={connected?"green":connectionState.state==="lost"?"red":"default"}>{connected?`已连接 ${channelName}`:connectionState.state==="lost"?`连接丢失 · ${connectionState.message}`:"未连接"}</Tag><Button loading={connectionBusy} onClick={()=>void connect()}>{connected?"断开工位":"连接虚拟工位"}</Button></Space></div>
    {!connected&&<Notice>{connectionState.state==="lost"?connectionState.message:"首次会话从断开开始。当前所有帧和反馈都带虚拟环境标识，不存在真实 USB 或 CAN 连接。"}</Notice>}
    <Group className="can-split" orientation="horizontal" defaultLayout={savedLayout} onLayoutChanged={layout=>localStorage.setItem(layoutKey(scope),JSON.stringify(layout))}>
      <Panel id="send" defaultSize="38%" minSize="28%" className="can-panel"><div className="pane can-pane"><div className="toolbar-main"><SectionTitle title="发送帧" sub="多条草稿可编辑、复制并逐帧发送。"/><Button type="primary" onClick={()=>{const d:FrameDraft={id:`frame-${crypto.randomUUID()}`,name:`发送帧 ${drafts.length+1}`,channel:active.channel,canId:"7E0",extended:false,data:"22 F1 90",periodMs:100};setDrafts(x=>[...x,d]);setSelected(d.id)}}>新增帧</Button></div><Table<FrameDraft> size="small" rowKey="id" columns={frameColumns} dataSource={[...drafts]} pagination={false} rowSelection={{type:"radio",selectedRowKeys:[selected],onChange:keys=>setSelected(String(keys[0]??""))}} scroll={{x:850}}/><div className="send-actions"><Space><Button type="primary" onClick={()=>void send()}>单次发送当前帧</Button><Button onClick={()=>void startPeriodic()}>启动当前帧周期</Button></Space></div><SectionTitle title="周期任务" sub="停止单条和停止全部为独立操作。切换视图不会隐式停止任务。"/><Table<PeriodicTask> size="small" rowKey="taskId" dataSource={[...tasks]} pagination={false} locale={{emptyText:"当前没有运行周期任务"}} columns={[{title:"任务",dataIndex:"taskId",render:(v:Id)=>String(v).slice(-8)},{title:"通道 / ID",render:(_,r)=>`${r.frame.channel} · 0x${r.frame.canId.toString(16).toUpperCase()}`},{title:"周期",render:(_,r)=>`${r.intervalMs} ms`},{title:"状态",render:(_,r)=><Tag color="green">{r.state}</Tag>},{title:"操作",render:(_,r)=><Button size="small" danger onClick={async()=>{const x=await can.stopPeriodic(scope,r.taskId);if(x.ok)refreshTasks();else toast.error(x.error.message)}}>停止此任务</Button>} ]}/><Button danger disabled={!tasks.length} onClick={async()=>{const r=await can.stopAll(scope);if(r.ok){refreshTasks();toast.info(`已停止 ${r.value.length} 个周期任务`)}}}>停止全部周期</Button></div></Panel>
      <Separator className="split-separator" aria-label="调整发送与观察区域宽度"/>
      <Panel id="observe" defaultSize="62%" minSize="35%" className="can-panel"><div className="pane can-pane"><div className="toolbar-main"><SectionTitle title={showAggregate?"按 CAN ID 聚合":"原始收发记录"} sub={`原始缓存 ${frameStats.retained.toLocaleString()} 帧 · 累计 ${frameStats.total.toLocaleString()} 帧${historyMode?` · 历史批次 ${historyPage+1} / ${historyPages.length}`:` · 观察窗 ${visible.length} 帧`}${paused?" · 显示已暂停，后台仍继续接收":""}`}/><Space wrap>{focusedFrameSequence&&<Tag color="blue">已定位原始帧 #{focusedFrameSequence}</Tag>}<Input.Search allowClear placeholder="筛选 ID 或 DATA" aria-label="筛选 CAN 帧" value={filter} onChange={e=>setFilter(e.target.value)} style={{width:190}}/><Button onClick={()=>{setDisplayAfter(frames.at(-1)?.sequence??0);setFrozen(frames)}}>清空显示窗</Button>{historyMode?<><Button disabled={historyPage===0} onClick={()=>setHistoryPage(0)}>返回首个定位帧</Button><Button disabled={historyPage===0} onClick={()=>void moveHistory(-1)}>上一批历史</Button><Button disabled={(historyPages[historyPage]?.at(-1)?.sequence??frameStats.latestSequence)>=frameStats.latestSequence} onClick={()=>void moveHistory(1)}>下一批历史</Button><Button onClick={()=>{setHistoryMode(false);setHistoryPages([]);setHistoryPage(0);setFocusedFrameSequence(undefined)}}>返回实时</Button></>:<Button onClick={showHistory}>查看原始历史</Button>}<Button disabled={historyMode} onClick={()=>{if(paused){setPaused(false);setFrozen([])}else{setFrozen(frames);setPaused(true)}}}>{paused?"恢复观察":"暂停观察"}</Button><Switch checked={showAggregate} onChange={setShowAggregate} checkedChildren="聚合" unCheckedChildren="原始"/></Space></div>{showAggregate?<Table size="small" rowKey="canId" columns={[{title:"CAN ID",dataIndex:"canId",render:(x:number)=>`0x${x.toString(16).toUpperCase()}`},{title:"计数",dataIndex:"count"},{title:"最近 DATA (HEX)",dataIndex:"lastData",render:(x:readonly number[])=>x.map(v=>v.toString(16).padStart(2,"0")).join(" ").toUpperCase()},{title:"最后时间",dataIndex:"lastAt",render:(x:number)=>new Date(x).toLocaleTimeString()}]} dataSource={[...aggregates]} pagination={false}/>:<Table<CanFrame> size="small" rowKey="id" columns={frameColumnsRx} dataSource={[...visible]} rowClassName={row=>row.sequence===focusedFrameSequence?"frame-focused":""} pagination={{pageSize:30,showSizeChanger:false}} scroll={{x:680,y:480}}/>}</div></Panel>
    </Group>
  </div>;
}
