import type {DemoProject,TestStep} from "./index.js";

export function inspectProgram(project:DemoProject){
 const errors:string[]=[],unchecked:string[]=[];
 const ids=new Set<string>(),orders=new Set<number>();
 if(!project.cases.length)errors.push("还没有用例，请先新增用例");
 if(project.preFlash&&(!project.preFlash.fileName.trim()||!project.preFlash.target.trim()))errors.push("请补齐烧录文件和目标");
 function inspect(steps:readonly TestStep[],name:string,callPath:string[]):boolean{
  let checked=false;
  for(const step of steps){
   const i=step.input,where=name+" / "+step.name;
   if(!callPath.length){
    if(ids.has(step.id))errors.push(where+" 的步骤编号重复");
    ids.add(step.id);
   }
   if(!step.name.trim())errors.push(name+" 中有未命名步骤");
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
    if(i.actual===undefined||i.expected===undefined)errors.push(where+" 缺少判定值");
   }
   if(step.kind==="flash.run"&&(!i.fileName||!i.target||!(Number(i.sizeBytes)>0)))errors.push(where+" 缺少烧录文件或目标");
   if(step.kind==="wave.compare"){
    if(!project.waveReferences.some(r=>r.id===i.referenceId))errors.push(where+" 缺少参考波形");
    if(i.expectedVerdict!==undefined)checked=true;
   }
   if(step.kind==="call"){
    const sub=project.subroutines?.find(s=>s.id===i.subroutineId);
    if(!sub||callPath.includes(sub.id))errors.push(where+" 的调用无效");
    else if(inspect(sub.steps,where,[...callPath,sub.id]))checked=true;
   }
   if(step.children&&inspect(step.children,where,callPath))checked=true;
   for(const branch of step.branches??[])if(inspect(branch.children,where,callPath))checked=true;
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
