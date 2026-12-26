import {it,expect} from "vitest";
import {environmentStep,id,inspectProgram,copyTestSteps,type TestStep,type Outcome} from "@autotest/contracts";
import {createVirtualRuntime,ManualClock} from "./index.js";
import {MemoryStore} from "./storage.js";

function value<T>(r:Outcome<T>){if(!r.ok)throw Error(r.error.message);return r.value}
const frame={channel:"CAN1" as const,canId:0x7b0,data:[0xff,0xee],extended:false};
async function setup(label:string,scenarioId="normal",expected=1){
 const clock=new ManualClock(0);
 const r=createVirtualRuntime({app:"engineering",scenarioId,clock,namespace:label,storage:new MemoryStore(label),seed:75});
 const s=r.scope;
 value(await r.connection.connect(s,id("virtual-dut-a")));
 const tasks=await Promise.all([65,100,80].map(async(period,i)=>value(await r.can.startPeriodic(s,{...frame,data:[i,1]},period,"manual"+i))));
 const children:TestStep[]=[
  {id:id("wait"),name:"动作期间",kind:"can.wait",input:{milliseconds:1200}},
  {id:id("check"),name:"检查",kind:"assert",input:{actual:1,expected}}
 ];
 const group=environmentStep(tasks,children,id("environment"));
 await r.can.stopAll(s);
 const p=value(await r.projects.create(s,label));
 const c={id:id("c"),order:1,name:"环境",steps:[group]};
 const project=value(await r.projects.save(s,{...p,cases:[c]}));
 const run=async()=>value(await r.tests.run(s,p.projectId,c.id)).runId;
 return {r,s,clock,project,c,run,group};
}
for(const expected of [1,2])it("只停止本次用例的三个同 ID 周期，判据 "+expected,async()=>{
 const {r,s,clock,run}=await setup("scope"+expected,"normal",expected);
 try{
  const keep=value(await r.can.startPeriodic(s,{...frame,channel:"CAN0"},70,"keep"));
  const runId=await run();
  await clock.advanceBy(300);
  expect(r.can.periodicTasks(s).filter(t=>t.ownerRunId===runId)).toHaveLength(3);
  expect((await r.can.startPeriodic(s,frame,20)).ok).toBe(false);
  await clock.advanceBy(1400);
  const end=r.tests.get(s,runId)!;
  expect(end.verdict).toBe(expected===1?"pass":"fail");
  expect(r.can.periodicTasks(s).map(t=>t.taskId)).toEqual([keep.taskId]);
  const rows=(end.steps[0]!.actual as {periodic:{sent:number}[]}).periodic;
  expect(rows.every(x=>x.sent>=12)).toBe(true);
  const at=r.can.frameStats(s).latestSequence;
  await clock.advanceBy(500);
  expect(r.can.queryFrames(s,at,100).every(f=>f.sourceTaskId===keep.taskId)).toBe(true);
 }finally{r.dispose()}
});
for(const mode of ["stop","connection-loss","stop-all","disconnect"])it("打开周期后中止并释放 · "+mode,async()=>{
 const {r,s,clock,run}=await setup(mode,mode==="connection-loss"?mode:"normal");
 try{
  const rid=await run();await clock.advanceBy(90);expect(r.can.periodicTasks(s)).toHaveLength(3);
  if(mode==="stop")await r.tests.requestStop(s,rid,"中断");
  if(mode==="stop-all")await r.can.stopAll(s);
  if(mode==="disconnect")await r.connection.disconnect(s);
  await clock.advanceBy(1600);
  expect(r.can.periodicTasks(s)).toHaveLength(0);
  expect(r.tests.get(s,rid)?.verdict).toBe("interrupted");
 }finally{r.dispose()}
});
it("冲突不抢占手动周期，无效参数阻止交接，子步骤复制保留独立身份",async()=>{
 const {r,s,clock,project,c,group,run}=await setup("conflict");
 try{
  const active=value(await r.can.startPeriodic(s,frame,100));
  const rid=await run();await clock.advanceBy(150);await clock.advanceBy(100);
  expect(r.tests.get(s,rid)?.verdict).toBe("fail");
  expect(r.can.periodicTasks(s)).toEqual([active]);
  expect(inspectProgram({...project,cases:[{...c,steps:[{...group,input:{frames:[{...frame,intervalMs:1}]}}]}]}).errors.join()).toContain("10 ms");
  let n=0;
  const duplicate=copyTestSteps([group],()=>id("copy"+(++n)))[0]!;
  expect(duplicate.children?.[0]?.id).not.toBe(group.children?.[0]?.id);
  expect(duplicate.input.frames).not.toBe(group.input.frames);
 }finally{r.dispose()}
});
