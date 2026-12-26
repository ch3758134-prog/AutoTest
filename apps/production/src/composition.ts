import {type VirtualPart,browserReceiver,browserExchange,createVirtualRuntime,createVirtualStore} from "@autotest/virtual";
const scenarioOptions=["normal","connection-loss","preparation-timeout","preparation-hold","diagnostic-nrc","diagnostic-timeout","diagnostic-partial","flash-failure"] as const;

export function composeProduction(search:string,namespace="production-default-v1",settingsNamespace="production-settings-v1",exchange=import.meta.env.VITE_WEB_EXCHANGE==="1"?browserExchange:""){
 const requested=new URLSearchParams(search).get("scenario");
 const scenarioId=scenarioOptions.find(value=>value===requested)??"normal";
 const demo={part:"正常样件" as VirtualPart};
 const session=createVirtualRuntime({app:"production",readPart:()=>demo.part,namespace,scenarioId,seed:0x8021});
 const {scope,events,projects,production,records}=session;
 return {demo:exchange?demo:undefined,runtime:{scope,events,projects,production,records,shutdown:()=>session.shutdown()},
  stationStore:createVirtualStore(settingsNamespace),receive:exchange?browserReceiver(exchange):undefined};
}
