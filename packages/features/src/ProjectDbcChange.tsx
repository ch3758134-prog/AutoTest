import React,{useMemo,useState} from "react";
import {Alert,Button,Checkbox,Modal,Tag} from "antd";
import {id,reviseDbc,waveRows,type DbcDocument,type DemoProject} from "@autotest/contracts";

export function ProjectDbcChange({project,base,raw,commit,close}:{project:DemoProject;base:DbcDocument;raw:string;commit:(next:DemoProject)=>Promise<boolean>;close:()=>void}){
 const [convert,setConvert]=useState(false),[saving,setSaving]=useState(false);
 const plan=useMemo(()=>reviseDbc(project,base,raw,convert,k=>id(k+"-"+crypto.randomUUID()),Date.now()),[project,base,raw,convert]);
 const preview=plan.ok?plan.value:undefined;
 const before=waveRows(project);
 const peaks=preview?waveRows(preview.next).flatMap(r=>{
  const previous=before.find(b=>b.key===r.key);
  return previous&&previous.peak!==r.peak?[r.name+" · 参考峰值 "+previous.peak+" → "+r.peak+" "+r.unit]:[];
 }):[];
 const apply=async()=>{
  if(!preview||saving)return;
  setSaving(true);
  try{if(await commit(preview.next))close()}finally{setSaving(false)}
 };
 return <Modal open width={610} title={"更新工程 DBC · "+project.name} onCancel={close} maskClosable={false}
  footer={<><Button onClick={close} disabled={saving}>取消</Button><Button type="primary" disabled={!preview} loading={saving} onClick={()=>void apply()}>确认更新 DBC</Button></>}>
  <p><b>{base.name}</b>　r{base.revision} → r{base.revision+1}</p>
  {!plan.ok&&<Alert type="error" title={plan.error.message}/>}
  {preview&&<div style={{maxHeight:"40vh",overflow:"auto"}}>
   {preview.changed.map((s,i)=><div key={i}>{s}</div>)}
   {preview.affected.length>0&&<><p>标定变化涉及</p>{preview.affected.map(s=><Tag color="blue" key={s} style={{marginBottom:6}}>{s}</Tag>)}</>}
   {!preview.affected.length&&<p>已用信号的系数和偏移未变。</p>}
  </div>}
  {(!!preview?.recalibrated.length||convert)&&<div style={{background:"#f1f6fc",padding:14,marginBlock:14,borderRadius:8}}>
   <Checkbox checked={convert} onChange={e=>setConvert(e.target.checked)}>按新系数和偏移换算本工程的参考曲线</Checkbox>
   {!convert&&<div>保留原参考值，新解码的电流可能超出原判据。</div>}
   {[...new Set(peaks)].map(s=><div key={s}>{s}</div>)}
  </div>}
  <p>所有引用随工程更新。保留信号期望值、允许偏差、原始采集和旧检测记录。</p>
 </Modal>
}
