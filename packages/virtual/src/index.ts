import {environmentFrames,frameKey,parseDbcSource,decodeDbcMessage} from "@autotest/contracts";
export type {VirtualPart} from "./motor.js";
import {type VirtualPart,currentBytes,motorDuration,motorPeriod} from "./motor.js";
import { copyTestSteps,inspectProgram,type ProgramPort,failure, id, success, type AppKind, type BenchPort, type CanFrame, type CanPort, type CaptureArchive, type CapturePort, type CaptureRecord, type CaptureSample, type CaptureSignalBinding, type ConnectionPort, type ConnectionSnapshot, type DbcDocument, type DemoProject, type DefinitionPort, type DiagnosticPort, type DiagnosticResponse, type EventEnvelope, type EventPort, type FlashPort, type FlashSnapshot, type FlashTestInput, type Id, type Outcome, type PeriodicTask, type ProductionPort, type ProductionSnapshot, type ProductionStationSettings, type ProjectPort, type RecordEntry, type RecordPort, type RecordSourceSnapshot, type Scope, type SendFrameInput, type TestPort, type TestRunSnapshot, type TestStep, type Unsubscribe, type WavePort, type WaveReference, type WaveSignalTolerance } from "@autotest/contracts";
import Ajv2020 from "ajv/dist/2020.js";
import projectExchangeSchema from "@autotest/contracts/schema";
import { createStore, type KeyValueStore } from "./storage.js";
import { createWallClock, type VirtualClock, type VirtualTimerHandle } from "./clock.js";

export interface RuntimeOptions { app:AppKind; namespace:string; scenarioId:string; seed:number; readPart?:()=>VirtualPart; clock?:VirtualClock; storage?:KeyValueStore; }
export interface VirtualRuntime { scope:Scope; clock:VirtualClock; connection:ConnectionPort; can:CanPort; definitions:DefinitionPort; bench:BenchPort; diagnostics:DiagnosticPort; flash:FlashPort; captures:CapturePort; waves:WavePort; projects:ProjectPort; tests:TestPort; program:ProgramPort; production:ProductionPort; records:RecordPort; events:EventPort; shutdown():Promise<void>; dispose():void; }
const defaultSnapshot=():ProductionSnapshot=>({phase:"waiting-scan",rawScan:"",cases:[],flashPercent:0,statusText:"等待扫码",verdict:"not-run"});
const validFrame=(f:SendFrameInput)=>Number.isInteger(f.canId)&&f.canId>=0&&f.canId<=(f.extended?0x1fffffff:0x7ff)&&f.data.length<=8&&f.data.every(x=>Number.isInteger(x)&&x>=0&&x<=255);
function hasCompleteSignalTolerances(signalIds:readonly Id[],tolerances:readonly WaveSignalTolerance[]|undefined):boolean{if(tolerances===undefined)return true;if(!Array.isArray(tolerances)||tolerances.some(v=>!v||typeof v!=="object"))return false;if(tolerances.length!==signalIds.length||new Set(tolerances.map(value=>value.signalId)).size!==signalIds.length||tolerances.some(value=>!Number.isFinite(value.allowedDelta)||value.allowedDelta<0))return false;return signalIds.every(signalId=>tolerances.some(value=>value.signalId===signalId));}
function captureSourceSnapshot(project:DemoProject,capturedAt:number,capturedCase?:DemoProject["cases"][number]):RecordSourceSnapshot{return{projectId:project.projectId,projectName:project.name,projectUpdatedAt:project.updatedAt,capturedAt,...(capturedCase?{caseId:capturedCase.id,caseName:capturedCase.name}:{}),cases:structuredClone(capturedCase?[capturedCase]:project.cases),definitions:structuredClone(project.definitions),waveReferences:structuredClone(project.waveReferences),...(project.preFlash?{preFlash:structuredClone(project.preFlash)}:{})};}
const flatten=(steps:readonly TestStep[],path:readonly Id[]=[]):{step:TestStep;path:readonly Id[]}[]=>steps.flatMap(step=>[{step,path:[...path,step.id]},...(step.branches??[]).flatMap(branch=>flatten(branch.children,[...path,step.id,branch.id])),...flatten(step.children??[],[...path,step.id])]);
const validateProjectExchange=new Ajv2020({allErrors:true,strict:true}).compile(projectExchangeSchema);
interface RunControl{stopped:boolean;stopReason?:string;paused:boolean;debugMode:boolean;permits:number;runToStepId:Id|undefined;skipStepIds:Set<Id>}

