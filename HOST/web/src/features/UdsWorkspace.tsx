import { useEffect, useState } from 'react';
import { z } from 'zod';
import { readViewDraft, clearViewDraft, useViewDraft } from '../core/viewDraft';
import { project as projectSchema, type Project } from '../core/contracts';

const transport=z.object({frameTimeoutMs:z.number(),receiveBlockSize:z.number(),receiveStMin:z.number(),
  flowControlDlc:z.number(),padRequestToEight:z.boolean(),paddingByte:z.number(),s3ClientMs:z.number(),
  s3ServerMs:z.number(),autoTesterPresent:z.boolean(),suppressTesterPresentResponse:z.boolean()});
const responseField=z.object({id:z.string().uuid(),name:z.string(),kind:z.enum(['Bytes','Ascii','Utf8','UInt','Int']),
  offset:z.number().int(),length:z.number().int(),byteOrder:z.enum(['BigEndian','LittleEndian']),unit:z.string()});
const document=z.object({schema:z.number(),profile:z.object({name:z.string(),ecuIdentity:z.string(),
  txId:z.number(),rxId:z.number(),p2Ms:z.number(),p2StarMs:z.number(),addressing:z.string(),
  transport:transport.nullable()}),services:z.array(z.object({name:z.string(),requestHex:z.string(),expectedHex:z.string(),responseFields:z.array(responseField).nullable().optional()}))});
const view=z.object({exists:z.boolean(),token:z.string().nullable(),document:document.nullable(),
  name:z.string().nullable(),saved:z.boolean(),dirty:z.boolean(),projectAssetId:z.string().uuid().nullable(),
  revision:z.number().nullable(),project:projectSchema.nullable()});
type Doc=z.infer<typeof document>;
const draftSchema=z.object({document,tx:z.string().max(16),rx:z.string().max(16)});
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;
const catalogSchema=z.array(z.object({sid:z.string(),name:z.string(),minimumRequestLength:z.number(),risk:z.string()}));
const previewSchema=z.object({requestHex:z.string(),name:z.string(),risk:z.string(),expected:z.string(),
  nrc:z.string().nullable(),executable:z.boolean()});
