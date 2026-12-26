import {projectChanges} from "@autotest/contracts";
import React,{useEffect,useState,useRef}from"react";
import{createRoot}from"react-dom/client";
import{Alert,App as AntdApp,Button,Card,Empty,Input,Modal,Progress,Select,Space,Table,Tag,Typography}from"antd";
import{id,inspectProgram}from"@autotest/contracts";
import type{DemoProject,ProductionSnapshot,ProductionStationSettings,RecordEntry}from"@autotest/contracts";
import{CaseEvidence,Verdict,RecordSourceSnapshotView,verdictText}from"@autotest/features";
import {composeProduction} from "./composition.js";
import{VirtualShell,SectionTitle}from"@autotest/ui";
import"./style.css";
function ProductionContent({runtime,stationStore,receive,demo}:ReturnType<typeof composeProduction>){
 const{message:toast,modal}=AntdApp.useApp();
 const [ready,setReady]=useState(false),[saving,setSaving]=useState(false),[loading,setLoading]=useState(false);
 const [part,setPart]=useState(demo?.part);
 const [query,setQuery]=useState("");
 const inputRef=useRef<React.ComponentRef<typeof Input>>(null);
 const [caseDetail,setCaseDetail]=useState<ProductionSnapshot["cases"][number]>();
 const version=(n:number)=>new Date(n).toLocaleString("zh-CN",{hour12:false});
 const [limit,setLimit]=useState(12);
 const[state,setState]=useState<ProductionSnapshot>(runtime.production.get(runtime.scope)),[projects,setProjects]=useState<readonly DemoProject[]>([]),[scan,setScan]=useState(""),[settingsOpen,setSettingsOpen]=useState(false),[stationSettings,setStationSettings]=useState<ProductionStationSettings>(runtime.production.stationSettings(runtime.scope)),[stationDraft,setStationDraft]=useState<ProductionStationSettings>(runtime.production.stationSettings(runtime.scope)),[records,setRecords]=useState<readonly RecordEntry[]>([]),[recordDetail,setRecordDetail]=useState<RecordEntry>();
 useEffect(()=>{let live=true;void runtime.projects.list(runtime.scope).then(r=>{if(r.ok&&live)setProjects(r.value)});void stationStore.get<ProductionStationSettings>("settings/station").then(async saved=>{if(!live)return;const next=saved??runtime.production.stationSettings(runtime.scope);const configured=await runtime.production.configureStation(runtime.scope,next);if(live&&configured.ok){setStationSettings(configured.value);setStationDraft(configured.value);setReady(true);requestAnimationFrame(()=>inputRef.current?.focus())}}).catch(()=>toast.error("工位配置无法读取，请检查本机存储"));const stop=runtime.production.subscribe(runtime.scope,setState);const events=runtime.events.subscribe(runtime.scope,["record.added","record.updated","record.recovered","record.recovery.failed"],()=>{void runtime.records.list(runtime.scope).then(r=>{if(r.ok&&live)setRecords(r.value)})});void runtime.records.list(runtime.scope).then(r=>{if(r.ok&&live)setRecords(r.value)});return()=>{live=false;stop();events();};},[]);
 const reload=async()=>{const p=await runtime.projects.list(runtime.scope);if(p.ok)setProjects(p.value);const r=await runtime.records.list(runtime.scope);if(r.ok)setRecords(r.value)};
 const upload=async(text:string,existing?:DemoProject)=>{
  setLoading(true);
  try{
   const r=await runtime.projects.importJson(runtime.scope,text,existing?.projectId);
   if(!r.ok){
    if(!existing&&r.error.code==="conflict"){
     const data=JSON.parse(text) as DemoProject;
     const old=projects.find(p=>p.projectId===data.projectId);
     if(old&&data.updatedAt>old.updatedAt){
      modal.confirm({title:"更新 "+old.name+" 的检测工程？",okText:"更新工程",cancelText:"取消",
       width:650,content:<div>现用 {version(old.updatedAt)} · {old.cases.length} 项　→　新版 {version(data.updatedAt)} · {data.cases.length} 项
        <div className="release-changes" style={{marginBlock:14,background:"#f5f8fc",padding:12,maxHeight:"40vh",overflow:"auto",lineHeight:1.9}}>
         {projectChanges(old,data).map((line,i)=><div key={i}>{line}</div>)}
        </div>保留工位映射和历史记录，更新后需重新扫码。</div>,
       afterClose:()=>inputRef.current?.focus(),onOk:()=>upload(text,old)});
      return;
     }
     if(old){toast.warning("当前已使用该版本或更新的版本");return}
    }
    modal.error({title:"工程未接收",content:r.error.message,okText:"关闭"});return;
   }
   if(existing&&existing.projectId===state.projectId)setScan("");
   await reload();toast.success(existing?"工程已更新，请重新匹配":"已导入 "+r.value.name);
  }finally{setLoading(false)}
 };
 type Files=Awaited<ReturnType<NonNullable<typeof receive>>>;
 const [inbox,setInbox]=useState<Files>();
 const showInbox=async()=>{
  if(!receive||loading)return;
  setLoading(true);
  try{setInbox(await receive())}
  catch{toast.error("未能读取工程，请检查浏览器存储")}
  finally{setLoading(false)}
 };
 const doScan=async()=>{
  if(!ready||saving||loading||!scan.trim())return;
  const r=await runtime.production.scan(runtime.scope,scan);
  if(!r.ok)toast.error(r.error.message);else setState(r.value);
 };
 const next=()=>{
  const result=runtime.production.nextProduct(runtime.scope);
  if(!result.ok){toast.warning(result.error.message);return}
  if(demo){demo.part="正常样件";setPart(demo.part)}setScan("");inputRef.current?.focus();
 };
 const configure=(item?:DemoProject)=>{
  const draft=item?{...stationSettings,mappings:[...stationSettings.mappings,{id:id("station-map-"+crypto.randomUUID()),marker:item.matchMarkers[0]??item.name,projectId:item.projectId}]}:stationSettings;
  setStationDraft(draft);setSettingsOpen(true);
 };
 const saveSettings=async()=>{
  if(saving)return;
  setSaving(true);
  try{
   const result=await runtime.production.configureStation(runtime.scope,stationDraft);
   if(!result.ok){toast.error(result.error.message);return}
   await stationStore.put("settings/station",result.value);
   setStationSettings(result.value);setStationDraft(result.value);setSettingsOpen(false);
   toast.success("工位设置已保存");
  }catch{
   await runtime.production.configureStation(runtime.scope,stationSettings);
   toast.error("工位设置未保存，请检查本机存储");
  }finally{setSaving(false)}
 };
 const start=async()=>{const r=await runtime.production.pressStart(runtime.scope);if(!r.ok)toast.error(r.error.message);};
 const stop=async()=>{const r=await runtime.production.requestStop(runtime.scope,"操作员停止");if(!r.ok)toast.error(r.error.message)};
 const openRecord=async(record:RecordEntry)=>{const result=await runtime.records.get(runtime.scope,record.id);if(result.ok)setRecordDetail(result.value);else toast.error(result.error.message)};
 const active=["preparation","flash","testing","closing"].includes(state.phase);
 const stale=!!state.rawScan&&state.rawScan!==scan;
 const finished=!!state.finishedAt||state.phase==="finished"||state.phase==="stopped";
 const job=projects.find(p=>p.projectId===state.projectId);
 const byId=new Map(records.map(r=>[r.id,r]));
 const parentOf=(r:RecordEntry)=>r.parentRecordId?byId.get(r.parentRecordId)??r:r;
 const recordNumber=(r:RecordEntry)=>r.productId??parentOf(r).productId;
 const matches=records.filter(r=>[recordNumber(r),r.caseName,r.sourceSnapshot?.projectName].join(" ").toLowerCase().includes(query.trim().toLowerCase()))
  .sort((a,b)=>parentOf(b).startedAt-parentOf(a).startedAt||Number(!!a.parentRecordId)-Number(!!b.parentRecordId)||a.startedAt-b.startedAt);
 const matched=stationSettings.mappings.some(m=>projects.some(p=>p.projectId===m.projectId));
 const completed=state.cases.filter(c=>c.verdict!=="pending").length;
 const title=active?"检测中":stale?"待匹配":finished?verdictText(state.verdict):state.phase==="blocked"?"无法启动":state.phase==="waiting-start"?"等待启动":"等待扫码";
 const setup=!projects.length?(receive?"请先接收检测工程":"先导入工程调试导出的文件"):!matched?"为工程设置扫码标记":"";
 const problem=finished&&!stale&&(state.cases.find(c=>c.verdict==="fail")??state.cases.find(c=>c.verdict==="not-run"));
 const describe=(row:ProductionSnapshot["cases"][number])=>{
  if(row.verdict!=="pass")return row.detail;
  for(const step of row.steps??[]){
   const value=step.actual;
   if(!value||typeof value!=="object"||!("signals" in value)||!Array.isArray(value.signals))continue;
   const items=value.signals.filter(s=>s?.peak!==undefined);
   if(items.length)return items.map(s=>"峰值 "+Number(s.peak.toFixed(4))+" "+s.unit+" · 最大偏差 "+Number(s.maxDelta.toFixed(4))+" "+s.unit).join(" / ");
  }
  return row.detail;
 };
 const columns=[{title:"顺序",dataIndex:"id",width:70,render:(_:unknown,row:{id:string})=>String((state.cases.findIndex(x=>x.id===row.id)+1)).padStart(2,"0")},{title:"测试用例",dataIndex:"name"},{title:"状态",dataIndex:"verdict",width:120,render:(v:string)=>v==="pending"?<Tag>待运行</Tag>:<Tag className="status-code" color={v==="pass"?"green":v==="fail"?"red":"default"}>{v}</Tag>},{title:"说明",dataIndex:"detail",render:(_:unknown,c:ProductionSnapshot["cases"][number])=>c.steps?<Button type="link" className="result-link" onClick={()=>setCaseDetail(c)}>{describe(c)}　›</Button>:c.id===state.currentCaseId&&active?"执行中":"—"}];
 return <div className="production-content"><div className="production-toolbar"><Tag color="gold">虚拟工位</Tag>{demo&&<Select aria-label="虚拟样件" value={part??"正常样件"} disabled={active||loading} style={{width:158}}
  onChange={v=>{demo.part=v;setPart(v);inputRef.current?.focus()}}
  options={["正常样件","左侧无电流","右侧电流偏高"].map(value=>({label:value,value}))}/>}<Typography.Text>{stationSettings.stationName}</Typography.Text><span className="station-dot">{!ready?"载入中":active?"工位运行中":matched?"已配置":"待设置"}</span><Button disabled={!ready||active||loading} onClick={()=>configure()}>工位设置</Button></div>
  <div className="production-grid">
   <Card className="production-main" extra={<span className="progress-count">已检测 {stale?0:completed} / {stale?0:state.cases.length}</span>} title={<SectionTitle title={job&&!stale?job.name:"当前产品"}/> }>
    <div className="scan-line"><Input size="large" autoFocus ref={inputRef} disabled={!ready||active||loading} aria-label="完整扫码内容" placeholder="输入或粘贴完整扫码内容" value={scan} onChange={e=>setScan(e.target.value)} onPressEnter={()=>void doScan()}/><Button disabled={active||!ready||saving||loading||!scan.trim()} size="large" type="primary" onClick={()=>void doScan()}>扫码匹配</Button></div>
    <div className="product-state"><div><small>完整编号</small><strong>{stale?scan||"待扫码":state.rawScan||"尚未扫码"}</strong></div>
     <div><small>工程版本</small><strong>{job&&!stale?version(job.updatedAt):"—"}</strong></div>
     <div><small>烧录文件</small><strong>{job&&!stale?job.preFlash?.fileName??"未启用":"—"}</strong></div></div>
    {!stale&&state.phase==="blocked"&&<Alert type="error" showIcon title={finished?"本次检测未完成":"当前产品未准备好"} description={state.statusText}/>}
    <div className="production-actions"><Button type="primary" size="large" disabled={loading||!ready||stale||state.phase!=="waiting-start"} onClick={()=>void start()}>START</Button><Button danger disabled={!["preparation","flash","testing","closing"].includes(state.phase)} onClick={()=>void stop()}>停止</Button><div className={"station-result "+(finished&&!stale?state.verdict:"")}>
      <strong>{title}</strong>{finished&&!stale&&<Tag className="status-code">{state.verdict}</Tag>}
      {problem&&<Button type="link" className="problem-link" onClick={()=>setCaseDetail(problem)}>{problem.name} · {problem.detail} ›</Button>}
      <span>{problem?"":stale?"编号已更改，请重新匹配":state.phase==="waiting-start"?"等待操作员开始本次完整流程":state.phase==="blocked"?"":setup||(!state.rawScan?(state.statusText.includes("重新扫码")?state.statusText:""):state.statusText)}</span>
     </div>
     {finished&&!stale&&<><Button onClick={()=>void doScan()}>复检本件</Button><Button type="primary" onClick={next}>下一件</Button></>}
    </div>
    <div className="stages">{(["preparation","flash","testing","closing"] as const).map((stage,i)=>{const names=["夹具 · IGN · ECU","烧录","检测用例","复位与记录"];const requiresFlash=!stale&&Boolean(job?.preFlash);const skipped=!stale&&stage==="flash"&&!!state.projectId&&!requiresFlash;const problemStage=i===2&&problem;const current=state.phase===stage;const halted=!stale&&finished&&state.phase!=="finished"&&((i===1&&state.flashPercent>0&&!state.currentCaseId)||(i===0&&!state.flashPercent&&!state.currentCaseId)||(i===2&&!!state.currentCaseId));const done=(!stale&&state.phase==="finished"&&(i!==2||(completed===state.cases.length&&state.verdict!=="interrupted")))||(state.phase==="flash"&&i===0)||(state.phase==="testing"&&i<2)||(state.phase==="closing"&&i<3);return <div className={problemStage?"stage halted":halted?"stage halted":current?"stage current":done?"stage done":"stage"} key={stage}><span>{String(i+1).padStart(2,"0")}</span><strong>{names[i]}</strong><Tag color={problemStage?"red":skipped?"default":done?"green":current?"processing":"default"}>{problemStage?verdictText(problemStage.verdict):skipped?"未启用":halted?"未完成":done?"完成":current?"进行中":"等待"}</Tag>{stage==="flash"&&requiresFlash&&<Progress status={halted?"exception":"normal"} percent={state.flashPercent} size="small"/>}</div>})}</div>
    <Card size="small" title="检测用例"><Table size="small" rowClassName={c=>c.verdict==="fail"?"case-error":c.id===state.currentCaseId&&active?"case-active":""} rowKey="id" columns={columns} dataSource={stale?[]:[...state.cases]} pagination={false} locale={{emptyText:<Empty description="匹配工程后显示该工程完整顺序"/>}}/></Card>
   </Card>
   <div className="production-side">
    <Card title="检测工程" extra={<Space>{receive&&<Button type="primary" disabled={active||!ready||loading} onClick={()=>void showInbox()}>接收工程</Button>}<label className="file-button">导入工程<input disabled={active||loading} type="file" accept=".json" onChange={e=>{const f=e.target.files?.[0];e.target.value="";if(f)void f.text().then(text=>upload(text)).catch(()=>toast.error("无法读取文件"))}}/></label></Space>}>
     <div className="project-list">
      {!projects.length&&<span className="muted">导入后可设置扫码标记。</span>}
      {projects.map(p=>{
       const tags=stationSettings.mappings.filter(m=>m.projectId===p.projectId).map(m=>m.marker);
       const audit=inspectProgram(p);
       return <div key={p.projectId}>
        <strong>{p.name}</strong><small>{p.cases.length} 项 · {version(p.updatedAt)}</small>
        {audit.errors.length>0?<span className="run-error">{audit.errors[0]}</span>:audit.unchecked.length>0&&<small>有 {audit.unchecked.length} 项未设判据</small>}
        {tags.length?<small>扫码标记　{tags.join(" / ")}</small>:<Button size="small" disabled={!ready||active} onClick={()=>configure(p)}>设置扫码标记</Button>}
       </div>})}
     </div>
    </Card>
     <Card title="检测记录" extra={<Button size="small" onClick={()=>void reload()}>刷新记录</Button>}>
     <Input allowClear aria-label="查询检测记录" placeholder="编号、工程或用例" value={query} onChange={e=>{setQuery(e.target.value);setLimit(12)}}/>{matches.length?<div className="record-list">{matches.slice(0,limit).map(r=><div key={r.id}><Tag className="record-type">{r.caseName?"用例记录":"整次检测"}</Tag><Tag className="status-code" color={r.lifecycleState==="running"?"processing":r.lifecycleState==="unknown"?"orange":r.verdict==="pass"?"green":r.verdict==="fail"?"red":"default"}>{r.lifecycleState==="running"?"运行中":r.lifecycleState==="unknown"?"结论未知":r.verdict}</Tag><strong>{recordNumber(r)??r.sourceSnapshot?.projectName??"检测记录"}</strong><small>{version(r.startedAt)}</small><small>{r.caseName?`${r.caseName} · `:""}{r.reason}</small><Button size="small" onClick={()=>void openRecord(r)}>查看记录</Button></div>)}</div>:<Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description="暂无记录"/>}{matches.length>limit&&<Button onClick={()=>setLimit(n=>n+12)}>更多记录</Button>}</Card>
   </div>
  </div>
  <Modal title="接收工程" open={!!inbox} onCancel={()=>setInbox(undefined)} footer={null} width={610}>
   {inbox?.length===0?<Empty description="同一浏览器的工程调试中，点“整程试跑”，再点“交给生产”。"/>:
    <div className="inbox-files">{inbox?.map(file=>{
     const used=projects.find(p=>p.projectId===file.projectId);
     const current=used&&used.updatedAt>=file.updatedAt;
     return <div key={file.projectId}>
      <div><strong>{file.name}</strong><span>{file.count} 个用例　{version(file.updatedAt)}</span></div>
      <Button type={current?"default":"primary"} disabled={!!current||active||loading} onClick={()=>{setInbox(undefined);void upload(file.text)}}>
       {current?"已接收":used?"查看更新":"接收此版"}
      </Button>
     </div>
    })}</div>}
  </Modal>
  <Modal open={!!caseDetail} title="检测详情" footer={null} onCancel={()=>setCaseDetail(undefined)} width={760}>
   {caseDetail&&<CaseEvidence rows={[caseDetail]} cases={job?.cases??[]}/>}
  </Modal>
  <Modal key={recordDetail?.id??"closed"} styles={{body:{maxHeight:"70vh",overflow:"auto",paddingRight:6}}} title={`检测记录${recordDetail?.productId?` · ${recordDetail.productId}`:""}`} open={Boolean(recordDetail)} onCancel={()=>setRecordDetail(undefined)} onOk={()=>setRecordDetail(undefined)} okText="关闭" cancelButtonProps={{style:{display:"none"}}} width={960}><Space wrap><Tag>{recordDetail?.lifecycleState==="running"?"运行中":recordDetail?.lifecycleState==="unknown"?"结论未知":recordDetail?.verdict}</Tag><Typography.Text>{recordDetail?.reason}</Typography.Text>{recordDetail?.notes?.map(n=><Tag key={n}>{n}</Tag>)}</Space>{recordDetail&&<>{recordDetail.caseResults&&<CaseEvidence rows={recordDetail.caseResults} cases={recordDetail.sourceSnapshot?.cases??[]}/>}
  <Button onClick={async()=>{const result=await runtime.records.export(runtime.scope,recordDetail.id);if(!result.ok){toast.error(result.error.message);return}const url=URL.createObjectURL(new Blob([result.value],{type:"application/json"}));const a=document.createElement("a");a.download="检测记录-"+recordDetail.startedAt+".json";a.href=url;a.click();setTimeout(()=>URL.revokeObjectURL(url),1000)}}>导出记录</Button>
  <RecordSourceSnapshotView compact snapshot={recordDetail.sourceSnapshot}/><details><summary>运行事件与记录原文</summary><pre>{JSON.stringify({evidence:recordDetail.evidence,notes:recordDetail.notes},null,2)}</pre></details></>}</Modal>
  <Modal title="工位设置" width={660} open={settingsOpen} confirmLoading={saving} onCancel={()=>setSettingsOpen(false)} onOk={()=>void saveSettings()} okText="保存"><Space orientation="vertical" style={{width:"100%"}}><label>工位名称<Input aria-label="工位名称" value={stationDraft.stationName} onChange={e=>setStationDraft(x=>({...x,stationName:e.target.value}))}/></label><Typography.Title level={5}>扫码识别标记</Typography.Title>{stationDraft.mappings.map(mapping=><Space key={mapping.id} style={{display:"flex"}}><Input aria-label={`识别标记 ${mapping.id}`} style={{width:242}} placeholder="在完整扫码内容中查找的固定标记" value={mapping.marker} onChange={e=>setStationDraft(x=>({...x,mappings:x.mappings.map(m=>m.id===mapping.id?{...m,marker:e.target.value}:m)}))}/><Select aria-label={`匹配工程 ${mapping.id}`} style={{minWidth:220}} value={mapping.projectId} onChange={value=>setStationDraft(x=>({...x,mappings:x.mappings.map(m=>m.id===mapping.id?{...m,projectId:value}:m)}))} options={projects.map(p=>({value:p.projectId,label:p.name}))}/><Button danger aria-label={`删除映射 ${mapping.id}`} onClick={()=>setStationDraft(x=>({...x,mappings:x.mappings.filter(m=>m.id!==mapping.id)}))}>删除</Button></Space>)}<Button disabled={!projects.length} onClick={()=>{const first=projects[0]!;setStationDraft(x=>({...x,mappings:[...x.mappings,{id:id(`station-map-${crypto.randomUUID()}`),marker:first.matchMarkers[0]??first.name,projectId:first.projectId}]}))}}>新增识别映射</Button><Alert type="info" title="编号中包含识别标记时匹配对应工程。命中多个工程将禁止启动。"/></Space></Modal>
 </div>
}
function App(){const [app]=useState(()=>composeProduction(window.location.search));const {runtime}=app;useEffect(()=>{const close=()=>void runtime.shutdown();window.addEventListener("pagehide",close);return()=>{window.removeEventListener("pagehide",close);close()}},[]);return <VirtualShell title="生产检测" extra={app.receive?<Button href="../" target="_blank" rel="noopener">打开工程调试</Button>:null}><ProductionContent {...app}/></VirtualShell>}
createRoot(document.getElementById("root")!).render(<App/>);
