import type React from "react";
import type { DemoProject, SendFrameInput, Scope, BenchPort, CanPort, CapturePort, ConnectionPort, DbcDocument, DefinitionPort, DiagnosticPort, EventPort, FlashPort, ProjectPort, RecordPort, TestPort, TestStep, WavePort, WaveReference } from "@autotest/contracts";
export type CapabilityId="connection"|"can.observe"|"can.frame-delta"|"dbc.definition"|"bench.actions"|"diagnostics"|"flash"|"capture.wave"|"test.sequence"|"projects"|"records"|"production.run";
export interface CapabilityNavigationTarget{capabilityId:CapabilityId;frameSequence?:number}
export interface CanStepTrial {
 draftId:string; name:string; frame:SendFrameInput;
 stage:(edited:SendFrameInput)=>void;
}
export interface CapabilityContext { canTrial?:CanStepTrial|undefined; project?:DemoProject|undefined; replaceProject?:(next:DemoProject)=>Promise<boolean>; scope:Scope; ports: { connection:ConnectionPort; can:CanPort; definitions:DefinitionPort; bench:BenchPort; diagnostics:DiagnosticPort; flash:FlashPort; captures:CapturePort; waves:WavePort; projects:ProjectPort; tests:TestPort; records:RecordPort; events:EventPort }; addToTest?:(kind:string,input:Readonly<Record<string,unknown>>,name?:string)=>void; caseName?:string|undefined; addSequenceToTest?:(steps:readonly TestStep[],resources:{newCaseName?:string;definitions:readonly DbcDocument[];waveReferences:readonly WaveReference[]})=>Promise<boolean>; navigateTo?:(target:CapabilityNavigationTarget)=>void; frameFocus?:{sequence:number;requestId:number}|undefined; }
export interface CapabilityDefinition { capabilityId:CapabilityId; views:readonly ("engineering"|"production"|"module-lab")[]; create(context:CapabilityContext):{Component:React.ComponentType;dispose():void}; }

// Only public ports are projected into a module. Never pass the runtime object
// itself, which also exposes shutdown, the clock and production controls.
export function capabilityPorts(source:CapabilityContext["ports"]):CapabilityContext["ports"] {
 const {connection,can,definitions,bench,diagnostics,flash,captures,waves,projects,tests,records,events}=source;
 return Object.freeze({connection,can,definitions,bench,diagnostics,flash,captures,waves,projects,tests,records,events});
}

export function createCapabilityRegistry(app:Scope["app"]){
 const entries=new Map<CapabilityId,CapabilityDefinition>();
 const registerCapability=(definition:CapabilityDefinition)=>{
  const {capabilityId,views}=definition;
  if(!views.includes(app))throw new Error(capabilityId+" unavailable in "+app);
  if(entries.has(capabilityId))throw new Error("Duplicate capability "+capabilityId);
  entries.set(capabilityId,{
   capabilityId,views:[...views],
   create(context){
    if(context.scope.app!==app)throw new Error("Unexpected application scope");
    const instance=definition.create(context);
    let disposed=false;
    return {Component:instance.Component,dispose(){
     if(disposed)return;
     disposed=true;
     instance.dispose();
    }};
   }
  });
 };
 return {registerCapability,findCapability:(id:CapabilityId)=>entries.get(id),listCapabilities:()=>[...entries.values()]};
}
export type CapabilityRegistry=ReturnType<typeof createCapabilityRegistry>;