const serviceGroups:Record<string,string>={
  '10':'会话与控制','11':'会话与控制','28':'会话与控制','3E':'会话与控制','85':'会话与控制',
  '22':'数据标识','23':'数据标识','24':'数据标识','2E':'数据标识','2C':'数据标识','2A':'数据标识',
  '19':'故障信息','14':'故障信息','31':'例程与输入输出','2F':'例程与输入输出','27':'安全访问'
};
const hex=(n:number)=>'0x'+n.toString(16).toUpperCase();
function parseHex(s:string) {
  if(!/^(0x)?[0-9a-f]+$/i.test(s.trim()))throw new Error('CAN ID 必须是十六进制。');
  const n=parseInt(s.trim().replace(/^0x/i,''),16);
  if(n>0x1fffffff)throw new Error('CAN ID 超出范围。');return n;
}
export function UdsWorkspace({request,projectRequest,project,onDirty,onProject}:{request:Request;
  projectRequest:Request;project:Project|null;onDirty:(v:boolean)=>void;onProject:(p:Project)=>void}) {
  const [token,setToken]=useState<string|null>(null),[doc,setDoc]=useState<Doc|null>(null);
  const [name,setName]=useState(''),[dirty,setDirty]=useState(false),[busy,setBusy]=useState(false);
  const [error,setError]=useState(''),[notice,setNotice]=useState(''),[discard,setDiscard]=useState(false);
  const [tx,setTx]=useState(''),[rx,setRx]=useState('');
  const [assetId,setAssetId]=useState<string|null>(null),[revision,setRevision]=useState<number|null>(null);
  const [adoptName,setAdoptName]=useState(''),[saved,setSaved]=useState(false);
  const [catalog,setCatalog]=useState<z.infer<typeof catalogSchema>>([]);
  const [search,setSearch]=useState(''),[selected,setSelected]=useState(0);
  const [preview,setPreview]=useState<z.infer<typeof previewSchema>|null>(null);
  useViewDraft(request,'uds',token,dirty,{document:doc,tx,rx},setError,setNotice);
  function adopt(value:unknown) {
    const v=view.parse(value);setToken(v.token);setDoc(v.document);setName(v.name??'新序列');
    setTx(v.document?hex(v.document.profile.txId):'');setRx(v.document?hex(v.document.profile.rxId):'');
    setDirty(v.dirty);onDirty(v.dirty);setAssetId(v.projectAssetId);setRevision(v.revision);setSaved(v.saved);
    if(v.project)onProject(v.project);
  }
  useEffect(()=>{
    let live=true;
    void request('uds.describe').then(async v=>{
      if(!live)return;const current=view.parse(v);adopt(current);
      if(current.token) {
        const cached=await readViewDraft(request,'uds',current.token);
        if(live&&cached){const d=draftSchema.parse(cached);setDoc(d.document);setTx(d.tx);setRx(d.rx);setDirty(true);onDirty(true);setNotice('已恢复临时草稿，请核对输入。');}
      }
    }).catch(e=>{if(live)setError(String(e));});
    void request('uds.catalog').then(v=>{if(live)setCatalog(catalogSchema.parse(v));})
      .catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;};
  },[request]);
  async function action(operation:string,payload?:unknown,mutate=false) {
    setBusy(true);setError('');setNotice('');
    try {adopt(await request(operation,payload,mutate));return true;}
    catch(e){setError(String(e));return false;}finally{setBusy(false);}
  }
  async function projectAction(operation:string,payload:unknown,mutate=false) {
    setBusy(true);setError('');setNotice('');
    try {adopt(await projectRequest(operation,payload,mutate));return true;}
    catch(e){setError(String(e));return false;}finally{setBusy(false);}
  }
  function mark() {
    setPreview(null);
    if(dirty||!token)return;
    setDirty(true);onDirty(true);
    void request('uds.dirty',{token}).catch(e=>setError(String(e)));
  }
  function profile<K extends keyof Doc['profile']>(key:K,value:Doc['profile'][K]) {
    setDoc(old=>old?{...old,profile:{...old.profile,[key]:value}}:old);mark();
  }
  function service(index:number,key:'name'|'requestHex'|'expectedHex',value:string) {
    setDoc(old=>old?{...old,services:old.services.map((s,i)=>i===index?{...s,[key]:value}:s)}:old);mark();
  }
  function fields(index:number,update:(v:z.infer<typeof responseField>[])=>z.infer<typeof responseField>[]) {
    setDoc(old=>old?{...old,services:old.services.map((s,i)=>i===index?
      {...s,responseFields:update(s.responseFields??[])}:s)}:old);mark();
  }
  async function inspect() {
    if(!doc?.services[selected])return;
    setError('');setPreview(null);
    try {setPreview(previewSchema.parse(await request('uds.preview',{service:doc.services[selected]})));}
    catch(e){setError(String(e));}
  }
  function move(delta:number) {
    if(!doc)return;
    const next=selected+delta;
    if(next<0||next>=doc.services.length)return;
    const services=[...doc.services];
    [services[selected],services[next]]=[services[next]!,services[selected]!];
    setDoc({...doc,services});setSelected(next);mark();
  }
  function append(name:string) {
    if(!doc||doc.services.length>=200)return;
    // Selecting a service supplies its SID only. Remaining bytes are explicit.
    const sid=catalog.find(s=>s.name===name)?.sid;
    setDoc({...doc,services:[...doc.services,{name:name+' '+(doc.services.length+1),
      requestHex:sid??'',expectedHex:''}]});
    setSelected(doc.services.length);mark();
  }
  async function save(asNew:boolean) {
    if(!doc||!token)return;
    try {
      const updated={...doc,profile:{...doc.profile,txId:parseHex(tx),rxId:parseHex(rx)}};
      if(await action('uds.save',{token,document:updated,saveAs:asNew},true))setNotice('UDS 序列已保存并回读。');
    } catch(e){setError(String(e));}
  }
  const matches=catalog.filter(s=>s.sid!=='27'&&(s.name+' '+s.sid+' '+(serviceGroups[s.sid]??'其他服务')).toLowerCase().includes(search.toLowerCase()));
  return <section className="wave-view"><h2>UDS · 诊断工作区</h2>
    <p>目录、请求预览和序列编辑使用 C# 诊断定义。预览不会发送请求。安全访问材料仅由原生工具处理。</p>
    <div className="wave-controls">
      <button disabled={busy||dirty} onClick={()=>void action('uds.new')}>新建 UDS 序列</button>
      <button disabled={busy||dirty} onClick={()=>void action('uds.open')}>打开 UDS 序列</button>
    </div>
    {project&&<div className="wave-controls">
      <label>工程诊断资源<select aria-label="工程诊断资源" disabled={busy||dirty} value={assetId??''}
        onChange={e=>{if(e.target.value)void projectAction('workspace.udsOpen',{assetId:e.target.value});}}>
        <option value="">选择已采用的诊断资源</option>
        {project.resources.filter(r=>r.kind==='uds').map(r=><option key={r.assetId} value={r.assetId}>{r.name} · r{r.revision}</option>)}
      </select></label>
      {assetId&&<span>工程内资源 · r{revision}</span>}
      {doc&&<><label>独立副本名称<input value={adoptName} onChange={e=>setAdoptName(e.target.value)}/></label>
        <button disabled={busy||dirty||!saved||!adoptName.trim()}
          onClick={()=>void projectAction('workspace.udsAdopt',{token,name:adoptName},true)
            .then(ok=>{if(ok){setAdoptName('');setNotice('已选用为独立工程资源。');}})}>选用到工程</button></>}
    </div>}
    {error&&<p className="error" role="alert">{error}</p>}{notice&&<p role="status">{notice}</p>}
    {doc&&<><h3>{name} {assetId?'· 工程资源':''} {dirty?'· 未保存':''}</h3>
      <details><summary>服务目录</summary><label>搜索服务<input value={search} onChange={e=>setSearch(e.target.value)}/></label>
        <div className="palette-list">{matches.map(s=><button key={s.sid} disabled={busy||doc.services.length>=200}
          onClick={()=>append(s.name)}>{serviceGroups[s.sid]??'其他服务'} · {s.sid} {s.name}</button>)}</div>
      </details>
      <div className="wave-controls">
        <label>配置名称<input value={doc.profile.name} onChange={e=>profile('name',e.target.value)}/></label>
        <label>ECU 标识<input value={doc.profile.ecuIdentity} onChange={e=>profile('ecuIdentity',e.target.value)}/></label>
        <label>请求 CAN ID<input value={tx} onChange={e=>{setTx(e.target.value);mark();}}/></label>
        <label>响应 CAN ID<input value={rx} onChange={e=>{setRx(e.target.value);mark();}}/></label>
        <label>P2 (ms)<input type="number" value={doc.profile.p2Ms} onChange={e=>profile('p2Ms',Number(e.target.value))}/></label>
        <label>P2* (ms)<input type="number" value={doc.profile.p2StarMs} onChange={e=>profile('p2StarMs',Number(e.target.value))}/></label>
        <p>寻址 · {doc.profile.addressing} · {doc.profile.transport?'保留文件中的 ISO-TP 参数':'默认 ISO-TP 参数'}</p>
      </div>
      <h3>请求序列</h3>
      {doc.services.map((s,i)=><div className="wave-controls" key={i}>
        <label><input type="radio" name="uds-selected" checked={selected===i}
          onChange={()=>{setSelected(i);setPreview(null);}}/>序列 {i+1}</label>
        <label>名称 {i+1}<input value={s.name} onChange={e=>service(i,'name',e.target.value)}/></label>
        <label>请求 HEX<input value={s.requestHex} onChange={e=>service(i,'requestHex',e.target.value)}/></label>
        <label>期望 HEX<input value={s.expectedHex} onChange={e=>service(i,'expectedHex',e.target.value)}/></label>
        <details><summary>声明响应字段</summary>
          {(s.responseFields??[]).map((f,j)=><div className="wave-controls" key={f.id}>
            <label>字段名<input value={f.name} onChange={e=>fields(i,fs=>fs.map((v,k)=>k===j?{...v,name:e.target.value}:v))}/></label>
            <label>类型<select aria-label="类型" value={f.kind} onChange={e=>fields(i,fs=>fs.map((v,k)=>k===j?
              {...v,kind:e.target.value as typeof v.kind,byteOrder:e.target.value==='UInt'||e.target.value==='Int'?v.byteOrder:'BigEndian'}:v))}>
              {['Bytes','Ascii','Utf8','UInt','Int'].map(k=><option key={k}>{k}</option>)}</select></label>
            <label>响应字节起点（含 SID）<input type="number" min="0" max="4094" value={f.offset}
              onChange={e=>fields(i,fs=>fs.map((v,k)=>k===j?{...v,offset:Number(e.target.value)}:v))}/></label>
            <label>长度<input type="number" min="1" max="4095" value={f.length}
              onChange={e=>fields(i,fs=>fs.map((v,k)=>k===j?{...v,length:Number(e.target.value)}:v))}/></label>
            <label>字节序<select disabled={f.kind!=='UInt'&&f.kind!=='Int'} value={f.byteOrder}
              onChange={e=>fields(i,fs=>fs.map((v,k)=>k===j?{...v,byteOrder:e.target.value as typeof v.byteOrder}:v))}>
              <option>BigEndian</option><option>LittleEndian</option></select></label>
            <label>单位<input value={f.unit} onChange={e=>fields(i,fs=>fs.map((v,k)=>k===j?{...v,unit:e.target.value}:v))}/></label>
            <button onClick={()=>fields(i,fs=>fs.filter((_,k)=>k!==j))}>删除字段</button>
          </div>)}
          <button disabled={(s.responseFields?.length??0)>=64} onClick={()=>fields(i,fs=>[...fs,
            {id:crypto.randomUUID(),name:'字段 '+(fs.length+1),kind:'Bytes',offset:0,length:1,byteOrder:'BigEndian',unit:''}])}>添加响应字段</button>
          <p>字节起点以完整响应 PDU 的第一个字节为 0。文本按原始编码保留空格与大小写。</p>
        </details>
        <button disabled={doc.services.length<2} onClick={()=>{setDoc({...doc,services:doc.services.filter((_,j)=>i!==j)});
          setSelected(Math.max(0,Math.min(selected>i?selected-1:selected,doc.services.length-2)));mark();}}>删除请求</button>
      </div>)}
      <div className="wave-controls"><button disabled={doc.services.length>=200} onClick={()=>{
        setDoc({...doc,services:[...doc.services,{name:'新请求 '+(doc.services.length+1),requestHex:'',expectedHex:''}]});
        setSelected(doc.services.length);mark();
      }}>添加请求</button>
      <button disabled={selected===0} onClick={()=>move(-1)}>上移</button>
      <button disabled={selected>=doc.services.length-1} onClick={()=>move(1)}>下移</button>
      <button disabled={!doc.services[selected]||doc.services.length>=200} onClick={()=>{
        const item=doc.services[selected];if(!item)return;
        const services=[...doc.services];services.splice(selected+1,0,{...item,name:item.name+' 副本'});
        setDoc({...doc,services});setSelected(selected+1);mark();
      }}>复制请求</button>
      <button onClick={()=>void inspect()}>预览选中请求</button>
        <button disabled={busy||!dirty} onClick={()=>void save(false)}>保存序列</button>
        <button disabled={busy} onClick={()=>void save(true)}>另存为</button>
        {dirty&&<button onClick={()=>setDiscard(true)}>放弃修改</button>}
      </div>
      {preview&&<section aria-label="请求预览"><h3>请求预览</h3><p>{preview.name} · {preview.requestHex}</p>
        <p>风险 {preview.risk} · 预期 {preview.expected==='Negative'?'否定 NRC '+preview.nrc:'肯定响应'}
          {' · '}{preview.executable?'编码有效，尚未发送':'需使用 FLASH 工具'}</p></section>}
      {discard&&<div role="dialog" aria-label="放弃 UDS 修改"><p>放弃当前修改？</p>
        <button onClick={()=>void clearViewDraft(request,'uds',token!).then(()=>action('uds.discard',{token})).then(ok=>{if(ok)setDiscard(false);}).catch(e=>setError(String(e)))}>确认放弃</button>
        <button onClick={()=>setDiscard(false)}>取消</button></div>}
    </>}
  </section>;
}
