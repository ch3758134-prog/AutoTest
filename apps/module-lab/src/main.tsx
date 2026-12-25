import React,{useEffect,useMemo,useRef,useState}from"react";
import{createRoot}from"react-dom/client";
import{Button,Card,Col,Row,Select,Space,Table,Tag,Typography}from"antd";
import type{EventEnvelope}from"@autotest/contracts";
import{createVirtualRuntime,ManualClock}from"@autotest/virtual";
import{findCapability,listCapabilities,registerCoreModules,registerModuleLabCapabilities,type CapabilityContext}from"@autotest/features";
import{VirtualShell}from"@autotest/ui";
import"./style.css";

const scenarios=[
 {value:"normal",label:"正常 EPB 事件流"},{value:"connection-loss",label:"虚拟连接意外中断"},{value:"diagnostic-nrc",label:"诊断否定响应"},{value:"diagnostic-timeout",label:"诊断超时"},{value:"diagnostic-partial",label:"诊断残缺响应"},{value:"flash-failure",label:"烧录校验失败"},{value:"preparation-timeout",label:"生产准备超时"},{value:"preparation-hold",label:"生产准备等待退出或停止"}
];
registerCoreModules();
registerModuleLabCapabilities();
const makeRuntime=(scenario:string,slot:"a"|"b")=>createVirtualRuntime({app:"module-lab",namespace:`module-lab/${scenario}/${slot}/${crypto.randomUUID()}`,scenarioId:scenario,seed:slot==="a"?11:22,clock:new ManualClock(1_766_000_000_000)});
function Lab(){
 const[scenario,setScenario]=useState("normal");
 const[capabilityId,setCapabilityId]=useState("can.observe");
 const[a,setA]=useState(()=>makeRuntime("normal","a"));
 const[b,setB]=useState(()=>makeRuntime("normal","b"));
 const[revision,setRevision]=useState(0);
  const[loadStatus,setLoadStatus]=useState(""),[loadRunning,setLoadRunning]=useState(false);
  const eventPending=useRef({a:false,b:false});
 useEffect(()=>()=>{a.dispose();b.dispose()},[a,b]);
 useEffect(()=>{const close=()=>{void a.shutdown();void b.shutdown()};window.addEventListener("pagehide",close);return()=>window.removeEventListener("pagehide",close)},[a,b]);
  useEffect(()=>{eventPending.current={a:false,b:false};const offA=a.events.subscribe(a.scope,undefined,()=>{eventPending.current.a=true});const offB=b.events.subscribe(b.scope,undefined,()=>{eventPending.current.b=true});const flush=window.setInterval(()=>{if(eventPending.current.a||eventPending.current.b){eventPending.current={a:false,b:false};setRevision(x=>x+1)}},100);return()=>{window.clearInterval(flush);offA();offB();}},[a,b]);
 const ports=(r:ReturnType<typeof createVirtualRuntime>)=>({connection:r.connection,can:r.can,definitions:r.definitions,bench:r.bench,diagnostics:r.diagnostics,flash:r.flash,captures:r.captures,waves:r.waves,projects:r.projects,tests:r.tests,records:r.records,events:r.events,production:r.production});
 const ca=useMemo<CapabilityContext>(()=>({scope:a.scope,ports:ports(a)}),[a]);
 const cb=useMemo<CapabilityContext>(()=>({scope:b.scope,ports:ports(b)}),[b]);
 const capabilities=listCapabilities("module-lab");
 const definition=findCapability(capabilityId as Parameters<typeof findCapability>[0]);
 const moduleA=useMemo(()=>definition?.create(ca),[definition,ca]);
 const moduleB=useMemo(()=>definition?.create(cb),[definition,cb]);
 useEffect(()=>()=>{moduleA?.dispose();moduleB?.dispose()},[moduleA,moduleB]);
 const applyScenario=()=>{setA(makeRuntime(scenario,"a"));setB(makeRuntime(scenario,"b"));setRevision(x=>x+1)};
  const injectFrameLoad=async()=>{if(a.connection.get(a.scope).state!=="connected"){setLoadStatus("请先连接实例 A 的虚拟工位");return}setLoadRunning(true);setLoadStatus("正在按公共 CAN 服务注入 100,000 条虚拟帧…");const started=performance.now();const memoryBefore=(performance as Performance&{memory?:{usedJSHeapSize:number}}).memory?.usedJSHeapSize;for(let index=0;index<100_000;index++){const sent=await a.can.sendOnce(a.scope,{channel:"CAN0",canId:0x730,extended:false,data:[index&0xff,(index>>>8)&0xff,0,0,0,0,0,0]});if(!sent.ok){setLoadStatus(`第 ${index+1} 条失败：${sent.error.message}`);setLoadRunning(false);return}if((index+1)%1000===0){setLoadStatus(`注入中 ${index+1}/100,000`);await new Promise<void>(resolve=>window.setTimeout(resolve,0))}}const stats=a.can.frameStats(a.scope);const memoryAfter=(performance as Performance&{memory?:{usedJSHeapSize:number}}).memory?.usedJSHeapSize;const memory=memoryBefore!==undefined&&memoryAfter!==undefined?` · JS 堆变化 ${((memoryAfter-memoryBefore)/1024/1024).toFixed(1)} MiB`:"";setLoadStatus(`完成 100,000 条虚拟 TX · ${((performance.now()-started)/1000).toFixed(2)} s · 保留 ${stats.retained.toLocaleString()} / 累计 ${stats.total.toLocaleString()} 帧${memory}`);setLoadRunning(false);setRevision(x=>x+1)};
 const advance=async(runtime:ReturnType<typeof createVirtualRuntime>,amount:number)=>{await runtime.clock.advanceBy?.(amount);setRevision(x=>x+1)};
 const next=async(runtime:ReturnType<typeof createVirtualRuntime>)=>{await runtime.clock.advanceToNext?.(5000);setRevision(x=>x+1)};
 const events=(runtime:ReturnType<typeof createVirtualRuntime>)=>runtime.events.query(runtime.scope,Math.max(0,runtime.events.latestSequence(runtime.scope)-30),40);
 const eventColumns=[{title:"序号",dataIndex:"sequence",width:70},{title:"虚拟时间",dataIndex:"timestamp",width:150,render:(v:number)=>new Date(v).toISOString().slice(11,23)},{title:"事件",dataIndex:"kind",width:190},{title:"数据",dataIndex:"payload",render:(v:unknown)=><Typography.Text ellipsis={{tooltip:JSON.stringify(v)}}>{JSON.stringify(v)}</Typography.Text>}];
 return <VirtualShell title="模块实验环境 · 研发专用">
  <div className="lab-page" data-revision={revision}>
   <Card title="确定性场景与虚拟时钟" className="lab-controls">
     <Row gutter={[12,12]} align="middle"><Col><Select aria-label="确定性故障场景" value={scenario} onChange={setScenario} options={scenarios} style={{width:240}}/></Col><Col><Select showSearch optionFilterProp="label" aria-label="独立实验模块" value={capabilityId} onChange={setCapabilityId} options={capabilities.map(x=>({value:x.capabilityId,label:x.capabilityId}))} style={{width:240}}/></Col><Col><Button type="primary" onClick={applyScenario}>以场景重建两个实例</Button></Col><Col><Tag color="blue">产品入口没有此控制台</Tag></Col><Col><Tag>固定 seed · 独立存储 · 手动时钟</Tag></Col><Col><Button disabled={a.connection.get(a.scope).state!=="connected"||loadRunning} onClick={()=>void injectFrameLoad()}>注入 100k 虚拟帧</Button></Col></Row>
     {loadStatus&&<Typography.Text className="frame-load-status" aria-live="polite">{loadStatus}</Typography.Text>}
    <Row gutter={[16,10]} className="clock-controls"><Col><Space><strong>实例 A</strong><Button onClick={()=>void advance(a,100)}>推进 100 ms</Button><Button onClick={()=>void advance(a,1000)}>推进 1 s</Button><Button onClick={()=>void next(a)}>下一事件</Button><Tag>{a.clock.now()} · 待处理 {a.clock.pendingCount?.()??0}</Tag></Space></Col><Col><Space><strong>实例 B</strong><Button onClick={()=>void advance(b,100)}>推进 100 ms</Button><Button onClick={()=>void advance(b,1000)}>推进 1 s</Button><Button onClick={()=>void next(b)}>下一事件</Button><Tag>{b.clock.now()} · 待处理 {b.clock.pendingCount?.()??0}</Tag></Space></Col></Row>
   </Card>
   <Row gutter={12} className="lab-modules"><Col span={12}><Card title={`实例 A · ${capabilityId}`}><div key={`${capabilityId}-a-${a.scope.sessionId}`}>{moduleA?React.createElement(moduleA.Component):"模块未注册"}</div></Card></Col><Col span={12}><Card title={`实例 B · ${capabilityId}`}><div key={`${capabilityId}-b-${b.scope.sessionId}`}>{moduleB?React.createElement(moduleB.Component):"模块未注册"}</div></Card></Col></Row>
   <Row gutter={12} className="lab-evidence"><Col span={12}><Card title="A 的事件序列"><Table<EventEnvelope<unknown>> size="small" rowKey="sequence" columns={eventColumns} dataSource={[...events(a)]} pagination={false} scroll={{y:180}} locale={{emptyText:"推进时钟或操作模块以产生事件"}}/></Card></Col><Col span={12}><Card title="B 的事件序列"><Table<EventEnvelope<unknown>> size="small" rowKey="sequence" columns={eventColumns} dataSource={[...events(b)]} pagination={false} scroll={{y:180}} locale={{emptyText:"B 实例尚无事件"}}/></Card></Col></Row>
   <Card title="静态注册模块与可用视图"><Space wrap>{capabilities.map(m=><Tag key={m.capabilityId}>{m.capabilityId} · {m.views.join(" / ")}</Tag>)}</Space></Card>
  </div>
 </VirtualShell>
}
const root=createRoot(document.getElementById("root")!);
root.render(<Lab/>);
if(import.meta.hot)import.meta.hot.dispose(()=>root.unmount());
