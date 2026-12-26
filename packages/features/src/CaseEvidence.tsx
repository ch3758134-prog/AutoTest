import type {Id,ProductionSnapshot,ProjectCase,TestStep,TestStepResult} from "@autotest/contracts";
import {Button,Tag} from "antd";

export function verdictText(key:string){
 return ({pass:"合格",fail:"不合格",interrupted:"已中断","not-run":"未判定",pending:"待运行"} as Record<string,string>)[key]??key;
}
export function Verdict({value}:{value:string}){
 return <Tag color={value==="pass"?"green":value==="fail"?"red":value==="interrupted"?"orange":"default"}>{verdictText(value)}</Tag>;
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
export function StepEvidence({result}:{result:TestStepResult}){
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
  {rows.map((c,i)=><details key={c.id} open={c.verdict==="fail"}>
   <summary><span>{String(i+1).padStart(2,"0")}</span><strong>{c.name}</strong><span>{c.detail}</span><Verdict value={c.verdict}/></summary>
   {c.steps?.length?c.steps.map((s,j)=><div key={j}><strong>{names.get(s.stepId)??"调用步骤"}</strong>
    <StepEvidence result={s}/>{s.verdict==="fail"&&onEdit&&names.has(s.stepId)&&<Button size="small" onClick={()=>onEdit(c.id,s.stepId)}>修改此步</Button>}{s.verdict==="not-run"&&s.state==="completed"?<span>已执行</span>:<Verdict value={s.verdict}/>}</div>):<p>未执行</p>}
  </details>)}
 </section>
}
