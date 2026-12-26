import {failure,success,type CaptureSignalBinding,type DbcDocument,type DbcSignal,type DemoProject,type Id,type Outcome,type TestStep,type WaveSignalTolerance} from "./index.js";
import {parseDbcSource} from "./dbc.js";

function transform(project:DemoProject, edit:(step:TestStep,name:string)=>TestStep):DemoProject {
 function walk(steps:readonly TestStep[],name:string):TestStep[]{
  return steps.map(s=>edit({...s,...(s.children&&{children:walk(s.children,name)}),
   ...(s.branches&&{branches:s.branches.map(b=>({...b,children:walk(b.children,name)}))})},name));
 }
 return {...project,cases:project.cases.map(c=>({...c,steps:walk(c.steps,c.name)})),
  ...(project.subroutines&&{subroutines:project.subroutines.map(c=>({...c,steps:walk(c.steps,c.name)}))})};
}
const clean=(n:number)=>Number(n.toPrecision(12));
export function waveRows(project:DemoProject){
 const captures=new Map<Id,TestStep>();
 transform(project,s=>{if(s.kind==="wave.capture")captures.set(s.id,s);return s});
 const rows:{key:string;stepId:Id;signalId:Id;caseName:string;name:string;unit:string;limit:number;peak:number|undefined;action:string;step:string}[]=[];
 transform(project,(s,caseName)=>{
  const ref=s.kind==="wave.compare"&&project.waveReferences.find(r=>r.id===s.input.referenceId);
  if(ref){
   const mask=captures.get(s.input.captureStepId as Id)?.input.keyMask;
   const action=mask===1?"K1":mask===2?"K2":mask===3?"K1 + K2":"—";
   for(const signalId of ref.signalIds){
    const binding=ref.signalBindings?.find(b=>b.signalId===signalId);
    const limits=s.input.tolerances as WaveSignalTolerance[]|undefined;
    const limit=limits?.find(v=>v.signalId===signalId)?.allowedDelta??ref.signalTolerances?.find(v=>v.signalId===signalId)?.allowedDelta??ref.allowedDelta;
    const peak=ref.samples?.reduce<number|undefined>((max,x)=>x.signalId===signalId?Math.max(max??-Infinity,Math.abs(x.value)):max,undefined);
    rows.push({key:JSON.stringify([s.id,signalId]),stepId:s.id,signalId,caseName,step:s.name,action,
     name:binding?.signalName??ref.name,unit:binding?.unit??"",limit,peak:peak===undefined?undefined:clean(peak)});
   }
  }
  return s;
 });
 return rows;
}
export function editLimits(project:DemoProject,values:ReadonlyMap<string,number>):DemoProject{
 const rows=waveRows(project);
 return transform(project,s=>{
  const affected=rows.filter(r=>r.stepId===s.id);
  if(!affected.some(r=>values.has(r.key)))return s;
  const tolerances=affected.map(r=>({signalId:r.signalId,allowedDelta:values.get(r.key)??r.limit}));
  if(tolerances.some(v=>!Number.isFinite(v.allowedDelta)||v.allowedDelta<0))throw new Error("允许偏差须为非负数");
  return {...s,input:{...s.input,tolerances}};
 });
}

