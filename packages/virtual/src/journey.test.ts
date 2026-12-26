import {it,expect} from "vitest";
import {id,type DemoProject} from "@autotest/contracts";
import {createVirtualRuntime,ManualClock} from "./index.js";
const sample:DemoProject={
 schemaVersion:1,projectId:id("zero"),name:"EPB",matchMarkers:["EPB"],createdAt:10,updatedAt:10,definitions:[],waveReferences:[],
 preFlash:{fileName:"virtual.bin",target:"EPB"},
 cases:[
  {id:id("one"),name:"响应核验",order:1,steps:[{id:id("send"),kind:"can.send",name:"请求",input:{channel:"CAN1",canId:0x321,extended:false,data:[1,2],expectedResponse:[0x50,2]}}]},
  {id:id("two"),name:"按键反馈",order:2,steps:[{id:id("key"),name:"按下 K1",kind:"bench.key",input:{mask:1,expectedKeys:1}}]}
 ]
};
function open(namespace:string,app:"engineering"|"production"="production",scenarioId="normal"){
 return createVirtualRuntime({app,namespace,scenarioId,clock:new ManualClock(100),seed:81});
}
type Rt=ReturnType<typeof open>;
async function load(rt:Rt,p:DemoProject){
 expect((await rt.projects.importJson(rt.scope,JSON.stringify(p))).ok).toBe(true);
 await rt.production.configureStation(rt.scope,{stationName:"A",mappings:[{id:id("m"),marker:"EPB",projectId:p.projectId}]});
 return rt.production.scan(rt.scope,"EPB-001");
}
async function finish(rt:Rt){
 for(let i=0;i<600;i++){
  await rt.clock.advanceBy?.(20);
  const s=rt.production.get(rt.scope);
  if(["finished","blocked","stopped"].includes(s.phase))return s;
 }
 throw Error("did not terminate");
}
it("rejects an empty job before start",async()=>{
 const rt=open("empty-job");await load(rt,{...sample,cases:[]});
 expect(rt.production.get(rt.scope).phase).toBe("blocked");
 expect((await rt.production.pressStart(rt.scope)).ok).toBe(false);rt.dispose();
});
it("retains both projects after restarting with the same seed",async()=>{
 const a=open("restart","engineering");
 const p=await a.projects.create(a.scope,"EPB A");a.dispose();
 const b=open("restart","engineering");
 const q=await b.projects.create(b.scope,"EPB B");
 expect(p.ok&&q.ok&&p.value.projectId!==q.value.projectId).toBe(true);
 const list=await b.projects.list(b.scope);expect(list.ok&&list.value.length).toBe(2);b.dispose();
});
it("takes observed bytes from this response, never from TX or another run",async()=>{
 for(const [channel,expectedResponse,result] of [["CAN1",[0x50,2],"pass"],["CAN1",[0x50,0],"fail"],["CAN0",[1,2],"fail"]] as const){
  const rt=open("read-"+channel+expectedResponse);
  const p=structuredClone(sample);
  Object.assign(p.cases[0]!.steps[0]!.input,{channel,expectedResponse});
  await load(rt,p);
  await rt.production.pressStart(rt.scope);
  const final=await finish(rt);
  expect(final.verdict).toBe(result);expect(final.flashPercent).toBe(100);
  expect(final.cases.map(c=>c.verdict)).toEqual([result,"pass"]);
  rt.dispose();
 }
});
it("releases virtual fixture, keys and ignition on failed preflash",async()=>{
 const rt=open("abort-job","production","flash-failure");
 await load(rt,sample);await rt.production.pressStart(rt.scope);
 expect((await finish(rt)).verdict).toBe("fail");
 expect(rt.bench.get(rt.scope)).toMatchObject({ign:false,keys:0,fixtures:[false,false]});rt.dispose();
});
it("runs an engineering snapshot and a production recheck, preserving earlier evidence",async()=>{
 const eng=open("eng-all","engineering"),line=open("line-all");
 await eng.projects.importJson(eng.scope,JSON.stringify(sample));
 const run=await eng.program.run(eng.scope,sample.projectId);
 expect(run.ok).toBe(true);
 await eng.projects.save(eng.scope,{...sample,cases:[]});
 expect((await finish(eng)).verdict).toBe("pass");
 await load(line,sample);
 for(let n=0;n<2;n++){
  await line.production.scan(line.scope,"EPB-001");
  await line.production.pressStart(line.scope);
  const s=await finish(line);expect(s.flashPercent).toBe(100);expect(s.verdict).toBe("pass");
 }
 const rows=await line.records.list(line.scope);
 expect(rows.ok&&rows.value.filter(x=>!x.caseName&&x.productId==="EPB-001").length).toBe(2);
 await line.production.scan(line.scope,"EPB-001");
 const revision=JSON.stringify({...sample,updatedAt:99});
 expect((await line.projects.importJson(line.scope,revision)).ok).toBe(false);
 expect((await line.projects.importJson(line.scope,revision,sample.projectId)).ok).toBe(true);
 expect((await line.production.pressStart(line.scope)).ok).toBe(false);
 expect(rows.ok&&rows.value[0]?.sourceSnapshot?.projectUpdatedAt).toBe(10);
 eng.dispose();line.dispose();
});
it("remaps capture references inside a copied branch without changing its external reference",async()=>{
 const rt=open("clone-capture","engineering");
 const p:DemoProject={...sample,cases:[{...sample.cases[0]!,steps:[
  {id:id("repeat"),name:"循环采集",kind:"loop",input:{count:2},children:[
   {id:id("capture"),kind:"wave.capture",name:"电流",input:{durationMs:60}},
   {id:id("compare"),kind:"wave.compare",name:"比较电流",input:{captureStepId:"capture",referenceId:"ref-current"}}
  ]}
 ]}]};
 expect((await rt.projects.importJson(rt.scope,JSON.stringify(p))).ok).toBe(true);
 const result=await rt.projects.clone(rt.scope,p.projectId,"副本");
 if(!result.ok)throw new Error(result.error.message);
 const children=result.value.cases[0]!.steps[0]!.children!;
 expect(children[0]!.id).not.toBe("capture");
 expect(children[1]!.input.captureStepId).toBe(children[0]!.id);
 expect(children[1]!.input.referenceId).toBe("ref-current");
 expect(p.cases[0]!.steps[0]!.children![1]!.input.captureStepId).toBe("capture");
 rt.dispose();
});
