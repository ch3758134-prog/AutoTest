import {environmentFrames} from "./periodic.js";
import type {CaptureSignalBinding,DemoProject,TestStep} from "./index.js";

export function inspectProgram(project:DemoProject){
 const errors:string[]=[],unchecked:string[]=[];
 const ids=new Set<string>(),orders=new Set<number>();
 if(!project.cases.length)errors.push("还没有用例，请先新增用例");
 if(project.preFlash&&(!project.preFlash.fileName.trim()||!project.preFlash.target.trim()))errors.push("请补齐烧录文件和目标");
 function matches(binding:Partial<CaptureSignalBinding>){
  const doc=project.definitions.find(d=>d.id===binding.definitionId&&d.revision===binding.definitionRevision);
  const msg=doc?.messages.find(m=>m.id===binding.messageId);
  return msg?.signals.some(s=>s.id===binding.signalId&&s.name===binding.signalName&&(binding.unit===undefined||s.unit===binding.unit))
    &&(binding.channel==="CAN0"||binding.channel==="CAN1");
 }
 function inspect(steps:readonly TestStep[],name:string,callPath:string[],prior=new Map<string,TestStep>()):boolean{
  const captures=new Map(prior);
  let checked=false;
  for(const step of steps){
   const i=step.input,where=name+" / "+step.name;
   if(!callPath.length){
    if(ids.has(step.id))errors.push(where+" 的步骤编号重复");
    ids.add(step.id);
   }
   if(!step.name.trim())errors.push(name+" 中有未命名步骤");
   if(step.kind==="can.periodic"){
    if(!environmentFrames(i))errors.push(where+" 需要 1–128 条有效报文，检查通道、ID、字节及周期（至少 10 ms）");
    if(!step.children?.length||step.branches?.length)errors.push(where+" 需要在周期发送期间执行的步骤");
   }
   if(step.kind==="can.send"){
    const bytes=(a:unknown)=>Array.isArray(a)&&a.length>0&&a.length<=8&&a.every(b=>Number.isInteger(b)&&b>=0&&b<=255);
    if(!bytes(i.data)||!Number.isInteger(i.canId)||Number(i.canId)<0||Number(i.canId)>(i.extended?0x1fffffff:0x7ff)||!["CAN0","CAN1"].includes(String(i.channel)))errors.push(where+" 的发送参数无效");
    if(i.expectedResponse!==undefined){
     if(!bytes(i.expectedResponse))errors.push(where+" 的期望响应无效");
     checked=true;
    }
   }
   if(step.kind==="bench.key"&&i.expectedKeys!==undefined)checked=true;
   if(step.kind==="assert"){
    checked=true;
    if(i.definitionId!==undefined){
     if(!matches(i)||!Number.isFinite(i.expected))errors.push(where+" 的 DBC 信号、修订或期望值无效");
    }else if(i.actual===undefined||i.expected===undefined)errors.push(where+" 缺少判定值");
   }
   if(step.kind==="flash.run"&&(!i.fileName||!i.target||!(Number(i.sizeBytes)>0)))errors.push(where+" 缺少烧录文件或目标");
   if(step.kind==="wave.capture"){
    const bindings=i.signalBindings;
    if(!Array.isArray(bindings)||!bindings.length||bindings.some(b=>!b||!matches(b)))errors.push(where+" 缺少有效的 DBC 信号绑定");
    if(i.keyMask!==undefined&&(![1,2,3].includes(Number(i.keyMask))||!Array.isArray(bindings)||bindings.some(b=>b?.channel!=="CAN1")))
     errors.push(where+" 的按键采集需要 CAN1 和有效按键");
    captures.set(step.id,step);
   }
   if(step.kind==="wave.compare"){
    const ref=project.waveReferences.find(r=>r.id===i.referenceId);
    const prev=captures.get(String(i.captureStepId));
    if(!ref)errors.push(where+" 缺少参考波形");
    if(!prev||i.captureId!==undefined)errors.push(where+" 需要引用本次用例前面的采集步骤");
    if(ref&&prev){
     const deltas=i.tolerances;
     if(deltas!==undefined&&(!Array.isArray(deltas)||deltas.length!==ref.signalIds.length||ref.signalIds.some(id=>!deltas.some(t=>t?.signalId===id&&Number.isFinite(t.allowedDelta)&&t.allowedDelta>=0))))
      errors.push(where+" 的每路允许偏差不完整，请重新设置");
     const bindings=prev.input.signalBindings;
     if(!ref.samples?.length||!ref.signalBindings?.length||ref.signalBindings.some(b=>!matches(b)||!Array.isArray(bindings)||!bindings.some(v=>v?.signalId===b.signalId&&v.channel===b.channel)))errors.push(where+" 的参考信号与采集不匹配");
     const end=ref.endAt-(ref.alignmentOriginAt??ref.startAt)+Number(i.targetTimeZeroMs??0);
     if(!prev.input.keyMask&&Number(prev.input.durationMs)<end)errors.push(where+" 的采集时长小于参考终点 "+end+" ms");
    }
    if(i.expectedVerdict!==undefined)checked=true;
   }
   if(step.kind==="call"){
    const sub=project.subroutines?.find(s=>s.id===i.subroutineId);
    if(!sub||callPath.includes(sub.id))errors.push(where+" 的调用无效");
    else if(inspect(sub.steps,where,[...callPath,sub.id]))checked=true;
   }
   if(step.children&&inspect(step.children,where,callPath,captures))checked=true;
   for(const branch of step.branches??[])if(inspect(branch.children,where,callPath,captures))checked=true;
  }
  return checked;
 }
 for(const c of project.cases){
  if(!c.name.trim()||ids.has(c.id)||orders.has(c.order))errors.push("请检查用例名称、身份和顺序");
  ids.add(c.id);orders.add(c.order);
  if(!c.steps.length)errors.push(c.name+" 还没有步骤");
  else if(!inspect(c.steps,c.name,[]))unchecked.push(c.name);
 }
 return {errors,unchecked};
}
