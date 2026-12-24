import{describe,expect,it}from"vitest";
import{id}from"@autotest/contracts";
import{ManualClock,createVirtualRuntime}from"./index.js";

describe("deterministic virtual clock",()=>{
 it("runs scheduled callbacks by due time and stable registration order",async()=>{
  const clock=new ManualClock(100);const calls:string[]=[];clock.setTimeout(()=>{calls.push("late")},20);clock.setTimeout(()=>{calls.push("early-a")},10);clock.setTimeout(()=>{calls.push("early-b")},10);
  await clock.advanceBy(9);expect(calls).toEqual([]);await clock.advanceToNext();expect(calls).toEqual(["early-a","early-b"]);await clock.advanceBy(10);expect(calls).toEqual(["early-a","early-b","late"]);expect(clock.now()).toBe(120);expect(clock.pendingCount()).toBe(0);
 });
 it("advances an entire production path without wall-clock waits and preserves explicit test verdict",async()=>{
  const clock=new ManualClock(1000);const runtime=createVirtualRuntime({app:"production",namespace:"manual-clock-production",scenarioId:"normal",seed:83,clock});
  const created=await runtime.projects.create(runtime.scope,"EPB deterministic");expect(created.ok).toBe(true);if(!created.ok)return;
  const testCase={id:id("case-deterministic"),name:"pressure check",order:1,steps:[{id:id("step-deterministic"),kind:"assert" as const,name:"explicit check",input:{actual:1,expected:1}}]};
  await runtime.projects.save(runtime.scope,{...created.value,matchMarkers:["EPB"],cases:[testCase]});await runtime.production.configureStation(runtime.scope,{stationName:"ST-CLK",mappings:[{id:id("map-clock"),marker:"EPB",projectId:created.value.projectId}]});
  const scan=await runtime.production.scan(runtime.scope,"EPB-UNIT-009");expect(scan.ok&&scan.value.phase).toBe("waiting-start");await runtime.production.pressStart(runtime.scope);
  await clock.advanceBy(3000);
  const final=runtime.production.get(runtime.scope);expect(final.phase).toBe("finished");expect(final.verdict).toBe("pass");expect(clock.now()).toBe(4000);
  const entries=await runtime.records.list(runtime.scope);expect(entries.ok&&entries.value.some(x=>x.productId==="EPB-UNIT-009"&&x.verdict==="pass")).toBe(true);runtime.dispose();
 });
});
