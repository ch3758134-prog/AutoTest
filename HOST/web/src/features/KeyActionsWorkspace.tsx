import { useEffect, useState } from 'react';
import { z } from 'zod';
import { project as projectSchema, type Project } from '../core/contracts';
import { readViewDraft, clearViewDraft, useViewDraft } from '../core/viewDraft';

const step=z.object({stepId:z.string().uuid(),keyMask:z.number().int(),holdMs:z.number().int(),waitOnly:z.boolean()});
const action=z.object({actionId:z.string().uuid(),name:z.string(),order:z.number().int(),steps:z.array(step)});
const catalog=z.object({catalogId:z.string().uuid(),schemaVersion:z.number().int(),
  controller:z.object({assetId:z.string().uuid(),revision:z.number().int(),sha256:z.string()}).nullable(),
  actions:z.array(action)});
const view=z.object({exists:z.boolean(),token:z.string().nullable(),catalog:catalog.nullable(),
  dirty:z.boolean(),revision:z.number().nullable(),project:projectSchema});
type Catalog=z.infer<typeof catalog>;
type Action=z.infer<typeof action>;
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;
const newStep=()=>({stepId:crypto.randomUUID(),keyMask:0,holdMs:100,waitOnly:false});

export function KeyActionsWorkspace({request,onDirty,onProject}:{request:Request;onDirty:(v:boolean)=>void;onProject:(p:Project)=>void}) {
  const [data,setData]=useState<Catalog|null>(null),[token,setToken]=useState<string|null>(null);
  const [selected,setSelected]=useState(''),[stepId,setStepId]=useState('');
  const [loaded,setLoaded]=useState(false),[dirty,setDirty]=useState(false),[busy,setBusy]=useState(false);
  const [error,setError]=useState(''),[notice,setNotice]=useState(''),[discard,setDiscard]=useState(false);
  useViewDraft(request,'keys',token,dirty,data,setError,setNotice);
  function adopt(value:unknown) {
    const v=view.parse(value);
    const ordered=v.catalog?{...v.catalog,actions:[...v.catalog.actions].sort((a,b)=>a.order-b.order)}:null;
    setData(ordered);setToken(v.token);setLoaded(true);
    setDirty(v.dirty);onDirty(v.dirty);onProject(v.project);
    setSelected(ordered?.actions[0]?.actionId??'');setStepId(ordered?.actions[0]?.steps[0]?.stepId??'');
  }
  useEffect(()=>{
    let live=true;
    void request('workspace.keysOpen').then(async v=>{if(!live)return;adopt(v);
      const current=view.parse(v);
      if(current.token){const cached=await readViewDraft(request,'keys',current.token);
        if(live&&cached){const restored=catalog.parse(cached);setData(restored);setDirty(true);onDirty(true);
          setSelected(restored.actions[0]?.actionId??'');setStepId(restored.actions[0]?.steps[0]?.stepId??'');
          setNotice('已恢复临时草稿，请核对输入。');}}
    }).catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;};
  },[request]);
  function mark() {
    if(dirty||!token)return;
    setDirty(true);onDirty(true);
    void request('workspace.keysDirty',{token}).catch(e=>setError(String(e)));
  }
  async function run(name:string,payload?:unknown,mutate=false) {
    setBusy(true);setError('');setNotice('');
    try {adopt(await request(name,payload,mutate));setNotice(name==='workspace.keysSave'?'按键配置已保存并回读。':'');}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  const current=data?.actions.find(a=>a.actionId===selected);
  const currentStep=current?.steps.find(s=>s.stepId===stepId);
  function editAction(fn:(a:Action)=>Action) {
    if(!data||!current)return;
    setData({...data,actions:data.actions.map(a=>a.actionId===selected?fn(a):a)});mark();
  }
  function editStep(fields:Partial<NonNullable<typeof currentStep>>) {
    editAction(a=>({...a,steps:a.steps.map(s=>s.stepId===stepId?{...s,...fields}:s)}));
  }
  function addAction() {
    if(!data)return;
    const s=newStep(),a:Action={actionId:crypto.randomUUID(),name:'动作 '+(data.actions.length+1),
      order:data.actions.length,steps:[s]};
    setData({...data,actions:[...data.actions,a]});setSelected(a.actionId);setStepId(s.stepId);mark();
  }
  function deleteAction() {
    if(!data||!current)return;
    const actions=data.actions.filter(a=>a.actionId!==selected).map((a,order)=>({...a,order}));
    setData({...data,actions});setSelected(actions[0]?.actionId??'');setStepId(actions[0]?.steps[0]?.stepId??'');mark();
  }
  return <section className="wave-view"><h2>模拟按键动作配置</h2>
    <p>配置 20 位组合与等待。保持时间结束不会自动释放；零掩码表示明确的全释放请求。此处保存配置，不发送 CAN。</p>
    {error&&<p className="error" role="alert">{error}</p>}{notice&&<p role="status">{notice}</p>}
    {loaded&&!data&&<button disabled={busy} onClick={()=>void run('workspace.keysCreate',undefined,true)}>创建按键动作库</button>}
    {data&&<><div className="wave-controls"><button disabled={busy||data.actions.length>=256} onClick={addAction}>新增动作</button>
      <label>动作<select value={selected} onChange={e=>{setSelected(e.target.value);
        setStepId(data.actions.find(a=>a.actionId===e.target.value)?.steps[0]?.stepId??'');}}>
        <option value="">选择动作</option>{data.actions.map(a=><option key={a.actionId} value={a.actionId}>{a.name}</option>)}
      </select></label>
    </div>
    {current&&<><div className="wave-controls"><label>动作名称<input value={current.name}
      onChange={e=>editAction(a=>({...a,name:e.target.value}))}/></label>
      <button onClick={deleteAction}>删除动作</button></div>
      <div className="wave-controls">{current.steps.map((s,i)=><button key={s.stepId} aria-pressed={s.stepId===stepId}
        onClick={()=>setStepId(s.stepId)}>步骤 {i+1}</button>)}
        <button disabled={current.steps.length>=512} onClick={()=>{const s=newStep();
          editAction(a=>({...a,steps:[...a.steps,s]}));setStepId(s.stepId);}}>添加步骤</button>
      </div>
      {currentStep&&<><div className="wave-controls"><label>保持时间 (ms)<input type="number" min={0} max={600000}
        value={currentStep.holdMs} onChange={e=>editStep({holdMs:Number(e.target.value)})}/></label>
        <label><input type="checkbox" checked={currentStep.waitOnly} onChange={e=>editStep({
          waitOnly:e.target.checked,...(e.target.checked?{keyMask:0}:{})})}/>仅等待</label>
        <button disabled={current.steps.length<2} onClick={()=>{
          const steps=current.steps.filter(s=>s.stepId!==stepId);editAction(a=>({...a,steps}));
          setStepId(steps[0]?.stepId??'');}}>删除步骤</button></div>
        <div className="key-pad" aria-label="20 KEY 组合">{Array.from({length:20},(_,i)=><button key={i}
          disabled={currentStep.waitOnly} aria-pressed={!!(currentStep.keyMask&(1<<i))}
          onClick={()=>editStep({keyMask:currentStep.keyMask^(1<<i)})}>KEY {i+1}</button>)}</div>
        <p>Mask · 0x{currentStep.keyMask.toString(16).toUpperCase().padStart(5,'0')}</p>
      </>}
    </>}
    <div className="wave-controls"><button disabled={busy||!dirty||!token} onClick={()=>void run('workspace.keysSave',
      {token,catalog:{...data,actions:data.actions.map((a,order)=>({...a,order}))}},true)}>保存按键配置</button>
      {dirty&&<button onClick={()=>setDiscard(true)}>放弃修改</button>}</div>
    {discard&&<div role="dialog" aria-label="放弃按键修改"><p>放弃当前修改？</p>
      <button onClick={()=>{if(token)void clearViewDraft(request,'keys',token).then(()=>run('workspace.keysDiscard',{token})).then(()=>setDiscard(false)).catch(e=>setError(String(e)));}}>确认放弃</button>
      <button onClick={()=>setDiscard(false)}>取消</button></div>}
    </>}
  </section>;
}
