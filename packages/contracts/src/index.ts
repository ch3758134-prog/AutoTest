export type Id = string & { readonly __id: unique symbol };
export const id = (value:string):Id => value as Id;
export type AppKind = "engineering"|"production"|"module-lab";
export interface Scope { readonly app:AppKind; readonly instanceId:Id; readonly sessionId:Id; }
export type ErrorCode = "not-connected"|"invalid-input"|"missing-reference"|"conflict"|"timeout"|"cancelled"|"unknown"|"not-found"|"unsupported"|"storage";
export interface ServiceError { code:ErrorCode; message:string; retryable:boolean; detail?:Readonly<Record<string,unknown>>; }
export type Outcome<T> = {ok:true;value:T}|{ok:false;error:ServiceError};
export const success=<T>(value:T):Outcome<T>=>({ok:true,value});
export const failure=(code:ErrorCode,message:string,retryable=false):Outcome<never>=>({ok:false,error:{code,message,retryable}});
export type TaskState="prepared"|"accepted"|"running"|"stop-requested"|"completed"|"failed"|"stopped"|"unknown";
export type TestVerdict="pass"|"fail"|"not-run"|"interrupted";
export interface EventEnvelope<T>{sessionId:Id;sourceId:Id;sequence:number;timestamp:number;kind:string;payload:T}
export type Unsubscribe=()=>void;
export interface EventPort{query(scope:Scope,afterSequence:number,limit:number):readonly EventEnvelope<unknown>[];latestSequence(scope:Scope):number;subscribe<T>(scope:Scope,kinds:readonly string[]|undefined,listener:(event:EventEnvelope<T>)=>void):Unsubscribe}
export interface VirtualChannel{id:Id;name:string;can0Kbit:number;can1Kbit:number}
export interface ConnectionSnapshot{state:"disconnected"|"connecting"|"connected"|"lost";channel?:VirtualChannel;message:string;changedAt:number}
export interface ConnectionPort{
 enumerate(scope:Scope):Promise<Outcome<readonly VirtualChannel[]>>;
 connect(scope:Scope,channelId:Id):Promise<Outcome<ConnectionSnapshot>>;
 disconnect(scope:Scope):Promise<Outcome<ConnectionSnapshot>>;
 get(scope:Scope):ConnectionSnapshot;
 subscribe(scope:Scope,listener:(value:ConnectionSnapshot)=>void):Unsubscribe;
}
export interface CanFrame{id:Id;sequence:number;at:number;channel:"CAN0"|"CAN1";direction:"tx"|"rx";canId:number;extended:boolean;dlc:number;data:readonly number[];sourceTaskId?:Id}
export interface SendFrameInput{channel:"CAN0"|"CAN1";canId:number;extended:boolean;data:readonly number[]}
export interface PeriodicTask{taskId:Id;ownerRunId?:Id;sourceDraftId?:string;frame:SendFrameInput;intervalMs:number;state:TaskState;startedAt:number}
export interface CanPort{
 sendOnce(scope:Scope,frame:SendFrameInput):Promise<Outcome<{commandId:Id;tx:CanFrame;response?:CanFrame}>>;
 startPeriodic(scope:Scope,frame:SendFrameInput,intervalMs:number,sourceDraftId?:string):Promise<Outcome<PeriodicTask>>;
 stopPeriodic(scope:Scope,taskId:Id):Promise<Outcome<PeriodicTask>>;
 stopAll(scope:Scope):Promise<Outcome<readonly PeriodicTask[]>>;
 queryFrames(scope:Scope,afterSequence:number,limit:number):readonly CanFrame[];
 frameStats(scope:Scope):{retained:number;total:number;latestSequence:number};
 queryAggregates(scope:Scope,afterSequence?:number,throughSequence?:number):readonly {channel:CanFrame["channel"];direction:CanFrame["direction"];extended:boolean;canId:number;count:number;lastAt:number;lastData:readonly number[]}[];
 subscribe(scope:Scope,listener:(frame:CanFrame)=>void):Unsubscribe;
 periodicTasks(scope:Scope):readonly PeriodicTask[];
}
export interface DbcSignal{id:Id;name:string;startBit:number;length:number;byteOrder?:"little"|"big";factor:number;offset:number;minimum?:number;maximum?:number;unit:string;isSigned:boolean}
export interface DbcMessage{id:Id;name:string;canId:number;extended:boolean;dlc:number;cycleMs?:number;signals:readonly DbcSignal[]}
export interface DbcDocument{id:Id;name:string;messages:readonly DbcMessage[];revision:number;updatedAt:number;rawText?:string}
export interface DefinitionPort{list(scope:Scope):Promise<Outcome<readonly DbcDocument[]>>;load(scope:Scope,content:string,name:string):Promise<Outcome<DbcDocument>>;save(scope:Scope,definition:DbcDocument):Promise<Outcome<DbcDocument>>;apply(scope:Scope,definitionId:Id):Promise<Outcome<DbcDocument>>;decode(scope:Scope,definitionId:Id,frame:CanFrame):Outcome<Readonly<Record<string,number>>>}
export interface BenchPort{operate(scope:Scope,operation:"key"|"ign"|"fixture"|"led",input:Readonly<Record<string,unknown>>):Promise<Outcome<{commandId:Id;state:Readonly<Record<string,unknown>>}>>;get(scope:Scope):Readonly<Record<string,unknown>>;subscribe(scope:Scope,listener:(state:Readonly<Record<string,unknown>>)=>void):Unsubscribe}
export interface DiagnosticResponse{requestId:Id;channel:"CAN0"|"CAN1";requestCanId:number;responseCanId:number;state:"positive"|"negative"|"pending"|"partial"|"timeout"|"cancelled"|"unknown";request:readonly number[];response:readonly number[];nrc?:number;startedAt:number;endedAt?:number;detail:string}
export interface DiagnosticPort{request(scope:Scope,input:{requestId?:Id;channel:"CAN0"|"CAN1";requestCanId:number;responseCanId:number;bytes:readonly number[];timeoutMs:number;expectedNrc?:number}):Promise<Outcome<DiagnosticResponse>>;history(scope:Scope):readonly DiagnosticResponse[]}
export interface FlashSnapshot{taskId:Id;state:TaskState;target:string;percent:number;stage:string;detail:string;startedAt:number;endedAt?:number}
export interface FlashPort{prepare(scope:Scope,input:{fileName:string;sizeBytes:number;target:string;channel:"CAN0"|"CAN1"}):Promise<Outcome<FlashSnapshot>>;start(scope:Scope,taskId:Id):Promise<Outcome<{commandId:Id;state:TaskState}>>;requestStop(scope:Scope,taskId:Id):Promise<Outcome<FlashSnapshot>>;get(scope:Scope,taskId:Id):FlashSnapshot|undefined;subscribe(scope:Scope,listener:(value:FlashSnapshot)=>void):Unsubscribe}
export interface CaptureSignalBinding{signalId:Id;signalName:string;unit:string;definitionId:Id;definitionRevision:number;messageId:Id;channel:"CAN0"|"CAN1"}
export interface CaptureRecord{triggerAt?:number;keyMask?:number;id:Id;startedAt:number;endedAt?:number;state:"capturing"|"complete"|"interrupted";source:string;sampleCount:number;signalIds:readonly Id[];signalNames:readonly string[];signalBindings?:readonly CaptureSignalBinding[]}
export interface CaptureSample{sourceRawValue?:number;at:number;signalId:Id;value:number;unit:string;sourceFrameSequence?:number}
export interface CaptureArchive{schemaVersion:1;capture:CaptureRecord;signalIds:readonly Id[];samples:readonly CaptureSample[]}
export interface CapturePort{press(scope:Scope,captureId:Id,keyMask:number,stop?:()=>boolean):Promise<Outcome<CaptureRecord>>;start(scope:Scope,signalIds:readonly Id[],source:string,signalNames?:readonly string[],signalBindings?:readonly CaptureSignalBinding[],projectId?:Id):Promise<Outcome<CaptureRecord>>;stop(scope:Scope,captureId:Id):Promise<Outcome<CaptureRecord>>;list(scope:Scope):readonly CaptureRecord[];exportJson(scope:Scope,captureId:Id):Outcome<string>;importJson(scope:Scope,json:string,replaceId?:Id):Promise<Outcome<CaptureRecord>>;querySamples(scope:Scope,captureId:Id,from:number,to:number,limit:number):readonly CaptureSample[];subscribe(scope:Scope,listener:(sample:CaptureSample)=>void):Unsubscribe}
export interface WaveSignalTolerance{signalId:Id;allowedDelta:number}
export interface WaveSignalComparison{
 signalName?:string;unit?:string;peak?:number;referencePeak?:number;worstAtMs?:number;
 trace?:readonly (readonly [number,number,number])[];
 signalId:Id;sampleCount:number;missingSampleCount:number;maxDelta:number;allowedDelta:number;verdict:TestVerdict;detail:string}
