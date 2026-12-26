import {it,expect} from "vitest";
import {createVirtualRuntime,ManualClock} from "./index.js";
import {id,inspectProgram,type Outcome,type TestStep} from "@autotest/contracts";
import {MemoryStore} from "./storage.js";
function value<T>(r:Outcome<T>){if(!r.ok)throw Error(r.error.message);return r.value}
async function bench(namespace="motors"){
 const clock=new ManualClock(10000);
 const rt=createVirtualRuntime({app:"engineering",namespace,storage:new MemoryStore(namespace),scenarioId:"normal",seed:42,clock});
 const s=rt.scope;
 value(await rt.connection.connect(s,id("virtual-dut-a")));
 const def=value(await rt.definitions.load(s,'BO_ 801 Motor: 8 ECU\n SG_ L : 0|16@1+ (0.01,0) [0|50] "A" ECU\n SG_ R : 16|16@1+ (0.01,0) [0|50] "A" ECU',"measured.dbc"));
 const msg=def.messages[0]!;
 const bindings=msg.signals.map(sig=>({signalName:sig.name,signalId:sig.id,unit:sig.unit,definitionId:def.id,definitionRevision:def.revision,messageId:msg.id,channel:"CAN1" as const}));
 const ids=bindings.map(b=>b.signalId);
 const start=async()=>value(await rt.captures.start(s,ids,"CAN1",["L","R"],bindings));
 const acquire=async(mask:number)=>{
  const c=await start();const pending=rt.captures.press(s,c.id,mask);
  await clock.advanceBy(600);value(await pending);
  return value(await rt.captures.stop(s,c.id));
 };
 return {rt,s,clock,def,bindings,ids,start,acquire};
}
it("按键产生可回查的 RX。更换触发键后两路都能报出实际偏差",async()=>{
 const {rt,s,clock,ids,acquire}=await bench();
 const c=await acquire(1);
 expect(c.sampleCount).toBe(62);
 const samples=rt.captures.querySamples(s,c.id,0,Infinity,1000);
 const peak=samples.find(x=>x.value===8.6)!;
 const frame=rt.can.queryFrames(s,0,100).find(f=>f.sequence===peak.sourceFrameSequence);
 expect(frame).toMatchObject({direction:"rx",channel:"CAN1",canId:801,data:[92,3,0,0,1,0,0,0]});
 expect(rt.bench.get(s).keys).toBe(0);
 const ref=value(await rt.waves.saveReference(s,{name:"动作全段",captureId:c.id,startAt:c.startedAt,endAt:c.startedAt+600,alignmentOriginAt:c.startedAt+80,signalIds:ids,timeToleranceMs:0,allowedDelta:0.25,signalTolerances:ids.map(signalId=>({signalId,allowedDelta:0.25}))}));
 const match=await acquire(1),other=await acquire(2);
 expect(value(rt.waves.evaluate(s,ref.id,match.id,80)).verdict).toBe("pass");
 const diff=value(rt.waves.evaluate(s,ref.id,other.id,80));
 expect(diff.verdict).toBe("fail");expect(diff.signals[0]).toMatchObject({sampleCount:31,maxDelta:8.6,peak:0,worstAtMs:0});
 expect(diff.signals[1]?.maxDelta).toBeCloseTo(7.74);
 const loose=ids.map(signalId=>({signalId,allowedDelta:9}));
 expect(value(rt.waves.evaluate(s,ref.id,other.id,80,loose)).verdict).toBe("pass");
 expect(value(rt.waves.evaluate(s,ref.id,other.id,80)).verdict).toBe("fail");
 expect(value(rt.waves.evaluate(s,ref.id,match.id,0)).verdict).toBe("not-run");
 rt.dispose();expect(clock.pendingCount()).toBe(0);
});
it("同步动作中禁止抢键，停止和断线都能释放按键",async()=>{
 const {rt,s,clock,start}=await bench();
 for(const cancel of [true,false]){
  const c=await start();let stop=false;
  const pending=rt.captures.press(s,c.id,3,()=>stop);
  await clock.advanceBy(80);
  expect(rt.bench.get(s).keys).toBe(3);
  expect((await rt.bench.operate(s,"key",{mask:1})).ok).toBe(false);
  if(cancel)stop=true;else await rt.connection.disconnect(s);
  await clock.advanceBy(60);
  expect((await pending).ok).toBe(false);expect(rt.bench.get(s).keys).toBe(0);
  expect(rt.captures.list(s).find(v=>v.id===c.id)?.state).toBe("interrupted");
 }
 rt.dispose();
});
it("旧帧不能替本次 DBC 判定，删除采集后不允许带着悬空比较进入生产",async()=>{
 const {rt,s,clock,def,bindings,acquire}=await bench();
 await acquire(1);
 const p=value(await rt.projects.create(s,"matrix"));
 const step:TestStep={id:id("check"),name:"左电流",kind:"assert",input:{...bindings[0],expected:0}};
 const testCase={id:id("case"),name:"断开输入",order:1,steps:[step]};
 const saved=value(await rt.projects.save(s,{...p,definitions:[def],cases:[testCase]}));
 expect(inspectProgram(saved).errors).toEqual([]);
 const run=value(await rt.tests.run(s,saved.projectId,testCase.id));
 await clock.advanceBy(600);
 expect(rt.tests.get(s,run.runId)?.steps[0]).toMatchObject({state:"unknown",verdict:"not-run"});
 const broken:TestStep={id:id("orphan"),kind:"wave.compare",name:"检查",input:{captureStepId:"deleted",expectedVerdict:"pass"}};
 expect(inspectProgram({...saved,cases:[{...testCase,steps:[broken]}]}).errors.join(" ")).toContain("前面的采集步骤");
 rt.dispose();
});

