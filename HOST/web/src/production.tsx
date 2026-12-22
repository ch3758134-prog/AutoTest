import { StrictMode, useCallback, useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { z } from 'zod';
import { Bridge } from './core/bridge';
import { RecordWorkspace } from './features/RecordWorkspace';
import './theme.css';

const snapshotSchema=z.object({
  headline:z.string(),guidance:z.string(),stage:z.string(),barcode:z.string(),device:z.string(),
  scanner:z.string(),result:z.string(),fixture:z.string(),flash:z.string(),test:z.string(),
  record:z.string(),currentCase:z.string(),currentStep:z.string(),actual:z.string(),expected:z.string(),
  failure:z.string(),running:z.boolean(),
  cases:z.array(z.object({index:z.string(),name:z.string(),state:z.string()})),
  timeline:z.array(z.object({caseIndex:z.string(),time:z.string(),name:z.string(),state:z.string(),isCase:z.boolean()}))
});
type Snapshot=z.infer<typeof snapshotSchema>;

function Production() {
  const [bridge,setBridge]=useState<Bridge|null>(null);
  const [snapshot,setSnapshot]=useState<Snapshot|null>(null);
  const [error,setError]=useState('');
  const [page,setPage]=useState<'station'|'records'>('station');
  useEffect(()=>{
    let live=true, timer:ReturnType<typeof setTimeout>|undefined;
    let b:Bridge;
    try {b=new Bridge();} catch(e){setError(String(e));return;}
    async function poll() {
      try {
        const s=snapshotSchema.parse(await b.request('production.describe'));
        if(live){setSnapshot(s);setError('');}
      } catch(e){if(live)setError(String(e));}
      if(live)timer=setTimeout(()=>void poll(),750);
    }
    void b.hello('production').then(()=>{if(live){setBridge(b);void poll();}})
      .catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;if(timer)clearTimeout(timer);b.dispose();};
  },[]);
  const request=useCallback(async(name:string,payload?:unknown,mutate?:boolean)=>{
    if(!bridge)throw new Error('生产宿主尚未连接。');
    return await bridge.request(name,payload,undefined,undefined,mutate?crypto.randomUUID():undefined);
  },[bridge]);
  return <main className="production-workspace">
    <header className="production-nav"><strong>AutoTest · 生产检测</strong>
      <button aria-pressed={page==='station'} onClick={()=>setPage('station')}>工位状态</button>
      <button disabled={!bridge} aria-pressed={page==='records'} onClick={()=>setPage('records')}>检测记录</button>
    </header>
    {error&&<p className="error" role="alert">工位状态读取失败：{error}</p>}
    {page==='records'&&bridge?<RecordWorkspace request={request}/>:snapshot?
      <div className="production-body">
        <section className="production-summary" aria-label="当前工位">
          <small>{snapshot.stage} · {snapshot.running?'检测进行中':'工位待命'}</small>
          <h1>{snapshot.headline}</h1><p>{snapshot.guidance}</p>
          <dl><dt>当前扫码</dt><dd>{snapshot.barcode||'—'}</dd><dt>检测结果</dt><dd>{snapshot.result}</dd></dl>
        </section>
        <section><h2>工位状态</h2><div className="production-status">
          {([['主控',snapshot.device],['扫码',snapshot.scanner],['夹具 / IGN',snapshot.fixture],
            ['FLASH',snapshot.flash],['TEST',snapshot.test],['记录',snapshot.record]] as const)
            .map(([label,value])=><div key={label}><small>{label}</small><p>{value||'—'}</p></div>)}
        </div></section>
        <section><h2>当前步骤</h2><dl>
          <dt>用例</dt><dd>{snapshot.currentCase||'—'}</dd><dt>步骤</dt><dd>{snapshot.currentStep||'—'}</dd>
          <dt>实测</dt><dd>{snapshot.actual||'—'}</dd><dt>期望</dt><dd>{snapshot.expected||'—'}</dd>
          {snapshot.failure&&<><dt>异常</dt><dd>{snapshot.failure}</dd></>}
        </dl></section>
        <section><h2>检测用例</h2>{snapshot.cases.length?
          <table><thead><tr><th>序号</th><th>用例</th><th>状态</th></tr></thead>
            <tbody>{snapshot.cases.map(c=><tr key={c.index}><td>{c.index}</td><td>{c.name}</td><td>{c.state}</td></tr>)}</tbody>
          </table>:<p>等待识别并加载检测工程。</p>}</section>
        <section><h2>执行记录</h2>{snapshot.timeline.length?
          <table><thead><tr><th>时间</th><th>用例</th><th>步骤</th><th>状态</th></tr></thead>
            <tbody>{snapshot.timeline.map((r,i)=><tr key={i}><td>{r.time}</td><td>{r.caseIndex}</td>
              <td>{r.isCase?'用例 · ':''}{r.name}</td><td>{r.state}</td></tr>)}</tbody></table>
          :<p>尚无执行步骤记录。</p>}</section>
      </div>:!error&&<p role="status">正在连接生产宿主…</p>}
  </main>;
}
createRoot(document.getElementById('root')!).render(<StrictMode><Production/></StrictMode>);