export interface WaveReference{id:Id;name:string;captureId:Id;signalIds:readonly Id[];signalBindings?:readonly CaptureSignalBinding[];startAt:number;endAt:number;alignmentOriginAt?:number;timeToleranceMs?:number;allowedDelta:number;signalTolerances?:readonly WaveSignalTolerance[];samples?:readonly CaptureSample[];createdAt:number}
export interface SaveWaveReferenceInput{name:string;captureId:Id;signalIds:readonly Id[];startAt:number;endAt:number;alignmentOriginAt:number;timeToleranceMs:number;allowedDelta:number;signalTolerances:readonly WaveSignalTolerance[]}
export interface WavePort{saveReference(scope:Scope,input:SaveWaveReferenceInput):Promise<Outcome<WaveReference>>;listReferences(scope:Scope,projectId?:Id):readonly WaveReference[];evaluate(scope:Scope,referenceId:Id,captureId:Id,targetTimeZeroMs?:number,tolerances?:readonly WaveSignalTolerance[],projectId?:Id):Outcome<{verdict:TestVerdict;maxDelta:number;detail:string;signals:readonly WaveSignalComparison[]}>}
export type TestAction="can.periodic"|"can.send"|"can.wait"|"bench.key"|"bench.ign"|"uds.request"|"wave.capture"|"wave.compare"|"flash.run"|"variable.set"|"assert";
export interface FlashTestInput{fileName:string;sizeBytes:number;target:string;channel:"CAN0"|"CAN1"}
export interface TestBranch{id:Id;name:string;when?:unknown;children:readonly TestStep[]}
export interface TestStep{id:Id;kind:TestAction|"if"|"switch"|"loop"|"call";name:string;input:Readonly<Record<string,unknown>>;children?:readonly TestStep[];branches?:readonly TestBranch[]}
export interface ProjectCase{id:Id;name:string;order:number;steps:readonly TestStep[]}
export interface ProjectSubroutine{id:Id;name:string;steps:readonly TestStep[]}
export interface DemoProject{schemaVersion:1;projectId:Id;name:string;matchMarkers:readonly string[];cases:readonly ProjectCase[];createdAt:number;updatedAt:number;definitions:readonly DbcDocument[];waveReferences:readonly WaveReference[];subroutines?:readonly ProjectSubroutine[];preFlash?:{fileName:string;target:string;scenarioOutcome?:"success"|"fail"}}
export interface ReferenceIssue{kind:"definition"|"wave"|"step";referenceId:Id;ownerId:Id;message:string}
export interface ProjectPort{list(scope:Scope):Promise<Outcome<readonly DemoProject[]>>;create(scope:Scope,name:string):Promise<Outcome<DemoProject>>;save(scope:Scope,project:DemoProject):Promise<Outcome<DemoProject>>;clone(scope:Scope,projectId:Id,name:string):Promise<Outcome<DemoProject>>;importJson(scope:Scope,json:string,replaceId?:Id):Promise<Outcome<DemoProject>>;exportJson(scope:Scope,projectId:Id):Promise<Outcome<string>>;get(scope:Scope,projectId:Id):Promise<Outcome<DemoProject>>;validateReferences(scope:Scope,projectId:Id):Promise<Outcome<readonly ReferenceIssue[]>>}
export interface TestStepResult{stepId:Id;path?:readonly Id[];state:TaskState;verdict:TestVerdict;startedAt:number;endedAt?:number;actual?:unknown;expected?:unknown;reason:string;eventSequenceFrom?:number;eventSequenceTo?:number}
export interface TestRunSnapshot{runId:Id;projectId:Id;caseId:Id;state:TaskState;paused:boolean;verdict:TestVerdict;steps:readonly TestStepResult[];variables?:Readonly<Record<string,unknown>>;inputRevision:number;startedAt:number;endedAt?:number;detail:string}
export interface TestPort{run(scope:Scope,projectId:Id,caseId:Id):Promise<Outcome<{commandId:Id;runId:Id;state:TaskState}>>;startDebug(scope:Scope,projectId:Id,caseId:Id):Promise<Outcome<{commandId:Id;runId:Id;state:TaskState}>>;step(scope:Scope,runId:Id):Promise<Outcome<TestRunSnapshot>>;runTo(scope:Scope,runId:Id,stepId:Id):Promise<Outcome<TestRunSnapshot>>;skip(scope:Scope,runId:Id,stepId:Id,reason:string):Promise<Outcome<TestRunSnapshot>>;pause(scope:Scope,runId:Id):Promise<Outcome<TestRunSnapshot>>;resume(scope:Scope,runId:Id):Promise<Outcome<TestRunSnapshot>>;requestStop(scope:Scope,runId:Id,reason:string):Promise<Outcome<TestRunSnapshot>>;get(scope:Scope,runId:Id):TestRunSnapshot|undefined;subscribe(scope:Scope,listener:(value:TestRunSnapshot)=>void):Unsubscribe}
export type ProductionPhase="waiting-scan"|"matched"|"waiting-start"|"preparation"|"flash"|"testing"|"closing"|"finished"|"blocked"|"stopped";
export interface ProductionSnapshot{phase:ProductionPhase;rawScan:string;productId?:string;projectId?:Id;projectName?:string;cases:readonly {id:Id;name:string;verdict:TestVerdict|"pending";detail?:string;steps?:readonly TestStepResult[]}[];currentCaseId?:Id;flashPercent:number;statusText:string;startedAt?:number;finishedAt?:number;verdict:TestVerdict;revision?:number}
export interface ProductionStationMapping{id:Id;marker:string;projectId:Id}
export interface ProductionStationSettings{stationName:string;mappings:readonly ProductionStationMapping[]}
export interface ProductionPort{nextProduct(scope:Scope):Outcome<ProductionSnapshot>;configureStation(scope:Scope,settings:ProductionStationSettings):Promise<Outcome<ProductionStationSettings>>;stationSettings(scope:Scope):ProductionStationSettings;scan(scope:Scope,raw:string):Promise<Outcome<ProductionSnapshot>>;pressStart(scope:Scope):Promise<Outcome<{runId:Id;state:TaskState}>>;requestStop(scope:Scope,reason:string):Promise<Outcome<{state:TaskState}>>;get(scope:Scope):ProductionSnapshot;subscribe(scope:Scope,listener:(snapshot:ProductionSnapshot)=>void):Unsubscribe}
export interface RecordSourceSnapshot{projectId:Id;projectName:string;projectUpdatedAt:number;capturedAt:number;caseId?:Id;caseName?:string;cases:readonly ProjectCase[];definitions:readonly DbcDocument[];waveReferences:readonly WaveReference[];preFlash?:DemoProject["preFlash"]}
export type RecordLifecycleState="running"|"final"|"unknown";
export interface RecordEntry{id:Id;parentRecordId?:Id;runId?:Id;app:AppKind;projectId?:Id;caseName?:string;productId?:string;startedAt:number;endedAt?:number;lifecycleState?:RecordLifecycleState;verdict:TestVerdict;reason:string;evidence:readonly EventEnvelope<unknown>[];sourceSnapshot?:RecordSourceSnapshot;caseResults?:ProductionSnapshot["cases"];notes?:readonly string[]}
export interface RecordPort{list(scope:Scope):Promise<Outcome<readonly RecordEntry[]>>;get(scope:Scope,recordId:Id):Promise<Outcome<RecordEntry>>;addNote(scope:Scope,recordId:Id,note:string):Promise<Outcome<RecordEntry>>;delete(scope:Scope,recordId:Id):Promise<Outcome<void>>;export(scope:Scope,recordId:Id):Promise<Outcome<string>>}

