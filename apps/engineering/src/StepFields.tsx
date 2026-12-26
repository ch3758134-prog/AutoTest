import {Button,Checkbox,Input,InputNumber,Select} from "antd";
import type {DemoProject,TestStep} from "@autotest/contracts";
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
   case "assert":case "if":return <>{text("actual","实际值或 $变量",true)}{text("expected","期望值或 $变量",true)}</>;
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
   case "wave.capture":return <>{num("durationMs","采集时长 (ms)")}<span>{Array.isArray(input.signalNames)?input.signalNames.join("、"):"在波形中选择信号并加入测试"}</span></>;
   case "wave.compare":return <><label>参考波形<Select value={String(input.referenceId??"")} options={project?.waveReferences.map((r,i)=>({label:r.name||"参考 "+(i+1),value:r.id}))??[]} onChange={v=>update("referenceId",v)}/></label>{num("targetTimeZeroMs","时间零点 (ms)")}</>;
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
