import {environmentFrames} from "@autotest/contracts";
import {Button,Checkbox,Input,InputNumber,Select} from "antd";
import type {DemoProject,TestStep,WaveReference,WaveSignalTolerance} from "@autotest/contracts";
import {hex,parseCanFields,canFields} from "@autotest/features";

export const responseText=(v:unknown)=>Array.isArray(v)?hex(v):String(v??"");
export function responseBytes(v:unknown){
 if(v===undefined||responseText(v).trim()==="")return undefined;
 return parseCanFields({canId:"1",data:responseText(v),extended:false,channel:"CAN1"})?.data??null;
}
function valueOf(text:string){
 if(!text.trim())return undefined;
 if(text==="true"||text==="false")return text==="true";
 if(/^-?(0|[1-9]\d*)(\.\d+)?$/.test(text))return Number(text);
 return text;
}
type Props={step:TestStep;input:Record<string,unknown>;update:(k:string,v:unknown)=>void;
 project:DemoProject|undefined;raw:string;stage:(value:string)=>void};

export function StepFields({step,input,update,project,raw,stage}:Props){
 const text=(key:string,title:string,auto=false)=><label>{title}<Input aria-label={title} value={String(input[key]??"")} onChange={e=>update(key,auto?valueOf(e.target.value):e.target.value)}/></label>;
 const num=(key:string,title:string,max=60000)=><label>{title}<InputNumber aria-label={title} precision={0} min={0} max={max} value={Number(input[key]??0)} onChange={v=>update(key,v??0)}/></label>;
 const fields=()=>{
  switch(step.kind){
   case "can.periodic":{
    const rows=Array.isArray(input.frames)?input.frames:[];
    return <div className="period-fields">
     {rows.map((row,i)=>{
      const draft=canFields(row??{});
      const change=(patch:Record<string,unknown>)=>update("frames",rows.map((r,j)=>j===i?{...r,...patch}:r));
      const prefix="环境报文 "+(i+1)+" ";
      return <div key={i}>
       <label>通道<select aria-label={prefix+"通道"} value={draft.channel} onChange={e=>change({channel:e.target.value})}><option>CAN0</option><option>CAN1</option></select></label>
       <label>ID · HEX<input aria-label={prefix+"ID"} value={draft.canId} onChange={e=>change({canId:e.target.value})}/></label>
       <label className="period-data">DATA · HEX<input aria-label={prefix+"DATA"} value={draft.data} onChange={e=>change({data:e.target.value})}/></label>
       <label>周期 ms<input aria-label={prefix+"周期 ms"} inputMode="numeric" value={String(row?.intervalMs??"")} onChange={e=>change({intervalMs:e.target.value})}/></label>
       <Checkbox checked={draft.extended} onChange={e=>change({extended:e.target.checked})}>扩展</Checkbox>
       <Button size="small" disabled={rows.length===1} onClick={()=>update("frames",rows.filter((_,j)=>j!==i))}>移除</Button>
      </div>;
     })}
     {!normalizeInput(step.kind,input)&&<span role="alert">检查十六进制 ID、1–8 字节数据与周期（至少 10 ms）</span>}
     <Button size="small" disabled={rows.length>=128} onClick={()=>update("frames",[...rows,{channel:"CAN1",canId:"",data:"00",intervalMs:100,extended:false}])}>新增环境报文</Button>
    </div>
   }
   case "bench.key":{
    const mask=Number(input.mask??0);
    return <>
     <div className="key-line">{Array.from({length:20},(_,i)=><button key={i} type="button" aria-pressed={!!(mask&(1<<i))}
       onClick={()=>update("mask",mask^(1<<i))}>K{i+1}</button>)}
       <Button size="small" onClick={()=>update("mask",0)}>全部释放</Button></div>
     <Checkbox checked={input.expectedKeys!==undefined} onChange={e=>update("expectedKeys",e.target.checked?mask:undefined)}>核对按键反馈</Checkbox>
     {input.expectedKeys!==undefined&&<Button size="small" onClick={()=>update("expectedKeys",mask)}>期望 0x{Number(input.expectedKeys).toString(16).toUpperCase()} · 更新为当前选择</Button>}
    </>;
   }
   case "bench.ign":return <Checkbox checked={!!input.enabled} onChange={e=>update("enabled",e.target.checked)}>打开 IGN</Checkbox>;
   case "can.wait":return num("milliseconds","观察时长 (ms)");
   case "assert":if(input.definitionId!==undefined)return <><span>{String(input.signalName)} · {String(input.channel)} RX · r{String(input.definitionRevision)}</span>{text("expected","期望信号值",true)}</>;
   case "if":return <>{text("actual","实际值或 $变量",true)}{text("expected","期望值或 $变量",true)}</>;
   case "variable.set":return <>{text("name","变量名")}{text("value","赋值",true)}</>;
   case "loop":return num("count","循环次数",100);
   case "switch":return text("selector","分支值",true);
   case "call":return <label>调用流程<Select placeholder="请选择流程" value={input.subroutineId||undefined} options={project?.subroutines?.map(s=>({label:s.name,value:s.id}))??[]} onChange={v=>update("subroutineId",v)}/></label>;
   case "flash.run":return <>{text("target","烧录目标")}<label>固件文件<input type="file" onChange={e=>{const f=e.target.files?.[0];if(f)stage(JSON.stringify({...input,fileName:f.name,sizeBytes:f.size},null,2))}}/></label><span>{String(input.fileName??"")}</span></>;
   case "uds.request":return <>
    {num("requestCanId","请求 ID (十进制)",0x1fffffff)}{num("responseCanId","响应 ID (十进制)",0x1fffffff)}{num("timeoutMs","超时 (ms)")}
    <label>请求数据 (HEX)<Input value={responseText(input.bytes)} onChange={e=>update("bytes",e.target.value)}/></label>
    <Checkbox checked={input.expectPositive===true} onChange={e=>update("expectPositive",e.target.checked)}>要求正响应</Checkbox>
   </>;
   case "wave.capture":return <>
    {!!project?.waveReferences.length&&<label>采集信号<Select aria-label="复用参考中的采集信号" style={{minWidth:195}} placeholder="从已有参考选择" value={null}
     options={project.waveReferences.filter(r=>r.signalBindings?.length).map(r=>({label:r.name,value:r.id}))}
     onChange={rid=>{
      const bindings=project.waveReferences.find(r=>r.id===rid)?.signalBindings;
      if(!bindings?.length)return;
      stage(JSON.stringify({...input,signalBindings:bindings,signalNames:bindings.map(b=>b.signalName),signalIds:bindings.map(b=>b.signalId),source:bindings[0]!.channel},null,2));
     }}/></label>}
    <label>采集动作<Select aria-label="采集动作" value={Number(input.keyMask??0)} style={{minWidth:170}} options={[{value:0,label:"仅监听"},{value:1,label:"K1 · 左电机"},{value:2,label:"K2 · 右电机"},{value:3,label:"K1 + K2 · 双电机"}]} onChange={v=>update("keyMask",v||undefined)}/></label>
    {input.keyMask?<span>600 ms · 自动释放</span>:num("durationMs","采集时长 (ms)")}<span>{Array.isArray(input.signalNames)?input.signalNames.join("、"):"在波形中选择信号并加入测试"}</span></>;
   case "wave.compare":{
    const ref=project?.waveReferences.find(r=>r.id===input.referenceId);
    const values=ref?limits(ref,input):[];
    const siblings=project?.cases.find(c=>c.steps.some(s=>s.id===step.id))?.steps;
    const previous=siblings?.slice(0,siblings.findIndex(s=>s.id===step.id)).filter(s=>s.kind==="wave.capture");
    return <>
     {previous&&<label>本次采集<Select aria-label="判定使用的采集步骤" style={{minWidth:162}} value={previous.find(s=>s.id===input.captureStepId)?.id??null}
      placeholder={previous.length?"选择前面的采集":"请先添加采集步骤"} options={previous.map(s=>({value:s.id,label:s.name}))}
      onChange={captureStepId=>stage(JSON.stringify({...input,captureId:undefined,captureStepId},null,2))}/></label>}
     <label>参考波形<Select aria-label="参考波形" value={String(input.referenceId??"")} options={project?.waveReferences.map((r,i)=>({label:r.name||"参考 "+(i+1),value:r.id}))??[]}
       onChange={referenceId=>stage(JSON.stringify({...input,referenceId,tolerances:undefined},null,2))}/></label>
     <label>时间零点 (ms)<InputNumber aria-label="时间零点 (ms)" value={Number(input.targetTimeZeroMs??0)} onChange={v=>update("targetTimeZeroMs",v??0)}/></label>
     {ref&&<span>{ref.samples?.length??0} 点 · 对齐 ±{ref.timeToleranceMs} ms</span>}
     {values.map((item,index)=>{
      const b=ref?.signalBindings?.find(binding=>binding.signalId===item.signalId);
      return <label key={item.signalId}>{b?.signalName} 允许偏差 ±
       <InputNumber aria-label={b?.signalName+" 允许偏差"} min={0} step={0.05} value={item.allowedDelta} onChange={v=>{
        if(v!==null)update("tolerances",values.map((t,i)=>i===index?{...t,allowedDelta:v}:t))
       }}/>{b?.unit}
      </label>
     })}
     {input.tolerances!==undefined&&<Button size="small" onClick={()=>update("tolerances",undefined)}>恢复参考容差</Button>}
    </>;
   }
   default:return null;
  }
 };
 return <>
  <div className="step-fields">{fields()}</div>
  <details className="advanced-input"><summary>高级参数</summary>
   <Input.TextArea aria-label="步骤参数" rows={4} value={raw} onChange={e=>stage(e.target.value)} spellCheck={false}/>
  </details>
 </>;
}