type Revision={next:DemoProject;affected:string[];changed:string[];recalibrated:string[]};
export function reviseDbc(project:DemoProject,old:DbcDocument,raw:string,convert:boolean,allocate:(kind:string)=>Id,now:number):Outcome<Revision>{
 const parsed=parseDbcSource(raw,old.name,allocate,now);
 if(!parsed.ok)return parsed;
 const invalid=(text:string)=>failure("invalid-input",text);
 const signals=new Map<Id,{before:DbcSignal;after:DbcSignal}>();
 const changed:string[]=[],affected=new Set<string>(),recalibrated=new Set<string>();
 if(!project.definitions.some(d=>d.id===old.id&&d.revision===old.revision&&d.rawText===old.rawText))return invalid("工程 DBC 已更改，请重新打开后再编辑");
 const messages=parsed.value.messages.map(m=>{
  const prior=old.messages.find(p=>p.canId===m.canId&&p.extended===m.extended);
  if(!prior)return m;
  const updated=m.signals.map(s=>{
   const before=prior.signals.find(p=>p.name===s.name);
   if(!before)return s;
   const after={...s,id:before.id};
   signals.set(before.id,{before,after});
   if(before.factor!==after.factor)changed.push(s.name+" 系数 "+before.factor+" → "+after.factor);
   if(before.offset!==after.offset)changed.push(s.name+" 偏移 "+before.offset+" → "+after.offset);
   return after;
  });
  return {...m,id:prior.id,signals:updated};
 });
 if(messages.length!==raw.match(/^\s*BO_\s+/gm)?.length||messages.reduce((n,m)=>n+m.signals.length,0)!==(raw.match(/^\s*SG_\s+/gm)?.length??0))
  return invalid("部分报文或信号无法解析，请检查 BO_ 和 SG_ 行");
 if(new Set(messages.map(m=>[m.canId,m.extended].join())).size!==messages.length)return invalid("存在重复的报文 ID");
 for(const m of messages){
  if(!Number.isInteger(m.dlc)||m.dlc<1||m.dlc>8||m.canId>(m.extended?0x1fffffff:0x7ff))return invalid(m.name+" 的 ID 或 DLC 无效");
  if(new Set(m.signals.map(s=>s.name)).size!==m.signals.length)return invalid(m.name+" 有重名信号");
  for(const s of m.signals){
   if(!s.factor||!Number.isFinite(s.factor)||!Number.isFinite(s.offset)||s.length<1||s.length>64)return invalid(s.name+" 的系数、偏移或位长无效");
   let pos=s.startBit;
   for(let i=0;i<s.length;i++){
    if(pos>=m.dlc*8)return invalid(s.name+" 超出报文长度");
    pos=s.byteOrder==="big"?(pos%8===0?pos+15:pos-1):pos+1;
   }
  }
 }
 const definition={...parsed.value,id:old.id,revision:old.revision+1,messages};
 let issue="";
 function bind(b:CaptureSignalBinding,name:string){
  if(b.definitionId!==old.id)return b;
  const pair=signals.get(b.signalId);
  if(!pair){issue=name+" 使用的 "+b.signalName+" 已更名、移除或更换报文，请先重新绑定";return b}
  const {before:a,after:z}=pair;
  if(a.unit!==z.unit||a.startBit!==z.startBit||a.length!==z.length||a.byteOrder!==z.byteOrder||a.isSigned!==z.isSigned)
   issue=name+" 的 "+a.name+" 单位或位布局改变，请重新绑定并采集";
  if(a.factor!==z.factor||a.offset!==z.offset)affected.add(name);
  return {...b,definitionRevision:definition.revision};
 }
 const updated=transform(project,(s,name)=>{
  if(s.input.definitionId===old.id)return {...s,input:{...s.input,...bind(s.input as unknown as CaptureSignalBinding,name)}};
  if(!Array.isArray(s.input.signalBindings))return s;
  return {...s,input:{...s.input,signalBindings:s.input.signalBindings.map((b:CaptureSignalBinding)=>bind(b,name))}};
 });
 const waveReferences=project.waveReferences.map(ref=>{
  if(!ref.signalBindings?.some(b=>b.definitionId===old.id))return ref;
  const bindings=ref.signalBindings.map(b=>bind(b,"参考 · "+ref.name));
  const samples=ref.samples?.map(sample=>{
   const pair=signals.get(sample.signalId);
   if(!pair)return sample;
   const {before:a,after:z}=pair;
   if(a.factor===z.factor&&a.offset===z.offset)return sample;
   recalibrated.add(ref.name);
   // Remember the original code even if the engineer keeps physical reference values this time.
   const n=sample.sourceRawValue??(sample.value-a.offset)/a.factor,rawValue=Math.round(n);
   // Use the exact decoder arithmetic. Display rounding here would break a zero tolerance.
   const value=rawValue*z.factor+z.offset;
   const range=2**(a.length-(a.isSigned?1:0));
   if(!Number.isSafeInteger(rawValue)||Math.abs(rawValue-n)>1e-6||!Number.isFinite(value)||rawValue<(a.isSigned?-range:0)||rawValue>=range){
    if(convert)issue=ref.name+" 无法还原原始码值，请保留原值或重新采集";
    return sample;
   }
   return {...sample,sourceRawValue:rawValue,value:convert?value:sample.value};
  });
  return {...ref,signalBindings:bindings,...(samples&&{samples})};
 });
 if(issue)return invalid(issue);
 const next={...updated,waveReferences,definitions:project.definitions.map(d=>d.id===old.id?definition:d)};
 return success({next,affected:[...affected],changed,recalibrated:[...recalibrated]});
}

