import { useEffect, useState } from 'react';
import { z } from 'zod';

const options=z.object({total:z.number(),items:z.array(z.object({choiceId:z.string(),label:z.string()}))});
const state=z.object({state:z.enum(['idle','capturing','stopped']),durationMs:z.number().optional(),
  limitReached:z.boolean().optional(),channels:z.array(z.object({name:z.string(),samples:z.number(),overflow:z.boolean().optional(),gap:z.boolean().optional(),ended:z.boolean().optional(),error:z.string().nullable().optional()})),
  evidence:z.array(z.string()).optional(),errors:z.array(z.string())});
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;

export function WaveCapture({request,onProject}:{request:Request;onProject:()=>Promise<void>}) {
  const [status,setStatus]=useState<z.infer<typeof state>|null>(null),[query,setQuery]=useState('');
  const [choices,setChoices]=useState<z.infer<typeof options>|null>(null),[offset,setOffset]=useState(0);
  const [selected,setSelected]=useState<Record<string,string>>({}),[duration,setDuration]=useState(''),[budget,setBudget]=useState('');
  const [busy,setBusy]=useState(false),[error,setError]=useState('');
  useEffect(()=>{let live=true;const read=()=>void request('workspace.waveCaptureState').then(v=>{if(live)setStatus(state.parse(v));})
    .catch(e=>{if(live)setError(String(e));});read();const timer=setInterval(read,1500);
    return ()=>{live=false;clearInterval(timer);};},[request]);
  useEffect(()=>{let live=true;void request('workspace.waveCaptureSignals',{query,offset})
    .then(v=>{if(live)setChoices(options.parse(v));}).catch(e=>{if(live)setError(String(e));});return ()=>{live=false;};},[request,query,offset]);
  async function act(name:string,payload?:unknown) {setBusy(true);setError('');try {
    setStatus(state.parse(await request('workspace.waveCapture'+name,payload,true)));
    if(name==='Save'){await onProject();setSelected({});}
  }catch(e){setError(String(e));}finally{setBusy(false);}}
  const ids=Object.keys(selected),ms=Number(duration),max=Number(budget);
  const valid=ids.length>0&&ids.length<=12&&duration!==''&&budget!==''&&Number.isInteger(ms)&&ms>=1000&&ms<=3600000&&Number.isInteger(max)&&max>=2&&max<=200000;
  return <section className="wave-view"><h2>波形采集</h2><p>采集使用当前连接的真实 CAN/DBC 信号。明确开始后，切换页面不会停止采集。采集上限和每路样本预算由工程师填写。</p>
    {error&&<p className="error" role="alert">{error}</p>}
    <p role="status">{status?.state==='capturing'?'采集中':status?.state==='stopped'?'已结束，等待保存':'未开始'}{status?.limitReached?' · 已到采集时间上限':''}</p>
    {status?.errors.map((e,i)=><p className="error" key={i}>{e}</p>)}
    {status?.state==='capturing'?<><ul>{status.channels.map(c=><li key={c.name}>{c.name} · {c.samples} 样本{c.overflow?' · 样本预算已满':''}{c.gap?' · 存在断采':''}{c.error?' · '+c.error:''}</li>)}</ul>
      <button disabled={busy} onClick={()=>void act('Stop')}>结束采集</button></>:status?.state==='stopped'?<>
      <p>已保存原始证据 {status.evidence?.length??0} 路。</p>
      <button disabled={busy||!status.evidence?.length} onClick={()=>void act('Save')}>登记到工程</button>
      <button disabled={busy} onClick={()=>void act('Dismiss')}>保留原件并关闭此次采集</button></>:<>
      <div className="wave-controls"><label>搜索 DBC 信号<input value={query} onChange={e=>{setQuery(e.target.value);setOffset(0);}}/></label>
        <label>持续时间上限 ms<input type="number" min="1000" max="3600000" value={duration} onChange={e=>setDuration(e.target.value)}/></label>
        <label>每路样本上限<input type="number" min="2" max="200000" value={budget} onChange={e=>setBudget(e.target.value)}/></label></div>
      <p>已选 {ids.length} / 12 路</p><div className="palette-list">{choices?.items.map(c=><label key={c.choiceId}>
        <input type="checkbox" checked={!!selected[c.choiceId]} disabled={!selected[c.choiceId]&&ids.length>=12} onChange={e=>setSelected(old=>{
          const next={...old};if(e.target.checked)next[c.choiceId]=c.label;else delete next[c.choiceId];return next;})}/>{c.label}</label>)}</div>
      <p>{Object.entries(selected).map(([id,label])=><button key={id} onClick={()=>setSelected(old=>{const next={...old};delete next[id];return next;})}>移除 {label}</button>)}</p>
      <button disabled={offset===0} onClick={()=>setOffset(Math.max(0,offset-100))}>上一页</button>
      <button disabled={!choices||offset+100>=choices.total} onClick={()=>setOffset(offset+100)}>下一页</button>
      <button disabled={busy||!valid} onClick={()=>void act('Start',{choiceIds:ids,durationMs:ms,maxSamples:max})}>开始采集</button>
    </>}
  </section>;
}
