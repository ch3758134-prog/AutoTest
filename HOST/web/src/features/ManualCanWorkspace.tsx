import { useEffect, useState } from 'react';
import { z } from 'zod';
import { readViewDraft, clearViewDraft, useViewDraft } from '../core/viewDraft';

const pin=z.object({assetId:z.string().uuid(),revision:z.number().int(),sha256:z.string(),messageId:z.number().int()});
const row=z.object({name:z.string(),idHex:z.string(),dataHex:z.string(),extended:z.boolean(),
  isPeriodic:z.boolean(),periodText:z.string(),included:z.boolean(),dbc:pin.nullable(),explicitRawCan:z.boolean()});
const document=z.object({schema:z.number(),rows:z.array(row)});
const view=z.object({token:z.string(),document:document,dirty:z.boolean()});
const messages=z.object({total:z.number(),items:z.array(z.object({name:z.string(),hex:z.string(),
  isExtended:z.boolean(),dlc:z.number(),pin}))});
const preview=z.object({hex:z.string(),editable:z.boolean(),signals:z.array(z.object({
  name:z.string(),unit:z.string(),minimum:z.number(),maximum:z.number(),value:z.number()}))});
type Row=z.infer<typeof row>;
type Message=z.infer<typeof messages>['items'][number];
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;

