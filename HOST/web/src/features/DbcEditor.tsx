import { useEffect, useState } from 'react';
import { z } from 'zod';
import { CanPayloadEditor } from './CanPayloadEditor';
import { readViewDraft, clearViewDraft, useViewDraft } from '../core/viewDraft';

export const dbcSnapshot=z.object({documentId:z.string().uuid(),name:z.string(),revision:z.string(),
  assetRevision:z.number().int(),dirty:z.boolean(),canEdit:z.boolean(),canSave:z.boolean(),unsupported:z.array(z.string())});
export type DbcSnapshot=z.infer<typeof dbcSnapshot>;
const messageRow=z.object({id:z.number().int().nonnegative(),name:z.string(),alias:z.string(),hex:z.string(),
  extended:z.boolean(),dlc:z.number().int(),signalCount:z.number().int()});
const pageSchema=z.object({total:z.number().int(),items:z.array(messageRow)});
const detailSchema=messageRow.omit({signalCount:true}).extend({transmitter:z.string(),signals:z.array(z.object({
  name:z.string(),alias:z.string(),displayName:z.string(),startBit:z.number(),bitLength:z.number(),intel:z.boolean(),signed:z.boolean(),
  factor:z.number(),offset:z.number(),minimum:z.number(),maximum:z.number(),unit:z.string(),receiver:z.string(),multiplexer:z.string().nullable()
}))});
type Detail=z.infer<typeof detailSchema>;
const editSchema=z.object({kind:z.enum(['message','signal']),name:z.string(),alias:z.string(),factor:z.string(),offset:z.string()});
const messageFieldsSchema=z.object({name:z.string(),dlc:z.string(),transmitter:z.string()});
const formDraft=z.object({messageId:z.number().int(),edit:editSchema,messageFields:messageFieldsSchema,signalFields:z.unknown().nullable()});
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;
export function DbcEditor({doc,busy,request,discard}:{doc:DbcSnapshot;busy:boolean;request:Request;discard:()=>Promise<void>}) {
  const [query,setQuery]=useState('');
  const [offset,setOffset]=useState(0);
  const [page,setPage]=useState<z.infer<typeof pageSchema>|null>(null);
  const [selected,setSelected]=useState<number|null>(null);
  const [previewOpen,setPreviewOpen]=useState(false);
  const [detail,setDetail]=useState<Detail|null>(null);
  const [edit,setEdit]=useState<{kind:'message'|'signal';name:string;alias:string;factor:string;offset:string}|null>(null);
  const [signalFields,setSignalFields]=useState<Detail['signals'][number]|null>(null);
  const [messageFields,setMessageFields]=useState({name:'',dlc:'',transmitter:''});
  const [error,setError]=useState('');
  const [notice,setNotice]=useState(''),[draftDirty,setDraftDirty]=useState(false),[draftReady,setDraftReady]=useState(false);
  const draftToken=doc.documentId+':'+doc.revision;
  useViewDraft(request,'dbc',draftToken,!!edit&&draftDirty,{messageId:selected,edit,messageFields,signalFields},setError,setNotice);
  useEffect(()=>{
    let live=true;setDraftReady(false);
    void readViewDraft(request,'dbc',draftToken).then(cached=>{
      if(!live||!cached)return;
      const d=formDraft.parse(cached);
      setSelected(d.messageId);setEdit(d.edit);setMessageFields(d.messageFields);
      setSignalFields(d.signalFields===null?null:detailSchema.shape.signals.element.parse(d.signalFields));
      setDraftDirty(false);setNotice('已恢复临时草稿，请核对输入。');
    }).catch(e=>{if(live)setError(String(e));}).finally(()=>{if(live)setDraftReady(true);});
    return ()=>{live=false;};
  // The token changes with the document revision.
  },[draftToken]);
  async function cancelEdit() {
    try {await clearViewDraft(request,'dbc',draftToken);setEdit(null);setDraftDirty(false);setNotice('');}
    catch(e){setError(String(e));}
  }
  const [confirmDiscard,setConfirmDiscard]=useState(false);
  useEffect(()=>{
    let live=true;
    void request('dbc.search',{query,offset}).then(v=>{if(live){const p=pageSchema.parse(v);setPage(p);
      setSelected(old=>p.items.some(m=>m.id===old)?old:(p.items[0]?.id??null));}})
      .catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;};
  // request is bound to the current document revision.
  },[doc.revision,doc.documentId,query,offset]);
  useEffect(()=>{
    let live=true;setDetail(null);
    if(selected!==null)void request('dbc.message',{id:selected}).then(v=>{if(live)setDetail(detailSchema.parse(v));})
      .catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;};
  },[selected,doc.revision,doc.documentId]);
  async function apply() {
    if(!edit||!detail)return;
    setError('');
    try {
      if(edit.kind==='message') {
        const dlc=Number(messageFields.dlc);
        if(!messageFields.dlc.trim()||!Number.isInteger(dlc)||dlc<0||dlc>8)throw new Error('DLC 必须为 0 至 8。');
        await request('dbc.updateMessage',{id:detail.id,alias:edit.alias||null,
          name:messageFields.name,dlc,transmitter:messageFields.transmitter},true);
      }
      else {
        const factor=Number(edit.factor),offset=Number(edit.offset);
        if(!edit.factor.trim()||!edit.offset.trim()||!Number.isFinite(factor)||!Number.isFinite(offset)||factor===0)
          throw new Error('系数必须为非零有限数，偏置必须为有限数。');
        if(!signalFields)throw new Error('信号已变化，请重新选择。');
        const f=signalFields;
        await request('dbc.updateSignal',{id:detail.id,name:edit.name,alias:edit.alias||null,factor,offset,
          startBit:f.startBit,bitLength:f.bitLength,intel:f.intel,signed:f.signed,minimum:f.minimum,
          maximum:f.maximum,unit:f.unit,receiver:f.receiver},true);
      }
      setEdit(null);setDraftDirty(false);setNotice('');
    } catch(e){setError(String(e));}
  }
  return <section className="dbc-editor">
    <div className="toolbar"><h1>{doc.name}</h1><span className="badge">DBC r{doc.assetRevision}</span>
      <span className="spacer"/><span>{doc.dirty?'未保存':'已保存'}</span>
      <button disabled={busy||!doc.dirty} onClick={()=>setConfirmDiscard(true)}>放弃修改</button>
      <button className="primary" disabled={busy||!doc.dirty||!doc.canSave} onClick={()=>{setError('');
        void request('dbc.save',undefined,true).catch(e=>setError(String(e)));}}>保存 DBC</button></div>
    {(!doc.canEdit||doc.unsupported.length>0)&&<p className="caption">保留原文模式 · {doc.unsupported.join('、')}。结构编辑由源文件支持范围决定。</p>}
    {error&&<p role="alert" className="error">{error}</p>}{notice&&<p role="status">{notice}</p>}
    <div className="dbc-layout">
      <aside><label>搜索报文 / 信号<input value={query} onChange={e=>{setQuery(e.target.value);setOffset(0);}}/></label>
        <div className="dbc-list">{page?.items.map(m=><button key={m.id} className={selected===m.id?'active':''}
          onClick={()=>setSelected(m.id)}><strong>{m.alias||m.name}</strong><small>{m.hex} · {m.extended?'扩展':'标准'} · DLC {m.dlc}</small></button>)}</div>
        <div className="dialog-actions"><button disabled={!offset} onClick={()=>setOffset(Math.max(0,offset-100))}>上一页</button>
          <button disabled={!page||offset+100>=page.total} onClick={()=>setOffset(offset+100)}>下一页</button></div>
      </aside>
      <section>{detail?<><div className="toolbar"><h2>{detail.name}</h2><span className="badge">{detail.hex}</span>
        <button disabled={busy} onClick={()=>setPreviewOpen(v=>!v)}>CAN 数据预览</button>
        <button disabled={busy||!draftReady} onClick={()=>{setDraftDirty(false);setMessageFields({name:detail.name,dlc:String(detail.dlc),transmitter:detail.transmitter});setEdit({kind:'message',name:detail.name,alias:detail.alias,factor:'',offset:''});}}>编辑报文</button></div>
        <p className="caption">发送节点 · {detail.transmitter}　DLC {detail.dlc}</p>
        <div className="dbc-signals"><table><thead><tr><th>信号</th><th>位 / 长度</th><th>系数</th><th>偏置</th><th>单位</th><th>操作</th></tr></thead>
          <tbody>{detail.signals.map(s=><tr key={s.name}><td>{s.displayName||s.name}<small>{s.name}</small></td>
            <td>{s.startBit} / {s.bitLength}</td><td>{s.factor}</td><td>{s.offset}</td><td>{s.unit}</td>
            <td><button disabled={busy||!draftReady} onClick={()=>{setDraftDirty(false);setSignalFields(s);setEdit({kind:'signal',name:s.name,alias:s.alias,
              factor:String(s.factor),offset:String(s.offset)});}}>编辑</button></td></tr>)}</tbody></table></div>
        {previewOpen&&<CanPayloadEditor key={detail.id+":"+doc.revision} id={detail.id} dlc={detail.dlc} request={request}/>}
      </>:<p className="empty">选择报文查看信号。</p>}</section>
    </div>
    {confirmDiscard&&<div className="modal-backdrop"><section className="dialog" role="dialog" aria-label="放弃 DBC 修改"><p>放弃尚未保存的 DBC 修改并重新读取原件？</p><div className="dialog-actions"><button onClick={()=>setConfirmDiscard(false)}>取消</button><button onClick={()=>{void discard().then(()=>setConfirmDiscard(false)).catch(e=>setError(String(e)));}}>确认放弃</button></div></section></div>}
    {edit&&<div className="modal-backdrop"><form role="dialog" aria-modal="true" aria-label="编辑 DBC" className="dialog"
      onChange={()=>setDraftDirty(true)} onSubmit={e=>{e.preventDefault();void apply();}}>
      <h2>{edit.kind==='message'?'报文别名':'信号属性'} · {edit.name}</h2>
      <label>中文别名<input value={edit.alias} onChange={e=>setEdit({...edit,alias:e.target.value})}/></label>
      {edit.kind==='message'&&<><label>报文名称<input required disabled={!doc.canEdit} value={messageFields.name}
        onChange={e=>setMessageFields({...messageFields,name:e.target.value})}/></label>
        <label>DLC<input required type="number" min="0" max="8" step="1" disabled={!doc.canEdit} value={messageFields.dlc}
        onChange={e=>setMessageFields({...messageFields,dlc:e.target.value})}/></label>
        <label>发送节点<input required disabled={!doc.canEdit} value={messageFields.transmitter}
        onChange={e=>setMessageFields({...messageFields,transmitter:e.target.value})}/></label></>}
      {edit.kind==='signal'&&<><label>系数<input required type="number" step="any" disabled={!doc.canEdit} value={edit.factor}
        onChange={e=>setEdit({...edit,factor:e.target.value})}/></label>
        <label>偏置<input required type="number" step="any" disabled={!doc.canEdit} value={edit.offset}
        onChange={e=>setEdit({...edit,offset:e.target.value})}/></label></>}
      {edit.kind==='signal'&&signalFields&&<fieldset disabled={!doc.canEdit}><legend>信号定义</legend>
        {(['startBit','bitLength','minimum','maximum'] as const).map(k=><label key={k}>
          {{startBit:'起始位',bitLength:'位长度',minimum:'最小值',maximum:'最大值'}[k]}
          <input type="number" required step={k==='startBit'||k==='bitLength'?1:'any'} value={signalFields[k]}
            onChange={e=>setSignalFields({...signalFields,[k]:Number(e.target.value)})}/></label>)}
        <label><input type="checkbox" checked={signalFields.intel} onChange={e=>setSignalFields({...signalFields,intel:e.target.checked})}/>Intel 字节序</label>
        <label><input type="checkbox" checked={signalFields.signed} onChange={e=>setSignalFields({...signalFields,signed:e.target.checked})}/>有符号</label>
        {(['unit','receiver'] as const).map(k=><label key={k}>{k==='unit'?'单位':'接收节点'}
          <input value={signalFields[k]} onChange={e=>setSignalFields({...signalFields,[k]:e.target.value})}/></label>)}
      </fieldset>}      {error&&<p role="alert">{error}</p>}
      <div className="dialog-actions"><button type="button" onClick={()=>void cancelEdit()}>取消</button>
        <button className="primary" disabled={busy}>应用</button></div>
    </form></div>}
  </section>;
}
