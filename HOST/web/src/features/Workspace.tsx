import { useCallback, useEffect, useRef, useState } from 'react';
import { z } from 'zod';
import { Bridge, type Role } from '../core/bridge';
import { canState, document as documentSchema, documentRows, project as projectSchema, mappingPage, flowDescription, testPlan, realRun, type CanState, type Catalog, type Project, type TestDocument, type Scope } from '../core/contracts';
import { TestEditor, type EditorLocation } from './TestEditor';
import { DbcEditor, dbcSnapshot, type DbcSnapshot } from './DbcEditor';
import { WaveEvidence } from './WaveEvidence';
import { WaveStandards } from './WaveStandards';
import { WaveViews } from './WaveViews';
import { WaveCapture } from './WaveCapture';
import { UdsWorkspace } from './UdsWorkspace';
import { KeyActionsWorkspace } from './KeyActionsWorkspace';
import { ManualCanWorkspace } from './ManualCanWorkspace';
import { FlashWorkspace } from './FlashWorkspace';
import { RecordWorkspace } from './RecordWorkspace';
import { WorkspaceLayout, CanMonitor } from './WorkspaceLayout';

export function Workspace({role}:{role:Role}) {
  const bridge=useRef<Bridge|null>(null);
  const [catalog,setCatalog]=useState<Catalog|null>(null);
  const [ready,setReady]=useState(false);
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [project,setProject]=useState<Project|null>(null);
  const [asset,setAsset]=useState('');
  const [doc,setDoc]=useState<TestDocument|null>(null);
  const [callers,setCallers]=useState<{assetId:string;name:string;location:EditorLocation}[]>([]);
  const [restore,setRestore]=useState<EditorLocation|undefined>();
  const [returnPrompt,setReturnPrompt]=useState(false);
  const [clipboardCount,setClipboardCount]=useState(0);
  const [dbc,setDbc]=useState<DbcSnapshot|null>(null);
  const [waveId,setWaveId]=useState('');
  const [specialist,setSpecialist]=useState<'flash'|'records'|'standards'|'uds'|'keys'|'manual'|'waveViews'|'waveCapture'|null>(null);
  const [specialistDirty,setSpecialistDirty]=useState(false);
  const [can,setCan]=useState<CanState|null>(null);
  const [status,setStatus]=useState('等待宿主');
  const [createMode,setCreateMode]=useState<'project'|'test'|'flow'|'dbc'|'wave'|null>(null);
  const [createName,setCreateName]=useState('');
  const busyRef=useRef(false);
  useEffect(()=>{
    let active=true, stream:string|undefined;
    let b:Bridge;
    try {b=new Bridge();bridge.current=b;} catch(e){setError(String(e));return;}
    const unsubscribe=b.subscribeCan(s=>{if(active && (!stream || stream===s.streamId)) setCan(old=>
      !old || old.streamId!==s.streamId || BigInt(s.seq)>BigInt(old.seq) ? s : old);});
    void b.hello(role).then(async hello=>{
      if(!active) return;
      setCatalog(hello.catalog);setReady(true);setStatus('已连接宿主');
      if(role==='desktop') {
        const restored=z.object({project:projectSchema.nullable(),assetId:z.string().nullable()})
          .parse(await b.request('workspace.resume'));
        if(!active)return;
        if(restored.project) {
          setProject(restored.project);
          if(restored.assetId) {
            const d=documentSchema.parse(await b.request('document.read',undefined,
              {projectId:restored.project.projectId,assetId:restored.assetId}));
            if(active){setAsset(restored.assetId);setDoc(d);setStatus('已恢复编辑会话，请核对最后输入。');}
          }
        }
        const snapshot=canState.parse(await b.request('view.subscribe',{topic:'can'}));
        stream=snapshot.streamId;
        if(active) setCan(old=>old && old.streamId===stream && BigInt(old.seq)>BigInt(snapshot.seq) ? old : snapshot);
      }
    }).catch(e=>{if(active)setError(e instanceof Error?e.message:String(e));});
    return ()=>{
      active=false;unsubscribe();
      if(stream) void b.request('view.unsubscribe',{streamId:stream}).catch(()=>{});
      b.dispose();if(bridge.current===b)bridge.current=null;
    };
  },[role]);
  async function run(fn:()=>Promise<void>):Promise<boolean> {
    if(busyRef.current)return false;
    busyRef.current=true;setBusy(true);setError('');
    try {await fn();return true;} catch(e){setError(e instanceof Error?e.message:String(e));return false;}
    finally {busyRef.current=false;setBusy(false);}
  }
  function scope(d:TestDocument):Scope {
    if(!project||!asset)throw new Error('请先选择测试用例。');
    return {projectId:project.projectId,assetId:asset,documentId:d.documentId};
  }
  async function choose() {
    await run(async()=>{
      if(specialistDirty)throw new Error('请先保存或放弃当前配置。');
      const b=bridge.current!;
      const p=projectSchema.parse(await b.request('workspace.choose'));
      setProject(p);setClipboardCount(0);setDoc(null);setDbc(null);setWaveId('');setSpecialist(null);setAsset('');setStatus('工程已打开');
      const first=p.assets[0];
      if(first) {
        const d=documentSchema.parse(await b.request('document.read',undefined,{projectId:p.projectId,assetId:first.assetId}));
        setAsset(first.assetId);setDoc(d);setStatus('用例已打开');
      }
    });
  }
  async function openAsset(id:string) {
    if(!project||id===asset)return;
    await run(async()=>{
      if(callers.length)throw new Error('请先返回原调用步骤，再切换工程资源。');
      if(doc?.dirty||dbc?.dirty||specialistDirty)throw new Error('请先保存或放弃当前文档。');
      const b=bridge.current!;
      if(dbc)await b.request('dbc.close',{discard:false},{projectId:project.projectId,assetId:asset,documentId:dbc.documentId},dbc.revision,crypto.randomUUID());
      const resource=project.resources.find(r=>r.assetId===id);
      setSpecialist(null);
      if(resource?.kind==='wave') {
        setWaveId(id);setAsset(id);setDoc(null);setDbc(null);setStatus('波形证据已选择');
      } else if(resource?.kind==='dbc') {
        const d=dbcSnapshot.parse(await b.request('dbc.open',undefined,{projectId:project.projectId,assetId:id}));
        setWaveId('');setAsset(id);setDoc(null);setDbc(d);setStatus('DBC 已打开');
      } else {
        const d=documentSchema.parse(await b.request('document.read',undefined,{projectId:project.projectId,assetId:id}));
        setWaveId('');setAsset(id);setDbc(null);setDoc(d);setStatus('用例已打开');
      }
    });
  }
  // Definition navigation keeps the caller's live editor in the C# session.
  // It never changes the call binding or adopts a newer revision implicitly.
  async function openDefinition(id:string,location:EditorLocation) {
    if(!project||!doc)return;
    await run(async()=>{
      if(callers.some(c=>c.assetId===id)||id===asset)throw new Error('公共流程导航存在循环。');
      const next=documentSchema.parse(await bridge.current!.request('document.read',undefined,
        {projectId:project.projectId,assetId:id}));
      setCallers(old=>[...old,{assetId:asset,name:doc.name,location}]);
      setRestore(undefined);setAsset(id);setDoc(next);setStatus('已打开定义，调用保持原修订');
    });
  }
  async function returnToCaller(mode:'keep'|'save'|'discard') {
    if(!project||!doc||!callers.length)return;
    const caller=callers[callers.length-1]!;
    const ok=await run(async()=>{
      const b=bridge.current!;
      if(mode==='save')await b.request('document.save',null,scope(doc),doc.revision,crypto.randomUUID());
      if(mode==='discard')await b.request('document.discard',null,scope(doc),doc.revision,crypto.randomUUID());
      const next=documentSchema.parse(await b.request('document.read',undefined,
        {projectId:project.projectId,assetId:caller.assetId}));
      const p=projectSchema.parse(await b.request('workspace.describe'));
      setProject(p);setAsset(caller.assetId);setDoc(next);setRestore(caller.location);
      setCallers(old=>old.slice(0,-1));setStatus('已返回原调用；绑定修订保持不变');
    });
    if(ok)setReturnPrompt(false);
  }
  async function change(name:string,payload:unknown):Promise<boolean> {
    if(!doc)return false;
    return await run(async()=>{
      const d=documentSchema.parse(await bridge.current!.request(name,payload,scope(doc),doc.revision,crypto.randomUUID()));
      setDoc(d);setStatus(d.dirty?'已修改，待保存':'已保存');
      if(name==='document.save'||name==='document.saveFlowParameters')setProject(projectSchema.parse(await bridge.current!.request('workspace.describe')));
    });
  }
  async function copySteps(ids:string[]):Promise<boolean> {
    if(!doc)return false;
    return await run(async()=>{
      const reply=await bridge.current!.request('test.clipboardCopy',{action:'copy',stepIds:ids},scope(doc),doc.revision) as {count?:unknown};
      if(typeof reply.count!=='number'||!Number.isInteger(reply.count)||reply.count<1)throw new Error('步骤副本回执无效。');
      setClipboardCount(reply.count);setStatus('已复制 '+reply.count+' 个步骤到编辑会话');
    });
  }
  async function stepDraft(action:'read'|'write'|'clear',stepId:string,name?:string,properties?:Record<string,string>) {
    if(!doc)throw new Error('文档尚未打开。');
    const payload=action==='write'?{stepId,name,properties}:{stepId};
    return z.object({draft:z.object({stepId:z.string(),name:z.string(),properties:z.record(z.string(),z.string())}).nullable()})
      .parse(await bridge.current!.request('draft.'+action,payload,scope(doc),doc.revision)).draft;
  }
  async function queryRows(ids:string[]) {
    if(!doc)throw new Error('请先打开测试用例。');
    return documentRows.parse(await bridge.current!.request('document.rows',{stepIds:ids},scope(doc),doc.revision));
  }
  if(role==='production')return <main className="app"><header className="top"><strong>AutoTest</strong><span>生产检测</span></header>
    <section className="empty"><h1>生产检测</h1><p>生产工作区尚未接入。当前离线审查入口不能启动检测。</p></section></main>;
  function openCreate(mode:'project'|'test'|'flow'|'dbc'|'wave') {
    setCreateName('');setCreateMode(mode);
  }
  async function create() {
    if(!createMode)return;
    const mode=createMode;
    const ok=await run(async()=>{
      if(doc?.dirty||dbc?.dirty||specialistDirty)throw new Error('请先保存或放弃当前文档。');
      const name=mode==='project'?'workspace.create':mode==='test'?'workspace.createTest':
        mode==='flow'?'workspace.createFlow':mode==='wave'?'workspace.importWave':'workspace.importDbc';
      const payload=mode==='wave'?undefined:mode==='dbc'?{replace:!!project?.resources.some(r=>r.kind==='dbc')}:{name:createName};
      const scope=mode==='project'?undefined:{projectId:project?.projectId};
      const p=projectSchema.parse(await bridge.current!.request(name,payload,scope,undefined,crypto.randomUUID()));
      if(mode==='project')setClipboardCount(0);
      setProject(p);setStatus('工程资源已更新');
      if(dbc){setDbc(null);setAsset('');setDoc(null);}
      setWaveId('');setSpecialist(null);
      if(mode==='project'||mode==='test'||mode==='flow') {
        const target=mode==='flow'?p.resources.find(r=>r.kind==='public-flow'&&r.name===createName):
          mode==='test'?p.assets[p.assets.length-1]:p.assets[0];
        if(target) {
          const d=documentSchema.parse(await bridge.current!.request('document.read',undefined,{projectId:p.projectId,assetId:target.assetId}));
          setAsset(target.assetId);setDoc(d);
        } else {setAsset('');setDoc(null);}
      }
    });
    if(ok)setCreateMode(null);
  }
  async function dbcRequest(name:string,payload?:unknown,mutate=false):Promise<unknown> {
    if(!dbc||!project||(mutate&&busyRef.current))throw new Error('DBC 工作区不可用。');
    const scope={projectId:project.projectId,assetId:asset,documentId:dbc.documentId};
    if(!mutate)return await bridge.current!.request(name,payload,scope,name.startsWith('view.draft')?dbc.revision:undefined);
    busyRef.current=true;setBusy(true);
    try {
      const result=await bridge.current!.request(name,payload,scope,dbc.revision,crypto.randomUUID());
      if(name!=='dbc.close')setDbc(dbcSnapshot.parse(result));
      if(name==='dbc.save')setProject(projectSchema.parse(await bridge.current!.request('workspace.describe')));
      return result;
    } finally {busyRef.current=false;setBusy(false);}
  }
  async function discardDbc() {
    if(!dbc||!project)throw new Error('DBC 工作区不可用。');
    await dbcRequest('dbc.close',{discard:true},true);
    setDbc(null);
    const d=dbcSnapshot.parse(await bridge.current!.request('dbc.open',undefined,{projectId:project.projectId,assetId:asset}));
    setDbc(d);
  }
  async function queryMappings(query:string,offset:number) {
    if(!doc)throw new Error('请先打开用例。');
    return mappingPage.parse(await bridge.current!.request('mapping.list',{query,offset},scope(doc)));
  }
  async function describeFlow(id:string) {
    if(!project)throw new Error('工程未打开。');
    return flowDescription.parse(await bridge.current!.request('flow.describe',undefined,{projectId:project.projectId,assetId:id}));
  }
  const waveRequest=useCallback(async(name:string,payload?:unknown,mutate=false):Promise<unknown>=>{
    if(!project||!waveId)throw new Error('波形证据尚未选择。');
    return await bridge.current!.request(name,payload,{projectId:project.projectId,assetId:waveId},
      undefined,mutate?crypto.randomUUID():undefined);
  },[project?.projectId,waveId]);
  const projectRequest=useCallback(async(name:string,payload?:unknown,mutate=false):Promise<unknown>=>{
    if(!project)throw new Error('工程未打开。');
    return await bridge.current!.request(name,payload,{projectId:project.projectId},
      undefined,mutate?crypto.randomUUID():undefined);
  },[project?.projectId]);
  const recordsRequest=useCallback(async(name:string,payload?:unknown,mutate=false):Promise<unknown> =>
    await bridge.current!.request(name,payload,undefined,undefined,mutate?crypto.randomUUID():undefined),[]);
  async function canPage(offset:number,query:string,mode:'aggregate'|'frames') {
    if(!can)return;
    const streamId=can.streamId;
    const next=canState.parse(await bridge.current!.request('view.canPage',{streamId,offset,query,mode}));
    setCan(old=>old?.streamId===next.streamId&&BigInt(old.seq)>BigInt(next.seq)?old:next);
  }
  function openRecords() {
    if(doc?.dirty||dbc?.dirty||specialistDirty){setError('请先保存或放弃当前文档。');return;}
    setError('');setSpecialist('records');setWaveId('');setDoc(null);setDbc(null);setAsset('');
  }
  function openFlash() {
    if(doc?.dirty||dbc?.dirty||specialistDirty){setError('请先保存或放弃当前文档。');return;}
    setError('');setSpecialist('flash');setWaveId('');setDoc(null);setDbc(null);setAsset('');
  }
  function openStandards() {
    if(doc?.dirty||dbc?.dirty||specialistDirty){setError('请先保存或放弃当前文档。');return;}
    setError('');setSpecialist('standards');setWaveId('');setDoc(null);setDbc(null);setAsset('');
  }
  function openWaveCapture() {
    if(doc?.dirty||dbc?.dirty||specialistDirty){setError('请先保存或放弃当前文档。');return;}
    setError('');setSpecialist('waveCapture');setWaveId('');setDoc(null);setDbc(null);setAsset('');
  }
  function openWaveViews() {
    if(doc?.dirty||dbc?.dirty||specialistDirty){setError('请先保存或放弃当前文档。');return;}
    setError('');setSpecialist('waveViews');setWaveId('');setDoc(null);setDbc(null);setAsset('');
  }
  function openUds() {
    if(doc?.dirty||dbc?.dirty||specialistDirty){setError('请先保存或放弃当前文档。');return;}
    setError('');setSpecialist('uds');setWaveId('');setDoc(null);setDbc(null);setAsset('');
  }
  function openKeys() {
    if(doc?.dirty||dbc?.dirty||specialistDirty){setError('请先保存或放弃当前文档。');return;}
    setError('');setSpecialist('keys');setWaveId('');setDoc(null);setDbc(null);setAsset('');
  }
  function openManual() {
    if(doc?.dirty||dbc?.dirty||specialistDirty){setError('请先保存或放弃当前文档。');return;}
    setError('');setSpecialist('manual');setWaveId('');setDoc(null);setDbc(null);setAsset('');
  }
  const navigation=<><button disabled={!ready||busy} onClick={()=>void choose()}>打开工程</button>
    <button disabled={!ready||busy} onClick={()=>openCreate('project')}>新建工程</button>
    <button disabled={!ready||busy} onClick={openRecords}>检测记录</button>
    <button disabled={!ready||busy} onClick={openUds}>UDS 序列</button>
    <h2>{project?.name??'工程资源'}</h2>
    {project&&<><button disabled={busy} onClick={()=>openCreate('test')}>新建测试用例</button>
      <button disabled={busy} onClick={()=>openCreate('flow')}>新建公共流程</button>
      <button disabled={busy} onClick={()=>openCreate('dbc')}>导入 DBC</button>
      <button disabled={busy} onClick={()=>openCreate('wave')}>导入波形证据</button>
      <button disabled={busy} onClick={openStandards}>标准波形</button>
      <button disabled={busy} onClick={openWaveViews}>波形命名视图</button>
      <button disabled={busy} onClick={openWaveCapture}>波形采集</button>
      <button disabled={busy} onClick={openKeys}>模拟按键配置</button>
      <button disabled={busy} onClick={openManual}>手动台架</button>
      <button disabled={busy} onClick={openFlash}>烧录配置</button></>}
    <div className="caption">测试用例</div>
    {project?.assets.map(a=><button className={'navitem '+(a.assetId===asset?'active':'')} key={a.assetId}
      disabled={busy} onClick={()=>void openAsset(a.assetId)}>{a.name}</button>)}
    {project?.resources.some(r=>r.kind!=='test-program')&&<><div className="caption">其他工程资源</div>
      {project.resources.filter(r=>r.kind!=='test-program').map(r=>(r.kind==='public-flow'||r.kind==='dbc'||r.kind==='wave')?
        <button className={'navitem '+(r.assetId===asset?'active':'')} key={r.assetId} disabled={busy}
          onClick={()=>void openAsset(r.assetId)}>{r.name} <small>· {r.kind==='dbc'?'DBC':r.kind==='wave'?'波形证据':'公共流程'} r{r.revision}</small></button>:
        <div className="navitem" key={r.assetId}>{r.name} <small>· {r.kind} r{r.revision}</small></div>)}</>}</>;
  return <main className="app" onKeyDown={e=>{
    if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='s'){e.preventDefault();if(doc?.dirty&&!busy)void change('document.save',null);else if(dbc?.dirty&&!busy)void dbcRequest('dbc.save',undefined,true).catch(e=>setError(String(e)));}
  }}>
    <header className="top"><strong>AutoTest</strong><span>工程开发</span><span className="spacer"/><small>{status}</small></header>
    {error&&<div className="error" role="alert">{error}<button onClick={()=>setError('')} aria-label="关闭错误提示">×</button></div>}
    {createMode&&<div className="modal-backdrop"><form role="dialog" aria-modal="true" aria-label="创建或导入资源" className="dialog"
      onSubmit={e=>{e.preventDefault();void create();}}>
      <h2>{createMode==='project'?'新建工程':createMode==='test'?'新建测试用例':createMode==='flow'?'新建公共流程':createMode==='wave'?'导入波形证据':'导入 DBC'}</h2>
      {createMode==='wave'?<p>选择已记录的波形证据文件。导入不会启动采集。</p>:createMode==='dbc'?<p>{project?.resources.some(r=>r.kind==='dbc')?'导入将替换当前工程的 DBC，请确认。':'选择要导入的 DBC 文件。'}</p>:
        <label>名称<input autoFocus required maxLength={100} value={createName} onChange={e=>setCreateName(e.target.value)}/></label>}
      <div className="dialog-actions"><button type="button" onClick={()=>setCreateMode(null)}>取消</button>
        <button className="primary" disabled={busy}>确认</button></div>
    </form></div>}
    {callers.length>0&&<div className="toolbar"><button disabled={busy} onClick={()=>{
      if(doc?.dirty)setReturnPrompt(true);else void returnToCaller('keep');
    }}>返回调用 · {callers[callers.length-1]!.name}</button></div>}
    {returnPrompt&&<div className="modal-backdrop"><section role="dialog" aria-modal="true" aria-label="返回调用" className="dialog">
      <h2>定义有未保存修改</h2><p>保存会更新工程中的共享定义，已有调用仍固定原修订。</p>
      <div className="dialog-actions"><button disabled={busy} onClick={()=>void returnToCaller('save')}>保存并返回</button>
        <button disabled={busy} onClick={()=>void returnToCaller('discard')}>放弃并返回</button>
        <button onClick={()=>setReturnPrompt(false)}>取消</button></div>
    </section></div>}
    <WorkspaceLayout navigation={navigation} monitor={<CanMonitor state={can} onPage={canPage}/>}>
      {specialist==='records' ? <RecordWorkspace request={recordsRequest}/> : specialist==='uds' ? <UdsWorkspace request={recordsRequest} projectRequest={projectRequest} project={project} onDirty={setSpecialistDirty} onProject={setProject}/> : specialist==='keys' ? <KeyActionsWorkspace request={projectRequest} onDirty={setSpecialistDirty} onProject={setProject}/> : specialist==='manual' ? <ManualCanWorkspace request={projectRequest} onDirty={setSpecialistDirty}/> : specialist==='flash' ? <FlashWorkspace request={projectRequest} onDirty={setSpecialistDirty}/> : specialist==='waveCapture' ? <WaveCapture request={projectRequest} onProject={async()=>{setProject(projectSchema.parse(await bridge.current!.request('workspace.describe')));}}/> : specialist==='waveViews' ? <WaveViews request={projectRequest} assets={project?.resources.filter(r=>r.kind==='wave')??[]} onDirty={setSpecialistDirty}/> : specialist==='standards' ? <WaveStandards request={projectRequest}/> : waveId ? <WaveEvidence key={waveId} assetId={waveId} assets={project?.resources.filter(r=>r.kind==='wave')??[]} request={waveRequest} projectRequest={projectRequest}/> : dbc ? <DbcEditor doc={dbc} busy={busy} request={dbcRequest} discard={discardDbc}/> : doc&&catalog ? <TestEditor key={doc.documentId} doc={doc} catalog={catalog} busy={busy} change={change} stepDraft={stepDraft} copySteps={copySteps} clipboardCount={clipboardCount} queryRows={queryRows} queryMappings={queryMappings}
          flows={project?.resources.filter(r=>r.kind==='public-flow'&&r.assetId!==asset)??[]}
          openFlow={(id,location)=>void openDefinition(id,location)} restore={restore} describeFlow={describeFlow}
          preparePlan={async stepId=>testPlan.parse(await bridge.current!.request('test.plan',stepId?{stepId}:undefined,scope(doc),doc.revision))}
          runRequest={async(action,payload)=>{
            const name={current:'test.runCurrent',start:'test.runStart',status:'test.runStatus',stop:'test.runStop'}[action];
            const value=await bridge.current!.request(name,payload,scope(doc),doc.revision,
              action==='start'?crypto.randomUUID():undefined);
            if(action==='stop')return null;
            return action==='current'?z.object({run:realRun.nullable()}).parse(value).run:realRun.parse(value);
          }}/> :
        <div className="empty"><h2>打开工程</h2><p>选择工程后查看测试用例与步骤。</p></div>}
    </WorkspaceLayout>
  </main>;
}