class Runtime implements VirtualRuntime {
 readonly scope:Scope; readonly clock:VirtualClock; readonly events:EventPort; readonly connection:ConnectionPort; readonly can:CanPort; readonly definitions:DefinitionPort; readonly bench:BenchPort; readonly diagnostics:DiagnosticPort; readonly flash:FlashPort; readonly captures:CapturePort; readonly waves:WavePort; readonly projects:ProjectPort; readonly tests:TestPort; readonly program:ProgramPort; readonly production:ProductionPort; readonly records:RecordPort;
 private readonly now:()=>number; private readonly seed:number; private cursor=0; private sequence=0; private frameSequence=0; private stopped=false; private abandoned=false;
 private readonly readPart:()=>VirtualPart;private part:VirtualPart="正常样件";
 private readonly storage:KeyValueStore; private readonly scenarioId:string; private ready:Promise<void>; private shutdownTask:Promise<void>|undefined;
  private connectionState:ConnectionSnapshot; private prod=defaultSnapshot(); private prodSourceSnapshot:RecordSourceSnapshot|undefined; private prodRecordId:Id|undefined; private prodTask:Promise<void>|undefined; private productionSettings:ProductionStationSettings={stationName:"STATION-DEMO-01",mappings:[]}; private frameBuffer:CanFrame[]=[]; private frameHead=0; private frameRetained=0; private prodGeneration=0; private prodActiveTestRunId:Id|undefined; private prodActiveFlashTaskId:Id|undefined;
 private benchState:Readonly<Record<string,unknown>>={ign:false,fixtures:[false,false],keys:0,leds:[false,false,false,false,false,false]};
 private definitionsMap=new Map<Id,DbcDocument>(); private diagnosticsLog:DiagnosticResponse[]=[]; private flashMap=new Map<Id,FlashSnapshot>(); private flashStops=new Map<Id,{stopped:boolean}>(); private captureMap=new Map<Id,CaptureRecord>(); private captureData=new Map<Id,CaptureSample[]>(); private captureSignals=new Map<Id,readonly Id[]>(); private captureBindings=new Map<Id,readonly {binding:CaptureSignalBinding;message:DbcDocument["messages"][number];signal:DbcDocument["messages"][number]["signals"][number]}[]>(); private waveMap=new Map<Id,WaveReference>();
 private frameListeners=new Set<(x:CanFrame)=>void>(); private connectionListeners=new Set<(x:ConnectionSnapshot)=>void>(); private productionListeners=new Set<(x:ProductionSnapshot)=>void>(); private testListeners=new Set<(x:TestRunSnapshot)=>void>();
 private eventListeners=new Set<{kinds:readonly string[]|undefined;fn:(x:EventEnvelope<unknown>)=>void}>(); private eventHistory:EventEnvelope<unknown>[]=[]; private prodStartSequence=0;
 private tasks=new Map<Id,{task:PeriodicTask;timer:VirtualTimerHandle}>(); private connectionLossTimer:VirtualTimerHandle|undefined; private connectionLossInjected=false;
 private projectMap=new Map<Id,DemoProject>(); private recordMap=new Map<Id,RecordEntry>(); private runMap=new Map<Id,TestRunSnapshot>(); private runStops=new Map<Id,RunControl>(); private runRecordIds=new Map<Id,Id>(); private runRecordStartSequences=new Map<Id,number>(); private runRecordFaults=new Set<Id>(); private runTasks=new Map<Id,Promise<void>>();
 private delay(ms:number){return new Promise<void>(resolve=>{this.clock.setTimeout(resolve,Math.max(0,ms));});}
 constructor(o:RuntimeOptions){
  this.readPart=o.readPart??(()=>"正常样件");this.clock=o.clock??createWallClock();this.now=()=>this.clock.now();this.seed=o.seed>>>0;this.scenarioId=o.scenarioId;this.storage=o.storage??createStore(o.namespace);
  this.scope={app:o.app,instanceId:this.makeId("instance"),sessionId:this.makeId("session")};
  this.connectionState={state:"disconnected",message:"尚未连接",changedAt:this.now()};
  this.ready=Promise.all([this.storage.entries<DemoProject>("project/"),this.storage.entries<RecordEntry>("record/"),this.storage.entries<DbcDocument>("definition/"),this.storage.entries<WaveReference>("wave/")]).then(async([ps,rs,ds,ws])=>{for(const [,p] of ps){this.projectMap.set(p.projectId,p);this.registerProjectReferences(p);}for(const [,r] of rs)this.recordMap.set(r.id,r);for(const [,d] of ds)this.definitionsMap.set(d.id,d);for(const [,w] of ws)this.waveMap.set(w.id,w);await this.recoverIncompleteRecords();});
  this.events={query:(_scope,afterSequence,limit)=>this.eventHistory.filter(x=>x.sequence>afterSequence).slice(0,Math.min(1000,Math.max(1,limit))),latestSequence:()=>this.sequence,subscribe:(_scope,kinds,fn)=>{const entry={kinds,fn:fn as (x:EventEnvelope<unknown>)=>void};this.eventListeners.add(entry);return()=>this.eventListeners.delete(entry);}};
  this.connection=this.connectionPort();this.can=this.canPort();this.definitions=this.definitionPort();this.bench=this.benchPort();this.diagnostics=this.diagnosticPort();this.flash=this.flashPort();this.captures=this.capturePort();this.waves=this.wavePort();this.projects=this.projectPort();this.records=this.recordPort();this.tests=this.testPort();this.production=this.productionPort();
  this.program={
   get:this.production.get,subscribe:this.production.subscribe,requestStop:this.production.requestStop,
   run:async(scope,projectId)=>{
    await this.ready;
    if(scope.app!=="engineering"||this.scope.app!=="engineering")return failure("unsupported","仅可在工程调试中试跑");
    if(this.isProducing()||this.runTasks.size)return failure("conflict","当前有运行中的用例");
    const p=this.projectMap.get(projectId);
    if(!p)return failure("missing-reference","请先打开工程");
    const issue=inspectProgram(p).errors[0];
    if(issue)return failure("invalid-input",issue);
    this.prod={...defaultSnapshot(),projectId,projectName:p.name,revision:p.updatedAt,phase:"waiting-start",
      cases:[...p.cases].sort((a,b)=>a.order-b.order).map(c=>({id:c.id,name:c.name,verdict:"pending"}))};
    return this.beginProgram();
   }
  };
 }
 private registerProjectReferences(project:DemoProject){for(const definition of project.definitions??[])this.definitionsMap.set(definition.id,definition);for(const reference of project.waveReferences??[])this.waveMap.set(reference.id,reference);}
 private makeId(prefix:string):Id{
  if(["project","record","run","production-run","case","step","branch","subroutine","reference","dbc","wave-reference","signal","message","definition"].includes(prefix))return id(prefix+"-"+crypto.randomUUID());
  return id(`${prefix}-${this.seed.toString(16)}-${(++this.cursor).toString(36)}`);}
 private storageFailure(error:unknown,operation:string){const detail=error instanceof Error?error.message:String(error);return failure("storage",`隔离演示数据${operation}失败：${detail}`,true)}
 private async persist<T>(key:string,value:T):Promise<Outcome<void>>{try{await this.storage.put(key,value);return success(undefined)}catch(error){return this.storageFailure(error,`写入 ${key}`)}}
 private async recoverIncompleteRecords(){for(const record of this.recordMap.values()){if(record.lifecycleState!=="running")continue;const recovered:RecordEntry={...record,lifecycleState:"unknown",verdict:"not-run",endedAt:this.now(),reason:"上次应用退出时运行尚未结束，结论未知；没有恢复连接、命令或任务。"};this.recordMap.set(record.id,recovered);const persisted=await this.persist(`record/${record.id}`,recovered);if(!persisted.ok){const warning={...recovered,reason:`${recovered.reason}恢复状态暂未写回存储，后续启动会重试。`};this.recordMap.set(record.id,warning);this.emit("record.recovery.failed",{recordId:record.id,error:persisted.error});}else this.emit("record.recovered",recovered);}}
 private async saveRecord(record:RecordEntry,kind:"record.added"|"record.updated"="record.updated"):Promise<Outcome<RecordEntry>>{const persisted=await this.persist(`record/${record.id}`,record);if(!persisted.ok)return failure(persisted.error.code,persisted.error.message,persisted.error.retryable);this.recordMap.set(record.id,record);this.emit(kind,record);return success(record)}
  private emit<T>(kind:string,payload:T):EventEnvelope<T>{const e={sessionId:this.scope.sessionId,sourceId:this.scope.instanceId,sequence:++this.sequence,timestamp:this.now(),kind,payload};this.eventHistory.push(e as EventEnvelope<unknown>);if(this.eventHistory.length>20_000)this.eventHistory.splice(0,1000);for(const l of this.eventListeners)if(!l.kinds||l.kinds.includes(kind))l.fn(e as EventEnvelope<unknown>);return e;}
 private notifyConnection(){for(const f of this.connectionListeners)f(this.connectionState)}
 private notifyProduction(){for(const f of this.productionListeners)f(this.prod)}
 private notifyTest(v:TestRunSnapshot){const control=this.runStops.get(v.runId);const terminal=["completed","failed","stopped","unknown"].includes(v.state);const snapshot={...v,paused:terminal?false:control?.paused??v.paused};this.runMap.set(snapshot.runId,snapshot);for(const f of this.testListeners)f(snapshot);this.emit("test.run.changed",snapshot)}
 private connectionPort():ConnectionPort{return{
  enumerate:async()=>this.stopped?failure("unknown","运行时已关闭"):success([{id:id("virtual-dut-a"),name:"虚拟工位 A",can0Kbit:500,can1Kbit:500},{id:id("virtual-dut-b"),name:"虚拟工位 B",can0Kbit:250,can1Kbit:500}]),
  connect:async(_scope,channelId)=>{if(this.stopped)return failure("unknown","运行时已关闭");const channels=[{id:id("virtual-dut-a"),name:"虚拟工位 A",can0Kbit:500,can1Kbit:500},{id:id("virtual-dut-b"),name:"虚拟工位 B",can0Kbit:250,can1Kbit:500}];const channel=channels.find(x=>x.id===channelId);if(!channel)return failure("not-found","没有该虚拟通道");if(this.connectionState.state==="connected")return failure("conflict","本运行实例已经连接");this.connectionState={state:"connected",channel,message:`已连接 ${channel.name}`,changedAt:this.now()};this.emit("connection.changed",this.connectionState);this.notifyConnection();this.startTelemetry();if(this.scenarioId==="connection-loss"&&!this.connectionLossInjected){this.connectionLossInjected=true;this.connectionLossTimer=this.clock.setTimeout(()=>{this.connectionLossTimer=undefined;if(this.stopped||this.connectionState.state!=="connected")return;this.connectionState={state:"lost",channel,message:"确定性故障注入：虚拟连接意外中断",changedAt:this.now()};this.emit("connection.changed",this.connectionState);this.notifyConnection();this.interruptPeriodicTasks("connection-lost");},1000);}return success(this.connectionState)},
  disconnect:async()=>{if(this.connectionState.state!=="connected")return failure("not-connected","当前未连接");if(this.connectionLossTimer!==undefined){this.clock.clearTimeout(this.connectionLossTimer);this.connectionLossTimer=undefined;}this.connectionState={state:"disconnected",message:"已断开虚拟工位",changedAt:this.now()};this.emit("connection.changed",this.connectionState);this.notifyConnection();this.interruptPeriodicTasks("station-disconnected");return success(this.connectionState)},
  get:()=>this.connectionState,subscribe:(_scope,fn)=>{this.connectionListeners.add(fn);return()=>this.connectionListeners.delete(fn)}
 };}
 private interruptPeriodicTasks(reason:"connection-lost"|"station-disconnected"){this.stopMotor();if(this.pulseOwner){this.pulseOwner=undefined;this.setBenchKey(0);}for(const [taskId,entry]of this.tasks){this.stopOwner(entry.task,"环境报文发送期间工位断开");this.clock.clearInterval(entry.timer);this.tasks.delete(taskId);this.emit("can.periodic.interrupted",{taskId,reason});}}
 private recordCaptureFrame(frame:CanFrame){
  if(frame.direction!=="rx")return;
  for(const [captureId,record]of this.captureMap){
   if(record.state!=="capturing")continue;
   const bindings=this.captureBindings.get(captureId)??[];
   const samples=this.captureData.get(captureId)??[];
   for(const selected of bindings){
    const {binding,message,signal}=selected;
    if(binding.channel!==frame.channel||message.canId!==frame.canId||message.extended!==frame.extended)continue;
    const decoded=decodeDbcMessage(message,frame);
    if(!decoded.ok)continue;
    const value=decoded.value[signal.name];
    if(value===undefined||!Number.isFinite(value))continue;
    const sample:CaptureSample={at:frame.at,signalId:signal.id,value,unit:signal.unit,sourceFrameSequence:frame.sequence};
    samples.push(sample);
    for(const listener of this.captureListeners)listener(sample);
   }
   this.captureData.set(captureId,samples);
   this.captureMap.set(captureId,{...record,sampleCount:samples.length});
  }
 }
 private remember(frame:Omit<CanFrame,"sequence">):CanFrame{const value:CanFrame={...frame,sequence:++this.frameSequence};this.frameBuffer.push(value);this.frameRetained++;if(this.frameRetained>100_000){this.frameHead++;this.frameRetained--;}if(this.frameHead>=10_000){this.frameBuffer=this.frameBuffer.slice(this.frameHead);this.frameHead=0;}this.emit("can.frame",value);for(const fn of this.frameListeners)fn(value);this.recordCaptureFrame(value);return value;}
 private startTelemetry(){if(this.frameRetained)return;this.remember({id:this.makeId("frame"),at:this.now(),channel:"CAN1",direction:"rx",canId:0x18ff5027,extended:true,dlc:8,data:[0,32,0,50,0,0,0,0]});}
 private startFrame(input:SendFrameInput,intervalMs:number,sourceDraftId?:string,ownerRunId?:Id):Outcome<PeriodicTask>{
   if(this.connectionState.state!=="connected")return failure("not-connected","连接虚拟工位后才能启动周期任务");
   if(!validFrame(input)||!Number.isSafeInteger(intervalMs)||intervalMs<10||intervalMs>2147483647)return failure("invalid-input","帧或周期参数不合法");
   if(sourceDraftId&&[...this.tasks.values()].some(x=>x.task.sourceDraftId===sourceDraftId))return failure("conflict","该行已在周期发送");
   // Allow two intentional same-ID rows within one group, never duplicate a
   // running manual environment when an automated run is launched.
   if([...this.tasks.values()].some(({task})=>task.ownerRunId!==ownerRunId&&frameKey(task.frame)===frameKey(input)))
    return failure("conflict",frameKey(input)+" 正在其他任务中发送，请先停掉冲突的周期帧");
   // A running task owns its bytes. Two draft rows may intentionally share a CAN ID.
   const frame=Object.freeze({...input,data:Object.freeze([...input.data])});
   const taskId=this.makeId("periodic");
   const task:PeriodicTask={taskId,...(ownerRunId?{ownerRunId}:{}),...(sourceDraftId?{sourceDraftId}:{}),frame,intervalMs,state:"running",startedAt:this.now()};
   const transmit=()=>{
    if(this.connectionState.state!=="connected")return;
    const tx=this.remember({id:this.makeId("frame"),at:this.now(),...frame,direction:"tx",dlc:frame.data.length,sourceTaskId:taskId});
    if(tx.channel==="CAN1")this.remember({id:this.makeId("frame"),at:this.now()+2,channel:tx.channel,direction:"rx",canId:tx.canId,extended:tx.extended,dlc:tx.dlc,data:[0x50,...tx.data.slice(1)],sourceTaskId:taskId});
   };
   const timer=this.clock.setInterval(transmit,intervalMs);
   this.tasks.set(taskId,{task,timer});
   this.emit("can.periodic.started",task);
   if(ownerRunId&&this.tasks.has(taskId))transmit();
   return success(task);
 }
 private stopOwner(task:PeriodicTask,reason:string){
  if(!task.ownerRunId)return;
  const control=this.runStops.get(task.ownerRunId);
  if(control&&!control.stopped){control.stopped=true;control.paused=false;control.stopReason=reason}
 }
 private finishFrame(taskId:Id,external=false):Outcome<PeriodicTask>{
  const entry=this.tasks.get(taskId);
  if(!entry)return failure("not-found","周期任务不存在");
  if(external)this.stopOwner(entry.task,"执行期间环境报文被停止");
  this.clock.clearInterval(entry.timer);
  this.tasks.delete(taskId);
  const task={...entry.task,state:"stopped" as const};
  this.emit("can.periodic.stopped",task);
  return success(task);
 }
 private canPort():CanPort{return{
  sendOnce:async(_scope,input)=>{if(this.connectionState.state!=="connected")return failure("not-connected","连接虚拟工位后才能发送");if(!validFrame(input))return failure("invalid-input","CAN ID 或 DATA 不合法");const tx=this.remember({id:this.makeId("frame"),at:this.now(),...input,direction:"tx",dlc:input.data.length});const response=input.channel==="CAN1"?this.remember({id:this.makeId("frame"),at:this.now()+2,channel:input.channel,direction:"rx",canId:input.canId,extended:input.extended,dlc:input.data.length,data:[0x50,...input.data.slice(1)]}):undefined;const commandId=this.makeId("command");this.emit("can.command.accepted",{commandId,tx,...(response?{response}:{})});return success({commandId,tx,...(response?{response}:{})})},
  startPeriodic:async(_scope,input,intervalMs,sourceDraftId)=>this.startFrame(input,intervalMs,sourceDraftId),
  stopPeriodic:async(_scope,taskId)=>this.finishFrame(taskId,true),
  stopAll:async()=>{const stopped:PeriodicTask[]=[];for(const [taskId,t]of this.tasks){this.stopOwner(t.task,"已停止全部周期");this.clock.clearInterval(t.timer);stopped.push({...t.task,state:"stopped"});this.tasks.delete(taskId)}this.emit("can.periodic.stop-all",{count:stopped.length});return success(stopped)},
  queryFrames:(_scope,afterSequence,limit)=>{let low=this.frameHead,high=this.frameBuffer.length;while(low<high){const mid=(low+high)>>>1;if(this.frameBuffer[mid]!.sequence<=afterSequence)low=mid+1;else high=mid;}return this.frameBuffer.slice(low,Math.min(this.frameBuffer.length,low+Math.min(1000,Math.max(1,limit))));},
   frameStats:()=>({retained:this.frameRetained,total:this.frameSequence,latestSequence:this.frameSequence}),
  queryAggregates:(_scope,after=0,through=Infinity)=>{
   const groups=new Map<string,ReturnType<CanPort["queryAggregates"]>[number]>();
   for(let i=this.frameHead;i<this.frameBuffer.length;i++){
    const frame=this.frameBuffer[i]!;
    if(frame.sequence<=after)continue;
    if(frame.sequence>through)break;
    const {channel,direction,extended,canId,at,data}=frame;
    const key=[channel,direction,extended,canId].join("/");
    const previous=groups.get(key);
    if(previous){previous.count++;previous.lastAt=at;previous.lastData=data}
    else groups.set(key,{channel,direction,extended,canId,count:1,lastAt:at,lastData:data});
   }
   return [...groups.values()];
  },
  subscribe:(_scope,fn)=>{this.frameListeners.add(fn);return()=>this.frameListeners.delete(fn)},
  periodicTasks:()=>[...this.tasks.values()].map(x=>x.task)
 };}
 private definitionPort():DefinitionPort{return{
  list:async()=>{try{await this.ready;return success([...this.definitionsMap.values()].sort((a,b)=>a.name.localeCompare(b.name,"zh-CN")))}catch(error){return this.storageFailure(error,"读取 DBC 列表")}},
  load:async(_scope,content,name)=>{await this.ready;const parsed=parseDbcSource(content,name,kind=>this.makeId(kind),this.now());
   if(!parsed.ok)return parsed;
   const document=parsed.value;this.definitionsMap.set(document.id,document);await this.storage.put(`definition/${document.id}`,document);this.emit("definition.loaded",document);return success(document);},
  save:async(_scope,definition)=>{await this.ready;const previous=this.definitionsMap.get(definition.id);if(!previous)return failure("not-found","DBC 定义不存在");if(definition.messages.some(m=>!Number.isInteger(m.dlc)||m.dlc<0||m.dlc>8||m.canId<0||m.canId>(m.extended?0x1fffffff:0x7ff)||m.signals.some(s=>s.length<1||s.length>64||s.factor===0)))return failure("invalid-input","报文 ID、DLC 或信号位定义不合法");if(previous.revision!==definition.revision)return failure("conflict","DBC 已有新修订，请重新打开后再保存");const next={...definition,revision:previous.revision+1,updatedAt:this.now()};this.definitionsMap.set(next.id,next);await this.storage.put(`definition/${next.id}`,next);this.emit("definition.saved",next);return success(next);},
  apply:async(_scope,definitionId)=>{await this.ready;const d=this.definitionsMap.get(definitionId);return d?success(d):failure("not-found","DBC 定义不存在");},
  decode:(_scope,definitionId,frame)=>{const d=this.definitionsMap.get(definitionId);if(!d)return failure("not-found","DBC 定义不存在");const message=d.messages.find(x=>x.canId===frame.canId&&x.extended===frame.extended);if(!message)return failure("missing-reference","该帧没有匹配的 DBC 报文");return decodeDbcMessage(message,frame);}
 };
 }
 private motorTimer:VirtualTimerHandle|undefined;
 private catchUpMotor:(()=>void)|undefined;
 private pulseOwner:Id|undefined;
 private stopMotor(){
  if(this.motorTimer!==undefined)this.clock.clearInterval(this.motorTimer);
  this.motorTimer=undefined;this.catchUpMotor=undefined;
 }
 private emitMotor(mask:number,tick:number,origin:number){
  if(this.stopped||this.connectionState.state!=="connected")return;
  this.remember({id:this.makeId("frame"),at:origin+tick*motorPeriod,channel:"CAN1",direction:"rx",canId:0x321,extended:false,dlc:8,data:currentBytes(mask,tick,this.part)});
 }
 private startMotor(mask:number){
  this.stopMotor();
  if(this.connectionState.state!=="connected")return;
  const origin=this.now();
  this.emitMotor(mask,0,origin);
  if(!(mask&3))return;
  let tick=0;
  const advance=()=>{
   const due=Math.min(motorDuration,this.now()-origin);
   while((tick+1)*motorPeriod<=due)this.emitMotor(mask,++tick,origin);
   if(tick*motorPeriod>=motorDuration){
    this.stopMotor();
    if(mask>3)return;
    for(const [captureId,c] of this.captureMap){
     if(c.state!=="capturing"||c.startedAt>origin||c.triggerAt!==undefined||!this.captureBindings.get(captureId)?.every(v=>
       v.binding.channel==="CAN1"&&v.message.canId===0x321&&!v.message.extended))continue;
     this.captureMap.set(captureId,{...c,keyMask:mask,triggerAt:origin});
    }
   }
  };
  this.catchUpMotor=advance;this.motorTimer=this.clock.setInterval(advance,motorPeriod);
 }
 private setBenchKey(mask:number){
  this.benchState={...this.benchState,keys:mask};
  const commandId=this.makeId("bench-command");
  this.emit("bench.changed",{commandId,operation:"key",state:this.benchState});
  for(const fn of this.benchListeners)fn(this.benchState);
  return success({commandId,state:this.benchState});
 }
 private benchPort():BenchPort{return{
  operate:async(_scope,operation,input)=>{const next={...this.benchState};if(operation==="key"){const mask=Number(input.mask);if(!Number.isInteger(mask)||mask<0||mask>0xfffff)return failure("invalid-input","KEY_SIM 掩码必须为 20 bit");if(this.pulseOwner)return failure("conflict","同步采集正在使用按键，请先停止采集");
   const changed=this.benchState.keys!==mask;this.catchUpMotor?.();
   const result=this.setBenchKey(mask);
   if(changed)this.startMotor(mask);
   return result;}else if(operation==="ign"){next.ign=Boolean(input.enabled);}else if(operation==="fixture"){const index=Number(input.index);if(![0,1].includes(index))return failure("invalid-input","夹具编号必须为 1 或 2");const fixtures=[...(next.fixtures as boolean[])];fixtures[index]=Boolean(input.enabled);next.fixtures=fixtures;}else{const index=Number(input.index);if(!Number.isInteger(index)||index<0||index>5)return failure("invalid-input","LED 编号必须为 1 至 6");const leds=[...(next.leds as boolean[])];leds[index]=Boolean(input.enabled);next.leds=leds;}this.benchState=next;const commandId=this.makeId("bench-command");this.emit("bench.changed",{commandId,operation,state:next});for(const fn of this.benchListeners)fn(next);return success({commandId,state:next});},
  get:()=>this.benchState,subscribe:(_scope,fn)=>{this.benchListeners.add(fn);return()=>this.benchListeners.delete(fn)}
 };}
 private benchListeners=new Set<(state:Readonly<Record<string,unknown>>)=>void>();
 private diagnosticPort():DiagnosticPort{return{
  request:async(_scope,input)=>{if(!validFrame({channel:input.channel,canId:input.requestCanId,extended:false,data:input.bytes}))return failure("invalid-input","诊断请求 CAN ID 或字节不合法");if(this.connectionState.state!=="connected")return failure("not-connected","请先连接虚拟工位");const requestId=input.requestId??this.makeId("uds-request");const startedAt=this.now();const sid=input.bytes[0]??0;let response:Omit<DiagnosticResponse,"channel"|"requestCanId"|"responseCanId">;if(this.scenarioId==="diagnostic-timeout")response={requestId,state:"timeout",request:input.bytes,response:[],startedAt,endedAt:this.now()+input.timeoutMs,detail:"确定性超时场景：未收到响应"};else if(this.scenarioId==="diagnostic-partial")response={requestId,state:"partial",request:input.bytes,response:[(sid+0x40)&0xff],startedAt,endedAt:this.now()+8,detail:"确定性残缺响应场景"};else if(this.scenarioId==="diagnostic-nrc"){const nrc=Number(input.expectedNrc??0x31);response={requestId,state:"negative",request:input.bytes,response:[0x7f,sid,nrc],nrc,startedAt,endedAt:this.now()+8,detail:`ECU 返回否定响应 NRC 0x${nrc.toString(16).padStart(2,"0")}`};}else response={requestId,state:"positive",request:input.bytes,response:[(sid+0x40)&0xff,...input.bytes.slice(1)],startedAt,endedAt:this.now()+8,detail:"虚拟 ECU 返回肯定响应；功能判定仍需独立预期值"};const complete:DiagnosticResponse={...response,channel:input.channel,requestCanId:input.requestCanId,responseCanId:input.responseCanId};this.diagnosticsLog.unshift(complete);this.emit("diagnostic.completed",complete);return success(complete);},
  history:()=>[...this.diagnosticsLog]
 };}
 private flashListeners=new Set<(value:FlashSnapshot)=>void>();
 private notifyFlash(value:FlashSnapshot){this.flashMap.set(value.taskId,value);for(const fn of this.flashListeners)fn(value);this.emit("flash.changed",value);}
 private flashPort():FlashPort{return{
  prepare:async(_scope,input)=>{if(!input.fileName.trim()||!Number.isFinite(input.sizeBytes)||input.sizeBytes<=0||!input.target.trim())return failure("invalid-input","固件文件、大小和目标均为必填");const task:FlashSnapshot={taskId:this.makeId("flash"),state:"prepared",target:input.target,percent:0,stage:"待开始",detail:`虚拟固件 ${input.fileName}，${input.sizeBytes} bytes`,startedAt:this.now()};this.flashStops.set(task.taskId,{stopped:false});this.notifyFlash(task);return success(task);},
  start:async(_scope,taskId)=>{const task=this.flashMap.get(taskId);if(!task)return failure("not-found","烧录任务不存在");if(task.state!=="prepared")return failure("conflict","烧录任务不处于待开始状态");this.notifyFlash({...task,state:"accepted",stage:"准备中"});void this.runFlash(taskId);return success({commandId:this.makeId("flash-command"),state:"accepted"});},
  requestStop:async(_scope,taskId)=>{const task=this.flashMap.get(taskId),control=this.flashStops.get(taskId);if(!task||!control)return failure("not-found","烧录任务不存在");if(["completed","failed","stopped"].includes(task.state))return failure("conflict","烧录任务已经结束");control.stopped=true;const stopped={...task,state:"stop-requested" as const,stage:"正在停止",detail:"停止请求已受理"};this.notifyFlash(stopped);return success(stopped);},get:(_scope,taskId)=>this.flashMap.get(taskId),subscribe:(_scope,fn)=>{this.flashListeners.add(fn);return()=>this.flashListeners.delete(fn)}
 };}
 private async runFlash(taskId:Id){const initial=this.flashMap.get(taskId);if(!initial)return;const control=this.flashStops.get(taskId)!;for(const percent of [10,25,45,70,90,100]){await this.delay(40);if(control.stopped){this.notifyFlash({...initial,state:"stopped",percent:this.flashMap.get(taskId)?.percent??0,stage:"已停止",detail:"虚拟烧录已停止",endedAt:this.now()});return;}if(this.scenarioId==="flash-failure"&&percent>=70){this.notifyFlash({...initial,state:"failed",percent,stage:"校验",detail:"确定性故障注入：虚拟校验失败",endedAt:this.now()});return;}this.notifyFlash({...initial,state:"running",percent,stage:percent===100?"完成":"写入",detail:`虚拟写入进度 ${percent}%`});}this.notifyFlash({...initial,state:"completed",percent:100,stage:"完成",detail:"虚拟烧录流程完成",endedAt:this.now()});}
 private captureListeners=new Set<(sample:CaptureSample)=>void>();
 private capturePort(project?:DemoProject):CapturePort{return{
  press:async(_scope,captureId,mask,stop)=>{
   const capture=this.captureMap.get(captureId);
   if(!capture||capture.state!=="capturing"||this.pulseOwner||this.benchState.keys!==0)
    return failure("conflict","请先释放按键并开始新的采集");
   if(![1,2,3].includes(mask)||!capture.signalBindings?.every(b=>b.channel==="CAN1"))
    return failure("invalid-input","同步按键只支持虚拟 CAN1 的 K1、K2 或两键");
   if(this.connectionState.state!=="connected")return failure("not-connected","请连接虚拟工位");
   this.stopMotor();this.pulseOwner=captureId;
   const active={...capture,keyMask:mask,triggerAt:capture.startedAt};
   this.captureMap.set(captureId,active);
   this.setBenchKey(mask);
   try{
    // Timestamp the virtual ECU frames on its sample clock even if rendering is slow.
    for(let tick=0;tick*motorPeriod<=motorDuration;tick++){
     // Drain already due samples in order instead of queuing a new zero-delay
     // browser timer for each overdue point when rendering falls behind.
     const remaining=capture.startedAt+tick*motorPeriod-this.now();
     if(remaining>0)await this.delay(remaining);
     if(this.stopped||this.pulseOwner!==captureId||stop?.()||this.captureMap.get(captureId)?.state!=="capturing"){
      const current=this.captureMap.get(captureId);
      if(current?.state==="capturing"){
       this.captureMap.set(captureId,{...current,state:"interrupted",endedAt:this.now()});this.captureBindings.delete(captureId);
      }
      return failure("conflict","同步按键采集已中断");
     }
     this.emitMotor(mask,tick,capture.startedAt);
    }
    return success(this.captureMap.get(captureId)!);
   }finally{
    if(this.pulseOwner===captureId){this.pulseOwner=undefined;this.setBenchKey(0);}
   }
  },
  start:async(_scope,signalIds,source,signalNames,signalBindings,projectId)=>{await this.ready;if(this.connectionState.state!=="connected")return failure("not-connected","采集需要已连接虚拟工位");if(!signalIds.length||!source.trim()||new Set(signalIds).size!==signalIds.length)return failure("invalid-input","至少选择一个不重复的信号并指定数据来源");const names=signalNames??signalIds.map(signalId=>String(signalId));if(names.length!==signalIds.length||names.some(name=>!name.trim()))return failure("invalid-input","信号显示名称必须与采集信号一一对应且非空");if(!signalBindings||signalBindings.length!==signalIds.length)return failure("invalid-input","波形采集必须绑定已加载 DBC 中的信号");if(new Set(signalBindings.map(binding=>binding.signalId)).size!==signalIds.length||signalIds.some(signalId=>!signalBindings.some(binding=>binding.signalId===signalId)))return failure("invalid-input","DBC 信号绑定必须与采集信号一一对应且不重复");const frozen:{binding:CaptureSignalBinding;message:DbcDocument["messages"][number];signal:DbcDocument["messages"][number]["signals"][number]}[]=[];for(const binding of signalBindings){const definition=project?project.definitions.find(d=>d.id===binding.definitionId):(projectId&&this.projectMap.get(projectId)?.definitions.find(d=>d.id===binding.definitionId))??this.definitionsMap.get(binding.definitionId);if(!definition||definition.revision!==binding.definitionRevision)return failure("conflict",`请核对 ${binding.signalName} 使用的 DBC 修订 r${binding.definitionRevision}`);const message=definition.messages.find(value=>value.id===binding.messageId);const signal=message?.signals.find(value=>value.id===binding.signalId);if(!message||!signal||signal.name!==binding.signalName||signal.unit!==binding.unit)return failure("missing-reference",`DBC 信号绑定已失效：${binding.signalName}`);frozen.push({binding:structuredClone(binding),message:structuredClone(message),signal:structuredClone(signal)});}const record:CaptureRecord={id:this.makeId("capture"),startedAt:this.now(),state:"capturing",source,sampleCount:0,signalIds:[...signalIds],signalNames:[...names],signalBindings:frozen.map(value=>value.binding)};this.captureMap.set(record.id,record);this.captureSignals.set(record.id,[...signalIds]);this.captureBindings.set(record.id,frozen);this.captureData.set(record.id,[]);this.emit("capture.started",record);return success(record);},
  stop:async(_scope,captureId)=>{this.catchUpMotor?.();const current=this.captureMap.get(captureId);if(!current)return failure("not-found","采集不存在");if(current.state!=="capturing")return failure("conflict","采集已经结束");const samples=this.captureData.get(captureId)??[];const record:CaptureRecord={...current,state:this.pulseOwner===captureId?"interrupted":"complete",endedAt:Math.max(this.now(),...samples.map(sample=>sample.at)),sampleCount:samples.length};this.captureMap.set(captureId,record);this.captureBindings.delete(captureId);this.emit("capture.completed",record);return success(record);},list:()=>[...this.captureMap.values()].sort((a,b)=>b.startedAt-a.startedAt),
  exportJson:(_scope,captureId)=>{const capture=this.captureMap.get(captureId);if(!capture)return failure("not-found","原始采集不存在");if(capture.state==="capturing")return failure("conflict","必须先结束采集才能导出原始数据");const samples=this.captureData.get(captureId);const signalIds=this.captureSignals.get(captureId);if(!samples||!signalIds?.length)return failure("missing-reference","原始采集或信号索引不存在");const archive:CaptureArchive={schemaVersion:1,capture,samples,signalIds};return success(JSON.stringify(archive));},
  importJson:async(_scope,json,replaceId)=>{
   let value:unknown;try{value=JSON.parse(json)}catch{return failure("invalid-input","原始采集归档不是有效 JSON")};
   if(!value||typeof value!=="object")return failure("invalid-input","原始采集归档结构无效");
   const archive=value as Partial<CaptureArchive>,capture=archive.capture,samples=archive.samples,signalIds=archive.signalIds;
   if(archive.schemaVersion!==1||!capture||!Array.isArray(samples)||!Array.isArray(signalIds))return failure("invalid-input","仅支持结构完整的原始采集归档 v1");
   if(samples.length>250_000)return failure("invalid-input","原始采集归档超过 250000 个样本的安全上限");
   const bindings:unknown=capture.signalBindings;
   const safeBindings=Array.isArray(bindings)?bindings:undefined;
   const bindingSignalIds=safeBindings?.map(binding=>binding&&typeof binding==="object"?(binding as {signalId?:unknown}).signalId:undefined);
   const bindingSignalNames=safeBindings?.map(binding=>binding&&typeof binding==="object"?(binding as {signalName?:unknown}).signalName:undefined);
   const capturedSignalIds=Array.isArray(capture.signalIds)?capture.signalIds:safeBindings?bindingSignalIds!:signalIds;
   const capturedSignalNames=Array.isArray(capture.signalNames)?capture.signalNames:safeBindings?bindingSignalNames!:capturedSignalIds.map(String);
   if(!Number.isFinite(capture.startedAt)||typeof capture.source!=="string"||!capture.source.trim()||!(capture.state==="complete"||capture.state==="interrupted")||capture.sampleCount!==samples.length||signalIds.length===0||signalIds.length>128||new Set(signalIds).size!==signalIds.length||signalIds.some(signalId=>typeof signalId!=="string"||!signalId)||capturedSignalIds.length!==signalIds.length||capturedSignalIds.some((signalId,index)=>signalId!==signalIds[index])||capturedSignalNames.length!==signalIds.length||capturedSignalNames.some(name=>typeof name!=="string"||!name.trim()))return failure("invalid-input","原始采集元数据、状态或信号索引不一致");
   if(bindings!==undefined&&(!Array.isArray(bindings)||bindings.length!==signalIds.length||bindings.some((binding,index)=>!binding||binding.signalId!==signalIds[index]||typeof binding.signalName!=="string"||!binding.signalName.trim()||typeof binding.unit!=="string"||typeof binding.definitionId!=="string"||!binding.definitionId.trim()||!Number.isInteger(binding.definitionRevision)||binding.definitionRevision<1||typeof binding.messageId!=="string"||!binding.messageId.trim()||(binding.channel!=="CAN0"&&binding.channel!=="CAN1")||binding.signalName!==capturedSignalNames[index])))return failure("invalid-input","原始采集 DBC 绑定与信号元数据不一致");
   if(capture.endedAt!==undefined&&(!Number.isFinite(capture.endedAt)||capture.endedAt<capture.startedAt))return failure("invalid-input","原始采集结束时间无效");
   if(samples.some(sample=>!sample||!Number.isFinite(sample.at)||sample.at<capture.startedAt||(capture.endedAt!==undefined&&sample.at>capture.endedAt)||typeof sample.signalId!=="string"||!signalIds.includes(sample.signalId)||!Number.isFinite(sample.value)||typeof sample.unit!=="string"||(sample.sourceFrameSequence!==undefined&&(!Number.isSafeInteger(sample.sourceFrameSequence)||sample.sourceFrameSequence<1))))return failure("invalid-input","原始采集样本无效或引用了未声明的信号");
   const imported:CaptureRecord={...capture,id:this.makeId("capture-import"),source:`导入 · ${capture.source}`,sampleCount:samples.length,signalIds:[...signalIds],signalNames:[...capturedSignalNames]};
   this.captureMap.set(imported.id,imported);this.captureData.set(imported.id,samples.map(sample=>({...sample})));this.captureSignals.set(imported.id,[...signalIds]);this.emit("capture.imported",imported);return success(imported);
  },
  querySamples:(_scope,captureId,from,to,limit)=>[...(this.captureData.get(captureId)??[])].filter(s=>s.at>=from&&s.at<=to).slice(0,Math.max(0,Math.min(limit,10000))),subscribe:(_scope,fn)=>{this.captureListeners.add(fn);return()=>this.captureListeners.delete(fn)}
 };}
 private wavePort(project?:DemoProject):WavePort{return{
  saveReference:async(_scope,input)=>{const capture=this.captureMap.get(input.captureId);if(!capture)return failure("missing-reference","原始采集不存在");if(capture.state!=="complete")return failure("conflict","必须先完整结束采集再保存波形参考");if(!Number.isFinite(input.startAt)||!Number.isFinite(input.endAt)||input.endAt<=input.startAt||!Number.isFinite(input.alignmentOriginAt)||!Number.isFinite(input.timeToleranceMs)||input.timeToleranceMs<0||!Number.isFinite(input.allowedDelta)||input.allowedDelta<0||!input.signalTolerances||!hasCompleteSignalTolerances(input.signalIds,input.signalTolerances)||!input.signalIds.length||new Set(input.signalIds).size!==input.signalIds.length)return failure("invalid-input","参考区间、对齐、容差或信号无效");const signalBindings=capture.signalBindings?.filter(binding=>input.signalIds.includes(binding.signalId))??[];if(signalBindings.length!==input.signalIds.length)return failure("missing-reference","参考所选信号没有完整 DBC 修订绑定");const samples=(this.captureData.get(input.captureId)??[]).filter(sample=>input.signalIds.includes(sample.signalId)&&sample.at>=input.startAt&&sample.at<=input.endAt).map(sample=>({...sample})).sort((a,b)=>a.at-b.at||String(a.signalId).localeCompare(String(b.signalId)));if(!input.signalIds.every(signalId=>samples.some(sample=>sample.signalId===signalId)))return failure("missing-reference","选定区间缺少一个或多个信号样本");const value:WaveReference={...input,signalBindings,samples,id:this.makeId("wave-reference"),createdAt:this.now()};this.waveMap.set(value.id,value);await this.storage.put(`wave/${value.id}`,value);this.emit("wave.reference.saved",value);return success(value);},listReferences:(_scope,projectId)=>{
   const pinned=projectId?this.projectMap.get(projectId)?.waveReferences??[]:[];
   return [...pinned,...[...this.waveMap.values()].filter(r=>!pinned.some(p=>p.id===r.id))];
  },
  evaluate:(_scope,referenceId,captureId,targetTimeZeroMs=0,tolerances,projectId)=>{
   const saved=project?project.waveReferences.find(ref=>ref.id===referenceId):(projectId&&this.projectMap.get(projectId)?.waveReferences.find(r=>r.id===referenceId))??this.waveMap.get(referenceId);
   const reference=saved&&tolerances!==undefined?{...saved,signalTolerances:tolerances}:saved;
   const capture=this.captureMap.get(captureId),target=this.captureData.get(captureId);
   if(!reference||!capture||!target)return failure("missing-reference","参考或待比较采集不存在");
   if(capture.state!=="complete")return failure("conflict","请先完整结束目标采集再进行波形比较");
   if(!Number.isFinite(targetTimeZeroMs))return failure("invalid-input","目标波形时间零点必须是有限数值");
   if(!reference.signalBindings||!Array.isArray(reference.samples)||typeof reference.alignmentOriginAt!=="number"||typeof reference.timeToleranceMs!=="number"){
    const detail="该波形参考缺少原始样本、DBC 修订或显式时间对齐信息，不能形成比较判定";
    return success({verdict:"not-run",maxDelta:0,detail,signals:reference.signalIds.map(signalId=>({signalId,sampleCount:0,missingSampleCount:1,maxDelta:0,allowedDelta:reference.allowedDelta,verdict:"not-run",detail}))});
   }
   if(reference.signalTolerances!==undefined&&(!Array.isArray(reference.signalTolerances)||!hasCompleteSignalTolerances(reference.signalIds,reference.signalTolerances))){const detail="每信号允许差值缺少信号项、重复或包含无效数值，不能形成比较判定";return success({verdict:"not-run",maxDelta:0,detail,signals:reference.signalIds.map(signalId=>({signalId,sampleCount:0,missingSampleCount:1,maxDelta:0,allowedDelta:reference.signalTolerances?.find(value=>value.signalId===signalId)?.allowedDelta??reference.allowedDelta,verdict:"not-run",detail}))});}
   const comparisons:import("@autotest/contracts").WaveSignalComparison[]=[];
   for(const signalId of reference.signalIds){
    const expected=reference.samples.filter(sample=>sample.signalId===signalId&&sample.at>=reference.startAt&&sample.at<=reference.endAt);
    const referenceBinding=reference.signalBindings.find(binding=>binding.signalId===signalId);
    const targetBinding=capture.signalBindings?.find(binding=>binding.signalId===signalId);const configuredTolerance=reference.signalTolerances?.find(value=>value.signalId===signalId);const allowedDelta=reference.signalTolerances===undefined?reference.allowedDelta:configuredTolerance?.allowedDelta;if(typeof allowedDelta!=="number"||!Number.isFinite(allowedDelta)||allowedDelta<0){comparisons.push({signalId,sampleCount:0,missingSampleCount:Math.max(1,expected.length),maxDelta:0,allowedDelta:reference.allowedDelta,verdict:"not-run",detail:"此信号缺少有效的独立允许差值"});continue;}
    if(!referenceBinding||!targetBinding||referenceBinding.definitionId!==targetBinding.definitionId||referenceBinding.definitionRevision!==targetBinding.definitionRevision||referenceBinding.messageId!==targetBinding.messageId||referenceBinding.channel!==targetBinding.channel||referenceBinding.signalName!==targetBinding.signalName||referenceBinding.unit!==targetBinding.unit){
     comparisons.push({signalId,sampleCount:0,missingSampleCount:Math.max(1,expected.length),maxDelta:0,allowedDelta,verdict:"not-run",detail:"参考与目标采集的 DBC 定义修订、报文、通道或单位不一致"});
     continue;
    }
    const observed=target.filter(sample=>sample.signalId===signalId).map(sample=>({sample,relative:sample.at-capture.startedAt-targetTimeZeroMs})).sort((a,b)=>a.relative-b.relative);
    const used=new Set<number>(),deltas:number[]=[];
    const trace:[number,number,number][]=[];
    let peak=0,referencePeak=0,worstAtMs=0,largest=-1;
    let missingSampleCount=expected.length?0:1;
    for(const sample of expected){
     const relative=sample.at-reference.alignmentOriginAt;
     let nearest=-1,nearestDistance=Number.POSITIVE_INFINITY;
     for(let index=0;index<observed.length;index++){
      if(used.has(index))continue;
      const distance=Math.abs(observed[index]!.relative-relative);
      if(distance<nearestDistance){nearest=index;nearestDistance=distance;}
     }
     if(nearest<0||nearestDistance>reference.timeToleranceMs){missingSampleCount++;continue;}
     used.add(nearest);
     const measured=observed[nearest]!.sample.value,delta=Math.abs(sample.value-measured);
     deltas.push(delta);
     peak=Math.max(peak,Math.abs(measured));referencePeak=Math.max(referencePeak,Math.abs(sample.value));
     if(delta>largest){largest=delta;worstAtMs=relative;}
     if((deltas.length-1)%Math.ceil(expected.length/96)===0)trace.push([relative,sample.value,measured]);
    }
    const maxDelta=deltas.reduce((maximum,delta)=>Math.max(maximum,delta),0);
    comparisons.push({signalId,signalName:referenceBinding.signalName,unit:referenceBinding.unit,peak,referencePeak,worstAtMs,trace,sampleCount:deltas.length,missingSampleCount,maxDelta,allowedDelta,verdict:missingSampleCount>0?"not-run":maxDelta<=allowedDelta?"pass":"fail",detail:missingSampleCount>0?"参考样本未在显式时间容差内一对一配对":"固定相对时间下比较 "+deltas.length+" 个样本，允许差 "+allowedDelta});
   }
   const maxDelta=Math.max(0,...comparisons.map(value=>value.maxDelta));
   const missing=comparisons.reduce((sum,value)=>sum+value.missingSampleCount,0);
   const verdict:import("@autotest/contracts").TestVerdict=missing>0||comparisons.some(value=>value.verdict==="not-run")?"not-run":comparisons.some(value=>value.verdict==="fail")?"fail":"pass";
   return success({verdict,maxDelta,signals:comparisons,detail:"固定相对时间与 "+reference.timeToleranceMs+" ms 显式容差对齐；"+comparisons.reduce((sum,value)=>sum+value.sampleCount,0)+" 个样本已比较，"+missing+" 个参考样本缺失；"+comparisons.map(value=>value.signalId+" 允许差 "+value.allowedDelta).join("，")});
  }
 };}
 private projectPort():ProjectPort{return{
  list:async()=>{await this.ready;return success([...this.projectMap.values()])},
  create:async(_scope,name)=>{try{await this.ready}catch(error){return this.storageFailure(error,"读取工程列表")};const clean=name.trim();if(!clean)return failure("invalid-input","工程名称不能为空");if([...this.projectMap.values()].some(p=>p.name===clean))return failure("conflict","同名工程已经存在");const now=this.now();const project:DemoProject={schemaVersion:1,projectId:this.makeId("project"),name:clean,matchMarkers:[clean],cases:[],createdAt:now,updatedAt:now,definitions:[],waveReferences:[]};const persisted=await this.persist(`project/${project.projectId}`,project);if(!persisted.ok)return failure(persisted.error.code,persisted.error.message,persisted.error.retryable);this.projectMap.set(project.projectId,project);this.emit("project.saved",project);return success(project)},
  save:async(_scope,p)=>{try{await this.ready}catch(error){return this.storageFailure(error,"读取工程列表")};if(!this.projectMap.has(p.projectId))return failure("not-found","工程身份不存在");const saved={...p,updatedAt:Math.max(this.now(),(this.projectMap.get(p.projectId)?.updatedAt??0)+1)};const persisted=await this.persist(`project/${saved.projectId}`,saved);if(!persisted.ok)return failure(persisted.error.code,persisted.error.message,persisted.error.retryable);this.projectMap.set(saved.projectId,saved);this.registerProjectReferences(saved);this.emit("project.saved",saved);return success(saved)},
  clone:async(_scope,projectId,name)=>{await this.ready;const p=this.projectMap.get(projectId),clean=name.trim();if(!p)return failure("not-found","工程不存在");if(!clean)return failure("invalid-input","副本名称不能为空");
   const subroutineIds=new Map((p.subroutines??[]).map(item=>[item.id,this.makeId("subroutine")]));
   const cloneSteps=(steps:readonly TestStep[])=>copyTestSteps(steps,kind=>this.makeId(kind),subroutineIds);
    const clone:DemoProject={...p,projectId:this.makeId("project"),name:clean,cases:p.cases.map(c=>({...c,id:this.makeId("case"),steps:cloneSteps(c.steps)})),...(p.subroutines?{subroutines:p.subroutines.map(item=>({...item,id:subroutineIds.get(item.id)!,steps:cloneSteps(item.steps)}))}:{}),createdAt:this.now(),updatedAt:this.now()};const persisted=await this.persist(`project/${clone.projectId}`,clone);if(!persisted.ok)return failure(persisted.error.code,persisted.error.message,persisted.error.retryable);this.projectMap.set(clone.projectId,clone);this.registerProjectReferences(clone);this.emit("project.cloned",{sourceProjectId:p.projectId,projectId:clone.projectId});return success(clone)},
   importJson:async(_scope,json,replaceId)=>{try{await this.ready}catch(error){return this.storageFailure(error,"读取工程列表")};let candidate:unknown;try{candidate=JSON.parse(json)}catch{return failure("invalid-input","工程交换件不是有效 JSON")};if(!validateProjectExchange(candidate)){const first=validateProjectExchange.errors?.[0];return failure("invalid-input",`工程交换件结构不符合 v1 Schema：${first?.instancePath||"/"} ${first?.message??"结构错误"}`)}const p=candidate as unknown as DemoProject;if(this.isProducing())return failure("conflict","正在运行，不能更换工程");
   const previous=this.projectMap.get(p.projectId);
   if(previous&&(replaceId!==p.projectId||this.scope.app!=="production"))return failure("conflict","同一工程已存在，请确认版本");
   if(previous&&p.updatedAt<=previous.updatedAt)return failure("conflict","该版本已经导入或早于当前版本");
   if(previous&&inspectProgram(p).errors.length)return failure("invalid-input",inspectProgram(p).errors[0]!);
   const persisted=await this.persist(`project/${p.projectId}`,p);if(!persisted.ok)return failure(persisted.error.code,persisted.error.message,persisted.error.retryable);this.projectMap.set(p.projectId,p);this.registerProjectReferences(p);if(previous&&this.prod.projectId===p.projectId){this.prod={...defaultSnapshot(),statusText:"工程版本已更新，请重新扫码"};this.notifyProduction()}
   this.emit("project.imported",p);return success(p)},
  exportJson:async(_scope,projectId)=>{await this.ready;const p=this.projectMap.get(projectId);return p?success(JSON.stringify(p,null,2)):failure("not-found","工程不存在")},
   get:async(_scope,projectId)=>{await this.ready;const p=this.projectMap.get(projectId);return p?success(p):failure("not-found","工程不存在")},
   validateReferences:async(_scope,projectId)=>{await this.ready;const p=this.projectMap.get(projectId);if(!p)return failure("not-found","工程不存在");const issues:import("@autotest/contracts").ReferenceIssue[]=[];for(const d of p.definitions)if(!this.definitionsMap.has(d.id))issues.push({kind:"definition",referenceId:d.id,ownerId:p.projectId,message:`DBC ${d.name} 不在当前实例中`});for(const w of p.waveReferences){if(!this.waveMap.has(w.id))issues.push({kind:"wave",referenceId:w.id,ownerId:p.projectId,message:`波形参考 ${w.name} 不在当前实例中`});else if(!w.signalBindings||!w.samples||typeof w.alignmentOriginAt!=="number"||typeof w.timeToleranceMs!=="number")issues.push({kind:"wave",referenceId:w.id,ownerId:p.projectId,message:`波形参考 ${w.name} 保留了旧版 v1 数据，缺少比较所需的 DBC 修订、原始样本或对齐信息`});else if(w.signalTolerances!==undefined&&!hasCompleteSignalTolerances(w.signalIds,w.signalTolerances))issues.push({kind:"wave",referenceId:w.id,ownerId:p.projectId,message:`波形参考 ${w.name} 的每信号允许差值不完整或无效`});}const walk=(steps:readonly TestStep[])=>{for(const s of steps){const definitionId=s.input.definitionId;if(typeof definitionId==="string"&&!this.definitionsMap.has(id(definitionId)))issues.push({kind:"definition",referenceId:id(definitionId),ownerId:s.id,message:`步骤 ${s.name} 的 DBC 引用失效`});const referenceId=s.input.referenceId;if(typeof referenceId==="string"&&!this.waveMap.has(id(referenceId)))issues.push({kind:"wave",referenceId:id(referenceId),ownerId:s.id,message:`步骤 ${s.name} 的波形参考失效`});if(s.children)walk(s.children);}};for(const c of p.cases)walk(c.steps);return success(issues)}
 };}
 private recordPort():RecordPort{return{
  list:async()=>{try{await this.ready;return success([...this.recordMap.values()].sort((a,b)=>b.startedAt-a.startedAt))}catch(error){return this.storageFailure(error,"读取检测记录")}},
  get:async(_scope,recordId)=>{try{await this.ready;const r=this.recordMap.get(recordId);return r?success(r):failure("not-found","记录不存在")}catch(error){return this.storageFailure(error,"读取检测记录")}},
  addNote:async(_scope,recordId,note)=>{try{await this.ready}catch(error){return this.storageFailure(error,"读取检测记录")};const r=this.recordMap.get(recordId);if(!r)return failure("not-found","记录不存在");if(r.lifecycleState==="running")return failure("conflict","运行中的记录尚未形成最终结论，结束后再添加备注");const updated={...r,notes:[...(r.notes??[]),note]};const persisted=await this.persist(`record/${recordId}`,updated);if(!persisted.ok)return failure(persisted.error.code,persisted.error.message,persisted.error.retryable);this.recordMap.set(recordId,updated);this.emit("record.updated",updated);return success(updated)},
  delete:async(_scope,recordId)=>{try{await this.ready}catch(error){return this.storageFailure(error,"读取检测记录")};const record=this.recordMap.get(recordId);if(!record)return failure("not-found","记录不存在");if(record.lifecycleState==="running")return failure("conflict","运行中的记录不能删除，请先结束该运行");try{await this.storage.delete(`record/${recordId}`);this.recordMap.delete(recordId);this.emit("record.deleted",{recordId});return success(undefined)}catch(error){return this.storageFailure(error,"删除检测记录")}},
  export:async(_scope,recordId)=>{try{await this.ready;const r=this.recordMap.get(recordId);return r?success(JSON.stringify(r,null,2)):failure("not-found","记录不存在")}catch(error){return this.storageFailure(error,"导出检测记录")}}
 };}
 private async beginRun(projectId:Id,caseId:Id,debugMode:boolean,frozen?:DemoProject){
  await this.ready;
  if(!frozen&&this.isProducing())return failure("conflict","请先结束整程运行");
  const p=frozen??this.projectMap.get(projectId),c=p?.cases.find(x=>x.id===caseId);
  if(!p||!c)return failure("missing-reference","工程或用例引用不存在");if(!c.steps.length)return failure("invalid-input","用例没有可执行步骤");
  const runId=this.makeId("run"),commandId=this.makeId("command");const run:TestRunSnapshot={runId,projectId,caseId,state:"accepted",paused:debugMode,verdict:"not-run",steps:flatten(c.steps).map(x=>({stepId:x.step.id,path:x.path,state:"prepared",verdict:"not-run",startedAt:this.now(),reason:"等待执行"})),inputRevision:p.updatedAt,startedAt:this.now(),detail:debugMode?"调试运行已建立输入快照，等待单步或运行到操作":"运行使用已冻结的工程与步骤快照"};
  const recordId=this.makeId("record"),requested=this.emit("test.run.start.requested",{runId,projectId,caseId,inputRevision:p.updatedAt});const record:RecordEntry={id:recordId,runId,app:this.scope.app,projectId,...(frozen&&this.prodRecordId?{parentRecordId:this.prodRecordId}:{}),caseName:c.name,startedAt:run.startedAt,lifecycleState:"running",verdict:"not-run",reason:run.detail,evidence:[requested],sourceSnapshot:captureSourceSnapshot(p,run.startedAt,c)};const persisted=await this.saveRecord(record,"record.added");if(!persisted.ok){this.emit("test.run.start.rejected",{runId,error:persisted.error});return failure(persisted.error.code,persisted.error.message,persisted.error.retryable)}
  this.runRecordIds.set(runId,recordId);this.runRecordStartSequences.set(runId,requested.sequence);this.runStops.set(runId,{stopped:false,paused:debugMode,debugMode,permits:0,runToStepId:undefined,skipStepIds:new Set()});this.notifyTest(run);const task=this.executeCase(run,structuredClone({project:p,case:c}));this.runTasks.set(runId,task);void task.finally(()=>this.runTasks.delete(runId));return success({commandId,runId,state:"accepted" as const});
 }
 private async updateRunRecord(run:TestRunSnapshot,lifecycleState:NonNullable<RecordEntry["lifecycleState"]>,verdict:RecordEntry["verdict"],reason:string,endedAt?:number):Promise<Outcome<RecordEntry>>{const recordId=this.runRecordIds.get(run.runId),previous=recordId?this.recordMap.get(recordId):undefined;if(!recordId||!previous){this.runRecordFaults.add(run.runId);return failure("not-found","运行记录身份不存在")}const {endedAt:_oldEndedAt,...base}=previous;const startSequence=this.runRecordStartSequences.get(run.runId)??0;const record:RecordEntry={...base,lifecycleState,verdict,reason,evidence:this.eventHistory.filter(event=>event.sequence>=startSequence&&!event.kind.startsWith("record.")),...(endedAt===undefined?{}:{endedAt})};const persisted=await this.saveRecord(record);if(!persisted.ok){this.runRecordFaults.add(run.runId);this.emit("test.record.update.failed",{runId:run.runId,recordId,error:persisted.error});}return persisted;}
 private testPort():TestPort{return{
   run:async(_scope,projectId,caseId)=>this.beginRun(projectId,caseId,false),
   startDebug:async(_scope,projectId,caseId)=>this.beginRun(projectId,caseId,true),
  step:async(_scope,runId)=>{const run=this.runMap.get(runId),control=this.runStops.get(runId);if(!run||!control)return failure("not-found","运行不存在");if(!control.debugMode)return failure("unsupported","单步只用于调试运行");if(["completed","failed","stopped","unknown"].includes(run.state))return failure("conflict","终态运行不能单步");control.paused=true;control.permits++;const next={...run,paused:true,detail:"已允许执行下一步"};this.notifyTest(next);return success(next)},
  runTo:async(_scope,runId,stepId)=>{const run=this.runMap.get(runId),control=this.runStops.get(runId);if(!run||!control)return failure("not-found","运行不存在");if(!control.debugMode)return failure("unsupported","运行到只用于调试运行");if(!run.steps.some(x=>x.stepId===stepId))return failure("not-found","目标步骤不在当前运行快照中");if(run.steps.some(x=>x.stepId===stepId&&x.state!=="prepared"))return failure("conflict","目标步骤已经执行或跳过");control.runToStepId=stepId;control.paused=false;const next={...run,paused:false,detail:"正在运行到选定步骤"};this.emit("test.run-to.requested",{runId,stepId});this.notifyTest(next);return success(next)},
  skip:async(_scope,runId,stepId,reason)=>{const run=this.runMap.get(runId),control=this.runStops.get(runId);if(!run||!control)return failure("not-found","运行不存在");if(!control.debugMode)return failure("unsupported","跳过只用于调试运行");if(!reason.trim())return failure("invalid-input","跳过原因不能为空");if(!run.steps.some(s=>s.stepId===stepId&&s.state==="prepared"))return failure("conflict","目标步骤已经开始或执行");control.skipStepIds.add(stepId);this.emit("test.step.skip-requested",{runId,stepId,reason});const next={...run,detail:`已请求调试跳过：${reason}`};this.notifyTest(next);return success(next)},
  pause:async(_scope,runId)=>this.setRunPause(runId,true),
  resume:async(_scope,runId)=>this.setRunPause(runId,false),
  requestStop:async(_scope,runId,reason)=>{const run=this.runMap.get(runId);if(!run)return failure("not-found","运行不存在");const control=this.runStops.get(runId);if(!control)return failure("not-found","运行控制器不存在");if(["completed","failed","stopped","unknown"].includes(run.state))return failure("conflict","运行已经结束");control.stopped=true;control.stopReason=reason;control.paused=false;const next={...run,state:"stop-requested" as const,paused:false,detail:`已请求停止：${reason}`};this.notifyTest(next);return success(next)},
  get:(_scope,runId)=>this.runMap.get(runId),
  subscribe:(_scope,fn)=>{this.testListeners.add(fn);return()=>this.testListeners.delete(fn)}
 };}
 private setRunPause(runId:Id,pause:boolean):Outcome<TestRunSnapshot>{const run=this.runMap.get(runId),control=this.runStops.get(runId);if(!run||!control)return failure("not-found","运行不存在");if(["completed","failed","stopped","unknown"].includes(run.state))return failure("conflict","终态运行不能暂停或继续");control.paused=pause;const next={...run,state:"running" as const,paused:pause,detail:pause?"演示执行已暂停":"演示执行已继续"};this.notifyTest(next);return success(next);}
  private async executeCase(initial:TestRunSnapshot,snapshot:{project:DemoProject;case:DemoProject["cases"][number]}){
    const firstRxSequence=this.frameSequence+1;const control=this.runStops.get(initial.runId)!;const eventStart=this.sequence+1;let assertions=0;let protocolChecks=0;let hasFailure=false;let hasSkipped=false;const captureByStepId=new Map<Id,CaptureRecord>();let run:TestRunSnapshot={...initial,state:"running",variables:{}};this.notifyTest(run);
   const sleep=async(ms:number)=>{const end=this.now()+Math.max(0,Math.min(ms,60_000));while(this.now()<end){if(control.stopped)return false;while(control.paused&&!control.stopped)await this.delay(20);if(control.stopped)return false;await this.delay(Math.min(20,end-this.now()));}return !control.stopped;};
   const resolve=(value:unknown)=>typeof value==="string"&&value.startsWith("$")?run.variables?.[value.slice(1)]:value;
   const publish=(result:TestRunSnapshot["steps"][number])=>{const index=run.steps.findIndex(s=>s.stepId===result.stepId&&JSON.stringify(s.path??[])===JSON.stringify(result.path??[]));run={...run,steps:index<0?[...run.steps,result]:run.steps.map((s,i)=>i===index?result:s)};this.notifyTest(run)};
   const evidenceRange=(from:number):Pick<TestRunSnapshot["steps"][number],"eventSequenceFrom"|"eventSequenceTo">=>this.sequence>=from?{eventSequenceFrom:from,eventSequenceTo:this.sequence}:{};
    const executeSteps=async(steps:readonly TestStep[],path:readonly Id[]):Promise<boolean>=>{for(const step of steps){let permission:"execute"|"skip"|"stop";while(true){if(control.stopped){permission="stop";break;}if(control.skipStepIds.delete(step.id)){permission="skip";break;}if(!control.paused||control.permits>0){if(control.paused&&control.permits>0)control.permits--;permission="execute";break;}await this.delay(20);}if(permission==="stop")return false;const from=this.sequence+1,startedAt=this.now();let state:TestRunSnapshot["steps"][number]["state"]="completed",stepVerdict:TestRunSnapshot["verdict"]="not-run",actual:unknown,expected:unknown,reason="动作已完成，功能判定尚未产生";const childPath=[...path,step.id];if(permission==="skip"){hasSkipped=true;state="stopped";reason="该步骤仅在本次调试运行中跳过，正式测试内容未更改";publish({stepId:step.id,path:childPath,state,verdict:stepVerdict,startedAt,endedAt:this.now(),reason,...evidenceRange(from)});await this.updateRunRecord(run,"running","not-run",run.detail);continue;}
    if(step.kind==="can.periodic"){
     const frames=environmentFrames(step.input);
     const owned:PeriodicTask[]=[];
     const counts=new Map<Id,number>();
     const observe=this.can.subscribe(this.scope,f=>{
      if(f.direction==="tx"&&f.sourceTaskId)counts.set(f.sourceTaskId,1+(counts.get(f.sourceTaskId)??0));
     });
     try{
      if(!frames||!step.children?.length||step.branches?.length){
       state="failed";hasFailure=true;reason="检查环境报文和发送期间的步骤";
      }else{
       const conflict=frames.find(f=>[...this.tasks.values()].some(t=>frameKey(t.task.frame)===frameKey(f)));
       if(conflict){state="failed";hasFailure=true;reason=frameKey(conflict)+" 已在周期发送，请先停止重复报文"}
       else for(const {intervalMs,...input} of frames){
        if(control.stopped)break;
        const r=this.startFrame(input,intervalMs,undefined,run.runId);
        if(!r.ok){state="failed";hasFailure=true;reason=r.error.message;break}
        owned.push(r.value);
       }
       if(state!=="failed"&&!control.stopped){
        publish({stepId:step.id,path:childPath,state:"running",verdict:"not-run",startedAt,reason:"周期发送中 · "+owned.length+" 条"});
        if(control.runToStepId===step.id){control.runToStepId=undefined;control.paused=true}
        await executeSteps(step.children,childPath);
       }
      }
     }catch(error){
      state="failed";hasFailure=true;reason=error instanceof Error?error.message:"环境报文执行异常";
     }finally{
      observe();
      for(const task of owned)if(this.tasks.has(task.taskId))this.finishFrame(task.taskId);
      actual={periodic:owned.map(t=>({...t.frame,intervalMs:t.intervalMs,sent:counts.get(t.taskId)??0}))};
     }
     if(control.stopped){state="stopped";reason=control.stopReason??"运行已停止"}
     else if(state==="completed")reason=owned.length+" 条环境报文已停止";
     if(state!=="completed")reason+=" · 已清理本组 "+owned.length+" 条周期";
    }
    else if(step.kind==="can.send"){const input=step.input;const out=await this.can.sendOnce(this.scope,{channel:input.channel==="CAN0"?"CAN0":"CAN1",canId:Number(input.canId??0),extended:Boolean(input.extended),data:Array.isArray(input.data)?input.data.map(Number):[]});if(!out.ok){state="failed";hasFailure=true;reason=out.error.message}else{actual=out.value.response?.data;
     const bytes=input.expectedResponse;
     if(bytes!==undefined){
      expected=bytes;assertions++;
      const rx=out.value.response?.data;
      const ok=!!rx&&Array.isArray(bytes)&&bytes.length>0&&bytes.length===rx.length&&bytes.every((v,i)=>v===rx[i]);
      stepVerdict=ok?"pass":"fail";
      reason=ok?"本次响应与期望一致":!rx?"本次发送未收到响应":"响应数据与期望不一致";
      if(!ok){hasFailure=true;state="failed"}
     }else reason="CAN 发送/响应已记录；仍需显式判据"}}
    else if(step.kind==="can.wait"){const ok=await sleep(Number(step.input.milliseconds??50));if(!ok){state="stopped";reason="等待期间收到停止请求"}else{const frames=this.can.queryFrames(this.scope,Number(step.input.afterSequence??0),1000);actual=frames;reason=`观察窗口内读取 ${frames.length} 帧；未隐式选择旧数据`}}
    else if(step.kind==="bench.key"||step.kind==="bench.ign"){const operation=step.kind==="bench.key"?"key":"ign";const out=await this.bench.operate(this.scope,operation,step.input);if(!out.ok){state="failed";hasFailure=true;reason=out.error.message}else{actual=out.value.state;reason="已收到虚拟台架反馈";
     if(operation==="key"&&step.input.expectedKeys!==undefined){
      actual=out.value.state.keys;expected=step.input.expectedKeys;assertions++;
      stepVerdict=actual===expected?"pass":"fail";reason=actual===expected?"按键反馈匹配":"按键反馈与期望不一致";
      if(stepVerdict==="fail"){hasFailure=true;state="failed"}
     }}}
    else if(step.kind==="uds.request"){const input=step.input;const out=await this.diagnostics.request(this.scope,{channel:input.channel==="CAN0"?"CAN0":"CAN1",requestCanId:Number(input.requestCanId),responseCanId:Number(input.responseCanId),bytes:Array.isArray(input.bytes)?input.bytes.map(Number):[],timeoutMs:Number(input.timeoutMs??500),...(typeof input.expectedNrc==="number"?{expectedNrc:input.expectedNrc}:{})});if(!out.ok){state="failed";hasFailure=true;reason=out.error.message}else{actual=out.value;const expectedNrc=typeof input.expectedNrc==="number"?input.expectedNrc:undefined;const expectPositive=input.expectPositive===true;if(expectedNrc!==undefined||expectPositive){const matched=expectedNrc!==undefined?out.value.state==="negative"&&out.value.nrc===expectedNrc:out.value.state==="positive";protocolChecks++;stepVerdict=matched?"not-run":"fail";if(!matched){state="failed";hasFailure=true}reason=matched?"响应符合显式协议预期；功能判定仍需单独判据":"响应不符合显式协议预期"}else reason=`收到 ${out.value.state} 响应；没有显式协议预期，未判定功能`;}}
     else if(step.kind==="flash.run"){
      const input=step.input as Partial<FlashTestInput>;
      if(typeof input.fileName!=="string"||!input.fileName.trim()||typeof input.sizeBytes!=="number"||!Number.isFinite(input.sizeBytes)||input.sizeBytes<=0||typeof input.target!=="string"||!input.target.trim()||(input.channel!=="CAN0"&&input.channel!=="CAN1")){
       state="failed";hasFailure=true;reason="烧录步骤缺少有效固件文件、大小、目标或 CAN 通道参数";
      }else{
       const prepared=await this.flash.prepare(this.scope,{fileName:input.fileName,sizeBytes:input.sizeBytes,target:input.target,channel:input.channel});
       if(!prepared.ok){state="failed";hasFailure=true;reason=prepared.error.message;}
       else{
        const taskId=prepared.value.taskId,started=await this.flash.start(this.scope,taskId);
        if(!started.ok){state="failed";hasFailure=true;reason=started.error.message;actual=this.flash.get(this.scope,taskId);}
        else{
         let task=this.flash.get(this.scope,taskId),stopRequested=false;
         for(let attempt=0;attempt<100&&task&&!(["completed","failed","stopped"].includes(task.state));attempt++){
          if(control.stopped&&!stopRequested){await this.flash.requestStop(this.scope,taskId);stopRequested=true;}
          await this.delay(20);task=this.flash.get(this.scope,taskId);
         }
         task=this.flash.get(this.scope,taskId);actual=task;
         if(control.stopped||task?.state==="stopped"){state="stopped";reason=control.stopReason?`测试停止导致虚拟烧录停止：${control.stopReason}`:"测试停止导致虚拟烧录停止";}
         else if(task?.state==="completed")reason="虚拟烧录任务完成；测试功能仍需独立判据";
         else if(task?.state==="failed"){state="failed";hasFailure=true;reason=task.detail;}
         else{state="unknown";reason="烧录任务在等待期限内没有形成终态，结果未知";}
        }
       }
      }
     }
    else if(step.kind==="wave.capture"){const signalIds=Array.isArray(step.input.signalIds)?step.input.signalIds.map(x=>id(String(x))):[];const signalNames=Array.isArray(step.input.signalNames)?step.input.signalNames.map(String):undefined;const signalBindings=Array.isArray(step.input.signalBindings)?step.input.signalBindings.filter((value):value is CaptureSignalBinding=>!!value&&typeof value==="object"&&typeof (value as CaptureSignalBinding).signalId==="string"&&typeof (value as CaptureSignalBinding).definitionId==="string"&&typeof (value as CaptureSignalBinding).messageId==="string"&&((value as CaptureSignalBinding).channel==="CAN0"||(value as CaptureSignalBinding).channel==="CAN1")).map(value=>({...value,signalId:id(value.signalId),definitionId:id(value.definitionId),messageId:id(value.messageId)})):undefined;const started=await this.capturePort(snapshot.project).start(this.scope,signalIds,String(step.input.source??"TEST 波形步骤"),signalNames,signalBindings);if(!started.ok){state="failed";hasFailure=true;reason=started.error.message}else{const pulse=step.input.keyMask===undefined?undefined:await this.captures.press(this.scope,started.value.id,Number(step.input.keyMask),()=>control.stopped);
      const ok=pulse?pulse.ok:await sleep(Number(step.input.durationMs??100));const stopped=await this.captures.stop(this.scope,started.value.id);actual=stopped.ok?stopped.value:started.value;captureByStepId.set(step.id,stopped.ok?stopped.value:started.value);if(!ok&&pulse&&!pulse.ok&&!control.stopped){state="unknown";reason=pulse.error.message}
      else if(!ok){state="stopped";reason="采集期间收到停止请求"}else reason=`采集完成，样本 ${stopped.ok?stopped.value.sampleCount:0}`}}
    else if(step.kind==="wave.compare"){
     const referenceId=id(String(step.input.referenceId??""));
     const captureStepId=typeof step.input.captureStepId==="string"?id(step.input.captureStepId):undefined;
     const captureId=typeof step.input.captureId==="string"?id(step.input.captureId):captureStepId?captureByStepId.get(captureStepId)?.id:undefined;
     if(!captureId){state="unknown";reason=captureStepId?"前面的采集没有完成，请检查采集步骤":"请先选择要比较的采集步骤";}
     else{
      const out=this.wavePort(snapshot.project).evaluate(this.scope,referenceId,captureId,Number(step.input.targetTimeZeroMs??0),
       step.input.tolerances as readonly import("@autotest/contracts").WaveSignalTolerance[]|undefined);
      if(!out.ok){state="unknown";reason=out.error.message;}
      else{
       actual=out.value;expected=step.input.expectedVerdict;
       if(out.value.verdict==="not-run"){
        state="unknown";stepVerdict="not-run";reason="波形未形成可判定证据："+(out.value.signals.find(s=>s.missingSampleCount)?.detail??out.value.detail);
       }else if(step.input.expectedVerdict!==undefined){
        assertions++;stepVerdict=out.value.verdict===step.input.expectedVerdict?"pass":"fail";
        if(stepVerdict==="fail"){state="failed";hasFailure=true;}
        const fault=out.value.signals.find(signal=>signal.verdict==="fail");
        reason=stepVerdict==="pass"?"波形对比结果符合显式预期":fault?
         (fault.signalName??"波形")+" 偏差 "+Number(fault.maxDelta.toFixed(4))+" "+(fault.unit??"")+"，允许 ±"+fault.allowedDelta+" "+(fault.unit??""):"波形对比结果不符合显式预期";
       }else reason="波形对比 "+out.value.verdict+"；未配置测试预期";
      }
     }
    }
    else if(step.kind==="variable.set"){const name=String(step.input.name??"").trim();if(!name){state="failed";hasFailure=true;reason="变量名称不能为空"}else{const value=resolve(step.input.value);run={...run,variables:{...run.variables,[name]:value}};actual=value;reason=`变量 ${name} 已写入本次运行作用域`}}
    else if(step.kind==="assert"&&step.input.definitionId!==undefined){
     const i=step.input;
     const def=snapshot.project.definitions.find(d=>d.id===i.definitionId&&d.revision===i.definitionRevision);
     const msg=def?.messages.find(m=>m.id===i.messageId),sig=msg?.signals.find(s=>s.id===i.signalId);
     let frame:CanFrame|undefined;
     if(msg)for(let n=this.frameBuffer.length-1;n>=this.frameHead;n--){
      const f=this.frameBuffer[n]!;
      if(f.sequence<firstRxSequence)break;
      if(f.direction==="rx"&&f.channel===i.channel&&f.canId===msg.canId&&f.extended===msg.extended){frame=f;break}
     }
     const decoded=msg&&frame&&decodeDbcMessage(msg,frame);
     actual=decoded?.ok&&sig?decoded.value[sig.name]:undefined;
     expected=i.expected;
     if(!sig||typeof actual!=="number"||!Number.isFinite(expected)){state="unknown";reason=sig?"本用例未收到可解码的 "+sig.name+"，请检查通道和发送步骤":"工程中缺少对应 DBC 信号或修订"}
     else{
      assertions++;
      stepVerdict=Math.abs(actual-Number(expected))<1e-9?"pass":"fail";
      reason=sig.name+" · "+String(i.channel)+" RX 0x"+msg!.canId.toString(16).toUpperCase()+" #"+frame!.sequence+" "+sig.unit;
      if(stepVerdict==="fail"){hasFailure=true;state="failed"}
     }
    }
    else if(step.kind==="assert"){actual=resolve(step.input.actual);expected=resolve(step.input.expected);if(actual===undefined||expected===undefined){state="unknown";reason="缺少实际值或期望值，结果未知"}else{assertions++;if(Object.is(actual,expected)){stepVerdict="pass";reason="实际值满足明确期望值"}else{stepVerdict="fail";state="failed";hasFailure=true;reason="实际值不满足明确期望值"}}}
    else if(step.kind==="if"){const actualValue=resolve(step.input.actual),expectedValue=resolve(step.input.expected);const condition=typeof step.input.condition==="boolean"?step.input.condition:actualValue!==undefined&&expectedValue!==undefined?Object.is(actualValue,expectedValue):undefined;if(condition===undefined){state="unknown";reason="IF 条件缺少可计算的实际值/期望值"}else{actual=condition;const named=step.branches?.find(b=>b.name.toLowerCase()===(condition?"then":"else"));const children=named?.children??(condition?step.children??[]:[]);reason=`条件为 ${condition?"真":"假"}，执行对应分支`;if(!await executeSteps(children,[...childPath,named?.id??id(condition?"then":"else")]))return false}}
    else if(step.kind==="switch"){const selector=resolve(step.input.selector);actual=selector;const branch=step.branches?.find(b=>Object.is(b.when,selector));if(!branch){state="unknown";reason="SWITCH 没有匹配 CASE"}else{reason=`执行 CASE ${branch.name}`;if(!await executeSteps(branch.children,[...childPath,branch.id]))return false}}
    else if(step.kind==="loop"){const count=Number(step.input.count);if(!Number.isInteger(count)||count<0||count>100){state="failed";hasFailure=true;reason="循环次数必须在 0 至 100 之间"}else{actual=count;for(let i=0;i<count;i++){if(!await executeSteps(step.children??[],[...childPath,id(`${step.id}-iteration-${i+1}`)]))return false}reason=`完成 ${count} 次循环`}}
    else if(step.kind==="call"){const subroutine=snapshot.project.subroutines?.find(x=>x.id===id(String(step.input.subroutineId??"")));if(!subroutine){state="unknown";reason="公共流程引用不存在"}else{reason=`调用并返回公共流程 ${subroutine.name}`;if(!await executeSteps(subroutine.steps,[...childPath,subroutine.id]))return false}}
    else{state="unknown";reason="未知步骤类型"}
    publish({stepId:step.id,path:childPath,state,verdict:stepVerdict,startedAt,endedAt:this.now(),...(actual!==undefined?{actual}:{}),...(expected!==undefined?{expected}:{}),reason,...evidenceRange(from)});run={...run,detail:reason};if(control.runToStepId===step.id){control.runToStepId=undefined;control.paused=true;run={...run,detail:`已运行到步骤：${step.name}`};}this.notifyTest(run);await this.updateRunRecord(run,"running","not-run",run.detail);if(!control.paused&&!await sleep(10))return false;
   }return true;};
    const completed=await executeSteps(snapshot.case.steps,[])&&!control.stopped;if(this.abandoned)return;const unresolved=run.steps.some(s=>s.state==="unknown");const recordPersistenceFailed=this.runRecordFaults.has(run.runId);const finalVerdict:TestRunSnapshot["verdict"]=recordPersistenceFailed?"not-run":!completed?"interrupted":hasFailure?"fail":assertions>0&&!unresolved&&!hasSkipped?"pass":"not-run";const finalReason=recordPersistenceFailed?"运行期间检测记录持久化失败，最终结论未知；已执行动作不自动重放。":finalVerdict==="fail"?"存在失败步骤":finalVerdict==="pass"?"明确判据满足":finalVerdict==="interrupted"?`运行被停止${control.stopReason?`：${control.stopReason}`:""}`:hasSkipped?"本次调试存在显式跳过，未形成完整通过结论":protocolChecks>0&&assertions===0&&!unresolved?"诊断协议预期已满足（"+protocolChecks+" 项），但缺少独立的功能判据":"存在未形成判定的步骤";run={...run,state:recordPersistenceFailed?"unknown":finalVerdict==="fail"?"failed":finalVerdict==="interrupted"?"stopped":"completed",verdict:finalVerdict,endedAt:this.now(),detail:finalReason};const archived=await this.updateRunRecord(run,recordPersistenceFailed?"unknown":"final",finalVerdict,finalReason,run.endedAt);if(!archived.ok){const previous=this.recordMap.get(this.runRecordIds.get(run.runId)??id("missing"));if(previous){const unknown={...previous,lifecycleState:"unknown" as const,endedAt:this.now(),verdict:"not-run" as const,reason:`运行已结束，但最终记录写入失败：${archived.error.message}；结论未知。`};this.recordMap.set(unknown.id,unknown);this.emit("record.updated",unknown)}run={...run,state:"unknown",verdict:"not-run",detail:`测试动作已结束，但最终记录无法持久化：${archived.error.message}；结论未知。`};this.emit("test.record.failed",{runId:run.runId,detail:run.detail})}this.runRecordIds.delete(run.runId);this.runRecordStartSequences.delete(run.runId);this.runRecordFaults.delete(run.runId);this.notifyTest(run);
  }
 private productionPort():ProductionPort{return{
  nextProduct:()=>{
   if(this.isProducing())return failure("conflict","检测进行中");
   this.prod=defaultSnapshot();this.prodRecordId=undefined;this.prodSourceSnapshot=undefined;
   this.notifyProduction();return success(this.prod);
  },
  configureStation:async(_scope,settings)=>{await this.ready;if(this.isProducing())return failure("conflict","检测中不能变更工位设置");const stationName=settings.stationName.trim();if(!stationName)return failure("invalid-input","工位名称不能为空");if(settings.mappings.some(x=>!x.marker.trim()))return failure("invalid-input","识别标记不能为空");this.productionSettings={stationName,mappings:settings.mappings.map(x=>({...x,marker:x.marker.trim()}))};if(this.prod.phase==="waiting-start"){this.prod={...defaultSnapshot(),statusText:"工位设置已变更，请重新扫码"};this.notifyProduction()}this.emit("production.station.configured",this.productionSettings);return success(this.productionSettings)},
  stationSettings:(_scope)=>structuredClone(this.productionSettings),
   scan:async(_scope,raw)=>{await this.ready;if(this.isProducing())return failure("conflict","当前产品检测中，不能重新扫码");const value=raw.trim();if(!value)return failure("invalid-input","请先输入完整扫码内容");this.prod={...defaultSnapshot(),rawScan:raw};this.prodSourceSnapshot=undefined;this.prodRecordId=undefined;const matchedIds=new Set(this.productionSettings.mappings.filter(m=>m.marker&&value.includes(m.marker)).map(m=>m.projectId));const matches=[...matchedIds].map(projectId=>this.projectMap.get(projectId)).filter((p):p is DemoProject=>Boolean(p));const missingMapping=matchedIds.size>matches.length;if(matches.length!==1||missingMapping){const statusText=missingMapping?"扫码映射指向不存在或未导入的工程":matches.length?"匹配到多个工程，需消除工位映射歧义":"没有匹配工程，请在工位设置中维护识别标记";this.prod={...this.prod,phase:"blocked",statusText,verdict:"not-run"};this.notifyProduction();this.emit("production.scan.blocked",{raw,matchCount:matches.length,missingMapping});return success(this.prod)}const p=matches[0]!;
   const issue=inspectProgram(p).errors[0];
   if(issue){
    this.prod={...this.prod,phase:"blocked",statusText:issue+"，请在工程调试中修正后重新导入"};
    this.notifyProduction();return success(this.prod);
   }
   this.prod={...this.prod,revision:p.updatedAt,phase:"waiting-start",rawScan:raw,productId:value,projectId:p.projectId,projectName:p.name,cases:[...p.cases].sort((a,b)=>a.order-b.order).map(c=>({id:c.id,name:c.name,verdict:"pending"})),statusText:"已匹配，等待操作员 START"};this.notifyProduction();this.emit("production.scan.matched",{raw,projectId:p.projectId});return success(this.prod)},
   pressStart:async()=>{await this.ready;return this.beginProgram()},
  requestStop:async(_scope,reason)=>{if(!["preparation","flash","testing","closing"].includes(this.prod.phase))return failure("conflict","当前没有可请求停止的运行");this.prodGeneration++;const testRunId=this.prodActiveTestRunId,flashTaskId=this.prodActiveFlashTaskId;this.prodActiveTestRunId=undefined;this.prodActiveFlashTaskId=undefined;if(testRunId)await this.tests.requestStop(this.scope,testRunId,reason);if(flashTaskId)await this.flash.requestStop(this.scope,flashTaskId);await this.releaseStation();this.prod={...this.prod,phase:"stopped",finishedAt:this.now(),verdict:"interrupted",statusText:`已停止：${reason}`};this.notifyProduction();this.emit("production.stop.requested",{reason,testRunId,flashTaskId});const archived=await this.writeProductionRecord("interrupted",this.prod.statusText);if(!archived.ok){this.prod={...this.prod,statusText:`已停止；检测记录归档失败：${archived.error.message}`};this.notifyProduction();return failure(archived.error.code,archived.error.message,archived.error.retryable)}return success({state:"stopped"})},
  get:()=>this.prod,subscribe:(_scope,fn)=>{this.productionListeners.add(fn);return()=>this.productionListeners.delete(fn)}
 };}
 private async releaseStation(){
  await this.bench.operate(this.scope,"key",{mask:0});
  await this.bench.operate(this.scope,"ign",{enabled:false});
  await this.bench.operate(this.scope,"fixture",{index:0,enabled:false});
 }
 private async beginProgram():ReturnType<ProductionPort["pressStart"]>{
  if(this.prod.phase!=="waiting-start"||!this.prod.projectId)return failure("conflict","当前状态不允许 START");const p=this.projectMap.get(this.prod.projectId);if(!p)return failure("missing-reference","已匹配工程不存在");if(this.prod.revision!==p.updatedAt)return failure("conflict","工程已更改，请重新匹配");
  const issue=inspectProgram(p).errors[0];if(issue)return failure("invalid-input",issue);
  const runId=this.makeId("production-run"),recordId=this.makeId("record"),startedAt=this.now(),generation=++this.prodGeneration;this.prodActiveTestRunId=undefined;this.prodActiveFlashTaskId=undefined;this.part=this.readPart();this.prodSourceSnapshot=captureSourceSnapshot(p,startedAt);this.prod={...this.prod,phase:"preparation",startedAt,statusText:"虚拟工位准备：连接、夹具与 IGN"};const record:RecordEntry={id:recordId,runId,app:this.scope.app,projectId:p.projectId,...(this.prod.productId?{productId:this.prod.productId}:{}),startedAt,lifecycleState:"running",verdict:"not-run",reason:"正在准备虚拟工位",notes:["虚拟样件 · "+this.part],evidence:[],sourceSnapshot:this.prodSourceSnapshot};const persisted=await this.saveRecord(record,"record.added");if(!persisted.ok){this.prod={...this.prod,phase:"blocked",finishedAt:this.now(),verdict:"not-run",statusText:`运行记录无法持久化，未开始检测：${persisted.error.message}`};this.notifyProduction();return failure(persisted.error.code,persisted.error.message,persisted.error.retryable)}this.prodRecordId=recordId;this.prodStartSequence=this.sequence+1;this.notifyProduction();this.emit("production.started",{runId,projectId:p.projectId});this.prodTask=this.runProduction(structuredClone(p),runId,generation);void this.prodTask.finally(()=>{this.prodTask=undefined});return success({runId,state:"accepted"})
 }
 private isProducing(){return ["preparation","flash","testing","closing"].includes(this.prod.phase)}
 private isCurrentProduction(generation:number){return !this.stopped&&this.prodGeneration===generation&&this.prod.phase!=="stopped";}
 private async waitForTest(runId:Id,generation:number):Promise<TestRunSnapshot|undefined>{const isFinal=(x:TestRunSnapshot)=>["completed","failed","stopped","unknown"].includes(x.state);const current=this.runMap.get(runId);if(current&&isFinal(current))return current;return new Promise(resolve=>{let finished=false;let timer:VirtualTimerHandle;let connectionOff:Unsubscribe=()=>{};const complete=(value:TestRunSnapshot|undefined)=>{if(finished)return;finished=true;off();connectionOff();this.clock.clearInterval(timer);resolve(value);};const off=this.tests.subscribe(this.scope,x=>{if(x.runId===runId&&isFinal(x))complete(x)});connectionOff=this.connection.subscribe(this.scope,state=>{if(state.state!=="connected")void this.tests.requestStop(this.scope,runId,state.message||"连接中断");});timer=this.clock.setInterval(()=>{if(!this.isCurrentProduction(generation)){complete(undefined);return;}const latest=this.runMap.get(runId);if(latest&&isFinal(latest))complete(latest);},20);});}
 private async runProduction(project:DemoProject,runId:Id,generation:number){const wait=(n:number)=>this.delay(n);const blocked=async(reason:string)=>{if(!this.isCurrentProduction(generation))return;await this.releaseStation();if(!this.isCurrentProduction(generation))return;this.prod={...this.prod,phase:"blocked",finishedAt:this.now(),verdict:"not-run",statusText:reason};this.notifyProduction();this.emit("production.blocked",{runId,reason});const archived=await this.writeProductionRecord("not-run",reason);if(!archived.ok){this.prod={...this.prod,statusText:`${reason}；检测记录归档失败：${archived.error.message}`};this.notifyProduction()}};
  await wait(50);if(!this.isCurrentProduction(generation))return;if(this.scenarioId==="preparation-hold"){this.prod={...this.prod,statusText:"确定性场景：准备阶段保持运行，等待停止或应用退出"};this.notifyProduction();while(this.isCurrentProduction(generation))await wait(20);return;}
  if(this.scenarioId==="preparation-timeout"){await blocked("确定性准备超时：未收到虚拟 ECU 确认");return;}
  if(this.connection.get(this.scope).state!=="connected"){const channels=await this.connection.enumerate(this.scope);if(!channels.ok||!channels.value[0]){await blocked("没有可用虚拟通道");return;}const connected=await this.connection.connect(this.scope,channels.value[0].id);if(!connected.ok){await blocked(connected.error.message);return;}}
  const fixture=await this.bench.operate(this.scope,"fixture",{index:0,enabled:true});const ign=await this.bench.operate(this.scope,"ign",{enabled:true});if(!fixture.ok||!ign.ok){await blocked("虚拟夹具或 IGN 准备失败");return;}
  const confirm=await this.can.sendOnce(this.scope,{channel:"CAN1",canId:0x7e0,extended:false,data:[0x3e,0x00]});if(!confirm.ok||!confirm.value.response){await blocked("虚拟 ECU 未返回准备确认");return;}this.prod={...this.prod,statusText:"收到虚拟 ECU 准备响应"};this.notifyProduction();this.emit("production.preparation.confirmed",{runId,response:confirm.value.response});
  if(project.preFlash){if(!this.isCurrentProduction(generation))return;this.prod={...this.prod,phase:"flash",flashPercent:0,statusText:`前置烧录：${project.preFlash.fileName}`};this.notifyProduction();const prepared=await this.flash.prepare(this.scope,{fileName:project.preFlash.fileName,sizeBytes:1,target:project.preFlash.target,channel:"CAN1"});if(!prepared.ok){await blocked(prepared.error.message);return;}const flashId=prepared.value.taskId;this.prodActiveFlashTaskId=flashId;const complete=new Promise<FlashSnapshot|undefined>(resolve=>{let done=false;let timer:VirtualTimerHandle;const finish=(x:FlashSnapshot|undefined)=>{if(done)return;done=true;off();this.clock.clearInterval(timer);resolve(x)};const off=this.flash.subscribe(this.scope,x=>{if(x.taskId===flashId&&["completed","failed","stopped"].includes(x.state))finish(x)});timer=this.clock.setInterval(()=>{if(!this.isCurrentProduction(generation))finish(undefined);else{const x=this.flash.get(this.scope,flashId);if(x&&["completed","failed","stopped"].includes(x.state))finish(x);else if(x)this.prod={...this.prod,flashPercent:x.percent,statusText:`前置烧录 ${x.stage} ${x.percent}%`};this.notifyProduction();}},20);});const started=await this.flash.start(this.scope,flashId);if(!started.ok){this.prodActiveFlashTaskId=undefined;await blocked(started.error.message);return;}const result=await complete;this.prodActiveFlashTaskId=undefined;if(!this.isCurrentProduction(generation))return;if(result){this.prod={...this.prod,flashPercent:result.percent};this.notifyProduction()}if(!result||result.state!=="completed"||project.preFlash.scenarioOutcome==="fail"){await this.releaseStation();if(!this.isCurrentProduction(generation))return;this.prod={...this.prod,phase:"blocked",flashPercent:result?.percent??this.prod.flashPercent,finishedAt:this.now(),verdict:"fail",statusText:project.preFlash.scenarioOutcome==="fail"?"指定虚拟场景：烧录失败":result?.detail??"烧录已停止或结果未知"};this.notifyProduction();const archived=await this.writeProductionRecord("fail",this.prod.statusText);if(!archived.ok){this.prod={...this.prod,statusText:`${this.prod.statusText}；检测记录归档失败：${archived.error.message}`};this.notifyProduction()}return;}}
  if(!this.isCurrentProduction(generation))return;this.prod={...this.prod,phase:"testing",statusText:"按工程顺序执行全部测试用例"};this.notifyProduction();let aggregate:ProductionSnapshot["verdict"]="pass";let interruptedReason:string|undefined;for(const c of [...project.cases].sort((a,b)=>a.order-b.order)){if(!this.isCurrentProduction(generation))return;this.prod={...this.prod,currentCaseId:c.id,statusText:`正在检测 ${c.name}`};this.notifyProduction();const accepted=await this.beginRun(project.projectId,c.id,false,project);if(!accepted.ok){aggregate="fail";this.prod={...this.prod,cases:this.prod.cases.map(x=>x.id===c.id?{...x,verdict:"fail",detail:accepted.error.message}:x)};this.notifyProduction();continue;}if(!this.isCurrentProduction(generation)){await this.tests.requestStop(this.scope,accepted.value.runId,"整程已停止");return}
  this.prodActiveTestRunId=accepted.value.runId;const result=await this.waitForTest(accepted.value.runId,generation);this.prodActiveTestRunId=undefined;if(!result)return;const verdict=result.verdict;this.prod={...this.prod,cases:this.prod.cases.map(x=>x.id===c.id?{...x,verdict,detail:result.steps.find(s=>s.verdict==="fail"||s.state==="unknown")?.reason??result.detail,steps:result.steps}:x),statusText:`${c.name}：${verdict}`};if(verdict==="fail")aggregate="fail";else if(verdict==="interrupted"){aggregate="interrupted";interruptedReason=result.detail;this.notifyProduction();this.emit("production.case.completed",{runId,caseId:c.id,testRunId:result.runId,verdict});break;}else if(verdict==="not-run"&&aggregate==="pass")aggregate="not-run";this.notifyProduction();this.emit("production.case.completed",{runId,caseId:c.id,testRunId:result.runId,verdict});}
  if(!this.isCurrentProduction(generation))return;this.prod={...this.prod,phase:"closing",statusText:"虚拟工位收尾中"};this.notifyProduction();await this.releaseStation();await wait(50);if(!this.isCurrentProduction(generation))return;const finalStatus=aggregate==="pass"?"全部显式判据满足":aggregate==="fail"?"存在失败记录":aggregate==="interrupted"?`检测中断${interruptedReason?`：${interruptedReason}`:""}`:"存在未形成判定的用例";const archived=await this.writeProductionRecord(aggregate,finalStatus);if(!archived.ok){this.prod={...this.prod,phase:"blocked",finishedAt:this.now(),verdict:"not-run",statusText:`检测步骤结束，但结果记录未能保存：${archived.error.message}`};this.notifyProduction();this.emit("production.archive.failed",{runId,error:archived.error});return}this.prod={...this.prod,phase:"finished",finishedAt:this.now(),verdict:aggregate,statusText:finalStatus};this.notifyProduction();this.emit("production.completed",{runId,verdict:aggregate});}
 private async writeProductionRecord(verdict:RecordEntry["verdict"],reason:string):Promise<Outcome<RecordEntry>>{const previous=this.prodRecordId?this.recordMap.get(this.prodRecordId):undefined;const record:RecordEntry={...(previous??{id:this.prodRecordId??this.makeId("record"),app:this.scope.app}),...(this.prod.projectId?{projectId:this.prod.projectId}:{}),...(this.prod.productId?{productId:this.prod.productId}:{}),caseResults:structuredClone(this.prod.cases),startedAt:this.prod.startedAt??this.now(),endedAt:this.now(),lifecycleState:"final",verdict,reason,evidence:this.eventHistory.filter(e=>e.sequence>=this.prodStartSequence&&!e.kind.startsWith("record.")),...(this.prodSourceSnapshot?{sourceSnapshot:this.prodSourceSnapshot}:{})};const archived=await this.saveRecord(record,previous?"record.updated":"record.added");if(!archived.ok){const unknown:RecordEntry={...record,lifecycleState:"unknown",verdict:"not-run",reason:`检测执行已结束，但记录归档失败：${archived.error.message}；结论未知。`};this.recordMap.set(unknown.id,unknown);this.emit("record.updated",unknown);return failure(archived.error.code,archived.error.message,archived.error.retryable)}return archived;}
 shutdown(){if(this.shutdownTask)return this.shutdownTask;this.shutdownTask=this.shutdownCore();return this.shutdownTask;}
 private async shutdownCore(){await this.ready;if(this.stopped)return;const productionRunId=this.prodActiveTestRunId;const activePhase=["preparation","flash","testing","closing"].includes(this.prod.phase);if(activePhase)await this.production.requestStop(this.scope,"应用正常退出");for(const [runId,run]of this.runMap){if(!["completed","failed","stopped","unknown"].includes(run.state)&&runId!==productionRunId)await this.tests.requestStop(this.scope,runId,"应用正常退出");}await Promise.allSettled([...this.runTasks.values()]);if(this.prodTask)await Promise.allSettled([this.prodTask]);this.shutdownTask=undefined;this.dispose();}
 dispose(){this.stopMotor();if(this.stopped||this.shutdownTask)return;this.abandoned=true;this.stopped=true;for(const control of this.runStops.values()){control.stopped=true;control.stopReason="runtime-disposed";}if(this.connectionLossTimer!==undefined){this.clock.clearTimeout(this.connectionLossTimer);this.connectionLossTimer=undefined;}for(const t of this.tasks.values())this.clock.clearInterval(t.timer);this.tasks.clear();this.frameListeners.clear();this.connectionListeners.clear();this.productionListeners.clear();this.testListeners.clear();this.eventListeners.clear();}
}
export function createVirtualRuntime(options:RuntimeOptions):VirtualRuntime{return new Runtime(options)}
export { createStore as createVirtualStore,type KeyValueStore } from "./storage.js";
export { ManualClock,createWallClock,type VirtualClock,type VirtualTimerHandle } from "./clock.js";
export {type ProjectFile,browserSender,browserReceiver,browserExchange} from "./handoff.js";
