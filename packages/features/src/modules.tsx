import React from "react";
import type { CapabilityContext } from "./registry.js";
import type { CapabilityRegistry } from "./registry.js";
import { CanWorkbench } from "./CanWorkbench.js";

const DbcWorkbench=React.lazy(()=>import("./WorkbenchModules.js").then(module=>({default:module.DbcWorkbench})));
const BenchWorkbench=React.lazy(()=>import("./WorkbenchModules.js").then(module=>({default:module.BenchWorkbench})));
const DiagnosticWorkbench=React.lazy(()=>import("./WorkbenchModules.js").then(module=>({default:module.DiagnosticWorkbench})));
const FlashWorkbench=React.lazy(()=>import("./WorkbenchModules.js").then(module=>({default:module.FlashWorkbench})));
const WaveWorkbench=React.lazy(()=>import("./WorkbenchModules.js").then(module=>({default:module.WaveWorkbench})));
const RecordsWorkbench=React.lazy(()=>import("./WorkbenchModules.js").then(module=>({default:module.RecordsWorkbench})));

export function registerCoreModules({registerCapability}:CapabilityRegistry){
 registerCapability({
  capabilityId:"can.observe",views:["engineering","module-lab"],
  create(context:CapabilityContext){return{Component:()=> <CanWorkbench context={context} trial={context.canTrial} bench={context.ports.bench} definitions={context.ports.definitions} pinned={context.project?.definitions} addStep={context.addToTest} scope={context.scope} can={context.ports.can} connection={context.ports.connection} events={context.ports.events} frameFocus={context.frameFocus} onAddToTest={context.addToTest?((frame,name)=>context.addToTest?.("can.send",{...frame},name)):undefined}/>,dispose:()=>{}};}
 });
 const modules=[
  ["dbc.definition",DbcWorkbench],
  ["bench.actions",BenchWorkbench],
  ["diagnostics",DiagnosticWorkbench],
  ["flash",FlashWorkbench],
  ["capture.wave",WaveWorkbench],
  ["records",RecordsWorkbench]
 ] as const;
 for(const [capabilityId,View] of modules)registerCapability({capabilityId,views:["engineering","module-lab"],create(context){return{Component:()=> <React.Suspense fallback={<div role="status">正在打开工作区…</div>}><View context={context}/></React.Suspense>,dispose:()=>{}};}});
}