export function ManualCanWorkspace({request,onDirty}:{request:Request;onDirty:(v:boolean)=>void}) {
  const [rows,setRows]=useState<Row[]>([]),[token,setToken]=useState(''),[selected,setSelected]=useState(0);
  const [dirty,setDirty]=useState(false),[busy,setBusy]=useState(false),[error,setError]=useState(''),[notice,setNotice]=useState('');
  const [search,setSearch]=useState(''),[choices,setChoices]=useState<Message[]>([]);
  const [signals,setSignals]=useState<z.infer<typeof preview>['signals']>([]);
  const [discard,setDiscard]=useState(false);
  useViewDraft(request,'manual',token||null,dirty,{schema:1,rows},setError,setNotice);
  function adopt(value:unknown) {
    const v=view.parse(value);setRows(v.document.rows);setToken(v.token);setDirty(v.dirty);onDirty(v.dirty);
    setSelected(i=>Math.min(i,Math.max(0,v.document.rows.length-1)));setSignals([]);setChoices([]);
  }
  useEffect(()=>{
    let live=true;
    void request('workspace.manualCanOpen').then(async v=>{if(!live)return;adopt(v);
      const current=view.parse(v),cached=await readViewDraft(request,'manual',current.token);
      if(live&&cached){setRows(document.parse(cached).rows);setDirty(true);onDirty(true);setNotice('已恢复临时草稿，请核对输入。');}
    }).catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;};
  },[request]);
  const current=rows[selected];
  function mark() {
    if(dirty||!token)return;
    setDirty(true);onDirty(true);
    void request('workspace.manualCanDirty',{token}).catch(e=>setError(String(e)));
  }
  function edit(fields:Partial<Row>) {
    setRows(old=>old.map((r,i)=>i===selected?{...r,...fields}:r));mark();
  }
  async function find(offset=0) {
    setError('');setBusy(true);
    try {const result=messages.parse(await request('workspace.manualCanMessages',{query:search,offset}));
      setChoices(result.items);}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  async function inspect(signal?:string,value?:number) {
    if(!current?.dbc)return;
    setError('');setBusy(true);
    try {
      const result=preview.parse(await request('workspace.manualCanPreview',{
        pin:current.dbc,hex:current.dataHex,...(signal?{signal,value}:{} )}));
      setSignals(result.signals);
      if(signal)edit({dataHex:result.hex.match(/.{2}/g)?.join(' ')??''});
    }catch(e){setError(String(e));}finally{setBusy(false);}
  }
  async function save() {
    setBusy(true);setError('');setNotice('');
    try {adopt(await request('workspace.manualCanSave',{token,document:{schema:1,rows}},true));
      setNotice('CAN 配置已保存并回读。');}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  async function drop() {
    setBusy(true);setError('');
    try {await clearViewDraft(request,'manual',token);adopt(await request('workspace.manualCanDiscard',{token}));setDiscard(false);}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  return <section className="wave-view"><h2>手动台架 · 配置与监视</h2>
    <p>离线审查仅编辑 CAN 发送表。主控、IGN、夹具与 KEY 实际状态未知；不会发送物理命令。CAN 接收见右侧监视。</p>
    {error&&<p role="alert" className="error">{error}</p>}{notice&&<p role="status">{notice}</p>}
    <div className="wave-controls"><button disabled={!token||busy||rows.length>=64} onClick={()=>{
      setRows([...rows,{name:'报文 '+(rows.length+1),idHex:'',dataHex:'',extended:false,
        isPeriodic:false,periodText:'100',included:true,dbc:null,explicitRawCan:true}]);
      setSelected(rows.length);setSignals([]);mark();
    }}>新增 CAN 报文</button>
      <button disabled={busy||!dirty} onClick={()=>void save()}>保存发送表</button>
      {dirty&&<button onClick={()=>setDiscard(true)}>放弃修改</button>}
      <button disabled title="离线审查不允许物理发送">发送已勾选</button>
      <button disabled title="离线审查不允许物理输出">IGN / 夹具控制</button>
    </div>
    {discard&&<div role="dialog" aria-label="放弃 CAN 修改"><p>放弃发送表修改？</p>
      <button onClick={()=>void drop()}>确认放弃</button><button onClick={()=>setDiscard(false)}>取消</button></div>}
    <div className="wave-controls">{rows.map((r,i)=><button key={i} aria-pressed={i===selected}
      onClick={()=>{setSelected(i);setSignals([]);setChoices([]);}}>{r.name}</button>)}</div>
    {current&&<><div className="wave-controls">
      <label>报文名称<input value={current.name} onChange={e=>edit({name:e.target.value})}/></label>
      <label>CAN ID<input readOnly={!!current.dbc} value={current.idHex} onChange={e=>edit({idHex:e.target.value})}/></label>
      <label>DATA (HEX)<input value={current.dataHex} onChange={e=>{edit({dataHex:e.target.value});setSignals([]);}}/></label>
      <label><input type="checkbox" disabled={!!current.dbc} checked={current.extended}
        onChange={e=>edit({extended:e.target.checked})}/>扩展帧</label>
      <label><input type="checkbox" checked={current.isPeriodic} onChange={e=>edit({isPeriodic:e.target.checked})}/>周期</label>
      <label>周期 (ms)<input value={current.periodText} onChange={e=>edit({periodText:e.target.value})}/></label>
      <label><input type="checkbox" checked={current.included} onChange={e=>edit({included:e.target.checked})}/>勾选</label>
    </div>
      <div className="wave-controls"><label>DBC 查询<input value={search} onChange={e=>setSearch(e.target.value)}/></label>
        <button disabled={busy} onClick={()=>void find()}>查询 DBC 报文</button>
        {current.dbc&&<><button disabled={busy} onClick={()=>void inspect()}>读取信号预览</button>
          <button onClick={()=>{edit({dbc:null,explicitRawCan:true});setSignals([]);}}>转为原始帧</button></>}
      </div>
      <div className="wave-controls">{choices.map(m=><button key={m.pin.messageId} onClick={()=>{
        edit({name:m.name,idHex:m.hex,extended:m.isExtended,dbc:m.pin,explicitRawCan:false,
          dataHex:Array.from({length:m.dlc},()=> '00').join(' ')});setSignals([]);setChoices([]);
      }}>{m.name} · {m.hex}</button>)}</div>
      {signals.map(s=><div className="wave-controls" key={s.name}><span>{s.name} · {s.value} {s.unit}</span>
        <label>物理值<input type="number" step="any" min={s.minimum} max={s.maximum} defaultValue={s.value}
          onBlur={e=>{const n=Number(e.target.value);if(Number.isFinite(n)&&n!==s.value)void inspect(s.name,n);}}/></label></div>)}
      <button onClick={()=>{const next=rows.filter((_,i)=>i!==selected);setRows(next);
        setSelected(Math.max(0,selected-1));setSignals([]);mark();}}>删除报文</button>
    </>}
  </section>;
}
