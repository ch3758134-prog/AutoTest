import type React from "react";
import type { Scope, BenchPort, CanPort, CapturePort, ConnectionPort, DbcDocument, DefinitionPort, DiagnosticPort, EventPort, FlashPort, ProjectPort, ProductionPort, RecordPort, TestPort, TestStep, WavePort, WaveReference } from "@autotest/contracts";
export type CapabilityId="connection"|"can.observe"|"can.frame-delta"|"dbc.definition"|"bench.actions"|"diagnostics"|"flash"|"capture.wave"|"test.sequence"|"projects"|"records"|"production.run";
export interface CapabilityNavigationTarget{capabilityId:CapabilityId;frameSequence?:number}
export interface CapabilityContext { scope:Scope; ports: { connection:ConnectionPort; can:CanPort; definitions:DefinitionPort; bench:BenchPort; diagnostics:DiagnosticPort; flash:FlashPort; captures:CapturePort; waves:WavePort; projects:ProjectPort; tests:TestPort; records:RecordPort; events:EventPort; production:ProductionPort }; addToTest?:(kind:string,input:Readonly<Record<string,unknown>>,name?:string)=>void; addSequenceToTest?:(steps:readonly TestStep[],resources:{definitions:readonly DbcDocument[];waveReferences:readonly WaveReference[]})=>Promise<boolean>; navigateTo?:(target:CapabilityNavigationTarget)=>void; frameFocus?:{sequence:number;requestId:number}|undefined; }
export interface CapabilityDefinition { capabilityId:CapabilityId; views:readonly ("engineering"|"production"|"module-lab")[]; create(context:CapabilityContext):{Component:React.ComponentType;dispose():void}; }
const registry=new Map<CapabilityId,CapabilityDefinition>();
export function registerCapability(definition:CapabilityDefinition){if(registry.has(definition.capabilityId))throw new Error(`Capability already registered: ${definition.capabilityId}`);registry.set(definition.capabilityId,definition);}
export function findCapability(id:CapabilityId){return registry.get(id);}
export function listCapabilities(view?:CapabilityDefinition["views"][number]){return [...registry.values()].filter(m=>!view||m.views.includes(view));}
export function clearRegistryForTests(){registry.clear();}
