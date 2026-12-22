import { useEffect, useRef, useState } from 'react';
import { Bridge, type Role } from '../core/bridge';
import { document as documentSchema, project as projectSchema, flatten, type Project, type TestDocument, type Scope } from '../core/contracts';

const labels = {prepare:'准备',test:'测试',cleanup:'后续操作'} as const;
type Phase = keyof typeof labels;
export function Workspace({role}:{role:Role}) {
  const bridge = useRef<Bridge | null>(null);
  const [ready,setReady] = useState(false);
  const [error,setError] = useState('');
  const [busy,setBusy] = useState(false);
  const [project,setProject] = useState<Project | null>(null);
  const [asset,setAsset] = useState('');
  const [doc,setDoc] = useState<TestDocument | null>(null);
  const [selected,setSelected] = useState('');
  const [duration,setDuration] = useState('');
  const [insertPhase,setInsertPhase] = useState<Phase>('test');
  const [status,setStatus] = useState('等待宿主');
  const requestBusy = useRef(false);
  useEffect(() => {
    let active = true; let b: Bridge;
    try { b = new Bridge(); bridge.current = b; }
    catch(e) { setError(String(e)); return; }
    void b.hello(role).then(() => { if(active) {setReady(true);setStatus('已连接宿主');} })
      .catch(e => {if(active) setError(String(e));});
    return () => {active=false;b.dispose();if(bridge.current===b) bridge.current=null;};
  },[role]);
  async function run(fn:()=>Promise<void>) {
    if(requestBusy.current) return;
    requestBusy.current=true; setBusy(true);setError('');
    try {await fn();} catch(e) {setError(e instanceof Error ? e.message : String(e));}
    finally {requestBusy.current=false;setBusy(false);}
  }
  function scope(d:TestDocument):Scope {
    if(!project || !asset) throw new Error('请先选择测试用例。');
    return {projectId:project.projectId,assetId:asset,documentId:d.documentId};
  }
  async function choose() {
    await run(async () => {
      const b=bridge.current!;
      const p=projectSchema.parse(await b.request('workspace.choose'));
      setProject(p);setDoc(null);setAsset('');setSelected('');setStatus('工程已打开');
      const first=p.assets[0];
      if(first) {
        const d=documentSchema.parse(await b.request('document.read',undefined,{projectId:p.projectId,assetId:first.assetId}));
        setAsset(first.assetId);setDoc(d);setStatus('用例已打开');
      }
    });
  }
  async function openAsset(id:string) {
    if(!project || id===asset) return;
    await run(async () => {
      const b=bridge.current!;
      if(doc?.dirty) throw new Error('请先保存当前用例。');
      const d=documentSchema.parse(await b.request('document.read',undefined,{projectId:project.projectId,assetId:id}));
      setAsset(id);setDoc(d);setSelected('');setStatus('用例已打开');
    });
  }
  async function change(name:string,payload:unknown) {
    if(!doc) return;
    await run(async () => {
      const d=documentSchema.parse(await bridge.current!.request(name,payload,scope(doc),doc.revision,crypto.randomUUID()));
      setDoc(d);setStatus(d.dirty?'已修改，待保存':'已保存');
    });
  }
  const rows=doc ? Object.entries(doc.phases).flatMap(([phase,nodes])=>flatten(nodes).map(x=>({...x,phase}))) : [];
  const current=rows.find(x=>x.step.id===selected)?.step;
  return <main className="app">
    <header className="top"><strong>AutoTest</strong><span>{role==='desktop'?'工程开发':'生产检测'}</span><span className="spacer"/><small>{status}</small></header>
    {error && <div className="error" role="alert">{error}</div>}
    {role==='production' ? <section className="empty"><h1>生产检测</h1><p>当前等待工位状态。此入口的生产工作区尚未接入。</p></section> :
    <div className="layout">
      <aside className="navigation"><button disabled={!ready||busy} onClick={()=>void choose()}>打开工程</button>
        <h2>{project?.name ?? '工程资源'}</h2>
        <div className="caption">测试用例</div>
        {project?.assets.map(a=><button className={'navitem '+(a.assetId===asset?'active':'')} key={a.assetId} disabled={busy} onClick={()=>void openAsset(a.assetId)}>{a.name}</button>)}
      </aside>
      <section className="editor">
        <div className="toolbar"><h1>{doc?.name ?? 'TEST 测试程序'}</h1><span className="spacer"/>
          <button disabled={!doc||!doc.canUndo||busy} onClick={()=>void change('test.apply',{action:'undo'})}>撤销</button>
          <button disabled={!doc||!doc.canRedo||busy} onClick={()=>void change('test.apply',{action:'redo'})}>重做</button>
          <button className="primary" disabled={!doc||!doc.dirty||busy} onClick={()=>void change('document.save',null)}>保存</button>
        </div>
        {doc ? <>
          <div className="actions">
            <select aria-label="插入阶段" value={insertPhase} onChange={e=>setInsertPhase(e.target.value as Phase)}>
              {Object.entries(labels).map(([k,v])=><option key={k} value={k}>{v}</option>)}
            </select>
            <button disabled={busy} onClick={()=>void change('test.apply',{action:'insertWait',phase:insertPhase,index:doc.phases[insertPhase].length,durationMs:500})}>添加等待</button>
          </div>
          <div className="tablehead"><span>序号</span><span>步骤</span><span>参数</span></div>
          {(Object.keys(labels) as Phase[]).map(phase=><section key={phase} className="phase">
            <h2>{labels[phase]}</h2>
            {flatten(doc.phases[phase]).map(({step:s,depth},i)=><button className={'row '+(selected===s.id?'active':'')} key={s.id}
              onClick={()=>{setSelected(s.id);setDuration(s.properties.milliseconds??'');}}>
              <span>{i+1}</span><span style={{paddingInlineStart:depth*16}}>{s.name}</span><span>{s.type==='Wait' ? (s.properties.milliseconds??'—')+' ms' : s.type}</span>
            </button>)}
          </section>)}
        </> : <div className="empty"><h2>打开工程</h2><p>选择工程后查看测试用例与步骤。</p></div>}
      </section>
      <aside className="monitor"><h2>CAN 监视</h2><div className="caption">时间　 ID　 DATA　次数</div><p>暂无接收数据</p>
        <h2>步骤属性</h2>
        {current?.type==='Wait' ? <form onSubmit={e=>{e.preventDefault();const n=Number(duration);if(!Number.isInteger(n)||n<0||n>60000){setError('等待时间必须为 0～60000 ms。');return;}
          void change('test.apply',{action:'setWaitDuration',stepId:current.id,durationMs:n});}}>
          <label>等待时间（ms）<input type="number" min="0" max="60000" value={duration} onChange={e=>setDuration(e.target.value)}/></label>
          <button disabled={busy} className="primary">应用属性</button>
        </form> : <p>选择等待步骤查看属性。</p>}
      </aside>
    </div>}
  </main>;
}
