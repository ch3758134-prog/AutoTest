import {CaseTools} from "./CaseTools.js";
import {ProgramPanel,FlashSetup} from "./ProgramPanel.js";
import {StepFields,stepNote,responseText,responseBytes,normalizeInput} from "./StepFields.js";
import {pendingDefinition,StepEvidence,StepVerdict,Verdict,hex} from "@autotest/features";
import React,{useEffect,useMemo,useRef,useState}from"react";
import{createRoot}from"react-dom/client";
import{Alert,App as AntdApp,Button,Card,Dropdown,Empty,Input,Modal,Select,Space,Tag,Typography}from"antd";
import type{DemoProject,ProjectCase,TestStep,TestRunSnapshot,SendFrameInput,Id}from"@autotest/contracts";
import{id,copyTestSteps}from"@autotest/contracts";
import motorExample from "./EPB-21.autotest-project.json?raw";
import {buildExample,exampleId,buildFiveCaseExample,fiveId} from "./Example.js";
import {composeEngineering} from "./composition.js";
import{canFields,parseCanFields,type CapabilityContext}from"@autotest/features";
import{VirtualShell,SectionTitle}from"@autotest/ui";
import { LiveFrames } from "./LiveFrames.js";
import"./style.css";

const newId=(kind:string)=>id(`${kind}-${crypto.randomUUID()}`);
type View="workspace"|"test"|"records"|"dbc"|"diagnostic"|"flash"|"bench"|"wave";
type InsertTarget={value:string;label:string;stepId?:Id;branchId?:Id};
type InspectorDraft={name:string;inputJson:string};
function download(name:string,text:string){const a=document.createElement("a");a.href=URL.createObjectURL(new Blob([text],{type:"application/json"}));a.download=name;a.click();setTimeout(()=>URL.revokeObjectURL(a.href),1000);}
function readDrafts(projectId:Id):Record<string,InspectorDraft>{try{return JSON.parse(localStorage.getItem(`ui-rebuild:step-drafts:${projectId}`)??"{}") as Record<string,InspectorDraft>}catch{return{}}}
function insertInto(steps:readonly TestStep[],target:InsertTarget,step:TestStep):readonly TestStep[]{
 if(!target.stepId)return[...steps,step];
 let inserted=false;
 const visit=(nodes:readonly TestStep[]):readonly TestStep[]=>nodes.map(current=>{
  if(current.id===target.stepId){inserted=true;if(target.branchId)return{...current,branches:(current.branches??[]).map(branch=>branch.id===target.branchId?{...branch,children:[...branch.children,step]}:branch)};return{...current,children:[...(current.children??[]),step]};}
  return{...current,...(current.children?{children:visit(current.children)}:{}),...(current.branches?{branches:current.branches.map(branch=>({...branch,children:visit(branch.children)}))}:{})};
 });
 const result=visit(steps);return inserted?result:[...steps,step];
}
function updateStep(steps:readonly TestStep[],stepId:Id,update:(step:TestStep)=>TestStep):readonly TestStep[]{return steps.map(step=>step.id===stepId?update(step):{...step,...(step.children?{children:updateStep(step.children,stepId,update)}:{}),...(step.branches?{branches:step.branches.map(branch=>({...branch,children:updateStep(branch.children,stepId,update)}))}:{})});}
function removeStep(steps:readonly TestStep[],stepId:Id):readonly TestStep[]{return steps.filter(x=>x.id!==stepId).map(step=>({...step,...(step.children?{children:removeStep(step.children,stepId)}:{}),...(step.branches?{branches:step.branches.map(branch=>({...branch,children:removeStep(branch.children,stepId)}))}:{})}));}
function reorderStep(steps:readonly TestStep[],stepId:Id,delta:number):readonly TestStep[]{const index=steps.findIndex(x=>x.id===stepId);if(index>=0){const next=index+delta;if(next<0||next>=steps.length)return steps;const copy=[...steps];[copy[index],copy[next]]=[copy[next]!,copy[index]!];return copy;}return steps.map(step=>({...step,...(step.children?{children:reorderStep(step.children,stepId,delta)}:{}),...(step.branches?{branches:step.branches.map(branch=>({...branch,children:reorderStep(branch.children,stepId,delta)}))}:{})}));}
function getStep(steps:readonly TestStep[],stepId:Id):TestStep|undefined{for(const step of steps){if(step.id===stepId)return step;const nested=step.children?getStep(step.children,stepId):undefined;if(nested)return nested;for(const branch of step.branches??[]){const found=getStep(branch.children,stepId);if(found)return found;}}return undefined;}
function insertTargets(steps:readonly TestStep[]):InsertTarget[]{const result:InsertTarget[]=[{value:"root",label:"用例末尾（顶层）"}];const visit=(nodes:readonly TestStep[])=>{for(const step of nodes){if(step.kind==="can.periodic")result.push({value:`child:${step.id}`,label:step.name+" / 发送期间",stepId:step.id});if(step.kind==="loop")result.push({value:`child:${step.id}`,label:`${step.name} / 循环体`,stepId:step.id});for(const branch of step.branches??[])result.push({value:`branch:${step.id}:${branch.id}`,label:`${step.name} / ${branch.name}`,stepId:step.id,branchId:branch.id});if(step.children)visit(step.children);for(const branch of step.branches??[])visit(branch.children);}};visit(steps);return result;}
type StepRow={step?:TestStep;label?:string;depth:number};
function rowsFor(steps:readonly TestStep[],depth=0,collapsed:ReadonlySet<Id>=new Set(),query=""):StepRow[]{
 const rows:StepRow[]=[];const needle=query.trim().toLocaleLowerCase();
 for(const step of steps){
  const childRows:StepRow[]=[];
  if(!collapsed.has(step.id)||needle){
   for(const branch of step.branches??[]){
    const branchRows=rowsFor(branch.children,depth+2,collapsed,needle);
    const label=`${branch.name}${branch.when===undefined?"":` · ${String(branch.when)}`}`;
    if(!needle||label.toLocaleLowerCase().includes(needle)||branchRows.length){childRows.push({label,depth:depth+1},...branchRows);}
   }
   if(step.children)childRows.push(...rowsFor(step.children,depth+1,collapsed,needle));
   if(step.kind==="can.periodic"&&(!needle||childRows.length))childRows.push({label:step.children?.length?"停止本组周期":"在发送期间插入步骤 · 结束后自动停发",depth:depth+1});
  }
  const matches=!needle||`${step.name} ${step.kind} ${JSON.stringify(step.input)}`.toLocaleLowerCase().includes(needle);
  if(matches||childRows.length)rows.push({step,depth},...childRows);
 }
 return rows;
}
function findInsertTarget(steps:readonly TestStep[],stepId:Id):InsertTarget{for(const parent of steps){if(parent.children?.some(x=>x.id===stepId))return{value:`child:${parent.id}`,label:parent.name+(parent.kind==="can.periodic"?" / 发送期间":" / 循环体"),stepId:parent.id};for(const branch of parent.branches??[]){if(branch.children.some(x=>x.id===stepId))return{value:`branch:${parent.id}:${branch.id}`,label:`${parent.name} / ${branch.name}`,stepId:parent.id,branchId:branch.id};const nested=findInsertTarget(branch.children,stepId);if(nested.stepId)return nested;}const nested=parent.children?findInsertTarget(parent.children,stepId):undefined;if(nested?.stepId)return nested;}return{value:"root",label:"用例末尾（顶层）"};}
function makeStep(kind:TestStep["kind"],order:number):TestStep{
 const base:TestStep={id:newId("step"),kind,name:`${kind} ${order}`,input:{}};
 if(kind==="can.periodic")return{...base,name:"环境报文",input:{frames:[{channel:"CAN1",canId:0x18ff5027,extended:true,data:[0,32,0,50,0,0,0,0],intervalMs:100}]},children:[]};
 if(kind==="can.send")return{...base,name:`发送 CAN ${order}`,input:{channel:"CAN1",canId:0x18ff5027,extended:true,data:[0,32,0,50,0,0,0,0]}};
 if(kind==="can.wait")return{...base,name:`观察 CAN ${order}`,input:{milliseconds:100}};
 if(kind==="bench.key")return{...base,name:`按键动作 ${order}`,input:{mask:1}};
 if(kind==="bench.ign")return{...base,name:"IGN 操作",input:{enabled:true}};
 if(kind==="uds.request")return{...base,name:`UDS 请求 ${order}`,input:{channel:"CAN1",requestCanId:0x7e0,responseCanId:0x7e8,bytes:[0x22,0xf1,0x90],timeoutMs:500}};
 if(kind==="wave.capture")return{...base,name:`采集波形 ${order}`,input:{source:"CAN1",signalIds:[],durationMs:200}};
 if(kind==="wave.compare")return{...base,name:`波形判定 ${order}`,input:{referenceId:"",expectedVerdict:"pass"}};
  if(kind==="flash.run")return{...base,name:`烧录 ${order}`,input:{fileName:"",sizeBytes:0,target:"ECU virtual",channel:"CAN1"}};
 if(kind==="variable.set")return{...base,name:`设置变量 ${order}`,input:{name:"pressure",value:0}};
 if(kind==="assert")return{...base,name:`判定 ${order}`,input:{}};
 if(kind==="if")return{...base,name:`条件分支 ${order}`,input:{actual:true,expected:true},branches:[{id:newId("branch"),name:"then",when:true,children:[]},{id:newId("branch"),name:"else",when:false,children:[]}]};
 if(kind==="switch")return{...base,name:`多分支 ${order}`,input:{selector:1},branches:[{id:newId("branch"),name:"CASE 1",when:1,children:[]},{id:newId("branch"),name:"CASE 2",when:2,children:[]}]};
 if(kind==="loop")return{...base,name:`循环 ${order}`,input:{count:2},children:[]};
 return{...base,name:`公共流程调用 ${order}`,input:{subroutineId:""}};
}
const actionOptions=[{value:"can.send",label:"CAN 单次发送"},{value:"can.periodic",label:"周期发送"},{value:"can.wait",label:"CAN 观察窗口"},{value:"bench.key",label:"KEY 按键动作"},{value:"bench.ign",label:"IGN 操作"},{value:"uds.request",label:"UDS 请求"},{value:"wave.capture",label:"波形采集"},{value:"wave.compare",label:"波形判定"},{value:"flash.run",label:"前置烧录"},{value:"variable.set",label:"设置变量"},{value:"assert",label:"显式判据"},{value:"if",label:"IF / ELSE"},{value:"switch",label:"SWITCH / CASE"},{value:"loop",label:"LOOP"},{value:"call",label:"公共流程调用"}];

