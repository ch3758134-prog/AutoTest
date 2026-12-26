import {it,expect,vi} from "vitest";
import {composeEngineering} from "../../apps/engineering/src/composition.js";
import {composeProduction} from "../../apps/production/src/composition.js";
import {createCapabilityRegistry,registerCoreModules,registerModuleLabCapabilities} from "@autotest/features";

it("builds independent registries in one process and restricts ports by application",async()=>{
 const a=composeEngineering("compose-a"),b=composeEngineering("compose-b");
 const p=composeProduction("","compose-p","compose-station");
 try{
  expect(a.registry).not.toBe(b.registry);
  expect(a.ports.can).not.toBe(b.ports.can);
  expect(a.runtime.scope.app).toBe("engineering");
  expect(p.runtime.scope.app).toBe("production");
  expect(a.ports).not.toHaveProperty("production");
  expect(p.runtime).not.toHaveProperty("bench");
  expect(p.runtime).not.toHaveProperty("can");
  const lab=createCapabilityRegistry("module-lab");
  registerCoreModules(lab);
  registerModuleLabCapabilities(lab);
  expect(lab.findCapability("can.frame-delta")).toBeDefined();
  expect(a.registry.findCapability("can.frame-delta")).toBeUndefined();
  expect(()=>registerModuleLabCapabilities(a.registry)).toThrow(/unavailable/);
  expect(()=>registerCoreModules(a.registry)).toThrow(/Duplicate/);
  expect(()=>lab.findCapability("can.observe")!.create({scope:a.runtime.scope,ports:a.ports})).toThrow(/scope/);
  const dispose=vi.fn();
  a.registry.registerCapability({capabilityId:"projects",views:["engineering"],create:()=>({Component:()=>null,dispose})});
  const instance=a.registry.findCapability("projects")!.create({scope:a.runtime.scope,ports:a.ports});
  instance.dispose();instance.dispose();
  expect(dispose).toHaveBeenCalledTimes(1);
  expect(b.registry.findCapability("projects")).toBeUndefined();
 }finally{await Promise.all([a.runtime.shutdown(),b.runtime.shutdown(),p.runtime.shutdown()])}
});
