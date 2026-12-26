import { expect, it } from "vitest";
import { id, type DemoProject } from "@autotest/contracts";
import { createVirtualRuntime, ManualClock } from "./index.js";

it("keeps identical IDs separate across bus, direction and format, and observes a clear boundary",async()=>{
 const rt=createVirtualRuntime({app:"engineering",namespace:"isolation-frames",scenarioId:"normal",seed:22,clock:new ManualClock(1)});
 try{
  await rt.connection.connect(rt.scope,id("virtual-dut-a"));
  for(const channel of ["CAN0","CAN1"] as const){
    for(const extended of [false,true]){
      await rt.can.sendOnce(rt.scope,{channel,canId:0x512,extended,data:[2,3]});
    }
  }
  const rows=rt.can.queryAggregates(rt.scope).filter(row=>row.canId===0x512);
  expect(rows).toHaveLength(6);
  expect(rows.every(r=>r.count===1)).toBe(true);
  expect(rt.can.queryAggregates(rt.scope,rt.can.frameStats(rt.scope).latestSequence)).toHaveLength(0);
 }finally{rt.dispose()}
});

it("prevents a second scan and station remapping from replacing the active product",async()=>{
 const rt=createVirtualRuntime({app:"production",namespace:"isolation-scan",scenarioId:"preparation-hold",seed:23,clock:new ManualClock(1)});
 try{
  const p:DemoProject={schemaVersion:1,projectId:id("project-1"),name:"EPB",matchMarkers:["EPB"],createdAt:1,updatedAt:1,definitions:[],waveReferences:[],cases:[{id:id("case-1"),name:"test",order:1,steps:[{id:id("step-1"),kind:"assert",name:"test",input:{actual:0,expected:0}}]}]};
  const station={stationName:"A",mappings:[{id:id("map-1"),marker:"EPB",projectId:p.projectId}]};
  const port=rt.production,s=rt.scope;
  await rt.projects.importJson(s,JSON.stringify(p));
  await port.configureStation(s,station);
  await port.scan(s,"EPB-001");
  expect((await port.pressStart(s)).ok).toBe(true);
  expect(await port.scan(s,"EPB-002")).toMatchObject({ok:false,error:{code:"conflict"}});
  expect(await port.configureStation(s,station)).toMatchObject({ok:false,error:{code:"conflict"}});
  expect(port.get(s).productId).toBe("EPB-001");
  await port.requestStop(s,"停止");
  expect((await port.scan(s,"EPB-002")).ok).toBe(true);
  await port.configureStation(s,{...station,mappings:[]});
  expect((await port.pressStart(s)).ok).toBe(false);
 }finally{rt.dispose()}
});
