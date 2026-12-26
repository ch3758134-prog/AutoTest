import { describe, expect, it } from "vitest";
import { createVirtualRuntime,ManualClock } from "./index.js";
import { id,type CaptureSignalBinding,type RecordEntry,type TestStep,type WaveReference } from "@autotest/contracts";
import { MemoryStore,type KeyValueStore } from "./storage.js";

class PrefixFailureStore implements KeyValueStore{
 private readonly inner:MemoryStore;
 constructor(namespace:string,private readonly failurePrefix:string){this.inner=new MemoryStore(namespace)}
 get<T>(key:string){return this.inner.get<T>(key)}
 async put<T>(key:string,value:T){if(key.startsWith(this.failurePrefix))throw new Error("deterministic quota fault");await this.inner.put(key,value)}
 delete(key:string){return this.inner.delete(key)}
 entries<T>(prefix:string){return this.inner.entries<T>(prefix)}
}

async function waitRun(runtime:ReturnType<typeof createVirtualRuntime>,runId:ReturnType<typeof id>){for(let i=0;i<100;i++){const run=runtime.tests.get(runtime.scope,runId);if(run&&["completed","failed","stopped","unknown"].includes(run.state))return run;await new Promise(r=>setTimeout(r,10));}throw new Error("test run did not reach a terminal state");}
async function waitProduction(runtime:ReturnType<typeof createVirtualRuntime>){for(let i=0;i<300;i++){const value=runtime.production.get(runtime.scope);if(["finished","blocked","stopped"].includes(value.phase))return value;await new Promise(r=>setTimeout(r,10));}throw new Error("production run did not reach a terminal state");}
async function loadWaveSignal(runtime:ReturnType<typeof createVirtualRuntime>,factor=0.5,offset=1){const text=`VERSION "wave-test"\nBO_ 1840 EPB_Sample: 8 ECU\n SG_ Pressure : 0|8@1+ (${factor},${offset}) [0|255] "bar" ECU\n SG_ Temperature : 8|8@1+ (1,0) [0|255] "C" ECU\n`;const loaded=await runtime.definitions.load(runtime.scope,text,"EPB-wave.dbc");if(!loaded.ok)throw new Error(loaded.error.message);const message=loaded.value.messages[0]!,signal=message.signals[0]!;const binding:CaptureSignalBinding={signalId:signal.id,signalName:signal.name,unit:signal.unit,definitionId:loaded.value.id,definitionRevision:loaded.value.revision,messageId:message.id,channel:"CAN1"};return{definition:loaded.value,message,signal,binding}}

