import {capabilityPorts,createCapabilityRegistry,registerCoreModules} from "@autotest/features";
import {createVirtualRuntime} from "@autotest/virtual";

export function composeEngineering(namespace="engineering-default-v1"){
 const session=createVirtualRuntime({app:"engineering",namespace,scenarioId:"normal",seed:0x5237});
 const registry=createCapabilityRegistry("engineering");
 registerCoreModules(registry);
 const ports=capabilityPorts(session);
 const runtime={...ports,program:session.program,scope:session.scope,shutdown:()=>session.shutdown()};
 return {registry,runtime,ports};
}
