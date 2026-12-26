import {useState} from "react";
import {Alert,Button,Checkbox,Input,Modal,Progress,Space,Tag} from "antd";
import {inspectProgram,type DemoProject,type Id,type ProductionSnapshot} from "@autotest/contracts";
import {CaseEvidence,Verdict} from "@autotest/features";

export function FlashSetup({project,onSave,onClose}:{project:DemoProject;onSave:(p:DemoProject)=>Promise<boolean>;onClose:()=>void}){
 const [enabled,setEnabled]=useState(!!project.preFlash);
 const [file,setFile]=useState(project.preFlash?.fileName??"");
 const [target,setTarget]=useState(project.preFlash?.target??project.name);
 const [busy,setBusy]=useState(false);
 async function save(){
  const {preFlash,...base}=project;
  setBusy(true);
  const ok=await onSave(enabled?{...base,preFlash:{fileName:file.trim(),target:target.trim()}}:base);
  setBusy(false);if(ok)onClose();
 }
 return <Modal open title={"检测设置 · "+project.name} onCancel={onClose} onOk={()=>void save()} confirmLoading={busy}
  okText="保存设置" okButtonProps={{disabled:enabled&&(!file.trim()||!target.trim())}}>
  <div className="flash-setup">
   <Checkbox checked={enabled} onChange={e=>setEnabled(e.target.checked)}>每次完整检测前烧录</Checkbox>
   <small>适用于整程试跑、生产检测和复检。单个用例调试不执行此项。</small>
   {enabled&&<>
    <Space><Button onClick={()=>setFile("EPB-demo.bin")}>使用演示固件</Button>
    <label className="file-button">选择本地文件<input aria-label="前置固件" type="file" onChange={e=>{const f=e.target.files?.[0];if(f)setFile(f.name)}}/></label></Space>
    <div>{file||"尚未选择固件"}</div>
    <label>烧录目标<Input aria-label="前置烧录目标" value={target} onChange={e=>setTarget(e.target.value)}/></label>
    <small>虚拟环境只保存文件名和目标，不读取固件内容。</small>
   </>}
  </div>
 </Modal>
}

type Props={project:DemoProject;state:ProductionSnapshot;busy:boolean;dirty:boolean;onRun:()=>void;onStop:()=>void;
 onClose:()=>void;onExport:()=>void;sendOnline:boolean;sending:boolean;onEdit:(caseId?:Id,stepId?:Id)=>void;onSetup:()=>void};
export function ProgramPanel({project,state,busy,dirty,onRun,onStop,onClose,onExport,onEdit,onSetup,sendOnline,sending}:Props){
 const {errors,unchecked}=inspectProgram(project);
 const current=state.projectId===project.projectId&&state.revision===project.updatedAt;
 const rows=current?state.cases:[...project.cases].sort((a,b)=>a.order-b.order).map(c=>({id:c.id,name:c.name,verdict:"pending" as const}));
 const done=rows.filter(c=>c.verdict!=="pending").length;
 const invalid=dirty||!!errors.length;
 const isFinal=current&&["finished","blocked","stopped"].includes(state.phase);
 return <Modal open width={800} title={"整程试跑 · "+project.name} onCancel={onClose} footer={<Space wrap>
   <Button onClick={onClose}>返回编排</Button>
   {busy?<Button danger onClick={onStop}>停止整程</Button>:<Button type="primary" disabled={invalid} onClick={onRun}>{isFinal?"重新试跑":"开始整程试跑"}</Button>}
   <Button onClick={onExport} loading={sending} disabled={busy||invalid}>{sendOnline?"交给生产":"导出给生产"}</Button>
  </Space>}>
  <div className="program-review">
   <div className="program-meta"><strong>{rows.length} 个用例</strong>
    <span>烧录　{project.preFlash?project.preFlash.fileName+" · "+project.preFlash.target:"未启用"}</span>
    <Button size="small" disabled={busy} onClick={onSetup}>检测设置</Button>
   </div>
   {invalid?<Alert type="warning" title={dirty?"仍有未应用的步骤草稿":errors.join("、")} action={<Button onClick={()=>onEdit()}>返回修改</Button>}/>:
    unchecked.length>0&&<Alert type="warning" title={unchecked.join("、")+" 未设置判据，不能判合格"}/>}
   <div className="program-state" role="status">
    <span>{current?state.statusText:"虚拟工位将按工程顺序执行，完成后保留记录"}</span>
    {isFinal?<Verdict value={state.verdict}/>:<Tag>{done} / {rows.length}</Tag>}
   </div>
   {current&&state.phase==="flash"&&<Progress percent={state.flashPercent}/>}
   <CaseEvidence rows={rows} cases={project.cases} onEdit={isFinal?onEdit:undefined}/>
  </div>
 </Modal>
}