function EngineeringWorkbench({runtime,registry,ports,send}:ReturnType<typeof composeEngineering>){
 const{message:toast,modal:dialogs}=AntdApp.useApp();
 type AddSequence=NonNullable<CapabilityContext["addSequenceToTest"]>;
 type Handoff={sequence:Parameters<AddSequence>[0];resources:Parameters<AddSequence>[1];finish:(ok:boolean)=>void};
 const [handoff,setHandoff]=useState<Handoff>();
 const [firstCase,setFirstCase]=useState(""),[firstProject,setFirstProject]=useState("");
 const [writing,setWriting]=useState(false);
 const saving=useRef(false);
 const [programOpen,setProgramOpen]=useState(false),[setupOpen,setSetupOpen]=useState(false);
 const [program,setProgram]=useState(()=>runtime.program.get(runtime.scope));
 const [initialCase,setInitialCase]=useState("");
 const [renaming,setRenaming]=useState("");
 const [editCaseOpen,setEditCaseOpen]=useState(false);
 const busy=["preparation","flash","testing","closing"].includes(program.phase);
 useEffect(()=>runtime.program.subscribe(runtime.scope,setProgram),[runtime]);
 const[addingCase,setAddingCase]=useState(false);
 const[view,setView]=useState<View>("workspace"),[projects,setProjects]=useState<readonly DemoProject[]>([]),[project,setProject]=useState<DemoProject>(),[modal,setModal]=useState(false),[name,setName]=useState(""),[caseName,setCaseName]=useState(""),[selectedCase,setSelectedCase]=useState<Id>(),[selectedStep,setSelectedStep]=useState<Id>(),[stepDraft,setStepDraft]=useState<TestStep>(),[inputJson,setInputJson]=useState("{}"),[drafts,setDrafts]=useState<Record<string,InspectorDraft>>({}),[run,setRun]=useState<TestRunSnapshot>(),[runId,setRunId]=useState<Id>(),[records,setRecords]=useState<readonly unknown[]>([]),[stepKind,setStepKind]=useState<TestStep["kind"]>("can.send"),[targetValue,setTargetValue]=useState("root"),[undoStack,setUndoStack]=useState<DemoProject[]>([]),[redoStack,setRedoStack]=useState<DemoProject[]>([]),[debugMode,setDebugMode]=useState(false),[frameFocus,setFrameFocus]=useState<{sequence:number;requestId:number}>(),[stepSearch,setStepSearch]=useState(""),[collapsedByCase,setCollapsedByCase]=useState<Record<string,readonly Id[]>>({});const frameRequest=useRef(0);
 useEffect(()=>{let live=true;const close=()=>void runtime.shutdown();window.addEventListener("pagehide",close);void runtime.projects.list(runtime.scope).then(r=>{if(r.ok&&live){setProjects(r.value);
   if(send&&new URLSearchParams(location.search).get("example")==="EPB-25"){
    const url=new URL(window.location.href);const canView=url.searchParams.get("view")==="can";url.searchParams.delete("example");if(canView)url.searchParams.delete("view");
    window.history.replaceState(null,"",url.href);
    void openExample("extended",canView);return;
   }
   const last=r.value.find(item=>item.projectId===localStorage.getItem("at.engineering.last"))??r.value[0];if(last){setProject(last);setSelectedCase(last.cases[0]?.id);setDrafts(readDrafts(last.projectId))}}});const stop=runtime.tests.subscribe(runtime.scope,x=>setRun(x));return()=>{live=false;stop();window.removeEventListener("pagehide",close);close();};},[]);
 useEffect(()=>{if(project)localStorage.setItem(`ui-rebuild:step-drafts:${project.projectId}`,JSON.stringify(drafts))},[project?.projectId,drafts]);
 useEffect(()=>{if(project)localStorage.setItem("at.engineering.last",project.projectId);setRun(undefined);setRunId(undefined);setTargetValue("root");setStepSearch("")},[project?.projectId]);
 const [trial,setTrial]=useState<{projectId:Id;stepId:Id;caseId:Id;draftId:string;name:string;frame:SendFrameInput}>();
 useEffect(()=>{if(view!=="workspace")setFrameFocus(undefined)},[view]);
 const [caseFilter,setCaseFilter]=useState("");
 useEffect(()=>setCaseFilter(""),[project?.projectId,project?.cases.length]);
 const currentCase=project?.cases.find(c=>c.id===selectedCase);const steps=currentCase?.steps??[];const collapseKey=project&&selectedCase?`${project.projectId}/${selectedCase}`:undefined;const allRows=useMemo(()=>rowsFor(steps),[steps]);const collapsedSteps=useMemo(()=>new Set(collapseKey?collapsedByCase[collapseKey]??[]:[]),[collapseKey,collapsedByCase]);const visibleRows=useMemo(()=>rowsFor(steps,0,collapsedSteps,stepSearch),[steps,collapsedSteps,stepSearch]);const dirtyCount=allRows.filter(row=>{if(!row.step)return false;const draft=drafts[row.step.id];return !!draft&&(draft.name!==row.step.name||draft.inputJson.trim()!==JSON.stringify(row.step.input,null,2));}).length;
 const dirtyProgram=!!project?.cases.some(c=>rowsFor(c.steps).some(({step})=>{
  if(!step)return false;
  const d=drafts[step.id];
  return d&&(d.name!==step.name||d.inputJson.trim()!==JSON.stringify(step.input,null,2));
 }));
 const running=!!run&&["accepted","running","stopping"].includes(run.state);
 const [sending,setSending]=useState(false);
 const handToProduction=async()=>{
  if(!send)return exportProject();
  if(!project||busy||sending||dirtyProgram)return;
  setSending(true);
  try{
   const file=await send(project.projectId);
   dialogs.success({title:"工程已交给生产检测",content:<div>
    <strong>{file.name}</strong> · {file.count} 个用例
    <p>在同一浏览器打开生产检测，点“接收工程”确认此版本。后续编辑不会自动更新生产工位。</p>
    <Button href="./production/" target="_blank" rel="noopener">打开生产检测</Button></div>,okText:"留在调试"});
  }catch(e){toast.error(e instanceof Error?e.message:"交接失败，请检查浏览器存储")}
  finally{setSending(false)}
 };
 const exportProject=async()=>{
  if(!project)return;
  if(dirtyProgram){toast.warning("先应用或放弃尚未保存的步骤草稿");return}
  const r=await runtime.projects.exportJson(runtime.scope,project.projectId);
  if(r.ok)download(project.name+".autotest-project.json",r.value);else toast.error(r.error.message)
 };
 const refresh=async()=>{const r=await runtime.projects.list(runtime.scope);if(r.ok)setProjects(r.value)};
 const persist=async(next:DemoProject,remember=true)=>{const r=await runtime.projects.save(runtime.scope,next);if(r.ok){if(remember&&project){setUndoStack(x=>[...x.slice(-49),project]);setRedoStack([])}setProject(r.value);await refresh();return true}toast.error(r.error.message);return false};
 const latestActions=useRef({project,currentCase,targetValue,persist});latestActions.current={project,currentCase,targetValue,persist};
 const commitSequence=async(item:Handoff,setup=false)=>{
  if(saving.current)return;
  saving.current=true;
  setWriting(true);
  try{
   const current=latestActions.current;
   let base=current.project,selected=item.resources.newCaseName?undefined:current.currentCase;
   const appendCase=!selected;
   if(!base){
    const created=await runtime.projects.create(runtime.scope,firstProject);
    if(!created.ok){toast.error(created.error.message);return}
    base=created.value;
    setProject(base);setProjects(list=>[...list,created.value]);
    setUndoStack([]);setRedoStack([]);setDrafts({});
   }
   if(!selected)selected={id:newId("case"),order:base.cases.length+1,name:item.resources.newCaseName||firstCase.trim()||"用例 1",steps:[]};
   const target=insertTargets(selected.steps).find(x=>x.value===current.targetValue)??{value:"root",label:"用例末尾"};
   const updated={...selected,steps:item.sequence.reduce((steps,step)=>insertInto(steps,target,step),selected.steps)};
   const cases=!appendCase?base.cases.map(c=>c.id===updated.id?updated:c):[...base.cases,updated];
   const definitions=new Map(base.definitions.map(v=>[v.id,v]));
   const references=new Map(base.waveReferences.map(v=>[v.id,v]));
   for(const def of item.resources.definitions){
    const saved=definitions.get(def.id);
    if(saved&&(saved.revision!==def.revision||saved.rawText!==def.rawText)){
     toast.warning(def.name+" 与工程修订不一致，请按当前工程 DBC 重新选择信号");item.finish(false);return;
    }
    definitions.set(def.id,def);
   }
   for(const ref of item.resources.waveReferences){
    const saved=references.get(ref.id);
    if(saved&&JSON.stringify(saved)!==JSON.stringify(ref)){
     toast.warning(ref.name+" 与工程参考不一致，请重新选择参考");item.finish(false);return;
    }
    references.set(ref.id,ref);
   }
   if(!await current.persist({...base,cases,definitions:[...definitions.values()],waveReferences:[...references.values()]})){
    if(!setup)item.finish(false);
    return;
   }
   const last=item.sequence.at(-1)!;
   setTargetValue(last.kind==="can.periodic"&&!last.children?.length?"child:"+last.id:target.value);
   setSelectedCase(updated.id);setSelectedStep(last.id);setStepDraft(last);
   setInputJson(JSON.stringify(last.input,null,2));setStepSearch("");
   setCollapsedByCase(prev=>({...prev,[base.projectId+"/"+updated.id]:[]}));
   setView("test");setHandoff(undefined);item.finish(true);
   toast.success(`已加入「${updated.name}」· ${target.label}`);
  }finally{saving.current=false;setWriting(false)}
 };
 const acceptSequence:AddSequence=(sequence,resources)=>new Promise<boolean>(finish=>{
  if(!sequence.length||saving.current){finish(false);return}
  const item={sequence:structuredClone(sequence),resources:structuredClone(resources),finish};
  if(latestActions.current.currentCase||item.resources.newCaseName){void commitSequence(item);return}
  setFirstProject("");setFirstCase("");setHandoff(item);
 });
 const resetInspector=()=>{
  setDrafts({});setSelectedStep(undefined);setStepDraft(undefined);setInputJson("{}");setRun(undefined);setRunId(undefined);
 };
 const replaceProject=async(next:DemoProject)=>{
  if(saving.current||running||busy){toast.warning("请等待当前任务结束");return false}
  if(dirtyProgram){toast.warning("请先应用或放弃未保存的步骤修改");return false}
  const base=latestActions.current.project;
  if(!base||next.projectId!==base.projectId||next.updatedAt!==base.updatedAt){toast.warning("工程已更新，请重新打开编辑");return false}
  saving.current=true;setWriting(true);
  try{
   if(!await latestActions.current.persist(next))return false;
   resetInspector();return true;
  }finally{saving.current=false;setWriting(false)}
 };
 const context:CapabilityContext=useMemo(()=>({scope:runtime.scope,ports,project,replaceProject,
  canTrial:trial&&trial.projectId===project?.projectId&&trial.caseId===selectedCase&&trial.stepId===stepDraft?.id&&stepDraft.kind==="can.send"?{
   ...trial,stage:frame=>{
    if(busy||running){toast.warning("请先结束试跑");return}
    stageInputText(JSON.stringify({...parsedInput,...frame},null,2));
    setView("test");setTrial(undefined);
   }
  }:undefined,caseName:currentCase?.name,addToTest:(kind,input,stepName)=>{void acceptSequence([{id:newId("step"),kind:kind as TestStep["kind"],name:stepName??kind,input,...kind==="can.periodic"?{children:[]}:{}}],{definitions:[],waveReferences:[]})},addSequenceToTest:acceptSequence,navigateTo:target=>{if(target.capabilityId==="capture.wave")setView("wave");if(target.capabilityId==="can.observe"){setView("workspace");if(target.frameSequence!==undefined)setFrameFocus({sequence:target.frameSequence,requestId:++frameRequest.current});}},frameFocus}),[project,selectedCase,currentCase?.name,frameFocus,dirtyProgram,running,busy,trial,stepDraft,inputJson]);
 const modules=useMemo(()=>Object.fromEntries(
  registry.listCapabilities().map(def=>[def.capabilityId,def.create(context)] as const)
 ),[registry,context]);
 useEffect(()=>()=>Object.values(modules).forEach(m=>m?.dispose()),[modules]);
 const createProject=async()=>{
  if(saving.current)return;
  saving.current=true;
  try{
   const r=await runtime.projects.create(runtime.scope,name);
   if(!r.ok){toast.error(r.error.message);return}
   const created=r.value;
   setProject(created);setProjects(x=>[...x,created]);setSelectedCase(undefined);setSelectedStep(undefined);setStepDraft(undefined);
   setDrafts({});setName("");setModal(false);setUndoStack([]);setRedoStack([]);setView("test");
   if(initialCase.trim()){
    const c={id:newId("case"),name:initialCase.trim(),order:1,steps:[]};
    if(await persist({...created,cases:[c]},false))setSelectedCase(c.id)
   }
   setInitialCase("");
  }finally{saving.current=false}
 };
 const editCase=async(mode:"rename"|"copy"|"delete")=>{
  if(!project||!currentCase||(!renaming.trim()&&mode!=="delete"))return;
  const c={...currentCase,name:renaming.trim()};
  const next=mode==="copy"?{...c,id:newId("case"),steps:copyTestSteps(c.steps,newId)}:c;
  const cases=(mode==="delete"?project.cases.filter(v=>v.id!==c.id):mode==="copy"?[...project.cases,next]:project.cases.map(v=>v.id===c.id?next:v)).map((v,i)=>({...v,order:i+1}));
  if(await persist({...project,cases})){
   setSelectedCase(mode==="delete"?cases[0]?.id:next.id);setStepDraft(undefined);setSelectedStep(undefined);setEditCaseOpen(false);setRun(undefined);setRunId(undefined);
  }
 };
 const openProject=async(projectId:string)=>{const r=await runtime.projects.get(runtime.scope,id(projectId));if(!r.ok){toast.error(r.error.message);return}setProject(r.value);setSelectedCase(r.value.cases[0]?.id);setSelectedStep(undefined);setStepDraft(undefined);setDrafts(readDrafts(r.value.projectId));setUndoStack([]);setRedoStack([]);};
 const openExample=async(motor:boolean|"extended"=false,canView=false)=>{
  if(saving.current||busy||running)return;
  saving.current=true;
  try{
   const selectedId=motor==="extended"?fiveId:motor?id(JSON.parse(motorExample).projectId):exampleId;
   const existing=await runtime.projects.get(runtime.scope,selectedId);
   if(!existing.ok){
    const created=await runtime.projects.importJson(runtime.scope,motor==="extended"?JSON.stringify(buildFiveCaseExample(JSON.parse(motorExample) as DemoProject)):motor?motorExample:JSON.stringify(buildExample()));
    if(!created.ok){toast.error(created.error.message);return}
    await refresh();
   }
   await openProject(selectedId);setView(canView?"workspace":"test");
  }finally{saving.current=false}
 };
 const duplicateProject=async()=>{if(!project)return;const r=await runtime.projects.clone(runtime.scope,project.projectId,`${project.name} 副本`);if(!r.ok){toast.error(r.error.message);return}setProject(r.value);setProjects(x=>[...x,r.value]);setSelectedCase(r.value.cases[0]?.id);setSelectedStep(undefined);setStepDraft(undefined);setDrafts({});setUndoStack([]);setRedoStack([]);toast.success("已创建独立工程副本")};
 const addCase=async()=>{if(!project)return toast.warning("请先创建或打开工程");if(addingCase)return;const submittedName=caseName.trim();const c:ProjectCase={id:newId("case"),name:submittedName||`用例 ${project.cases.length+1}`,order:project.cases.length+1,steps:[]};const next={...project,cases:[...project.cases,c]};setAddingCase(true);setCaseName("");try{if(await persist(next)){setSelectedCase(c.id);setSelectedStep(undefined);setStepDraft(undefined);setView("test")}else setCaseName(value=>value||submittedName)}finally{setAddingCase(false)}};
 const addStep=async()=>{if(!project||!currentCase)return;const target=insertTargets(currentCase.steps).find(x=>x.value===targetValue)??{value:"root",label:"用例末尾"};const step=makeStep(stepKind,rowsFor(currentCase.steps).length+1);const cases=project.cases.map(c=>c.id===currentCase.id?{...c,steps:insertInto(c.steps,target,step)}:c);if(await persist({...project,cases})){if(step.kind==="can.periodic")setTargetValue("child:"+step.id);setSelectedStep(step.id);setStepDraft(step);setInputJson(JSON.stringify(step.input,null,2))}};
 const editStep=async()=>{if(!project||!currentCase||!stepDraft)return;let input:Readonly<Record<string,unknown>>;try{input=JSON.parse(inputJson) as Record<string,unknown>}catch{toast.error("步骤参数 JSON 格式错误");return}const normalized=normalizeInput(stepDraft.kind,input);
 if(!stepDraft.name.trim()||!normalized){toast.error("请检查名称、ID 或十六进制数据");return}
 input=normalized;const cases=project.cases.map(c=>c.id===currentCase.id?{...c,steps:updateStep(c.steps,stepDraft.id,s=>({...s,name:stepDraft.name,input}))}:c);if(await persist({...project,cases})){setStepDraft({...stepDraft,input});setInputJson(JSON.stringify(input,null,2));setDrafts(x=>{const next={...x};delete next[stepDraft.id];return next});toast.success("步骤名称与参数已保存")}};
 const copyStep=async()=>{if(!project||!currentCase||!stepDraft)return;let input=stepDraft.input;try{input=JSON.parse(inputJson) as Record<string,unknown>}catch{toast.error("步骤参数 JSON 格式错误");return}const normalized=normalizeInput(stepDraft.kind,input);
 if(!stepDraft.name.trim()||!normalized){toast.error("请检查名称、ID 或十六进制数据");return}
 input=normalized;const copied=copyTestSteps([{...stepDraft,input}],newId)[0]!;const target=findInsertTarget(currentCase.steps,stepDraft.id);const cases=project.cases.map(c=>c.id===currentCase.id?{...c,steps:insertInto(c.steps,target,copied)}:c);if(await persist({...project,cases})){setSelectedStep(copied.id);setStepDraft(copied);setInputJson(JSON.stringify(copied.input,null,2));setDrafts(x=>({...x,[copied.id]:{name:copied.name,inputJson:JSON.stringify(copied.input,null,2)}}))}};
 const deleteStep=async()=>{if(!project||!currentCase||!selectedStep)return;const cases=project.cases.map(c=>c.id===currentCase.id?{...c,steps:removeStep(c.steps,selectedStep)}:c);if(await persist({...project,cases})){setSelectedStep(undefined);setStepDraft(undefined);setDrafts(x=>{const next={...x};delete next[selectedStep];return next})}};
 const moveStep=async(delta:number)=>{if(!project||!currentCase||!selectedStep)return;const cases=project.cases.map(c=>c.id===currentCase.id?{...c,steps:reorderStep(c.steps,selectedStep,delta)}:c);await persist({...project,cases})};
 const moveCase=async(index:number,delta:number)=>{if(!project)return;const list=[...project.cases],to=index+delta;if(to<0||to>=list.length)return;[list[index],list[to]]=[list[to]!,list[index]!];const cases=list.map((c,i)=>({...c,order:i+1}));await persist({...project,cases})};
 const restore=async(forward:boolean)=>{
  const snapshot=(forward?redoStack:undoStack).at(-1);
  if(!project||!snapshot||saving.current||busy||running)return;
  if(dirtyProgram){toast.warning("请先应用或放弃未保存的步骤修改");return}
  saving.current=true;setWriting(true);
  try{
   if(!await persist(snapshot,false))return;
   if(forward){setRedoStack(x=>x.slice(0,-1));setUndoStack(x=>[...x,project])}
   else{setUndoStack(x=>x.slice(0,-1));setRedoStack(x=>[...x,project])}
   const focus=snapshot.cases.find(c=>c.id===selectedCase)??snapshot.cases.at(-1);
   setSelectedCase(focus?.id);resetInspector();
  }finally{saving.current=false;setWriting(false)}
 };
 const undo=()=>restore(false),redo=()=>restore(true);
 const loadFile=async(file?:File)=>{if(!file)return;const r=await runtime.projects.importJson(runtime.scope,await file.text());if(!r.ok){toast.error(r.error.message);return}await refresh();setProject(r.value);setSelectedCase(r.value.cases[0]?.id);setSelectedStep(undefined);setStepDraft(undefined);setUndoStack([]);setRedoStack([]);setDrafts(readDrafts(r.value.projectId));toast.success("工程交换件已导入独立演示空间")};
 const openRecords=async()=>{const r=await runtime.records.list(runtime.scope);if(r.ok)setRecords(r.value);setView("records")};
 const runCase=async(debug=false):Promise<Id|undefined>=>{if(!project||!currentCase)return;if(dirtyCount){toast.warning("请先应用当前测试用例的所有步骤草稿，再建立运行快照");return}const r=debug?await runtime.tests.startDebug(runtime.scope,project.projectId,currentCase.id):await runtime.tests.run(runtime.scope,project.projectId,currentCase.id);if(!r.ok){toast.error(r.error.message);return}setRunId(r.value.runId);setDebugMode(debug);toast.info(debug?"调试快照已建立，等待单步或运行到指定步骤":"虚拟完整用例已受理；功能结论仅由显式判据产生");return r.value.runId};
 const stepCommand=async(action:"step"|"runTo"|"skip"|"pause"|"resume"|"stop")=>{if(!runId)return;const result=action==="step"?await runtime.tests.step(runtime.scope,runId):action==="runTo"&&selectedStep?await runtime.tests.runTo(runtime.scope,runId,selectedStep):action==="skip"&&selectedStep?await runtime.tests.skip(runtime.scope,runId,selectedStep,"用户本次调试显式跳过"):action==="pause"?await runtime.tests.pause(runtime.scope,runId):action==="resume"?await runtime.tests.resume(runtime.scope,runId):await runtime.tests.requestStop(runtime.scope,runId,"用户停止");if(!result.ok)toast.warning(result.error.message);else setRun(result.value)};
 const runDebugStep=async()=>{const activeRunId=runId&&debugMode&&running?runId:await runCase(true);if(!activeRunId)return;const result=await runtime.tests.step(runtime.scope,activeRunId);if(result.ok){setRunId(activeRunId);setDebugMode(true);setRun(result.value)}else toast.warning(result.error.message)};
  const changeCase=(c:ProjectCase)=>{setSelectedCase(c.id);setSelectedStep(undefined);setStepDraft(undefined);setInputJson("{}");if(!running){setRun(undefined);setRunId(undefined)}setStepSearch("");};
 const toggleCollapse=(stepId:Id)=>{if(!collapseKey)return;setCollapsedByCase(previous=>{const next=new Set(previous[collapseKey]??[]);if(next.has(stepId))next.delete(stepId);else next.add(stepId);return{...previous,[collapseKey]:[...next]}})};
 const selectStep=(step:TestStep)=>{const draft=drafts[step.id];setSelectedStep(step.id);setStepDraft({...step,name:draft?.name??step.name});setInputJson(draft?.inputJson??JSON.stringify(step.input,null,2));};
 const editFromReview=(caseId?:Id,stepId?:Id)=>{
  setView("test");setProgramOpen(false);
  const c=project?.cases.find(x=>x.id===caseId);
  if(!c||!project)return;
  changeCase(c);
  setCollapsedByCase(x=>({...x,[project.projectId+"/"+c.id]:[]}));
  const step=stepId&&getStep(c.steps,stepId);
  if(step)selectStep(step);
 };
 const stageName=(name:string)=>{if(!stepDraft)return;setStepDraft({...stepDraft,name});const source=getStep(currentCase?.steps??[],stepDraft.id);if(source)setDrafts(x=>({...x,[stepDraft.id]:{name,inputJson:x[stepDraft.id]?.inputJson??JSON.stringify(source.input,null,2)}}));};
 const stageInputText=(text:string)=>{setInputJson(text);if(!stepDraft)return;const source=getStep(currentCase?.steps??[],stepDraft.id);setDrafts(x=>({...x,[stepDraft.id]:{name:stepDraft.name,inputJson:text||JSON.stringify(source?.input??{},null,2)}}));};
 const discardDraft=()=>{if(!selectedStep)return;const source=getStep(currentCase?.steps??[],selectedStep);setDrafts(x=>{const next={...x};delete next[selectedStep];return next});if(source){setStepDraft(source);setInputJson(JSON.stringify(source.input,null,2));}};
 const targetOptions=currentCase?insertTargets(currentCase.steps):[{value:"root",label:"用例末尾（顶层）"}];
 const selectedResult=selectedStep&&run?.caseId===selectedCase?run?.steps.find(x=>x.stepId===selectedStep):undefined;let parsedInput:Record<string,unknown>={};try{const value=JSON.parse(inputJson) as unknown;if(value&&typeof value==="object"&&!Array.isArray(value))parsedInput=value as Record<string,unknown>}catch{/* invalid JSON remains visible in the advanced editor */}
 const updateInputField=(key:string,value:unknown)=>{const next={...parsedInput,[key]:value};const text=JSON.stringify(next,null,2);setInputJson(text);if(stepDraft)setDrafts(x=>({...x,[stepDraft.id]:{name:stepDraft.name,inputJson:text}}))};
 const fields=canFields(parsedInput);
 const invalidFrame=stepDraft?.kind==="can.periodic"?!normalizeInput("can.periodic",parsedInput):stepDraft?.kind==="can.send"&&(!parseCanFields(fields)||responseBytes(parsedInput.expectedResponse)===null);
 const caseResult=program.projectId===project?.projectId&&program.revision===project?.updatedAt?program.cases.find(v=>v.id===selectedCase):undefined;
 const canWrap=stepDraft?.kind==="can.periodic"&&!stepDraft.children?.length&&steps.length>1&&steps.some(s=>s.id===stepDraft.id)&&
  !allRows.some(r=>r.step?.kind==="can.periodic"&&r.step.id!==stepDraft.id);
 const wrapCurrentCase=async()=>{
  if(!canWrap||!stepDraft||!project||!currentCase||dirtyCount||running||busy||saving.current)return;
  const group={...stepDraft,children:steps.filter(s=>s.id!==stepDraft.id)};
  const cases=project.cases.map(c=>c.id===currentCase.id?{...c,steps:[group]}:c);
  if(await persist({...project,cases})){
   setStepDraft(group);setTargetValue("child:"+group.id);
   setCollapsedByCase(prev=>({...prev,[project.projectId+"/"+currentCase.id]:[]}));
  }
 };
 const runAll=async()=>{
  if(dirtyProgram||!project||busy)return;
  const result=await runtime.program.run(runtime.scope,project.projectId);
  if(!result.ok)toast.error(result.error.message);
 };
 const activeStepResult=(stepId:Id)=>run?.caseId===currentCase?.id&&run?.inputRevision===project?.updatedAt?run?.steps.find(s=>s.stepId===stepId):caseResult?.steps?.find(s=>s.stepId===stepId);
 return <div className="engineering-app">
  <div className="workspace engineering-root">
   <div className="toolbar"><Space wrap className="project-line"><Button disabled={busy} onClick={()=>setModal(true)}>新建工程</Button>{send&&<><Space.Compact><Button disabled={busy||running} onClick={()=>void openExample(true)}>双电机示例</Button><Dropdown trigger={["click"]} disabled={busy||running} menu={{items:[{key:"original",label:"EPB-21 · 原始三项"},{key:"extended",label:"EPB-25 · 扩展五项"}],onClick:e=>void openExample(e.key==="extended"?"extended":true)}}><Button aria-label="选择双电机示例" style={{paddingInline:8}}>▾</Button></Dropdown></Space.Compact>
    <Button disabled={busy||running} onClick={()=>void openExample()}>打开示例</Button></>}<span className="muted">工程</span><Select disabled={busy} aria-label="当前工程" style={{minWidth:220}} value={project?.projectId??null} placeholder="选择工程" onChange={v=>v&&void openProject(v)} options={projects.map(p=>({value:p.projectId,label:p.name}))}/><Button disabled={!project||dirtyProgram||busy} onClick={()=>void persist(project!)}>保存工程</Button><Button disabled={!project||busy||dirtyProgram} onClick={()=>void duplicateProject()}>另存副本</Button><Button disabled={!project||dirtyProgram} onClick={()=>void exportProject()}>导出</Button><label className="file-button">导入<input type="file" accept=".json,.autotest-project.json" disabled={busy} onChange={e=>{void loadFile(e.target.files?.[0]);e.target.value=""}}/></label><Button onClick={()=>void openRecords()}>运行记录</Button>
    {project&&<><span className="project-spacer"/><Button disabled={busy} onClick={()=>setSetupOpen(true)}>检测设置</Button>
    <Button type="primary" onClick={()=>{
     const pending=pendingDefinition(runtime.scope,project);
     if(pending&&!busy){
      dialogs.confirm({maskClosable:false,keyboard:false,title:"DBC 修改尚未写入工程",content:"试跑和交给生产将使用已保存的 "+pending+"。",okText:"返回 DBC",cancelText:"使用已保存版",onOk:()=>setView("dbc"),onCancel:()=>setProgramOpen(true)});
     }else setProgramOpen(true);
    }}>{busy?"查看整程进度":"整程试跑"}</Button></>}</Space><div className="task-nav">
     {([["workspace","CAN / 实时观察","收发"],["test","测试编排","测试编排"],["bench","手动台架","手动台架"],["dbc","DBC","DBC"],["wave","波形","波形"],["diagnostic","诊断","诊断"],["flash","烧录","烧录"]] as const).map(([key,label,title])=>
       <button type="button" key={key} aria-label={label} aria-pressed={view===key} onClick={()=>setView(key)}>{title}</button>)}
    </div></div>
    <div className="working-surface">
   {view==="workspace"&&<div className="grow">{modules["can.observe"]?.Component&&React.createElement(modules["can.observe"].Component)}</div>}
   {view==="test"&&<><div className="test-grid grow">
     <Card title="检测顺序" className="cases-card" extra={<Button size="small" disabled={!currentCase||busy} onClick={()=>{setRenaming(currentCase?.name??"");setEditCaseOpen(true)}}>管理用例</Button>}><Space.Compact style={{width:"100%"}}><Input aria-label="用例名称" placeholder="用例名称" onPressEnter={()=>void addCase()} value={caseName} onChange={e=>setCaseName(e.target.value)}/><Button type="primary" disabled={!project||addingCase} onClick={()=>void addCase()}>新增用例</Button></Space.Compact>{project&&currentCase&&<CaseTools project={project} current={currentCase} save={replaceProject} focus={changeCase} disabled={busy||running||writing}/>}{project&&project.cases.length>5&&<Input aria-label="筛选用例" placeholder="用例名称、步骤或信号" value={caseFilter} allowClear onChange={e=>setCaseFilter(e.target.value)}/>}
      <div className="cases-list">{project?.cases.map((c,i)=>caseFilter.trim()&&![c.name,...rowsFor(c.steps).flatMap(r=>r.step?[r.step.name,stepNote(r.step,project)]:[])].join(" ").toLowerCase().includes(caseFilter.trim().toLowerCase())?null:<div className={c.id===selectedCase?"case-row selected":"case-row"} key={c.id}><button className="case-name" onClick={()=>changeCase(c)}>{String(c.order).padStart(2,"0")} · {c.name}<small>{rowsFor(c.steps).filter(v=>v.step).length} 步{program.projectId===project.projectId&&program.revision===project.updatedAt&&<Verdict value={program.cases.find(v=>v.id===c.id)?.verdict??"pending"}/>}</small></button><Space><Button size="small" disabled={i===0} onClick={()=>void moveCase(i,-1)}>上移</Button><Button size="small" disabled={i===project.cases.length-1} onClick={()=>void moveCase(i,1)}>下移</Button></Space></div>)}</div></Card>
    <Card title={currentCase?.name??"先选择或新建测试用例"} className="steps-card" extra={<Space wrap><Button onClick={()=>void runCase(false)} disabled={busy||running||!currentCase||!steps.length||dirtyCount>0}>运行当前用例</Button><Button onClick={()=>void runDebugStep()} disabled={busy||(running&&!debugMode)||!currentCase||!steps.length||dirtyCount>0}>单步调试</Button><Button onClick={()=>void runCase(true)} disabled={busy||running||!currentCase||!steps.length||dirtyCount>0}>调试暂停启动</Button></Space>}>
     {currentCase?<><Space wrap className="step-create"><Select showSearch optionFilterProp="label" aria-label="新增步骤类型" value={stepKind} onChange={setStepKind} options={actionOptions}/><Select aria-label="步骤插入位置" value={targetOptions.some(x=>x.value===targetValue)?targetValue:"root"} onChange={setTargetValue} options={targetOptions}/><Button type="primary" onClick={()=>void addStep()}>插入步骤</Button><Button onClick={()=>void undo()} disabled={!undoStack.length}>撤销</Button><Button onClick={()=>void redo()} disabled={!redoStack.length}>重做</Button><Input allowClear aria-label="搜索测试步骤" placeholder="搜索步骤名称、类型或参数" value={stepSearch} onChange={e=>setStepSearch(e.target.value)} style={{width:240}}/>{dirtyCount>0&&<Tag color="orange">{dirtyCount} 项步骤草稿未应用</Tag>}</Space><div className={steps.some(s=>s.kind==="can.periodic")?"steps-list has-periods":"steps-list"} role="tree" aria-label="测试步骤树">{visibleRows.length?visibleRows.map((row,index)=>row.step?<div role="treeitem" aria-level={row.depth+1} key={row.step.id} className={row.step.id===selectedStep?"step-row active":"step-row"} style={{marginLeft:row.depth*18}}>{(row.step.children?.length||row.step.branches?.length)&&<button type="button" className="step-disclosure" aria-label={`${collapsedSteps.has(row.step.id)?"展开":"收起"} ${row.step.name}`} aria-expanded={!collapsedSteps.has(row.step.id)} onClick={()=>toggleCollapse(row.step!.id)}>{collapsedSteps.has(row.step.id)?"▸":"▾"}</button>}<button className="step-select" onClick={()=>selectStep(row.step!)}><span>{String(index+1).padStart(2,"0")}</span><strong>{row.step.name}</strong><span className="step-kind">{actionOptions.find(a=>a.value===row.step!.kind)?.label??row.step.kind}</span>{row.step.kind==="can.send"&&<code>{String(row.step.input.channel)}　0x{Number(row.step.input.canId).toString(16).toUpperCase()}　{Array.isArray(row.step.input.data)?row.step.input.data.map(v=>Number(v).toString(16).padStart(2,"0")).join(" ").toUpperCase():""}</code>}<span className="step-note">{stepNote(row.step,project)}</span>{drafts[row.step.id]&&(drafts[row.step.id]?.name!==row.step.name||drafts[row.step.id]?.inputJson.trim()!==JSON.stringify(row.step.input,null,2))&&<Tag color="orange">草稿</Tag>}</button>{row.step.kind==="can.send"&&Array.isArray(row.step.input.expectedResponse)&&<span className="expect-chip">期望 {hex(row.step.input.expectedResponse)}</span>}
 {activeStepResult(row.step.id)&&<StepVerdict result={activeStepResult(row.step.id)!}/>}</div>:<div className="branch-label" key={`${index}-${row.label}`} style={{marginLeft:row.depth*18}}>{row.label}</div>):<Empty description={stepSearch.trim()?"没有匹配的测试步骤":"选择上方的动作，或从手动操作中加入步骤"}/>}</div></>:<div className="first-case">{project?<><strong>添加第一个用例</strong><span>在左侧输入名称，按回车开始编排。</span></>:<><strong>开始编排测试</strong><Button type="primary" onClick={()=>setModal(true)}>创建工程和用例</Button></>}</div>}
    </Card>
    <Card title="步骤与运行" className="inspector-card" extra={stepDraft?.kind==="can.periodic"&&selectedResult&&run?.inputRevision===project?.updatedAt?<Space><StepVerdict result={selectedResult}/><span className="period-result">{selectedResult.reason}</span></Space>:canWrap?<Button size="small" type="primary" disabled={busy||running||!!dirtyCount} onClick={()=>void wrapCurrentCase()}>将本用例其余 {steps.length-1} 步移入组内</Button>:stepDraft?.kind==="can.send"&& <Button type="link" size="small" disabled={!parseCanFields(fields)||!project||!currentCase||busy||running} onClick={()=>{
  const frame=parseCanFields(fields);
  if(!frame||!project||!currentCase)return;
  setTrial({projectId:project.projectId,caseId:currentCase.id,stepId:stepDraft.id,draftId:"trial-"+crypto.randomUUID(),name:stepDraft.name,frame});
  setView("workspace");
 }}>在收发中试调</Button>}>{stepDraft?<Space orientation="vertical" style={{width:"100%"}}><Input aria-label="步骤名称" value={stepDraft.name} onChange={e=>stageName(e.target.value)}/>{stepDraft.kind==="can.send"?<>
 <div className="can-fields">
  <label>通道<Select aria-label="步骤通道" value={fields.channel} options={["CAN0","CAN1"].map(value=>({value,label:value}))} onChange={v=>updateInputField("channel",v)}/></label>
  <label>帧类型<Select aria-label="步骤帧类型" value={fields.extended?"ext":"std"} options={[{value:"ext",label:"扩展帧"},{value:"std",label:"标准帧"}]} onChange={v=>updateInputField("extended",v==="ext")}/></label>
  <label>CAN ID (HEX)<Input aria-label="步骤 CAN ID" value={fields.canId} onChange={e=>updateInputField("canId",e.target.value)}/></label>
  <label>DATA (HEX)<Input aria-label="步骤 DATA" value={fields.data} onChange={e=>updateInputField("data",e.target.value)}/></label>
  <label>期望响应 (HEX)<Input aria-label="期望响应" placeholder="留空只发送" value={responseText(parsedInput.expectedResponse)} onChange={e=>updateInputField("expectedResponse",e.target.value)}/></label>
 </div>

 {invalidFrame&&<span role="alert" className="run-error">ID 范围 0–{fields.extended?"1FFFFFFF":"7FF"}，数据为 1–8 个十六进制字节</span>}
 </>:<StepFields step={stepDraft} input={parsedInput} update={updateInputField} project={project} raw={inputJson} stage={stageInputText}/>}<Space wrap><Button type="primary" disabled={invalidFrame} onClick={()=>void editStep()}>应用并保存</Button><Button onClick={discardDraft} disabled={!drafts[selectedStep??""]}>放弃当前草稿</Button><Button disabled={invalidFrame} onClick={()=>void copyStep()}>复制步骤</Button><Button onClick={()=>void moveStep(-1)}>上移</Button><Button onClick={()=>void moveStep(1)}>下移</Button><Button danger onClick={()=>void deleteStep()}>删除</Button></Space><Space wrap><Button disabled={!runId||!debugMode} onClick={()=>void stepCommand("runTo")}>运行到选中步骤</Button><Button disabled={!runId||!debugMode} onClick={()=>void stepCommand("skip")}>本次调试跳过</Button><Button disabled={!runId||!debugMode} onClick={()=>void stepCommand(run?.paused?"resume":"pause")}>{run?.paused?"继续":"暂停"}</Button><Button danger disabled={!runId} onClick={()=>void stepCommand("stop")}>停止运行</Button></Space></Space>:<Empty description="选择步骤后编辑动作输入"/>}
     <div className="run-summary">{!run&&selectedStep&&activeStepResult(selectedStep)&&<StepEvidence result={activeStepResult(selectedStep)!}/>}{run&&run.caseId===selectedCase&&<><Tag color={run.verdict==="pass"?"green":run.verdict==="fail"?"red":"default"}>{run.state} · {run.verdict}</Tag><div>{run.detail}</div><div>{run.inputRevision===project?.updatedAt?"执行版本":"此前版本，已修改"} {new Date(run.inputRevision).toLocaleTimeString()}</div>{selectedResult&&<><StepEvidence result={selectedResult}/><details><summary>步骤结果</summary><pre>{JSON.stringify(selectedResult,null,2)}</pre></details></>}</>}</div>
    </Card>
   </div><LiveFrames scope={runtime.scope} can={runtime.can} connection={runtime.connection} onOpen={()=>setView("workspace")}
    document={project?.definitions.length===1?project.definitions[0]:undefined}
    request={stepDraft?.kind==="can.send"&&!busy&&!running?parseCanFields(fields):undefined}
    onResponse={data=>updateInputField("expectedResponse",data)}/></>}
   {view==="dbc"&&modules["dbc.definition"]?.Component&&React.createElement(modules["dbc.definition"].Component)}
   {view==="diagnostic"&&modules.diagnostics?.Component&&React.createElement(modules.diagnostics.Component)}
   {view==="flash"&&modules.flash?.Component&&React.createElement(modules.flash.Component)}
   {view==="bench"&&modules["bench.actions"]?.Component&&React.createElement(modules["bench.actions"].Component)}
   {view==="wave"&&modules["capture.wave"]?.Component&&React.createElement(modules["capture.wave"].Component)}
   {view==="records"&&modules.records?.Component&&React.createElement(modules.records.Component)}
    </div>
  </div>
  <Modal title="加入测试" open={!!handoff} confirmLoading={writing} okText="创建并加入"
    okButtonProps={{disabled:(!project&&!firstProject.trim())||!firstCase.trim()}}
    onCancel={()=>{if(writing)return;handoff?.finish(false);setHandoff(undefined)}}
    onOk={()=>{if(handoff)void commitSequence(handoff,true)}}>
   <div className="handoff">
    <strong>{handoff?.sequence.map(step=>step.name).join(" → ")}</strong>
    {project?<div>工程 · {project.name}</div>:<label>工程名称<Input autoFocus placeholder="输入新工程名称" value={firstProject} onChange={e=>setFirstProject(e.target.value)}/></label>}
    <label>用例名称<Input placeholder="输入首个用例名称" value={firstCase} onChange={e=>setFirstCase(e.target.value)}/></label>
   </div>
  </Modal>
  {project&&programOpen&&<ProgramPanel project={project} dirty={dirtyProgram} busy={busy} state={program} onClose={()=>setProgramOpen(false)} onRun={()=>void runAll()} onStop={()=>void runtime.program.requestStop(runtime.scope,"操作员停止")} onSetup={()=>setSetupOpen(true)} onExport={()=>void handToProduction()} sendOnline={!!send} sending={sending} onEdit={editFromReview}/>}
  {project&&setupOpen&&<FlashSetup project={project} onClose={()=>setSetupOpen(false)} onSave={persist}/>}
  <Modal open={editCaseOpen} title="管理用例" onCancel={()=>setEditCaseOpen(false)} footer={<Space>
   <Button danger onClick={()=>void editCase("delete")}>删除此用例</Button>
   <Button onClick={()=>void editCase("copy")}>复制为新用例</Button>
   <Button type="primary" onClick={()=>void editCase("rename")}>保存名称</Button>
  </Space>}><Input aria-label="编辑用例名称" value={renaming} onChange={e=>setRenaming(e.target.value)}/></Modal>
  <Modal title="新建工程" open={modal} onCancel={()=>setModal(false)} onOk={()=>void createProject()} okText="创建"><Input autoFocus placeholder="工程名称" value={name} onChange={e=>setName(e.target.value)} onPressEnter={()=>void createProject()}/><Input style={{marginTop:12}} placeholder="首个用例名称（可选）" value={initialCase} onChange={e=>setInitialCase(e.target.value)} onPressEnter={()=>void createProject()}/></Modal>
 </div>
}
function ActiveCan({runtime}:{runtime:ReturnType<typeof composeEngineering>["runtime"]}){
 const {message}=AntdApp.useApp();
 const {scope,can,events}=runtime;
 const [count,setCount]=useState(()=>can.periodicTasks(scope).length);
 useEffect(()=>events.subscribe(scope,["can.periodic.started","can.periodic.stopped","can.periodic.interrupted","can.periodic.stop-all"],()=>setCount(can.periodicTasks(scope).length)),[can,events,scope]);
 if(!count)return null;
 return <Space><strong style={{fontSize:13,color:"#087455"}}>CAN 周期运行 · {count}</strong>
  <Button danger size="small" onClick={async()=>{const r=await can.stopAll(scope);if(!r.ok)message.error(r.error.message)}}>停止全部周期</Button>
 </Space>;
}
function App(){const [app]=useState(()=>composeEngineering());return <VirtualShell title="工程调试" extra={<><ActiveCan runtime={app.runtime}/>{app.send?<Button href="./production/" target="_blank" rel="noopener">打开生产检测</Button>:null}</>}><EngineeringWorkbench {...app}/></VirtualShell>}
createRoot(document.getElementById("root")!).render(<App/>);