it("显示滞后时同步采集补齐已到期的 CAN 样点，不再逐点排队等待零延时定时器",async()=>{
 const {rt,s,clock,start}=await bench();
 try{
  const c=await start();
  const press=rt.captures.press(s,c.id,1);
  // Simulate a delayed browser callback without changing the sampler's 20 ms time base.
  const now=clock.now.bind(clock);
  clock.now=()=>now()+500;
  await clock.advanceBy(20);
  const frames=()=>rt.can.queryFrames(s,0,100).filter(f=>f.canId===0x321);
  expect(frames()).toHaveLength(27);
  await clock.advanceBy(80);
  value(await press);
  expect(frames().map(f=>f.at)).toEqual(Array.from({length:31},(_,i)=>c.startedAt+i*20));
  expect(value(await rt.captures.stop(s,c.id)).sampleCount).toBe(62);
 }finally{rt.dispose()}
});

for(const mode of ["pass","wrong-key","interrupt"]){
 it("三个周期共用一个按键采集窗口 · "+mode,async()=>{
  const {rt,s,clock,def,bindings,ids,acquire}=await bench("motor-periods-"+mode);
  try{
   const c=await acquire(1);
   const ref=value(await rt.waves.saveReference(s,{name:"左电机",captureId:c.id,startAt:c.startedAt,endAt:c.startedAt+600,
    alignmentOriginAt:c.startedAt,signalIds:ids,timeToleranceMs:0,allowedDelta:0.25,
    signalTolerances:ids.map(signalId=>({signalId,allowedDelta:0.25}))}));
   const frames=[65,80,100].map((intervalMs,i)=>({intervalMs,channel:"CAN1",extended:false,canId:0x500+i,data:[i,0]}));
   const capture:TestStep={id:id("sample"),kind:"wave.capture",name:"电流",input:{
    signalIds:ids,signalBindings:bindings,signalNames:["L","R"],source:"CAN1",keyMask:mode==="wrong-key"?2:1,durationMs:600}};
   const compare:TestStep={id:id("judge"),kind:"wave.compare",name:"判定",input:{captureStepId:capture.id,referenceId:ref.id,expectedVerdict:"pass"}};
   const group:TestStep={id:id("group"),kind:"can.periodic",name:"环境",input:{frames},children:[capture,compare]};
   const p=value(await rt.projects.create(s,"motor-periods"));
   const tc={id:id("case"),name:"周期与电流",order:1,steps:[group]};
   const saved=value(await rt.projects.save(s,{...p,definitions:[def],waveReferences:[ref],cases:[tc]}));
   expect(inspectProgram(saved).errors).toEqual([]);
   const first=rt.can.frameStats(s).latestSequence;
   const run=value(await rt.tests.run(s,saved.projectId,tc.id));
   await clock.advanceBy(220);
   expect(rt.can.periodicTasks(s)).toHaveLength(3);
   expect(rt.bench.get(s).keys).toBe(capture.input.keyMask);
   if(mode==="interrupt")await rt.tests.requestStop(s,run.runId,"停止");
   await clock.advanceBy(900);
   const end=rt.tests.get(s,run.runId)!;
   expect(end.verdict).toBe(mode==="interrupt"?"interrupted":mode==="wrong-key"?"fail":"pass");
   expect(rt.can.periodicTasks(s)).toHaveLength(0);
   expect(rt.bench.get(s).keys).toBe(0);
   const seen=rt.can.queryFrames(s,first,500);
   const rx=seen.filter(f=>f.direction==="rx"&&f.canId===0x321);
   if(mode==="interrupt"){expect(rx.length).toBeLessThan(31);return}
   expect(rx).toHaveLength(31);
   for(const frame of frames){
    const tx=seen.filter(f=>f.direction==="tx"&&f.canId===frame.canId);
    expect(tx[0]!.sequence).toBeLessThan(rx[0]!.sequence);
    expect(tx.at(-1)!.at).toBeGreaterThanOrEqual(rx.at(-1)!.at-frame.intervalMs);
    expect(tx.slice(1).every((f,i)=>f.at-tx[i]!.at===frame.intervalMs)).toBe(true);
   }
   expect(end.steps[0]!.endedAt!).toBeGreaterThanOrEqual(end.steps[2]!.endedAt!);
  }finally{rt.dispose()}
 });
}
