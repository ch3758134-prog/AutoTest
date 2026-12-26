import {id,editLimits,reviseDbc,waveRows,copyTestSteps,type DemoProject,type TestStep} from "@autotest/contracts";

// Editable inputs for the virtual station. There are no stored results or station mappings.
export const exampleId=id("virtual-example-epb-08");
export function buildExample():DemoProject{
 const now=Date.now();
 let cursor=0;
 const step=(name:string,kind:TestStep["kind"],input:TestStep["input"]):TestStep=>({id:id("epb-action-"+(++cursor)),kind,name,input});
 const key=(name:string,mask:number)=>step(name,"bench.key",{mask,expectedKeys:mask});
 const release=()=>key("释放全部按键",0);
 const send=(name:string,marker:number)=>step(name,"can.send",{
  channel:"CAN1",canId:0x321,extended:false,data:[0x10,marker],expectedResponse:[0x50,marker]
 });
 const wait=()=>step("观察 200 ms","can.wait",{milliseconds:200});
 const rows:[string,...TestStep[]][]=[
  ["唤醒响应",send("发送唤醒帧",1)],
  ["按键初始状态",release(),wait()],
  ["单键反馈",key("按下 K1",1),wait(),release()],
  ["组合键反馈",key("同时按下 K1 和 K2",3),wait(),release()],
  ["末位按键反馈",key("按下 K20",1<<19),wait(),release()],
  ["诊断与通信确认",step("读取虚拟标识","uds.request",{channel:"CAN1",requestCanId:0x7e0,responseCanId:0x7e8,bytes:[0x22,0xf1,0x90],timeoutMs:500,expectPositive:true}),send("确认返回数据",6)],
  ["重复操作",{...step("按下并释放两次","loop",{count:2}),children:[key("按下 K2",2),wait(),release()]}],
  ["复位确认",release(),send("确认复位响应",8)]
 ];
 return {schemaVersion:1,projectId:exampleId,name:"EPB-08 · 虚拟示例",matchMarkers:["EPB-08"],
  createdAt:now,updatedAt:now,definitions:[],waveReferences:[],
  preFlash:{fileName:"EPB-demo.bin",target:"EPB-08"},
  cases:rows.map(([name,...steps],i)=>({name,steps,id:id("epb-case-"+(i+1)),order:i+1}))};
}

// The five-case example is a separate editable project so it cannot replace EPB-21 on an existing station.
export const fiveId=id("virtual-example-epb-25");
export function buildFiveCaseExample(base:DemoProject,now=Date.now()):DemoProject{
 let seq=0;
 const allocate=(k:string)=>id("epb25-"+k+"-"+(++seq));
 const left=base.cases[1]!;
 const extra=["左侧重复动作","双键联动左侧"].map((name,i)=>({
  name,id:allocate("case"),order:base.cases.length+i+1,
  steps:copyTestSteps(left.steps,allocate).map(s=>i===1&&s.kind==="wave.capture"?{...s,input:{...s.input,keyMask:3}}:s)
 }));
 const d=base.definitions[0]!;
 const updated=reviseDbc({...base,cases:[...base.cases,...extra]},d,d.rawText!.replace("(0.01,0)","(0.012,0)"),true,allocate,now);
 if(!updated.ok)throw Error(updated.error.message);
 const p=updated.value.next;
 const limits=new Map([[left.name,0.17],[extra[0]!.name,0.12],[extra[1]!.name,0.15]]);
 const fine=editLimits(p,new Map(waveRows(p).filter(r=>limits.has(r.caseName)).map(r=>[r.key,limits.get(r.caseName)!])));
 return {...fine,projectId:fiveId,name:"EPB-25",matchMarkers:["EPB-25"],createdAt:now,updatedAt:now,
  ...(fine.preFlash&&{preFlash:{...fine.preFlash,target:"EPB-25"}})};
}