export {inspectProgram} from "./readiness.js";
export interface ProgramPort{
 run(scope:Scope,projectId:Id):Promise<Outcome<{runId:Id;state:TaskState}>>;
 get:ProductionPort["get"];
 subscribe:ProductionPort["subscribe"];
 requestStop:ProductionPort["requestStop"];
}

/** Only links within the copied selection change. External references keep their identity. */
export function copyTestSteps(steps:readonly TestStep[],allocate:(kind:"step"|"branch")=>Id,
 subroutines:ReadonlyMap<Id,Id>=new Map()):readonly TestStep[]{
 const identities=new Map<string,Id>();
 const collect=(items:readonly TestStep[])=>{
  for(const step of items){
   identities.set(step.id,allocate("step"));
   if(step.children)collect(step.children);
   for(const branch of step.branches??[])collect(branch.children);
  }
 };
 collect(steps);
 const copy=(step:TestStep):TestStep=>{
  const input=structuredClone({...step.input});
  if(typeof input.captureStepId==="string")input.captureStepId=identities.get(input.captureStepId)??input.captureStepId;
  if(typeof input.subroutineId==="string")input.subroutineId=subroutines.get(id(input.subroutineId))??input.subroutineId;
  return {...step,id:identities.get(step.id)!,input,
   ...(step.children?{children:step.children.map(copy)}:{}),
   ...(step.branches?{branches:step.branches.map(b=>({...b,id:allocate("branch"),children:b.children.map(copy)}))}:{})};
 };
 return steps.map(copy);
}

export * from "./dbc.js";
export * from "./evolution.js";

export * from "./periodic.js";
