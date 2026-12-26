import type {WaveSignalComparison,Id,ProductionSnapshot,ProjectCase,TestStep,TestStepResult} from "@autotest/contracts";
import {Button,Tag} from "antd";

export function verdictText(key:string){
 return ({pass:"合格",fail:"不合格",interrupted:"已中断","not-run":"未判定",pending:"待运行"} as Record<string,string>)[key]??key;
}
export function Verdict({value}:{value:string}){
 return <Tag color={value==="pass"?"green":value==="fail"?"red":value==="interrupted"?"orange":"default"}>{verdictText(value)}</Tag>;
}
export function StepVerdict({result}:{result:TestStepResult}){
 if(result.state==="running")return <Tag color="blue">执行中</Tag>;
 if(result.state==="failed"&&result.verdict==="not-run")return <Tag color="red">失败</Tag>;
 if(result.verdict==="not-run"&&result.state==="completed")return <Tag>已执行</Tag>;
 return <Verdict value={result.verdict}/>;
}
export function hex(bytes:readonly number[]){
 return bytes.map(n=>n.toString(16).toUpperCase().padStart(2,"0")).join(" ");
}
function show(value:unknown){
 if(value===undefined)return "—";
 if(Array.isArray(value)&&value.every(x=>typeof x==="number"))return hex(value);
 if(typeof value==="object")return JSON.stringify(value)?.slice(0,120);
 return String(value);
}
function number(value:number|undefined){return value===undefined?"—":String(Number(value.toFixed(4)))}
export function WaveDetail({signal:s}:{signal:WaveSignalComparison}){
 const trace=s.trace??[],unit=s.unit?" "+s.unit:"";
 const start=trace[0]?.[0]??0,end=trace.at(-1)?.[0]??1;
 const values=trace.flatMap(point=>[point[1],point[2]]);
 const lo=Math.min(0,...values),hi=Math.max(0,...values);
 const points=(i:1|2)=>trace.map(t=>[6+(t[0]-start)*338/(end-start||1),78-(t[i]-lo)*68/(hi-lo||1)].join(",")).join(" ");
 return <span className={"wave-detail "+s.verdict}>
  <b>{s.signalName??"信号"} · {s.sampleCount} 点</b>
  {s.missingSampleCount>0?<span>缺 {s.missingSampleCount} 点 · {s.detail}</span>:<>
   <span>最大偏差 {number(s.maxDelta)}{unit}　允许 ±{number(s.allowedDelta)}{unit}{number(s.maxDelta)!=="0"&&s.worstAtMs!==undefined?"　出现在 "+s.worstAtMs+" ms":""}</span>
   {trace.length>0&&<>
    <span className="wave-legend">实测峰值 {number(s.peak)}{unit}　<span>参考峰值 {number(s.referencePeak)}{unit}</span></span>
    <svg viewBox="0 0 350 88" role="img" aria-label={s.signalName+" 实测与参考曲线"}>
     {[10,27,44,61,78].map(y=><path key={y} d={"M6 "+y+"H344"} stroke="#e1e9f0"/>)}
     <polyline points={points(2)} fill="none" stroke="#086acc" strokeWidth="3"/>
     <polyline points={points(1)} fill="none" stroke="#d47210" strokeWidth="1.7" strokeDasharray="5 3"/>
    </svg><span className="wave-axis"><span>{start} ms</span><span>{end} ms</span></span>
   </>}
  </>}
 </span>
}
export function StepEvidence({result}:{result:TestStepResult}){
 const value=result.actual;
 if(value&&typeof value==="object"){
  if("periodic" in value&&Array.isArray(value.periodic))return <span className="step-evidence">
   <b>{result.reason}</b>
   {value.periodic.map((f:import("@autotest/contracts").EnvironmentFrame&{sent:number},i:number)=>
    <span key={i}>{f.channel}　0x{f.canId.toString(16).toUpperCase()}{f.extended?" 扩":" 标"}　{hex(f.data)}　{f.intervalMs} ms · 已发 {f.sent} 次</span>)}
  </span>;
  if("signals" in value&&Array.isArray(value.signals))return <span className="step-evidence">
    {value.signals.map((signal:WaveSignalComparison,i:number)=><WaveDetail signal={signal} key={i}/>)}
  </span>;
  if("sampleCount" in value&&"signalNames" in value&&Array.isArray(value.signalNames))
   return <span className="step-evidence">{value.signalNames.join(" / ")} · {String(value.sampleCount)} 点
    {"keyMask" in value&&<> · {["","K1","K2","K1 + K2"][Number(value.keyMask)]} · 600 ms</>}
   </span>;
 }
 return <span className="step-evidence">
  <span>{result.reason}</span>
  {(result.actual!==undefined||result.expected!==undefined)&&<span>实际 <b>{show(result.actual)}</b>{result.expected!==undefined&&<>　期望 <b>{show(result.expected)}</b></>}</span>}
 </span>
}
export function CaseEvidence({rows,cases,onEdit}:{rows:ProductionSnapshot["cases"];cases:readonly ProjectCase[];onEdit?:((caseId:Id,stepId:Id)=>void)|undefined}){
 const names=new Map<string,string>();
 function index(steps:readonly TestStep[]){
  for(const step of steps){
   names.set(step.id,step.name);
   if(step.children)index(step.children);
   for(const b of step.branches??[])index(b.children);
  }
 }
 cases.forEach(c=>index(c.steps));
 return <section className="case-evidence" aria-label="用例执行明细">
  {rows.map((c,i)=><details key={c.id} open={rows.length===1||c.verdict==="fail"||c.verdict==="not-run"}>
   <summary onClick={event=>{
    const detail=event.currentTarget.parentElement;
    if(detail&&!detail.hasAttribute("open"))requestAnimationFrame(()=>{
     if(detail.isConnected&&detail.hasAttribute("open"))detail.scrollIntoView({block:"nearest"});
    });
   }}><span>{String(cases.find(item=>item.id===c.id)?.order??i+1).padStart(2,"0")}</span><strong>{c.name}</strong><span>{c.detail}</span><Verdict value={c.verdict}/></summary>
   {c.steps?.length?c.steps.map((s,j)=><div key={j}><strong>{names.get(s.stepId)??"调用步骤"}</strong>
    <StepEvidence result={s}/>{s.verdict==="fail"&&onEdit&&names.has(s.stepId)&&<Button size="small" onClick={()=>onEdit(c.id,s.stepId)}>修改此步</Button>}<StepVerdict result={s}/></div>):<p>未执行</p>}
  </details>)}
 </section>
}