export function normalizeInput(kind:TestStep["kind"],source:Readonly<Record<string,unknown>>){
 const input={...source};
 if(kind==="can.periodic"){
  if(!Array.isArray(input.frames))return;
  const frames=environmentFrames({frames:input.frames.map(row=>{
   const frame=parseCanFields(canFields(row??{}));
   if(!frame||!/^\d+$/.test(String(row?.intervalMs)))return;
   return {...frame,intervalMs:Number(row.intervalMs)};
  })});
  if(!frames)return;
  return {frames};
 }
 if(kind==="can.send"){
  const frame=parseCanFields(canFields(input)),response=responseBytes(input.expectedResponse);
  if(!frame||response===null)return;
  if(response)input.expectedResponse=response;
  else delete input.expectedResponse;
  Object.assign(input,frame);
 }
 if(kind==="uds.request"&&typeof input.bytes==="string"){
  const parts=input.bytes.trim().split(/[\s,]+/);
  if(parts.some(p=>!/^[0-9a-f]{1,2}$/i.test(p)))return;
  input.bytes=parts.map(p=>parseInt(p,16));
 }
 return input;
}

function limits(ref:WaveReference,input:TestStep["input"]):WaveSignalTolerance[]{
 const configured=Array.isArray(input.tolerances)?input.tolerances:ref.signalTolerances;
 return ref.signalIds.map(signalId=>({signalId,allowedDelta:configured?.find(item=>item?.signalId===signalId)?.allowedDelta??ref.allowedDelta}));
}
export function stepNote(step:TestStep,project:DemoProject|undefined){
 const i=step.input;
 if(step.kind==="can.periodic"){
  const rows=environmentFrames(i);
  return rows?rows.length+" 条 · "+rows.map(r=>r.intervalMs).join(" / ")+" ms":"请检查环境报文";
 }
 if(step.kind==="assert"&&i.definitionId)return String(i.signalName)+" = "+String(i.expected)+" · RX";
 if(step.kind==="bench.key")return Number(i.mask)===0?"释放全部按键":Array.from({length:20},(_,j)=>Number(i.mask)&(1<<j)?"K"+(j+1):"").filter(Boolean).join(" + ");
 if(step.kind==="wave.capture")return [i.keyMask?["","K1","K2","K1 + K2"][Number(i.keyMask)]:"监听",Array.isArray(i.signalNames)?i.signalNames.join(" / "):"",i.keyMask?"600 ms":String(i.durationMs)+" ms"].filter(Boolean).join(" · ");
 if(step.kind==="wave.compare"){
  const ref=project?.waveReferences.find(r=>r.id===i.referenceId);
  return ref?limits(ref,i).map(t=>"±"+t.allowedDelta+" "+(ref.signalBindings?.find(b=>b.signalId===t.signalId)?.unit??"")).join(" / "):"需选择参考";
 }
 return "";
}