describe("virtual runtime",()=>{
  it("隔离实例拥有独立连接、帧缓存和事件序号",async()=>{
    const a=createVirtualRuntime({app:"engineering",namespace:"a",scenarioId:"empty",seed:5});
    const b=createVirtualRuntime({app:"engineering",namespace:"b",scenarioId:"empty",seed:5});
    const channels=(await a.connection.enumerate(a.scope)); expect(channels.ok).toBe(true);
    if(!channels.ok)return;
    await a.connection.connect(a.scope,id("virtual-dut-a"));
    await a.can.sendOnce(a.scope,{channel:"CAN1",canId:0x702,extended:false,data:[0x22,0xf1,0x90]});
    expect(a.connection.get(a.scope).state).toBe("connected");
    expect(b.connection.get(b.scope).state).toBe("disconnected");
    expect(a.can.queryFrames(a.scope,0,20).length).toBeGreaterThan(0);
    expect(a.can.frameStats(a.scope).total).toBe(3);
    expect(b.can.frameStats(b.scope)).toEqual({retained:0,total:0,latestSequence:0});
    expect(b.can.queryFrames(b.scope,0,20)).toHaveLength(0);
    a.dispose();b.dispose();
  });
  it("10 万条 CAN 虚拟帧保持精确计数与有界历史分页",async()=>{
    const runtime=createVirtualRuntime({app:"module-lab",namespace:"can-100k",scenarioId:"normal",seed:77});
    await runtime.connection.connect(runtime.scope,id("virtual-dut-a"));
    const started=performance.now();
    for(let index=0;index<100_000;index++){
      const result=await runtime.can.sendOnce(runtime.scope,{channel:"CAN0",canId:0x730,extended:false,data:[index&0xff,(index>>>8)&0xff,0,0,0,0,0,0]});
      if(!result.ok)throw new Error(`frame ${index+1} rejected: ${result.error.message}`);
    }
    const elapsed=performance.now()-started;const stats=runtime.can.frameStats(runtime.scope);
    expect(stats).toEqual({retained:100_000,total:100_001,latestSequence:100_001});
    const first=runtime.can.queryFrames(runtime.scope,0,500),second=runtime.can.queryFrames(runtime.scope,first.at(-1)?.sequence??0,500);
    expect(first).toHaveLength(500);expect(second).toHaveLength(500);expect(second[0]?.sequence).toBe(first.at(-1)!.sequence+1);
    console.info(`T5 100k virtual CAN frames: ${(elapsed/1000).toFixed(2)} s, ${(100_000/(elapsed/1000)).toFixed(0)} commands/s, retained=${stats.retained}, first-page=500`);
    runtime.dispose();
  },60_000);
  it("未连接发送返回 typed error，输入无效时不产生帧",async()=>{
    const r=createVirtualRuntime({app:"engineering",namespace:"test",scenarioId:"empty",seed:1});
    const result=await r.can.sendOnce(r.scope,{channel:"CAN1",canId:0x7ff,extended:false,data:[0x22]});
    expect(result.ok).toBe(false);
    if(!result.ok)expect(result.error.code).toBe("not-connected");
    expect(r.can.queryFrames(r.scope,0,20)).toHaveLength(0);r.dispose();
  });
  it("工程存储写入失败返回 typed storage 错误且不改变活动工程索引",async()=>{
    const storage=new PrefixFailureStore("project-save-failure","project/");const runtime=createVirtualRuntime({app:"engineering",namespace:"project-save-failure",scenarioId:"normal",seed:6,storage});
    const created=await runtime.projects.create(runtime.scope,"不会保存");expect(created.ok).toBe(false);if(!created.ok)expect(created.error.code).toBe("storage");
    const listed=await runtime.projects.list(runtime.scope);expect(listed.ok&&listed.value).toHaveLength(0);runtime.dispose();
  });
  it("工程交换件按 JSON Schema 严格拒绝畸形嵌套步骤",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"schema-invalid",scenarioId:"empty",seed:2});
    const invalid={schemaVersion:1,projectId:"bad-project",name:"bad",matchMarkers:["bad"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],cases:[{id:"case-1",name:"case",order:1,steps:[{id:"step-1",kind:"mystery",name:"unknown",input:{}}]}]};
    const result=await runtime.projects.importJson(runtime.scope,JSON.stringify(invalid));expect(result.ok).toBe(false);if(!result.ok){expect(result.error.code).toBe("invalid-input");expect(result.error.message).toContain("/cases/0/steps/0/kind");}
    const listed=await runtime.projects.list(runtime.scope);expect(listed.ok).toBe(true);if(listed.ok)expect(listed.value).toHaveLength(0);runtime.dispose();
  });
  it("另存工程深拷贝所有测试身份并保留显式资源引用",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"clone-deep",scenarioId:"empty",seed:3});
    const source=await runtime.projects.create(runtime.scope,"source");expect(source.ok).toBe(true);if(!source.ok)return;
    const original={schemaVersion:1 as const,projectId:source.value.projectId,name:source.value.name,matchMarkers:["EPB"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],subroutines:[{id:id("sub-original"),name:"setup",steps:[{id:id("sub-step"),kind:"assert" as const,name:"call body",input:{actual:1,expected:1}}]}],cases:[{id:id("case-original"),name:"nested",order:1,steps:[{id:id("if-original"),kind:"if" as const,name:"if",input:{},branches:[{id:id("branch-original"),name:"then",when:true,children:[{id:id("nested-original"),kind:"call" as const,name:"call",input:{subroutineId:"sub-original"}}]}]}]}]};
    await runtime.projects.save(runtime.scope,original);const copy=await runtime.projects.clone(runtime.scope,original.projectId,"copy");expect(copy.ok).toBe(true);if(!copy.ok)return;
    const sourceIds=new Set([original.cases[0]!.id,original.cases[0]!.steps[0]!.id,original.cases[0]!.steps[0]!.branches![0]!.id,original.cases[0]!.steps[0]!.branches![0]!.children[0]!.id,original.subroutines[0]!.id,original.subroutines[0]!.steps[0]!.id]);
    const clonedCall=copy.value.cases[0]!.steps[0]!.branches![0]!.children[0]!;const copiedSubroutine=copy.value.subroutines![0]!;
    expect([copy.value.projectId,copy.value.cases[0]!.id,copy.value.cases[0]!.steps[0]!.id,copy.value.cases[0]!.steps[0]!.branches![0]!.id,clonedCall.id,copiedSubroutine.id,copiedSubroutine.steps[0]!.id].some(x=>sourceIds.has(x))).toBe(false);
    expect(clonedCall.input.subroutineId).toBe(copiedSubroutine.id);expect(copy.value.matchMarkers).toEqual(["EPB"]);runtime.dispose();
  });
  it("动作完成不等同于功能 PASS，只有显式判据能形成结论",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"action-only",scenarioId:"normal",seed:17});
    const made=await runtime.projects.create(runtime.scope,"action only");expect(made.ok).toBe(true);if(!made.ok)return;
    const connected=await runtime.connection.connect(runtime.scope,id("virtual-dut-a"));expect(connected.ok).toBe(true);
    const action={id:id("step-action"),kind:"can.send" as const,name:"send",input:{channel:"CAN1",canId:0x702,extended:false,data:[0x22,0xf1,0x90]}};
    const c={id:id("case-action"),name:"send without assertion",order:1,steps:[action]};
    const saved=await runtime.projects.save(runtime.scope,{...made.value,cases:[c]});expect(saved.ok).toBe(true);
    const accepted=await runtime.tests.run(runtime.scope,made.value.projectId,c.id);expect(accepted.ok).toBe(true);if(!accepted.ok)return;
    const run=await waitRun(runtime,accepted.value.runId);expect(run.verdict).toBe("not-run");expect(run.steps[0]?.state).toBe("completed");expect(run.steps[0]?.eventSequenceFrom).toBeDefined();expect(run.steps[0]?.eventSequenceTo).toBeGreaterThanOrEqual(run.steps[0]!.eventSequenceFrom!);
    const records=await runtime.records.list(runtime.scope);expect(records.ok&&records.value[0]?.verdict).toBe("not-run");if(records.ok){const record=records.value[0]!;expect(record.caseName).toBe(c.name);const noted=await runtime.records.addNote(runtime.scope,record.id,"回看虚拟执行证据");expect(noted.ok&&noted.value.notes).toEqual(["回看虚拟执行证据"]);const exported=await runtime.records.export(runtime.scope,record.id);expect(exported.ok&&exported.value).toContain("回看虚拟执行证据");expect((await runtime.records.delete(runtime.scope,record.id)).ok).toBe(true);const missing=await runtime.records.get(runtime.scope,record.id);expect(missing.ok).toBe(false)}runtime.dispose();
  });
  it("UDS 协议预期与独立功能判据形成不同的 TEST 结论",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"uds-protocol-verdict",scenarioId:"normal",seed:51});
    const made=await runtime.projects.create(runtime.scope,"UDS protocol verdict");expect(made.ok).toBe(true);if(!made.ok)return;
    const connected=await runtime.connection.connect(runtime.scope,id("virtual-dut-a"));expect(connected.ok).toBe(true);
    const protocolStep:TestStep={id:id("uds-positive-step"),kind:"uds.request",name:"读取标识符",input:{channel:"CAN1",requestCanId:0x7e0,responseCanId:0x7e8,bytes:[0x22,0xf1,0x90],timeoutMs:500,expectPositive:true}};
    const protocolCase={id:id("uds-protocol-only-case"),name:"仅检查协议结局",order:1,steps:[protocolStep]};
    const saved=await runtime.projects.save(runtime.scope,{...made.value,cases:[protocolCase]});expect(saved.ok).toBe(true);if(!saved.ok)return;
    const accepted=await runtime.tests.run(runtime.scope,saved.value.projectId,protocolCase.id);expect(accepted.ok).toBe(true);if(!accepted.ok)return;
    const protocolOnly=await waitRun(runtime,accepted.value.runId);
    expect(protocolOnly.state).toBe("completed");expect(protocolOnly.verdict).toBe("not-run");
    expect(protocolOnly.steps[0]).toMatchObject({state:"completed",verdict:"not-run"});
    expect(protocolOnly.steps[0]?.actual).toMatchObject({state:"positive",request:[0x22,0xf1,0x90]});
    expect(protocolOnly.steps[0]?.reason).toContain("响应符合显式协议预期");
    const records=await runtime.records.list(runtime.scope);expect(records.ok).toBe(true);
    if(records.ok){const record=records.value.find(value=>value.caseName===protocolCase.name);expect(record?.verdict).toBe("not-run");expect(record?.reason).toContain("缺少独立的功能判据");}
    const explicitCase={id:id("uds-with-function-criterion-case"),name:"协议加功能判据",order:2,steps:[
      {...protocolStep,id:id("uds-positive-second-step")},
      {id:id("uds-function-assert-step"),kind:"assert" as const,name:"独立功能判据",input:{actual:1,expected:1}}
    ]};
    const withCriterion=await runtime.projects.save(runtime.scope,{...saved.value,cases:[protocolCase,explicitCase]});expect(withCriterion.ok).toBe(true);if(!withCriterion.ok)return;
    const secondAccepted=await runtime.tests.run(runtime.scope,withCriterion.value.projectId,explicitCase.id);expect(secondAccepted.ok).toBe(true);if(!secondAccepted.ok)return;
    const functionRun=await waitRun(runtime,secondAccepted.value.runId);
    expect(functionRun.verdict).toBe("pass");
    expect(functionRun.steps.map(step=>step.verdict)).toEqual(["not-run","pass"]);
    runtime.dispose();

    const negativeRuntime=createVirtualRuntime({app:"engineering",namespace:"uds-negative-protocol-verdict",scenarioId:"diagnostic-nrc",seed:52});
    const negativeProject=await negativeRuntime.projects.create(negativeRuntime.scope,"UDS expected NRC");expect(negativeProject.ok).toBe(true);if(!negativeProject.ok)return;
    await negativeRuntime.connection.connect(negativeRuntime.scope,id("virtual-dut-a"));
    const negativeStep:TestStep={id:id("uds-expected-nrc-step"),kind:"uds.request",name:"接受指定 NRC",input:{channel:"CAN1",requestCanId:0x7e0,responseCanId:0x7e8,bytes:[0x22,0xf1,0x90],timeoutMs:500,expectedNrc:0x31}};
    const negativeCase={id:id("uds-negative-case"),name:"指定否定响应",order:1,steps:[negativeStep]};
    const negativeSaved=await negativeRuntime.projects.save(negativeRuntime.scope,{...negativeProject.value,cases:[negativeCase]});expect(negativeSaved.ok).toBe(true);if(!negativeSaved.ok)return;
    const negativeAccepted=await negativeRuntime.tests.run(negativeRuntime.scope,negativeSaved.value.projectId,negativeCase.id);expect(negativeAccepted.ok).toBe(true);if(!negativeAccepted.ok)return;
    const negativeRun=await waitRun(negativeRuntime,negativeAccepted.value.runId);
    expect(negativeRun.verdict).toBe("not-run");
    expect(negativeRun.steps[0]).toMatchObject({state:"completed",verdict:"not-run"});
    expect(negativeRun.steps[0]?.actual).toMatchObject({state:"negative",nrc:0x31});
    const mismatchCase={id:id("uds-negative-mismatch-case"),name:"否定预期不匹配",order:2,steps:[{...negativeStep,id:id("uds-positive-mismatch-step"),input:{...negativeStep.input,expectPositive:true,expectedNrc:undefined}}]};
    const mismatchSaved=await negativeRuntime.projects.save(negativeRuntime.scope,{...negativeSaved.value,cases:[negativeCase,mismatchCase]});expect(mismatchSaved.ok).toBe(true);if(!mismatchSaved.ok)return;
    const mismatchAccepted=await negativeRuntime.tests.run(negativeRuntime.scope,mismatchSaved.value.projectId,mismatchCase.id);expect(mismatchAccepted.ok).toBe(true);if(!mismatchAccepted.ok)return;
    const mismatchRun=await waitRun(negativeRuntime,mismatchAccepted.value.runId);
    expect(mismatchRun.verdict).toBe("fail");
    expect(mismatchRun.steps[0]).toMatchObject({state:"failed",verdict:"fail"});
    negativeRuntime.dispose();
  });
  it("运行记录保留不可变工程输入、测试用例与 DBC 修订快照",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"record-source-snapshot",scenarioId:"normal",seed:18});
    const created=await runtime.projects.create(runtime.scope,"快照工程");expect(created.ok).toBe(true);if(!created.ok)return;
    const definition=await runtime.definitions.load(runtime.scope,'VERSION "snapshot"\nBO_ 1808 EPB_Snapshot: 8 ECU\n SG_ Pressure : 0|8@1+ (0.5,1) [0|127.5] "bar" ECU\n',"snapshot.dbc");expect(definition.ok).toBe(true);if(!definition.ok)return;
    const testCase={id:id("snapshot-case"),name:"执行时用例",order:1,steps:[{id:id("snapshot-assert"),kind:"assert" as const,name:"压力判据",input:{actual:4,expected:4}}]};
    const saved=await runtime.projects.save(runtime.scope,{...created.value,name:"执行时工程",updatedAt:50,definitions:[definition.value],cases:[testCase]});expect(saved.ok).toBe(true);if(!saved.ok)return;
    const accepted=await runtime.tests.run(runtime.scope,saved.value.projectId,testCase.id);expect(accepted.ok).toBe(true);if(!accepted.ok)return;
    expect((await waitRun(runtime,accepted.value.runId)).verdict).toBe("pass");
    const changed=await runtime.projects.save(runtime.scope,{...saved.value,name:"后续改名工程",updatedAt:60,cases:[{...testCase,name:"后续改名用例",steps:[]}]});expect(changed.ok).toBe(true);
    const listed=await runtime.records.list(runtime.scope);expect(listed.ok).toBe(true);if(listed.ok){const record=listed.value[0]!;expect(record.sourceSnapshot).toMatchObject({projectId:saved.value.projectId,projectName:"执行时工程",projectUpdatedAt:saved.value.updatedAt,caseId:testCase.id,caseName:"执行时用例",cases:[{name:"执行时用例",steps:[{name:"压力判据",input:{actual:4,expected:4}}]}],definitions:[{name:"snapshot.dbc",revision:1}]});const exported=await runtime.records.export(runtime.scope,record.id);expect(exported.ok&&exported.value).toContain("执行时用例");}
    runtime.dispose();
  });
  it("生产读取导入工程并复用同一测试执行判据，且无前置烧录时跳过烧录",async()=>{
    const runtime=createVirtualRuntime({app:"production",namespace:"production-no-flash",scenarioId:"normal",seed:23});
    const project={schemaVersion:1 as const,projectId:id("project-production"),name:"EPB",matchMarkers:["EPB"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],cases:[{id:id("case-production"),name:"显式压力判据",order:1,steps:[{id:id("step-production"),kind:"assert" as const,name:"equals",input:{actual:8,expected:8}}]}]};
    expect((await runtime.projects.importJson(runtime.scope,JSON.stringify(project))).ok).toBe(true);
    expect((await runtime.production.configureStation(runtime.scope,{stationName:"ST-01",mappings:[{id:id("map-production"),marker:"EPB",projectId:project.projectId}]})).ok).toBe(true);
    const scan=await runtime.production.scan(runtime.scope,"SERIAL-EPB-0001");expect(scan.ok&&scan.value.phase).toBe("waiting-start");
    const started=await runtime.production.pressStart(runtime.scope);expect(started.ok).toBe(true);if(started.ok){const active=await runtime.records.list(runtime.scope);expect(active.ok&&active.value.find(value=>value.runId===started.value.runId)).toMatchObject({lifecycleState:"running",verdict:"not-run",productId:"SERIAL-EPB-0001"})}
    const result=await waitProduction(runtime);expect(result.phase).toBe("finished");expect(result.verdict).toBe("pass");expect(result.flashPercent).toBe(0);expect(result.cases[0]?.verdict).toBe("pass");
    const productionRunId=started.ok?started.value.runId:undefined;const records=await runtime.records.list(runtime.scope);expect(records.ok&&records.value.some(x=>x.app==="production"&&x.productId==="SERIAL-EPB-0001"&&x.verdict==="pass"&&x.lifecycleState==="final"&&x.runId===productionRunId)).toBe(true);if(records.ok){const own=records.value.filter(x=>x.productId==="SERIAL-EPB-0001");expect(own).toHaveLength(1);const record=own[0];expect(record?.evidence.some(event=>event.kind==="production.started")).toBe(true);expect(record?.sourceSnapshot).toMatchObject({projectId:project.projectId,projectName:"EPB",cases:[{name:"显式压力判据",steps:[{input:{actual:8,expected:8}}]}]})}runtime.dispose();
  });
  it("生产测试没有明确判据时保留 not-run，不把无判定动作当合格",async()=>{
    const runtime=createVirtualRuntime({app:"production",namespace:"production-unknown",scenarioId:"normal",seed:29});
    const project={schemaVersion:1 as const,projectId:id("project-unknown"),name:"unknown",matchMarkers:["UNKNOWN"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],cases:[{id:id("case-unknown"),name:"空判定",order:1,steps:[{id:id("step-wait"),kind:"can.wait" as const,name:"wait",input:{milliseconds:1}}]}]};
    await runtime.projects.importJson(runtime.scope,JSON.stringify(project));await runtime.production.configureStation(runtime.scope,{stationName:"ST-01",mappings:[{id:id("map-unknown"),marker:"UNKNOWN",projectId:project.projectId}]});await runtime.production.scan(runtime.scope,"UNKNOWN-001");await runtime.production.pressStart(runtime.scope);
    const result=await waitProduction(runtime);expect(result.phase).toBe("finished");expect(result.verdict).toBe("not-run");runtime.dispose();
  });
  it("生产扫码未维护独立映射时阻断，命中两个工位映射时阻断歧义",async()=>{
    const runtime=createVirtualRuntime({app:"production",namespace:"station-matching",scenarioId:"normal",seed:30});
    const first=await runtime.projects.create(runtime.scope,"first");const second=await runtime.projects.create(runtime.scope,"second");expect(first.ok&&second.ok).toBe(true);if(!first.ok||!second.ok)return;
    const unconfigured=await runtime.production.scan(runtime.scope,"FIRST-001");expect(unconfigured.ok&&unconfigured.value.phase).toBe("blocked");
    await runtime.production.configureStation(runtime.scope,{stationName:"ST-02",mappings:[{id:id("map-a"),marker:"SKU",projectId:first.value.projectId},{id:id("map-b"),marker:"SKU-X",projectId:second.value.projectId}]});
    const ambiguous=await runtime.production.scan(runtime.scope,"SKU-X-009");expect(ambiguous.ok&&ambiguous.value.phase).toBe("blocked");if(ambiguous.ok){expect(ambiguous.value.rawScan).toBe("SKU-X-009");expect(ambiguous.value.statusText).toContain("歧义");}
    runtime.dispose();
  });
  it("生产前置烧录失败会终止流程并产生失败记录",async()=>{
    const runtime=createVirtualRuntime({app:"production",namespace:"production-flash-failure",scenarioId:"flash-failure",seed:31});
    const project={schemaVersion:1 as const,projectId:id("project-flash-fail"),name:"EPB flash",matchMarkers:["unused"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],preFlash:{fileName:"sample.hex",target:"ECU-A"},cases:[{id:id("case-flash-fail"),name:"sample",order:1,steps:[{id:id("assert-flash"),kind:"assert" as const,name:"assert",input:{actual:1,expected:1}}]}]};
    await runtime.projects.importJson(runtime.scope,JSON.stringify(project));await runtime.production.configureStation(runtime.scope,{stationName:"ST-03",mappings:[{id:id("map-flash-fail"),marker:"FLASH",projectId:project.projectId}]});await runtime.production.scan(runtime.scope,"FLASH-001");await runtime.production.pressStart(runtime.scope);
    const result=await waitProduction(runtime);expect(result.phase).toBe("blocked");expect(result.verdict).toBe("fail");expect(result.flashPercent).toBeGreaterThanOrEqual(70);const records=await runtime.records.list(runtime.scope);expect(records.ok&&records.value.some(r=>r.verdict==="fail"&&r.productId==="FLASH-001")).toBe(true);runtime.dispose();
  });
  it("生产执行期间的意外断连停止当前用例、跳过后续用例并归档 interrupted",async()=>{
    const clock=new ManualClock(5000);const runtime=createVirtualRuntime({app:"production",namespace:"production-connection-loss",scenarioId:"connection-loss",seed:34,clock});
    const project={schemaVersion:1 as const,projectId:id("project-production-drop"),name:"connection drop",matchMarkers:["DROP"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],cases:[{id:id("case-production-drop-1"),name:"等待中的用例",order:1,steps:[{id:id("step-production-drop"),kind:"can.wait" as const,name:"长时间观察",input:{milliseconds:5000}}]},{id:id("case-production-drop-2"),name:"不得继续的用例",order:2,steps:[{id:id("step-production-drop-2"),kind:"assert" as const,name:"not reached",input:{actual:1,expected:1}}]}]};
    expect((await runtime.projects.importJson(runtime.scope,JSON.stringify(project))).ok).toBe(true);await runtime.production.configureStation(runtime.scope,{stationName:"ST-DROP",mappings:[{id:id("map-production-drop"),marker:"DROP",projectId:project.projectId}]});await runtime.production.scan(runtime.scope,"DROP-001");expect((await runtime.production.pressStart(runtime.scope)).ok).toBe(true);
    await clock.advanceBy(4000);const snapshot=runtime.production.get(runtime.scope);expect(snapshot.phase).toBe("finished");expect(snapshot.verdict).toBe("interrupted");expect(snapshot.cases.map(value=>value.verdict)).toEqual(["interrupted","pending"]);expect(snapshot.statusText).toContain("检测中断：");expect(snapshot.statusText).toContain("意外中断");
    const records=await runtime.records.list(runtime.scope);expect(records.ok).toBe(true);if(records.ok){const record=records.value.find(value=>value.productId==="DROP-001"&&value.caseName===undefined);expect(record?.verdict).toBe("interrupted");expect(record?.reason).toContain("检测中断");expect(record?.reason).toContain("意外中断");expect(record?.evidence.some(event=>event.kind==="connection.changed"&&(event.payload as {state?:string}).state==="lost")).toBe(true);expect(record?.evidence.some(event=>event.kind==="test.run.changed"&&(event.payload as {state?:string}).state==="stop-requested")).toBe(true)}runtime.dispose();
  });
  it("生产准备超时不启动用例且记录 not-run",async()=>{
    const runtime=createVirtualRuntime({app:"production",namespace:"production-prep-timeout",scenarioId:"preparation-timeout",seed:32});
    const project={schemaVersion:1 as const,projectId:id("project-prep-timeout"),name:"EPB timeout",matchMarkers:[],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],cases:[{id:id("case-prep-timeout"),name:"sample",order:1,steps:[{id:id("step-prep-timeout"),kind:"assert" as const,name:"assert",input:{actual:1,expected:1}}]}]};
    await runtime.projects.importJson(runtime.scope,JSON.stringify(project));await runtime.production.configureStation(runtime.scope,{stationName:"ST-04",mappings:[{id:id("map-prep-timeout"),marker:"TIMEOUT",projectId:project.projectId}]});await runtime.production.scan(runtime.scope,"TIMEOUT-001");await runtime.production.pressStart(runtime.scope);
    const result=await waitProduction(runtime);expect(result.phase).toBe("blocked");expect(result.verdict).toBe("not-run");expect(result.cases[0]?.verdict).toBe("pending");runtime.dispose();
  });
  it("生产 START 记录无法持久化时不执行流程或显示 PASS",async()=>{
    const storage=new PrefixFailureStore("production-record-failure","record/");const runtime=createVirtualRuntime({app:"production",namespace:"production-record-failure",scenarioId:"normal",seed:33,storage});
    const project={schemaVersion:1 as const,projectId:id("project-record-fail"),name:"archive fault",matchMarkers:["ARCHIVE"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],cases:[{id:id("case-record-fail"),name:"explicit pass before archive",order:1,steps:[{id:id("step-record-fail"),kind:"assert" as const,name:"assert",input:{actual:1,expected:1}}]}]};
    expect((await runtime.projects.importJson(runtime.scope,JSON.stringify(project))).ok).toBe(true);await runtime.production.configureStation(runtime.scope,{stationName:"ST-05",mappings:[{id:id("map-record-fail"),marker:"ARCHIVE",projectId:project.projectId}]});await runtime.production.scan(runtime.scope,"ARCHIVE-0001");const started=await runtime.production.pressStart(runtime.scope);expect(started.ok).toBe(false);
    const result=runtime.production.get(runtime.scope);expect(result.phase).toBe("blocked");expect(result.verdict).toBe("not-run");expect(result.statusText).toContain("运行记录无法持久化");expect(runtime.connection.get(runtime.scope).state).toBe("disconnected");const records=await runtime.records.list(runtime.scope);expect(records.ok&&records.value).toHaveLength(0);runtime.dispose();
  });
  it("DBC 解析、解码、编辑修订和失效引用返回真实类型化结果",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"dbc",scenarioId:"normal",seed:31});
    const loaded=await runtime.definitions.load(runtime.scope,'BO_ 1794 Status: 8 ECU\n SG_ pressure : 0|8@1+ (0.5,1) [0|127] "bar" ECU',"status.dbc");expect(loaded.ok).toBe(true);if(!loaded.ok)return;
    const frame={id:id("frame-test"),sequence:1,at:10,channel:"CAN1" as const,direction:"rx" as const,canId:1794,extended:false,dlc:8,data:[20,0,0,0,0,0,0,0]};
    const decoded=runtime.definitions.decode(runtime.scope,loaded.value.id,frame);expect(decoded.ok&&decoded.value.pressure).toBe(11);
    const saved=await runtime.definitions.save(runtime.scope,{...loaded.value,name:"edited.dbc"});expect(saved.ok&&saved.value.revision).toBe(2);
    const project=await runtime.projects.create(runtime.scope,"refs");expect(project.ok).toBe(true);if(!project.ok)return;
    const linked=await runtime.projects.save(runtime.scope,{...project.value,cases:[{id:id("stale-dbc-case"),name:"stale DBC reference",order:1,steps:[{id:id("stale-dbc-step"),kind:"assert",name:"stale DBC",input:{definitionId:"missing-definition",actual:1,expected:1}}]}]});expect(linked.ok).toBe(true);
    const issues=await runtime.projects.validateReferences(runtime.scope,project.value.projectId);expect(issues.ok&&issues.value.some(x=>x.kind==="definition"&&x.referenceId===id("missing-definition"))).toBe(true);runtime.dispose();
  });
  it("断开连接停止本实例周期任务，不影响另一实例",async()=>{
    const a=createVirtualRuntime({app:"engineering",namespace:"task-a",scenarioId:"normal",seed:41});const b=createVirtualRuntime({app:"engineering",namespace:"task-b",scenarioId:"normal",seed:42});
    await a.connection.connect(a.scope,id("virtual-dut-a"));const task=await a.can.startPeriodic(a.scope,{channel:"CAN0",canId:0x730,extended:false,data:[1]},15);expect(task.ok).toBe(true);if(!task.ok)return;
    await a.connection.disconnect(a.scope);expect(a.can.periodicTasks(a.scope)).toHaveLength(0);expect(b.can.periodicTasks(b.scope)).toHaveLength(0);expect(b.connection.get(b.scope).state).toBe("disconnected");a.dispose();b.dispose();
  });
  it("确定性连接丢失保留 lost 结局、中断本实例周期任务并允许显式重连",async()=>{
    const clock=new ManualClock(1000);const runtime=createVirtualRuntime({app:"module-lab",namespace:"connection-loss",scenarioId:"connection-loss",seed:44,clock});
    const changes: string[]=[];runtime.connection.subscribe(runtime.scope,value=>changes.push(value.state));
    await runtime.connection.connect(runtime.scope,id("virtual-dut-a"));const started=await runtime.can.startPeriodic(runtime.scope,{channel:"CAN0",canId:0x730,extended:false,data:[1]},100);expect(started.ok).toBe(true);if(!started.ok)return;
    await clock.advanceBy(999);expect(runtime.connection.get(runtime.scope).state).toBe("connected");expect(runtime.can.periodicTasks(runtime.scope)).toHaveLength(1);
    await clock.advanceBy(1);expect(runtime.connection.get(runtime.scope)).toMatchObject({state:"lost",message:"确定性故障注入：虚拟连接意外中断"});expect(runtime.can.periodicTasks(runtime.scope)).toHaveLength(0);
    const interrupted=runtime.events.query(runtime.scope,0,100).filter(event=>event.kind==="can.periodic.interrupted");expect(interrupted).toHaveLength(1);expect(interrupted[0]?.payload).toMatchObject({taskId:started.value.taskId,reason:"connection-lost"});
    expect(changes).toEqual(["connected","lost"]);expect((await runtime.connection.connect(runtime.scope,id("virtual-dut-a"))).ok).toBe(true);expect(runtime.connection.get(runtime.scope).state).toBe("connected");expect(runtime.can.periodicTasks(runtime.scope)).toHaveLength(0);runtime.dispose();
  });
  it("手动断开会取消尚未触发的虚拟连接丢失，不留下迟到故障",async()=>{
    const clock=new ManualClock(2000);const runtime=createVirtualRuntime({app:"module-lab",namespace:"cancel-connection-loss",scenarioId:"connection-loss",seed:45,clock});
    await runtime.connection.connect(runtime.scope,id("virtual-dut-a"));expect((await runtime.connection.disconnect(runtime.scope)).ok).toBe(true);await clock.advanceBy(1500);expect(runtime.connection.get(runtime.scope).state).toBe("disconnected");expect(runtime.events.query(runtime.scope,0,100).some(event=>event.kind==="connection.changed"&&(event.payload as {state?:string}).state==="lost")).toBe(false);runtime.dispose();
  });
  it("TEST 发送期间并行采集保持独立，样本回链实际 RX 帧且收尾显式结束",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"test-capture-ownership",scenarioId:"normal",seed:46});
    await runtime.connection.connect(runtime.scope,id("virtual-dut-a"));
    const created=await runtime.projects.create(runtime.scope,"test with capture");expect(created.ok).toBe(true);if(!created.ok)return;
    const testCase={id:id("capture-owner-case"),name:"send while capturing",order:1,steps:[
      {id:id("capture-send-step"),kind:"can.send" as const,name:"发送状态请求",input:{channel:"CAN1",canId:0x730,extended:false,data:[0x01,0x02,0,0,0,0,0,0]}},
      {id:id("capture-assert-step"),kind:"assert" as const,name:"明确结果判据",input:{actual:"captured",expected:"captured"}}
    ]};
    expect((await runtime.projects.save(runtime.scope,{...created.value,cases:[testCase]})).ok).toBe(true);
    const wave=await loadWaveSignal(runtime);const capture=await runtime.captures.start(runtime.scope,[wave.signal.id],"CAN1 · 独立观察",[wave.signal.name],[wave.binding]);expect(capture.ok).toBe(true);if(!capture.ok)return;
    const accepted=await runtime.tests.run(runtime.scope,created.value.projectId,testCase.id);expect(accepted.ok).toBe(true);if(!accepted.ok)return;
    const run=await waitRun(runtime,accepted.value.runId);expect(run.verdict).toBe("pass");expect(run.steps[0]?.eventSequenceFrom).toBeDefined();expect(run.steps[0]?.eventSequenceTo).toBeDefined();
    expect(runtime.captures.list(runtime.scope).find(record=>record.id===capture.value.id)?.state).toBe("capturing");
    let samples=runtime.captures.querySamples(runtime.scope,capture.value.id,0,Number.MAX_SAFE_INTEGER,20);expect(samples).toHaveLength(1);
    const rxFrames=runtime.can.queryFrames(runtime.scope,0,100).filter(frame=>frame.direction==="rx"&&frame.channel==="CAN1");expect(rxFrames.some(frame=>frame.sequence===samples[0]?.sourceFrameSequence)).toBe(true);
    const extra=await runtime.can.sendOnce(runtime.scope,{channel:"CAN1",canId:0x731,extended:false,data:[0x03]});expect(extra.ok).toBe(true);
    samples=runtime.captures.querySamples(runtime.scope,capture.value.id,0,Number.MAX_SAFE_INTEGER,20);expect(samples).toHaveLength(1);expect(samples[0]).toMatchObject({value:41,unit:"bar"});expect(runtime.captures.list(runtime.scope).find(record=>record.id===capture.value.id)?.state).toBe("capturing");
    const stopped=await runtime.captures.stop(runtime.scope,capture.value.id);expect(stopped.ok).toBe(true);expect(stopped.ok&&stopped.value.state).toBe("complete");expect(stopped.ok&&stopped.value.sampleCount).toBe(1);runtime.dispose();
  });
  it("测试停止保存 interrupted 记录，重试创建独立运行并可得到新结果",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"test-stop-retry",scenarioId:"normal",seed:47});
    const created=await runtime.projects.create(runtime.scope,"stop and retry");expect(created.ok).toBe(true);if(!created.ok)return;
    const testCase={id:id("retry-case"),name:"可停止并重试",order:1,steps:[
      {id:id("retry-wait-step"),kind:"can.wait" as const,name:"可中断等待",input:{milliseconds:180}},
      {id:id("retry-assert-step"),kind:"assert" as const,name:"后续明确判据",input:{actual:1,expected:1}}
    ]};
    expect((await runtime.projects.save(runtime.scope,{...created.value,cases:[testCase]})).ok).toBe(true);
    const first=await runtime.tests.run(runtime.scope,created.value.projectId,testCase.id);expect(first.ok).toBe(true);if(!first.ok)return;
    await new Promise(resolve=>setTimeout(resolve,35));expect((await runtime.tests.requestStop(runtime.scope,first.value.runId,"operator-stop")).ok).toBe(true);
    const interrupted=await waitRun(runtime,first.value.runId);expect(interrupted.state).toBe("stopped");expect(interrupted.verdict).toBe("interrupted");expect(interrupted.detail).toContain("operator-stop");expect(interrupted.steps[0]?.state).toBe("stopped");
    const second=await runtime.tests.run(runtime.scope,created.value.projectId,testCase.id);expect(second.ok).toBe(true);if(!second.ok)return;expect(second.value.runId).not.toBe(first.value.runId);
    const retried=await waitRun(runtime,second.value.runId);expect(retried.state).toBe("completed");expect(retried.verdict).toBe("pass");expect(retried.steps[1]?.verdict).toBe("pass");
    const records=await runtime.records.list(runtime.scope);expect(records.ok).toBe(true);if(records.ok){const own=records.value.filter(record=>record.projectId===created.value.projectId&&record.caseName===testCase.name);expect(own.map(record=>record.verdict)).toEqual(expect.arrayContaining(["interrupted","pass"]));expect(own).toHaveLength(2)}runtime.dispose();
  });
  it("优雅关闭会把运行中的 TEST 归档为 interrupted，且不允许删除活动记录",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"runtime-graceful-shutdown",scenarioId:"normal",seed:71});
    const created=await runtime.projects.create(runtime.scope,"shutdown path");expect(created.ok).toBe(true);if(!created.ok)return;
    const testCase={id:id("shutdown-case"),name:"退出时中断",order:1,steps:[{id:id("shutdown-wait"),kind:"can.wait" as const,name:"长观察",input:{milliseconds:5000}}]};
    expect((await runtime.projects.save(runtime.scope,{...created.value,cases:[testCase]})).ok).toBe(true);const accepted=await runtime.tests.run(runtime.scope,created.value.projectId,testCase.id);expect(accepted.ok).toBe(true);if(!accepted.ok)return;
    const running=await runtime.records.list(runtime.scope);expect(running.ok).toBe(true);if(running.ok){const record=running.value.find(value=>value.runId===accepted.value.runId);expect(record).toMatchObject({lifecycleState:"running",verdict:"not-run",caseName:testCase.name});if(record){const removed=await runtime.records.delete(runtime.scope,record.id);expect(removed.ok).toBe(false);if(!removed.ok)expect(removed.error.code).toBe("conflict")}}
    await runtime.shutdown();const completed=await runtime.records.list(runtime.scope);expect(completed.ok).toBe(true);if(completed.ok){const record=completed.value.find(value=>value.runId===accepted.value.runId);expect(record).toMatchObject({lifecycleState:"final",verdict:"interrupted",reason:expect.stringContaining("应用正常退出")});expect(record?.endedAt).toBeGreaterThanOrEqual(record?.startedAt??0);expect(record?.evidence.some(event=>event.kind==="test.run.changed"&&(event.payload as {runId?:string;state?:string}).runId===accepted.value.runId&&(event.payload as {state?:string}).state==="stop-requested")).toBe(true)}
  });
  it("重新打开会把遗留运行标为 unknown，不恢复连接或重放任务",async()=>{
    const storage=new MemoryStore("runtime-stale-run-recovery");const runId=id("run-crashed"),recordId=id("record-crashed"),projectId=id("project-crashed");const stale:RecordEntry={id:recordId,runId,app:"engineering",projectId,caseName:"异常退出样例",startedAt:100,lifecycleState:"running",verdict:"not-run",reason:"上次运行中",evidence:[],sourceSnapshot:{projectId,projectName:"快照工程",projectUpdatedAt:90,capturedAt:100,caseId:id("case-crashed"),caseName:"异常退出样例",cases:[],definitions:[],waveReferences:[]}};await storage.put(`record/${recordId}`,stale);
    const reopened=createVirtualRuntime({app:"engineering",namespace:"runtime-stale-run-recovery",scenarioId:"normal",seed:72,storage});const recovered=await reopened.records.list(reopened.scope);expect(recovered.ok).toBe(true);if(recovered.ok){const record=recovered.value.find(value=>value.id===recordId);expect(record).toMatchObject({lifecycleState:"unknown",verdict:"not-run",projectId,reason:expect.stringContaining("没有恢复连接、命令或任务"),sourceSnapshot:{projectName:"快照工程"}});expect(record?.endedAt).toBeGreaterThan(100)}expect(reopened.connection.get(reopened.scope).state).toBe("disconnected");expect(reopened.tests.get(reopened.scope,runId)).toBeUndefined();expect(reopened.production.get(reopened.scope).phase).toBe("waiting-scan");reopened.dispose();
    const reopenedAgain=createVirtualRuntime({app:"engineering",namespace:"runtime-stale-run-recovery",scenarioId:"normal",seed:73,storage});const stable=await reopenedAgain.records.get(reopenedAgain.scope,recordId);expect(stable.ok&&stable.value.lifecycleState).toBe("unknown");expect(stable.ok&&stable.value.reason.match(/没有恢复连接/g)).toHaveLength(1);reopenedAgain.dispose();
  });
  it("原始采集归档在新实例中往返保留样本并拒绝不一致元数据",async()=>{
    const first=createVirtualRuntime({app:"engineering",namespace:"capture-export",scenarioId:"normal",seed:43,clock:new ManualClock(1000)});
    await first.connection.connect(first.scope,id("virtual-dut-a"));
    const wave=await loadWaveSignal(first),signalId=wave.signal.id;const begun=await first.captures.start(first.scope,[signalId],"CAN1 · 波形组 1",[wave.signal.name],[wave.binding]);expect(begun.ok).toBe(true);if(!begun.ok)return;
    const sent=await first.can.sendOnce(first.scope,{channel:"CAN1",canId:0x730,extended:false,data:[1,2,3,0,0,0,0,0]});expect(sent.ok&&sent.value.response?.channel).toBe("CAN1");
    const stopped=await first.captures.stop(first.scope,begun.value.id);expect(stopped.ok).toBe(true);
    const exported=first.captures.exportJson(first.scope,begun.value.id);expect(exported.ok).toBe(true);if(!exported.ok)return;
    first.dispose();
    const second=createVirtualRuntime({app:"engineering",namespace:"capture-import",scenarioId:"empty",seed:44});
    const imported=await second.captures.importJson(second.scope,exported.value);expect(imported.ok).toBe(true);if(!imported.ok)return;
    expect(imported.value.id).not.toBe(begun.value.id);expect(imported.value.source).toContain("导入 · CAN1");expect(imported.value.signalNames).toEqual(["Pressure"]);expect(imported.value.signalBindings?.[0]).toMatchObject({definitionRevision:1,signalName:"Pressure",unit:"bar"});const importedSamples=second.captures.querySamples(second.scope,imported.value.id,0,Number.MAX_SAFE_INTEGER,20);expect(importedSamples).toHaveLength(1);expect(importedSamples[0]?.sourceFrameSequence).toBeGreaterThan(0);
    const legacy=JSON.parse(exported.value) as {capture:Record<string,unknown>};delete legacy.capture.signalIds;delete legacy.capture.signalNames;const legacyImported=await second.captures.importJson(second.scope,JSON.stringify(legacy));expect(legacyImported.ok).toBe(true);if(legacyImported.ok)expect(legacyImported.value.signalNames).toEqual(["Pressure"]);
    const malformed=JSON.parse(exported.value) as {capture:{sampleCount:number}};malformed.capture.sampleCount++;
    const rejected=await second.captures.importJson(second.scope,JSON.stringify(malformed));expect(rejected.ok).toBe(false);if(!rejected.ok)expect(rejected.error.code).toBe("invalid-input");
    const malformedBindings=JSON.parse(exported.value) as {capture:{signalBindings:unknown[]}};malformedBindings.capture.signalBindings=[null];
    const rejectedBindings=await second.captures.importJson(second.scope,JSON.stringify(malformedBindings));expect(rejectedBindings.ok).toBe(false);if(!rejectedBindings.ok)expect(rejectedBindings.error.code).toBe("invalid-input");
    second.dispose();
  });
  it("波形采集冻结 DBC 修订，只解码匹配报文并按该修订换算",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"wave-dbc-revision",scenarioId:"normal",seed:90});
    await runtime.connection.connect(runtime.scope,id("virtual-dut-a"));const wave=await loadWaveSignal(runtime);
    const first=await runtime.captures.start(runtime.scope,[wave.signal.id],"CAN1 · frozen DBC",[wave.signal.name],[wave.binding]);expect(first.ok).toBe(true);if(!first.ok)return;
    const edited={...wave.definition,messages:wave.definition.messages.map(message=>({...message,signals:message.signals.map(signal=>({...signal,factor:2}))}))};const saved=await runtime.definitions.save(runtime.scope,edited);expect(saved.ok&&saved.value.revision).toBe(2);
    await runtime.can.sendOnce(runtime.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,0,0,0,0,0,0,0]});await runtime.can.sendOnce(runtime.scope,{channel:"CAN1",canId:0x731,extended:false,data:[0]});
    const ended=await runtime.captures.stop(runtime.scope,first.value.id);expect(ended.ok).toBe(true);expect(ended.ok&&ended.value.signalBindings?.[0]?.definitionRevision).toBe(1);
    const frozenSamples=runtime.captures.querySamples(runtime.scope,first.value.id,0,Number.MAX_SAFE_INTEGER,10);expect(frozenSamples).toHaveLength(1);expect(frozenSamples[0]).toMatchObject({value:41,unit:"bar"});
    const stale=await runtime.captures.start(runtime.scope,[wave.signal.id],"CAN1 · stale revision",[wave.signal.name],[wave.binding]);expect(stale.ok).toBe(false);if(!stale.ok)expect(stale.error.code).toBe("conflict");
    const currentBinding={...wave.binding,definitionRevision:2};const second=await runtime.captures.start(runtime.scope,[wave.signal.id],"CAN1 · current DBC",[wave.signal.name],[currentBinding]);expect(second.ok).toBe(true);if(!second.ok)return;await runtime.can.sendOnce(runtime.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,0,0,0,0,0,0,0]});await runtime.captures.stop(runtime.scope,second.value.id);
    expect(runtime.captures.querySamples(runtime.scope,second.value.id,0,Number.MAX_SAFE_INTEGER,10)[0]?.value).toBe(161);runtime.dispose();
  });
  it("已有 v1 波形参考可导入，但缺少 DBC 修订绑定时比较明确返回 not-run",async()=>{
    const source=createVirtualRuntime({app:"engineering",namespace:"wave-v1-legacy-source",scenarioId:"normal",seed:94});
    await source.connection.connect(source.scope,id("virtual-dut-a"));const wave=await loadWaveSignal(source);
    const project=await source.projects.create(source.scope,"legacy-wave-reference");expect(project.ok).toBe(true);if(!project.ok)return;
    const baseline=await source.captures.start(source.scope,[wave.signal.id],"CAN1 · v1 baseline",[wave.signal.name],[wave.binding]);expect(baseline.ok).toBe(true);if(!baseline.ok)return;
    await source.can.sendOnce(source.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,0,0,0,0,0,0,0]});await source.captures.stop(source.scope,baseline.value.id);
    const reference=await source.waves.saveReference(source.scope,{name:"旧版 v1 参考",captureId:baseline.value.id,signalIds:[wave.signal.id],startAt:baseline.value.startedAt,endAt:baseline.value.startedAt+1000,alignmentOriginAt:baseline.value.startedAt,timeToleranceMs:100,allowedDelta:0,signalTolerances:[{signalId:wave.signal.id,allowedDelta:0}]});expect(reference.ok).toBe(true);if(!reference.ok)return;
    const legacyReference={...reference.value} as WaveReference;delete legacyReference.signalBindings;delete legacyReference.alignmentOriginAt;delete legacyReference.timeToleranceMs;delete legacyReference.samples;
    const saved=await source.projects.save(source.scope,{...project.value,definitions:[wave.definition],waveReferences:[legacyReference]});expect(saved.ok).toBe(true);
    const exported=await source.projects.exportJson(source.scope,project.value.projectId);expect(exported.ok).toBe(true);if(!exported.ok)return;source.dispose();
    const target=createVirtualRuntime({app:"engineering",namespace:"wave-v1-legacy-target",scenarioId:"empty",seed:95});const imported=await target.projects.importJson(target.scope,exported.value);expect(imported.ok).toBe(true);if(!imported.ok)return;const issues=await target.projects.validateReferences(target.scope,imported.value.projectId);expect(issues.ok).toBe(true);if(issues.ok){expect(issues.value).toHaveLength(1);expect(issues.value[0]).toMatchObject({kind:"wave",referenceId:reference.value.id});expect(issues.value[0]?.message).toContain("缺少比较所需的 DBC 修订、原始样本或对齐信息")}
    await target.connection.connect(target.scope,id("virtual-dut-a"));const capture=await target.captures.start(target.scope,[wave.signal.id],"CAN1 · current target",[wave.signal.name],[wave.binding]);expect(capture.ok).toBe(true);if(!capture.ok)return;
    await target.can.sendOnce(target.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,0,0,0,0,0,0,0]});await target.captures.stop(target.scope,capture.value.id);
    const compared=target.waves.evaluate(target.scope,reference.value.id,capture.value.id);expect(compared.ok).toBe(true);if(compared.ok)expect(compared.value).toMatchObject({verdict:"not-run",signals:[{sampleCount:0,missingSampleCount:1,verdict:"not-run"}]});
    const compareStep:TestStep={id:id("legacy-wave-step"),kind:"wave.compare",name:"比较旧版参考",input:{referenceId:reference.value.id,captureId:capture.value.id,expectedVerdict:"pass"}};
    const legacyCase={id:id("legacy-wave-case"),name:"旧参考不得判定",order:1,steps:[compareStep]};expect((await target.projects.save(target.scope,{...imported.value,cases:[legacyCase]})).ok).toBe(true);
    const run=await target.tests.run(target.scope,imported.value.projectId,legacyCase.id);expect(run.ok).toBe(true);if(run.ok){const finished=await waitRun(target,run.value.runId);expect(finished.verdict).toBe("not-run");expect(finished.steps[0]).toMatchObject({state:"unknown",verdict:"not-run"});expect(finished.steps[0]?.reason).toContain("不能形成比较判定")}
    target.dispose();
  });
  it("多信号参考在交换后按各自允许差值判定",async()=>{
    const source=createVirtualRuntime({app:"engineering",namespace:"wave-per-signal-source",scenarioId:"normal",seed:96});await source.connection.connect(source.scope,id("virtual-dut-a"));const wave=await loadWaveSignal(source);const temperature=wave.message.signals.find(signal=>signal.name==="Temperature");expect(temperature).toBeDefined();if(!temperature)return;
    const temperatureBinding:CaptureSignalBinding={...wave.binding,signalId:temperature.id,signalName:temperature.name,unit:temperature.unit};const signalIds=[wave.signal.id,temperature.id];const signalBindings=[wave.binding,temperatureBinding];const baseline=await source.captures.start(source.scope,signalIds,"CAN1 · 双信号基准",[wave.signal.name,temperature.name],signalBindings);expect(baseline.ok).toBe(true);if(!baseline.ok)return;await source.can.sendOnce(source.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,0,0,0,0,0,0,0]});await source.captures.stop(source.scope,baseline.value.id);
    const reference=await source.waves.saveReference(source.scope,{name:"压力与温度不同允许差",captureId:baseline.value.id,signalIds,startAt:baseline.value.startedAt,endAt:baseline.value.startedAt+1000,alignmentOriginAt:baseline.value.startedAt,timeToleranceMs:100,allowedDelta:99,signalTolerances:[{signalId:wave.signal.id,allowedDelta:0},{signalId:temperature.id,allowedDelta:3}]});expect(reference.ok).toBe(true);if(!reference.ok)return;expect(reference.value.signalTolerances).toEqual([{signalId:wave.signal.id,allowedDelta:0},{signalId:temperature.id,allowedDelta:3}]);
    const project=await source.projects.create(source.scope,"wave-per-signal-exchange");expect(project.ok).toBe(true);if(!project.ok)return;const saved=await source.projects.save(source.scope,{...project.value,definitions:[wave.definition],waveReferences:[reference.value]});expect(saved.ok).toBe(true);const exported=await source.projects.exportJson(source.scope,project.value.projectId);expect(exported.ok).toBe(true);if(!exported.ok)return;source.dispose();
    const target=createVirtualRuntime({app:"engineering",namespace:"wave-per-signal-target",scenarioId:"empty",seed:97});const imported=await target.projects.importJson(target.scope,exported.value);expect(imported.ok).toBe(true);if(!imported.ok)return;expect(await target.projects.validateReferences(target.scope,imported.value.projectId)).toMatchObject({ok:true,value:[]});await target.connection.connect(target.scope,id("virtual-dut-a"));const capture=await target.captures.start(target.scope,signalIds,"CAN1 · 双信号目标",[wave.signal.name,temperature.name],signalBindings);expect(capture.ok).toBe(true);if(!capture.ok)return;await target.can.sendOnce(target.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,4,0,0,0,0,0,0]});await target.captures.stop(target.scope,capture.value.id);
    const compared=target.waves.evaluate(target.scope,reference.value.id,capture.value.id);expect(compared.ok).toBe(true);if(compared.ok){expect(compared.value.verdict).toBe("fail");expect(compared.value.signals).toEqual([expect.objectContaining({signalId:wave.signal.id,allowedDelta:0,sampleCount:1,missingSampleCount:0,maxDelta:0,verdict:"pass"}),expect.objectContaining({signalId:temperature.id,allowedDelta:3,sampleCount:1,missingSampleCount:0,maxDelta:4,verdict:"fail"})])}
    const incompleteReference={...reference.value,signalTolerances:[{signalId:wave.signal.id,allowedDelta:0}]};const incompleteProject=await target.projects.save(target.scope,{...imported.value,waveReferences:[incompleteReference]});expect(incompleteProject.ok).toBe(true);const issues=await target.projects.validateReferences(target.scope,imported.value.projectId);expect(issues.ok&&issues.value.some(issue=>issue.kind==="wave"&&issue.message.includes("每信号允许差值不完整"))).toBe(true);const incompleteComparison=target.waves.evaluate(target.scope,reference.value.id,capture.value.id);expect(incompleteComparison.ok).toBe(true);if(incompleteComparison.ok)expect(incompleteComparison.value.verdict).toBe("not-run");target.dispose();
  });
  it("工程交换携带波形参考样本，TEST 前序采集到比较步骤可闭环",async()=>{
    const source=createVirtualRuntime({app:"engineering",namespace:"wave-project-source",scenarioId:"normal",seed:91});await source.connection.connect(source.scope,id("virtual-dut-a"));const wave=await loadWaveSignal(source);
    const project=await source.projects.create(source.scope,"wave-chain");expect(project.ok).toBe(true);if(!project.ok)return;
    const baseline=await source.captures.start(source.scope,[wave.signal.id],"CAN1 · baseline",[wave.signal.name],[wave.binding]);expect(baseline.ok).toBe(true);if(!baseline.ok)return;await source.can.sendOnce(source.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,0,0,0,0,0,0,0]});await source.captures.stop(source.scope,baseline.value.id);
    const reference=await source.waves.saveReference(source.scope,{name:"基准压力波形",captureId:baseline.value.id,signalIds:[wave.signal.id],startAt:baseline.value.startedAt,endAt:baseline.value.startedAt+1000,alignmentOriginAt:baseline.value.startedAt,timeToleranceMs:100,allowedDelta:0,signalTolerances:[{signalId:wave.signal.id,allowedDelta:0}]});expect(reference.ok).toBe(true);if(!reference.ok)return;
    const saved=await source.projects.save(source.scope,{...project.value,definitions:[wave.definition],waveReferences:[reference.value]});expect(saved.ok).toBe(true);const exported=await source.projects.exportJson(source.scope,project.value.projectId);expect(exported.ok).toBe(true);if(!exported.ok)return;source.dispose();
    const target=createVirtualRuntime({app:"engineering",namespace:"wave-project-target",scenarioId:"normal",seed:92});const imported=await target.projects.importJson(target.scope,exported.value);expect(imported.ok).toBe(true);if(!imported.ok)return;expect(await target.projects.validateReferences(target.scope,imported.value.projectId)).toMatchObject({ok:true,value:[]});
    await target.connection.connect(target.scope,id("virtual-dut-a"));const periodic=await target.can.startPeriodic(target.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,0,0,0,0,0,0,0]},20);expect(periodic.ok).toBe(true);if(!periodic.ok)return;
    const captureStep:TestStep={id:id("chain-capture-step"),kind:"wave.capture",name:"采集目标压力",input:{source:"CAN1",signalIds:[wave.signal.id],signalNames:[wave.signal.name],signalBindings:[wave.binding],durationMs:90}};
    const compareStep:TestStep={id:id("chain-compare-step"),kind:"wave.compare",name:"比较基准压力",input:{referenceId:reference.value.id,captureStepId:captureStep.id,targetTimeZeroMs:0,expectedVerdict:"pass"}};
    const caseValue={id:id("wave-chain-case"),name:"完整波形链",order:1,steps:[captureStep,compareStep]};const withCase=await target.projects.save(target.scope,{...imported.value,cases:[caseValue]});expect(withCase.ok).toBe(true);
    const run=await target.tests.run(target.scope,imported.value.projectId,caseValue.id);expect(run.ok).toBe(true);if(!run.ok)return;const finished=await waitRun(target,run.value.runId);await target.can.stopPeriodic(target.scope,periodic.value.taskId);
    expect(finished.verdict).toBe("pass");expect(finished.steps[0]?.actual).toMatchObject({state:"complete",signalBindings:[{definitionRevision:1}]});expect(finished.steps[1]?.actual).toMatchObject({verdict:"pass",signals:[{sampleCount:1,missingSampleCount:0,verdict:"pass"}]});target.dispose();
  });
  it("波形参考任何样本缺失都返回未判定而不隐式通过",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"wave-no-match",scenarioId:"normal",seed:93});await runtime.connection.connect(runtime.scope,id("virtual-dut-a"));const wave=await loadWaveSignal(runtime);
    const referenceCapture=await runtime.captures.start(runtime.scope,[wave.signal.id],"CAN1 · ref",[wave.signal.name],[wave.binding]);expect(referenceCapture.ok).toBe(true);if(!referenceCapture.ok)return;await runtime.can.sendOnce(runtime.scope,{channel:"CAN1",canId:0x730,extended:false,data:[0,0,0,0,0,0,0,0]});await runtime.captures.stop(runtime.scope,referenceCapture.value.id);
    const reference=await runtime.waves.saveReference(runtime.scope,{name:"missing-sample-reference",captureId:referenceCapture.value.id,signalIds:[wave.signal.id],startAt:referenceCapture.value.startedAt,endAt:referenceCapture.value.startedAt+1000,alignmentOriginAt:referenceCapture.value.startedAt,timeToleranceMs:0,allowedDelta:0,signalTolerances:[{signalId:wave.signal.id,allowedDelta:0}]});expect(reference.ok).toBe(true);if(!reference.ok)return;
    const targetCapture=await runtime.captures.start(runtime.scope,[wave.signal.id],"CAN1 · target",[wave.signal.name],[wave.binding]);expect(targetCapture.ok).toBe(true);if(!targetCapture.ok)return;await runtime.captures.stop(runtime.scope,targetCapture.value.id);
    const compared=runtime.waves.evaluate(runtime.scope,reference.value.id,targetCapture.value.id);expect(compared.ok).toBe(true);if(compared.ok)expect(compared.value).toMatchObject({verdict:"not-run",signals:[{sampleCount:0,missingSampleCount:1,verdict:"not-run"}]});runtime.dispose();
  });
  it("烧录任务通过手动虚拟时钟推进至完成或被停止",async()=>{
    const clock=new ManualClock(2000);const runtime=createVirtualRuntime({app:"module-lab",namespace:"flash-clock",scenarioId:"normal",seed:45,clock});
    const prepared=await runtime.flash.prepare(runtime.scope,{fileName:"virtual.hex",sizeBytes:8,target:"virtual target",channel:"CAN1"});expect(prepared.ok).toBe(true);if(!prepared.ok)return;
    expect((await runtime.flash.start(runtime.scope,prepared.value.taskId)).ok).toBe(true);await clock.advanceBy(1000);
    expect(runtime.flash.get(runtime.scope,prepared.value.taskId)?.state).toBe("completed");
    const stoppedTask=await runtime.flash.prepare(runtime.scope,{fileName:"stop.hex",sizeBytes:4,target:"virtual target",channel:"CAN1"});expect(stoppedTask.ok).toBe(true);if(!stoppedTask.ok)return;
    await runtime.flash.start(runtime.scope,stoppedTask.value.taskId);await runtime.flash.requestStop(runtime.scope,stoppedTask.value.taskId);await clock.advanceBy(1000);
    expect(runtime.flash.get(runtime.scope,stoppedTask.value.taskId)?.state).toBe("stopped");runtime.dispose();
  });
  it("TEST 烧录步骤每次都新建任务，任务完成不隐式产生功能 PASS",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"test-flash-fresh-task",scenarioId:"normal",seed:46});
    const project=await runtime.projects.create(runtime.scope,"烧录测试工程");expect(project.ok).toBe(true);if(!project.ok)return;
    const testCase={id:id("flash-run-case"),name:"重复执行烧录输入",order:1,steps:[{id:id("flash-run-step"),kind:"flash.run" as const,name:"前置烧录",input:{fileName:"EPB-virtual.hex",sizeBytes:128,target:"ECU virtual",channel:"CAN1"}}]};
    const saved=await runtime.projects.save(runtime.scope,{...project.value,cases:[testCase]});expect(saved.ok).toBe(true);if(!saved.ok)return;
    const taskIds:string[]=[];
    for(let index=0;index<2;index++){
      const accepted=await runtime.tests.run(runtime.scope,saved.value.projectId,testCase.id);expect(accepted.ok).toBe(true);if(!accepted.ok)return;
      const finished=await waitRun(runtime,accepted.value.runId);const step=finished.steps.find(value=>value.stepId===testCase.steps[0]!.id);
      expect(finished).toMatchObject({state:"completed",verdict:"not-run"});expect(step?.actual).toMatchObject({state:"completed",target:"ECU virtual",percent:100});expect(step?.reason).toContain("功能仍需独立判据");
      taskIds.push(String((step?.actual as {taskId?:string}|undefined)?.taskId));
    }
    expect(taskIds[0]).not.toBe(taskIds[1]);runtime.dispose();
  });
  it("TEST 烧录步骤故障注入保留失败任务而不形成合格结论",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"test-flash-failure",scenarioId:"flash-failure",seed:47});
    const project=await runtime.projects.create(runtime.scope,"烧录失败测试工程");expect(project.ok).toBe(true);if(!project.ok)return;
    const testCase={id:id("flash-failure-case"),name:"虚拟校验失败",order:1,steps:[{id:id("flash-failure-step"),kind:"flash.run" as const,name:"前置烧录",input:{fileName:"EPB-virtual.hex",sizeBytes:128,target:"ECU virtual",channel:"CAN1"}}]};
    const saved=await runtime.projects.save(runtime.scope,{...project.value,cases:[testCase]});expect(saved.ok).toBe(true);if(!saved.ok)return;
    const accepted=await runtime.tests.run(runtime.scope,saved.value.projectId,testCase.id);expect(accepted.ok).toBe(true);if(!accepted.ok)return;
    const finished=await waitRun(runtime,accepted.value.runId);expect(finished).toMatchObject({state:"failed",verdict:"fail"});expect(finished.steps[0]?.actual).toMatchObject({state:"failed",stage:"校验",percent:70});expect(finished.steps[0]?.reason).toContain("虚拟校验失败");runtime.dispose();
  });
  it("停止正在运行的 TEST 烧录会停止当前虚拟任务并保留 interrupted 结局",async()=>{
    const runtime=createVirtualRuntime({app:"engineering",namespace:"test-flash-stop",scenarioId:"normal",seed:48});
    const project=await runtime.projects.create(runtime.scope,"烧录停止工程");expect(project.ok).toBe(true);if(!project.ok)return;
    const testCase={id:id("flash-stop-case"),name:"停止虚拟烧录",order:1,steps:[{id:id("flash-stop-step"),kind:"flash.run" as const,name:"前置烧录",input:{fileName:"EPB-virtual.hex",sizeBytes:128,target:"ECU virtual",channel:"CAN1"}}]};
    const saved=await runtime.projects.save(runtime.scope,{...project.value,cases:[testCase]});expect(saved.ok).toBe(true);if(!saved.ok)return;
    let resolveTaskAccepted!:(taskId:string)=>void;const taskAccepted=new Promise<string>(resolve=>{resolveTaskAccepted=resolve});const off=runtime.flash.subscribe(runtime.scope,task=>{if(task.state==="accepted"){off();resolveTaskAccepted(task.taskId)}});
    const accepted=await runtime.tests.run(runtime.scope,saved.value.projectId,testCase.id);expect(accepted.ok).toBe(true);if(!accepted.ok){off();return;}
    const taskId=await taskAccepted;expect((await runtime.tests.requestStop(runtime.scope,accepted.value.runId,"operator-stop")).ok).toBe(true);
    const finished=await waitRun(runtime,accepted.value.runId);expect(finished).toMatchObject({state:"stopped",verdict:"interrupted"});expect(finished.detail).toContain("operator-stop");expect(finished.steps[0]?.state).toBe("stopped");expect(finished.steps[0]?.actual).toMatchObject({taskId,state:"stopped"});
    const records=await runtime.records.list(runtime.scope);expect(records.ok).toBe(true);if(records.ok)expect(records.value.some(value=>value.projectId===saved.value.projectId&&value.caseName===testCase.name&&value.verdict==="interrupted")).toBe(true);runtime.dispose();
  });
  it("调试运行在隔离快照中单步、运行到与继续，顺序和判据可重放",async()=>{
    const clock=new ManualClock(500);const runtime=createVirtualRuntime({app:"engineering",namespace:"debug-control",scenarioId:"normal",seed:51,clock});
    const project=await runtime.projects.create(runtime.scope,"debug");expect(project.ok).toBe(true);if(!project.ok)return;
    const testCase={id:id("debug-case"),name:"debug case",order:1,steps:[{id:id("debug-step-1"),kind:"assert" as const,name:"one",input:{actual:1,expected:1}},{id:id("debug-step-2"),kind:"assert" as const,name:"two",input:{actual:2,expected:2}},{id:id("debug-step-3"),kind:"assert" as const,name:"three",input:{actual:3,expected:3}}]};
    await runtime.projects.save(runtime.scope,{...project.value,cases:[testCase]});const started=await runtime.tests.startDebug(runtime.scope,project.value.projectId,testCase.id);expect(started.ok).toBe(true);if(!started.ok)return;
    await runtime.tests.step(runtime.scope,started.value.runId);await clock.advanceBy(30);let current=runtime.tests.get(runtime.scope,started.value.runId)!;expect(current.steps[0]?.verdict).toBe("pass");expect(current.steps[1]?.state).toBe("prepared");
    await runtime.tests.runTo(runtime.scope,started.value.runId,testCase.steps[1]!.id);await clock.advanceBy(40);current=runtime.tests.get(runtime.scope,started.value.runId)!;expect(current.steps[1]?.verdict).toBe("pass");expect(current.steps[2]?.state).toBe("prepared");
    await runtime.tests.resume(runtime.scope,started.value.runId);await clock.advanceBy(50);current=runtime.tests.get(runtime.scope,started.value.runId)!;expect(current.state).toBe("completed");expect(current.verdict).toBe("pass");runtime.dispose();
  });
  it("显式调试跳过只影响本次结果，不把跳过当成 PASS",async()=>{
    const clock=new ManualClock(700);const runtime=createVirtualRuntime({app:"engineering",namespace:"debug-skip",scenarioId:"normal",seed:52,clock});const project=await runtime.projects.create(runtime.scope,"skip");expect(project.ok).toBe(true);if(!project.ok)return;
    const testCase={id:id("skip-case"),name:"skip case",order:1,steps:[{id:id("skip-step"),kind:"assert" as const,name:"must run",input:{actual:1,expected:1}}]};await runtime.projects.save(runtime.scope,{...project.value,cases:[testCase]});const started=await runtime.tests.startDebug(runtime.scope,project.value.projectId,testCase.id);expect(started.ok).toBe(true);if(!started.ok)return;
    await runtime.tests.skip(runtime.scope,started.value.runId,testCase.steps[0]!.id,"scope check");await clock.advanceBy(40);const result=runtime.tests.get(runtime.scope,started.value.runId)!;expect(result.state).toBe("completed");expect(result.verdict).toBe("not-run");expect(result.steps[0]?.reason).toContain("正式测试内容未更改");expect(result.steps[0]?.eventSequenceFrom).toBeUndefined();expect(result.steps[0]?.eventSequenceTo).toBeUndefined();runtime.dispose();
  });
});
it("同 ID 周期帧按来源行独立启停，运行值不随输入草稿修改",async()=>{
 const clock=new ManualClock(1000);
 const r=createVirtualRuntime({app:"engineering",namespace:"can-row",scenarioId:"normal",seed:49,clock});
 try{
  const f={channel:"CAN1" as const,canId:0x7b0,extended:false,data:[1,2]};
  await r.connection.connect(r.scope,id("virtual-dut-a"));
  const a=await r.can.startPeriodic(r.scope,f,100,"a");
  f.data[0]=9;
  const b=await r.can.startPeriodic(r.scope,f,65,"b");
  expect(a.ok&&b.ok).toBe(true);
  if(!a.ok||!b.ok)return;
  expect(await r.can.startPeriodic(r.scope,f,100,"a")).toMatchObject({ok:false,error:{code:"conflict"}});
  await clock.advanceBy(200);
  const sent=()=>r.can.queryFrames(r.scope,0,200).filter(x=>x.direction==="tx");
  expect(sent().map(x=>[x.at,x.data[0]])).toEqual([[1065,9],[1100,1],[1130,9],[1195,9],[1200,1]]);
  await r.can.stopPeriodic(r.scope,b.value.taskId);
  await clock.advanceBy(100);
  expect(sent().slice(5).map(x=>x.sourceTaskId)).toEqual([a.value.taskId]);
  await r.can.stopAll(r.scope);
  await clock.advanceBy(200);
  expect(sent()).toHaveLength(6);
 }finally{r.dispose()}
});