export function projectChanges(old:DemoProject,next:DemoProject):string[]{
 const result:string[]=[];
 const prior=waveRows(old),current=waveRows(next);
 for(const d of next.definitions){
  const base=old.definitions.find(v=>v.id===d.id);
  if(!base){result.push("新增 DBC · "+d.name);continue}
  if(JSON.stringify(base)===JSON.stringify(d))continue;
  result.push(d.name+" · r"+base.revision+" → r"+d.revision);
  for(const m of d.messages)for(const s of m.signals){
   const b=base.messages.find(v=>v.id===m.id)?.signals.find(x=>x.id===s.id);
   if(!b){result.push("新增信号 · "+m.name+" / "+s.name);continue}
   if(b.factor!==s.factor)result.push(s.name+" 系数 "+b.factor+" → "+s.factor);
   if(b.offset!==s.offset)result.push(s.name+" 偏移 "+b.offset+" → "+s.offset);
  }
 }
 for(const d of old.definitions)if(!next.definitions.some(v=>v.id===d.id))result.push("移除 DBC · "+d.name);
 if(JSON.stringify(old.preFlash)!==JSON.stringify(next.preFlash))result.push("烧录 · "+(old.preFlash?.fileName??"无")+" → "+(next.preFlash?.fileName??"无"));
 for(const c of old.cases)if(!next.cases.some(v=>v.id===c.id))result.push("移除用例 · "+c.name);
 for(const c of next.cases){
  const prev=old.cases.find(v=>v.id===c.id);
  if(!prev)result.push("新增用例 · "+c.name);
  else{
   if(prev.name!==c.name)result.push("改名 · "+prev.name+" → "+c.name);
   if(prev.order!==c.order)result.push(c.name+" 顺序 "+prev.order+" → "+c.order);
   if(JSON.stringify(prev.steps,(k,v)=>k==="tolerances"||k==="definitionRevision"?undefined:v)!==JSON.stringify(c.steps,(k,v)=>k==="tolerances"||k==="definitionRevision"?undefined:v))
    result.push(c.name+" · 步骤或参数已更改");
  }
 }
 for(const r of current){
  const before=prior.find(b=>b.key===r.key);
  const label=r.caseName+" · "+r.name+" ";
  if(!before)result.push(label+r.action+"　±"+r.limit+" "+r.unit);
  else{
   if(before.peak!==r.peak)result.push(label+"参考峰值 "+(before.peak??"—")+" → "+(r.peak??"—")+" "+r.unit);
   if(before.limit!==r.limit)result.push(label+"偏差 ±"+before.limit+" → ±"+r.limit+" "+r.unit);
  }
 }
 if(JSON.stringify(old.subroutines)!==JSON.stringify(next.subroutines))result.push("子流程已更改");
 return result.length?result:["工程已重新保存，未发现用例、DBC 或波形判据的摘要变化"];
}
