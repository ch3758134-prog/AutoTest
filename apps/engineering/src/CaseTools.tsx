import React,{useState} from "react";
import {Alert,Button,Input,InputNumber,Modal,Select,Space} from "antd";
import {copyTestSteps,editLimits,id,waveRows,type DemoProject,type Id,type ProjectCase} from "@autotest/contracts";

type Props={project:DemoProject;current:ProjectCase;disabled:boolean;save:(p:DemoProject)=>Promise<boolean>;focus:(c:ProjectCase)=>void};
export function CaseTools(props:Props){
 const [dialog,set]=useState<"copy"|"limits">();
 return <div className="case-tools">
  <Button disabled={props.disabled} onClick={()=>set("copy")}>从用例新增</Button>
  <Button disabled={props.disabled} onClick={()=>set("limits")}>波形判据</Button>
  {dialog&&<Editor {...props} copy={dialog==="copy"} close={()=>set(undefined)}/>}
 </div>;
}
function Editor({project,current,save,focus,copy,close}:Props&{copy:boolean;close:()=>void}){
 const [template,setTemplate]=useState(current.id),[names,setNames]=useState(""),[busy,setBusy]=useState(false);
 const source=project.cases.find(c=>c.id===template)!;
 const lines=names.split(/\r?\n/).map(v=>v.trim()).filter(Boolean);
 const duplicates=lines.find((v,i)=>lines.indexOf(v)!==i||project.cases.some(c=>c.name===v));
 const rows=waveRows(project);
 const [draft,setDraft]=useState<Record<string,number|null>>({});
 const [filter,setFilter]=useState<Id>();
 const visible=rows.filter(r=>!filter||r.signalId===filter);
 const changed=rows.filter(r=>draft[r.key]!==undefined&&draft[r.key]!==r.limit);
 const invalid=changed.some(r=>draft[r.key]==null||!Number.isFinite(draft[r.key])||Number(draft[r.key])<0);
 const [batch,setBatch]=useState<number|null>(null);
 const add=async()=>{
  if(busy)return;
  setBusy(true);
  try{
   if(copy){
    const copies=lines.map((name,i)=>({id:id("case-"+crypto.randomUUID()),name,order:project.cases.length+i+1,
     steps:copyTestSteps(source.steps,k=>id(k+"-"+crypto.randomUUID()))}));
    if(await save({...project,cases:[...project.cases,...copies]})){
     focus(copies.at(-1)!);close();
     requestAnimationFrame(()=>document.querySelector(".case-row.selected")?.scrollIntoView({block:"nearest"}));
    }
   }else if(await save(editLimits(project,new Map(changed.map(r=>[r.key,draft[r.key]!])))))close();
  }finally{setBusy(false)}
 };
 return <Modal open width={copy?510:850} title={copy?"从已有用例新增":"波形判据 · "+project.name} onCancel={close} onOk={()=>void add()}
  maskClosable={false} confirmLoading={busy} okText={copy?"新增 "+lines.length+" 个用例":"保存 "+changed.length+" 项修改"} cancelText="取消"
  okButtonProps={{disabled:copy?!lines.length||!!duplicates:!changed.length||invalid}}>
  {copy?<div className="case-copy"><label>复制用例</label>
   <Select aria-label="复制用例" showSearch optionFilterProp="label" value={template} onChange={setTemplate}
    options={project.cases.map(c=>({value:c.id,label:c.name}))}/>
   <span>{source.steps.map(s=>s.name).join(" → ")||"空用例"}</span>
   <label>新用例名称，每行一个</label>
   <Input.TextArea aria-label="新用例名称" autoFocus rows={5} value={names} onChange={e=>setNames(e.target.value)}/>
   {duplicates?<Alert type="warning" title={"名称重复 · "+duplicates}/>:<span>按行追加到检测顺序。采集和判定独立执行，沿用原 DBC 与参考曲线。</span>}
  </div>:rows.length?<><Space wrap style={{marginBlock:12}}>
   <Select aria-label="筛选信号" style={{minWidth:205}} allowClear placeholder="全部信号" value={filter??null} onChange={v=>{setFilter(v);setBatch(null)}}
    options={[...new Map(rows.map(r=>[r.signalId,{value:r.signalId,label:r.name+" · "+r.unit}])).values()]}/>
   {filter&&<><InputNumber aria-label="统一偏差" placeholder="允许偏差" min={0} value={batch} onChange={setBatch}/>
    <Button disabled={batch===null||batch<0} onClick={()=>setDraft({...draft,...Object.fromEntries(visible.map(r=>[r.key,batch]))})}>填入这 {visible.length} 项</Button></>}
   <Button disabled={!changed.length} onClick={()=>setDraft({})}>还原修改</Button>
  </Space>
  <div className="limits-scroll"><table className="limits"><thead><tr><th>用例 / 判定步骤</th><th>动作</th><th>信号</th><th>参考峰值</th><th>原偏差</th><th>允许偏差 ±</th></tr></thead>
   <tbody>{visible.map(r=><tr key={r.key} className={changed.includes(r)?"changed":""}>
    <td>{r.caseName}<small>{r.step}</small></td><td>{r.action}</td><td>{r.name}</td><td>{r.peak??"—"} {r.unit}</td><td>±{r.limit}</td>
    <td><InputNumber aria-label={r.caseName+" · "+r.name+" 允许偏差"} value={draft[r.key]===undefined?r.limit:draft[r.key]??null}
     min={0} step={0.01} onChange={v=>setDraft({...draft,[r.key]:v})}/> {r.unit}</td></tr>)}</tbody></table></div>
  <p>{invalid?"请填写非负数":"仅保存高亮行的修改。切换信号筛选会保留其他行的编辑。"}</p></>:<p>还没有波形判定。先从波形采集选择信号、保存参考，再加入用例。</p>}
 </Modal>;
}
