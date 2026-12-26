import {buildFiveCaseExample} from "../../apps/engineering/src/Example.js";
import {expect,it} from "vitest";
import {createVirtualRuntime} from "@autotest/virtual";
import {editLimits,id,inspectProgram,projectChanges,reviseDbc,waveRows,type DemoProject,type Outcome} from "@autotest/contracts";
import example from "../../apps/engineering/src/EPB-21.autotest-project.json?raw";

const fresh=()=>JSON.parse(example) as DemoProject;
function value<T>(v:Outcome<T>):T{if(!v.ok)throw new Error(v.error.message);return v.value}
const revision=(p:DemoProject,convert=true,text?:string)=>{
 const d=p.definitions[0]!;
 return reviseDbc(p,d,text??d.rawText!.replace("(0.01,0)","(0.012,0)"),convert,k=>id(k+"-"+crypto.randomUUID()),1);
};
it("rejects broken signal matches, units, overlapping identities and malformed DBC without changing the project",()=>{
 const p=fresh(),old=p.definitions[0]!.rawText!;
 for(const text of [old.replace("Mot_L_current","Mot_renamed"),old.replace('"A"','"mA"'),old.replace("0|16","1|16"),old.replace("0.01","0"),old.replace("0.01","bad"),old+old]){
  expect(revision(p,true,text).ok).toBe(false);
 }
 expect(p).toEqual(fresh());
});
it("keeps source and tolerance separate, preserves unrelated signals, and handles consecutive calibrations",()=>{
 const p=fresh(),a=value(revision(p)),oldRows=waveRows(p);
 expect(a.affected).toContain("左电机电流");
 expect(a.affected).not.toContain("右电机电流");
 expect(inspectProgram(a.next).errors).toEqual([]);
 expect(waveRows(a.next).map(v=>v.peak)).toEqual([10.32,7.74]);
 expect(oldRows.map(v=>v.peak)).toEqual([8.6,7.74]);
 const held=value(revision(p,false)).next;
 const later=value(revision(held,true,held.definitions[0]!.rawText!.replace("(0.012,0)","(0.02,1)")));
 expect(waveRows(later.next).map(v=>v.peak)).toEqual([18.2,7.74]);
 const b=value(revision(a.next,true,a.next.definitions[0]!.rawText!.replace("(0.012,0)","(0.02,1)")));
 expect(waveRows(b.next).map(v=>v.peak)).toEqual([18.2,7.74]);
 expect(b.next.definitions[0]?.revision).toBe(4);
 expect(inspectProgram(b.next).errors).toEqual([]);
 const c=editLimits(b.next,new Map([[oldRows[0]!.key,0.12]]));
 expect(projectChanges(b.next,c)).toEqual(["左电机电流 · Mot_L_current 偏差 ±0.25 → ±0.12 A"]);
 expect(waveRows(b.next)[0]?.limit).toBe(0.25);
 expect(p).toEqual(fresh());
});
it("uses saved DBC and reference per project even when another copy or standalone editor is active",async()=>{
 const r=createVirtualRuntime({app:"engineering",namespace:"epb-mutation",scenarioId:"normal",seed:234});
 const s=r.scope;
 try{
  await r.connection.connect(s,id("virtual-dut-a"));
  const p=value(await r.projects.importJson(s,example));
  const copy=value(await r.projects.clone(s,p.projectId,"副本"));
  const kept=value(revision(copy,false)).next;
  value(await r.projects.save(s,kept));
  const standalone=value(await r.definitions.save(s,kept.definitions[0]!));
  expect(standalone.revision).toBe(4);
  const run=async(project:DemoProject,index:number)=>{
   const accepted=value(await r.tests.run(s,project.projectId,project.cases[index]!.id));
   for(let n=0;n<400;n++){
    const result=r.tests.get(s,accepted.runId);
    if(result&&["completed","failed","unknown","stopped"].includes(result.state))return result;
    await new Promise(resolve=>setTimeout(resolve,30));
   }
   throw Error("run timeout");
  };
  const mismatch=await run(kept,1);
  expect(mismatch.verdict).toBe("fail");
  expect((mismatch.steps.at(-1)?.actual as {maxDelta:number}).maxDelta).toBeCloseTo(1.72);
  expect((await run(kept,2)).verdict).toBe("pass");
  expect((await run(p,1)).verdict).toBe("pass");
  const corrected=value(revision(copy,true)).next;
  const exact=editLimits(corrected,new Map([[waveRows(corrected)[0]!.key,0]]));
  const converted=value(await r.projects.save(s,exact));
  const result=await run(converted,1);
  expect(result.verdict).toBe("pass");
  expect((result.steps.at(-1)?.actual as {maxDelta:number}).maxDelta).toBe(0);
  expect((await run(p,1)).verdict).toBe("pass");
 }finally{r.shutdown()}
},90000);

it("opens a separate five-case copy without colliding with an earlier station marker",()=>{
 const p=fresh(),other=buildFiveCaseExample(p);
 expect(other.projectId).not.toBe(p.projectId);
 expect(other.matchMarkers).toEqual(["EPB-25"]);
 expect(inspectProgram(other).errors).toEqual([]);
 expect(waveRows(other).map(r=>[r.action,r.limit])).toEqual([["K1",0.17],["K2",0.25],["K1",0.12],["K1 + K2",0.15]]);
 expect(p).toEqual(fresh());
});

it("round trips a recalibrated reference through the production exchange schema",async()=>{
 const line=createVirtualRuntime({app:"production",namespace:"epb-exchange-revision",scenarioId:"normal",seed:54});
 try{
  const p=fresh();
  const old=value(await line.projects.importJson(line.scope,example));
  const next={...value(revision(p)).next,updatedAt:old.updatedAt+1};
  const incoming=value(await line.projects.importJson(line.scope,JSON.stringify(next),old.projectId));
  expect(waveRows(incoming).map(r=>r.peak)).toEqual([10.32,7.74]);
  expect(waveRows(old).map(r=>r.peak)).toEqual([8.6,7.74]);
  value(await line.projects.importJson(line.scope,JSON.stringify(buildFiveCaseExample(p))));
 }finally{line.shutdown()}
});
