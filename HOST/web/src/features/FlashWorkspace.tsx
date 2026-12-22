import { useEffect, useState } from 'react';
import { z } from 'zod';
import { readViewDraft, clearViewDraft, useViewDraft } from '../core/viewDraft';

const profileSchema=z.object({
  model:z.string(),appRequest:z.number().int(),appResponse:z.number().int(),
  bootRequest:z.number().int(),bootResponse:z.number().int(),kbps:z.number().int(),
  start:z.number().int(),end:z.number().int(),blockLength:z.number().int(),
  binBaseAddress:z.string().nullable(),revision:z.number().int(),firmware:z.string(),
  firmwareSha:z.string().nullable(),saved:z.boolean()
});
const viewSchema=z.object({exists:z.boolean(),token:z.string().nullable(),profile:profileSchema.nullable()});
type View=z.infer<typeof viewSchema>;
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;
const hex=(n:number)=>'0x'+n.toString(16).toUpperCase();
function numberHex(s:string):number {
  if(!/^(?:0x)?[0-9a-f]+$/i.test(s.trim()))throw new Error('请输入有效十六进制数。');
  const n=Number.parseInt(s.trim().replace(/^0x/i,''),16);
  if(!Number.isSafeInteger(n)||n>0xffffffff)throw new Error('十六进制数超出范围。');
  return n;
}
function fields(p:NonNullable<View['profile']>) {
  return {model:p.model,appRequest:hex(p.appRequest),appResponse:hex(p.appResponse),
    bootRequest:hex(p.bootRequest),bootResponse:hex(p.bootResponse),kbps:String(p.kbps),
    start:hex(p.start),end:hex(p.end),blockLength:String(p.blockLength),binBaseAddress:p.binBaseAddress??''};
}
type Fields=ReturnType<typeof fields>;
const draftFields=z.object({model:z.string(),appRequest:z.string(),appResponse:z.string(),bootRequest:z.string(),
  bootResponse:z.string(),kbps:z.string(),start:z.string(),end:z.string(),blockLength:z.string(),binBaseAddress:z.string()});
const labels:Record<keyof Fields,string>={model:'ECU 型号',appRequest:'APP 请求 CAN ID',
  appResponse:'APP 响应 CAN ID',bootRequest:'Boot 请求 CAN ID',bootResponse:'Boot 响应 CAN ID',
  kbps:'ECU CAN 速率 (kbit/s)',start:'擦除起始地址',end:'擦除结束地址（含）',
  blockLength:'块长度',binBaseAddress:'BIN 基地址（可选）'};

export function FlashWorkspace({request,onDirty}:{request:Request;onDirty:(v:boolean)=>void}) {
  const [view,setView]=useState<View|null>(null),[edit,setEdit]=useState<Fields|null>(null);
  const [model,setModel]=useState(''),[error,setError]=useState(''),[notice,setNotice]=useState('');
  const [busy,setBusy]=useState(false);
  const [dirty,setDirty]=useState(false);
  const [discard,setDiscard]=useState(false);
  useViewDraft(request,'flash',view?.token??null,dirty,edit,setError,setNotice);
  function adopt(v:unknown) {
    const parsed=viewSchema.parse(v);setView(parsed);
    setEdit(parsed.profile?fields(parsed.profile):null);
    const changed=!!parsed.profile&&!parsed.profile.saved;setDirty(changed);onDirty(changed);
  }
  useEffect(()=>{
    let live=true;
    void request('workspace.flashOpen').then(async v=>{if(!live)return;adopt(v);
      const current=viewSchema.parse(v);
      if(current.token){const cached=await readViewDraft(request,'flash',current.token);
        if(live&&cached){setEdit(draftFields.parse(cached));setDirty(true);onDirty(true);setNotice('已恢复临时草稿，请核对输入。');}}
    })
      .catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;};
  },[request]);
  async function action(name:string,payload:unknown) {
    setBusy(true);setError('');setNotice('');
    try {adopt(await request(name,payload,true));setNotice(name==='workspace.flashCreate'?'配置草稿已建立，尚未保存。':'已保存并回读配置。');}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  async function save() {
    if(!edit||!view?.token)return;
    try {
      const decimal=(s:string)=>{if(!/^\d+$/.test(s))throw new Error('请输入有效整数。');return Number(s);};
      await action('workspace.flashSave',{token:view.token,model:edit.model,
        appRequest:numberHex(edit.appRequest),appResponse:numberHex(edit.appResponse),
        bootRequest:numberHex(edit.bootRequest),bootResponse:numberHex(edit.bootResponse),
        kbps:decimal(edit.kbps),start:numberHex(edit.start),end:numberHex(edit.end),
        blockLength:decimal(edit.blockLength),binBaseAddress:edit.binBaseAddress||null});
    } catch(e){setError(String(e));}
  }
  function change(key:keyof Fields,value:string) {
    setEdit(old=>old?{...old,[key]:value}:old);
    if(!dirty&&view?.token) {
      setDirty(true);onDirty(true);
      void request('workspace.flashDirty',{token:view.token}).catch(e=>setError(String(e)));
    }
  }
  async function discardChanges() {
    setBusy(true);setError('');setNotice('');
    try {if(view?.token)await clearViewDraft(request,'flash',view.token);adopt(await request('workspace.flashDiscard'));setDiscard(false);}
    catch(e){setError(String(e));} finally{setBusy(false);}
  }
  return <section className="wave-view">
    <h2>烧录 · 工程配置</h2>
    <p>仅编辑工程配置与固件资源。此页面不会连接设备或执行烧录。</p>
    {error&&<p role="alert" className="error">{error}</p>}{notice&&<p role="status">{notice}</p>}
    {view&&!view.exists&&<form onSubmit={e=>{e.preventDefault();void action('workspace.flashCreate',{model});}}>
      <label>ECU 型号<input required value={model} onChange={e=>setModel(e.target.value.toUpperCase())}/></label>
      <button disabled={busy}>创建烧录配置草稿</button>
    </form>}
    {view?.profile&&edit&&<>
      <p>修订 {view.profile.revision} · {view.profile.saved?'已保存':'尚未保存'}</p>
      <div className="wave-controls">{(Object.keys(labels) as (keyof Fields)[]).map(key=>
        <label key={key}>{labels[key]}<input value={edit[key]} disabled={busy}
          onChange={e=>change(key,e.target.value)}/></label>)}</div>
      <p>固件：{view.profile.firmware}</p>
      {view.profile.firmwareSha&&<p>SHA-256：{view.profile.firmwareSha}</p>}
      <button disabled={busy} onClick={()=>void save()}>保存烧录配置</button>
      <button disabled={busy||dirty||!view.profile.saved} onClick={()=>void action('workspace.flashFirmware',{token:view.token})}>选择并导入固件</button>
      {dirty&&<button disabled={busy} onClick={()=>setDiscard(true)}>放弃修改</button>}
      {discard&&<div role="dialog" aria-label="放弃烧录配置修改">
        <p>放弃尚未保存的配置修改？</p>
        <button disabled={busy} onClick={()=>void discardChanges()}>确认放弃</button>
        <button onClick={()=>setDiscard(false)}>取消</button></div>}
    </>}
  </section>;
}
