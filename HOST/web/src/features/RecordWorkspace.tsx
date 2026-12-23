import { useEffect, useState } from 'react';
import { z } from 'zod';

const sourceSchema=z.object({id:z.string().uuid(),label:z.string(),kind:z.enum(['runs','production'])});
const rowSchema=z.object({id:z.string().uuid(),dut:z.string(),mode:z.string(),started:z.string(),
  state:z.string(),verdict:z.string(),count:z.number(),reason:z.string().nullable()});
const detailSchema=z.object({id:z.string(),snapshotSha:z.string().nullable(),truncated:z.boolean(),
  snapshot:z.unknown().nullable(),currentDefinitions:z.array(z.object({assetId:z.string(),name:z.string(),kind:z.string(),historicalRevision:z.number(),currentRevision:z.number()})),
  artifacts:z.array(z.object({id:z.string().uuid(),kind:z.string(),sha256:z.string(),byteLength:z.number(),previewable:z.boolean()})),
  steps:z.array(z.object({id:z.string(),state:z.string(),time:z.string().nullable(),
    quality:z.string(),phase:z.string().nullable(),path:z.string().nullable(),
    signal:z.string().nullable(),failure:z.string().nullable()}))});
type Source=z.infer<typeof sourceSchema>;
type Row=z.infer<typeof rowSchema>;
type Detail=z.infer<typeof detailSchema>;
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;

export function RecordWorkspace({request}:{request:Request}) {
  const [sources,setSources]=useState<Source[]>([]),[source,setSource]=useState('');
  const [rows,setRows]=useState<Row[]>([]),[detail,setDetail]=useState<Detail|null>(null);
  const [preview,setPreview]=useState<unknown>(null);
  const [selected,setSelected]=useState(''),[dut,setDut]=useState(''),[mode,setMode]=useState('All');
  const [error,setError]=useState(''),[notice,setNotice]=useState(''),[busy,setBusy]=useState(false);
  useEffect(()=>{
    let live=true;
    void request('records.sources').then(v=>{if(live)setSources(z.array(sourceSchema).parse(v));})
      .catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;};
  },[request]);
  async function query(id=source) {
    if(!id)return;
    setBusy(true);setError('');setDetail(null);setSelected('');
    try {setRows(z.array(rowSchema).parse(await request('records.query',{source:id,dut:dut||null,mode})));}
    catch(e){setRows([]);setError(String(e));}finally{setBusy(false);}
  }
  async function openSource(kind:'Database'|'Archive') {
    setBusy(true);setError('');setNotice('');
    try {
      const s=sourceSchema.parse(await request('records.open'+kind,undefined,true));
      setSources(old=>[...old,s]);setSource(s.id);setRows([]);setDetail(null);setSelected('');
      const list=z.array(rowSchema).parse(await request('records.query',{source:s.id,dut:null,mode:'All'}));
      setDut('');setMode('All');setRows(list);
    } catch(e){setError(String(e));}finally{setBusy(false);}
  }
  async function select(row:Row) {
    setBusy(true);setError('');setSelected(row.id);setDetail(null);setPreview(null);
    try {setDetail(detailSchema.parse(await request('records.detail',{source,id:row.id})));}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  async function exportReport(html:boolean) {
    setBusy(true);setError('');setNotice('');
    try {await request('records.export',{source,id:selected,html},true);setNotice('报告已导出，原始记录保持不变。');}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  async function openArtifact(id:string) {
    setBusy(true);setError('');setPreview(null);
    try {setPreview(await request('records.artifact',{source,id:selected,artifactId:id}));}
    catch(e){setError(String(e));}finally{setBusy(false);}
  }
  const current=sources.find(s=>s.id===source);
  return <section className="wave-view">
    <h2>检测记录 · 只读</h2>
    <div className="wave-controls">
      <button disabled={busy} onClick={()=>void openSource('Database')}>选择记录库</button>
      <button disabled={busy} onClick={()=>void openSource('Archive')}>选择生产档案目录</button>
      <label>记录来源<select value={source} disabled={busy} onChange={e=>{
        setSource(e.target.value);setRows([]);setDetail(null);setSelected('');
      }}><option value="">请选择来源</option>{sources.map(s=><option key={s.id} value={s.id}>{s.label} · {s.kind}</option>)}</select></label>
      <label>设备编号<input value={dut} maxLength={256} onChange={e=>setDut(e.target.value)}/></label>
      <label>类型<select value={mode} onChange={e=>setMode(e.target.value)}>
        {['All','Production','Development','Diagnostic'].map(m=><option key={m}>{m}</option>)}</select></label>
      <button disabled={busy||!source} onClick={()=>void query()}>查询记录</button>
    </div>
    {error&&<p className="error" role="alert">{error}</p>}{notice&&<p role="status">{notice}</p>}
    {!source&&<p>选择已有记录来源。此页面不会创建或升级记录库。</p>}
    <table><thead><tr><th>设备</th><th>开始时间</th><th>类型</th><th>状态</th><th>结论</th><th>步骤</th></tr></thead>
      <tbody>{rows.map(r=><tr key={r.id}><td><button disabled={busy} onClick={()=>void select(r)}>{r.dut}</button></td>
        <td>{r.started}</td><td>{r.mode}</td><td>{r.state}</td><td>{r.verdict}</td><td>{r.count}</td></tr>)}</tbody></table>
    {detail&&<><h3>记录详情 · {detail.id}</h3>
      {detail.snapshotSha&&<p>冻结快照 SHA-256 · {detail.snapshotSha}</p>}
      {detail.snapshot!=null&&<details><summary>查看当次冻结定义</summary><pre>{JSON.stringify(detail.snapshot,null,2)}</pre></details>}
      {detail.currentDefinitions.length>0&&<details><summary>当前工程定义对照</summary>
        {detail.currentDefinitions.map(d=><p key={d.assetId}>{d.name} · 当次 r{d.historicalRevision} / 当前 r{d.currentRevision}</p>)}
      </details>}
      {detail.artifacts.length>0&&<section><h4>当次原始附件</h4>{detail.artifacts.map(a=><p key={a.id}>
        {a.kind} · {a.sha256.slice(0,12)} · {a.byteLength} B <button disabled={busy||!a.previewable} onClick={()=>void openArtifact(a.id)}>只读查看</button></p>)}</section>}
      {preview!=null&&<section><h4>已校验的历史附件</h4><pre>{JSON.stringify(preview,null,2)}</pre></section>}
      {detail.truncated&&<p>仅显示前 1000 个步骤，完整内容可导出。</p>}
      {current?.kind==='runs'&&<><button disabled={busy} onClick={()=>void exportReport(true)}>导出 HTML</button>
        <button disabled={busy} onClick={()=>void exportReport(false)}>导出 JSON</button></>}
      <table><thead><tr><th>步骤 / 用例</th><th>阶段</th><th>状态</th><th>时间</th><th>质量</th><th>信号 / 原因</th></tr></thead>
        <tbody>{detail.steps.map((s,i)=><tr key={s.id+':'+i}><td>{s.path||s.id}</td><td>{s.phase}</td>
          <td>{s.state}</td><td>{s.time}</td><td>{s.quality}</td><td>{s.signal||s.failure}</td></tr>)}</tbody></table>
    </>}
  </section>;
}
