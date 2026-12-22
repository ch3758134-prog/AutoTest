import { useEffect, useState } from 'react';
import { z } from 'zod';

const viewSchema=z.object({
  name:z.string(),revision:z.number().int(),kind:z.string(),signal:z.string(),unit:z.string(),
  canId:z.string(),source:z.string(),total:z.number().int(),start:z.number(),end:z.number(),
  quality:z.object({canJudge:z.boolean(),code:z.string(),reason:z.string()}),
  points:z.array(z.object({seconds:z.number(),value:z.number()})),
  suggestion:z.object({startSeconds:z.number().nullable(),endSeconds:z.number().nullable(),reason:z.string(),reliable:z.boolean()})
});
type View=z.infer<typeof viewSchema>;
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;

export function WaveEvidence({assetId,request}:{assetId:string;request:Request}) {
  const [view,setView]=useState<View|null>(null);
  const [start,setStart]=useState('0'),[end,setEnd]=useState('0');
  const [name,setName]=useState(''),[error,setError]=useState(''),[message,setMessage]=useState('');
  const [loading,setLoading]=useState(false);
  useEffect(()=>{
    let active=true;
    void request('wave.read').then(v=>{
      if(!active)return;
      const data=viewSchema.parse(v);setView(data);setStart(String(data.start));setEnd(String(data.end));
    }).catch(e=>{if(active)setError(String(e));});
    return ()=>{active=false;};
  },[assetId,request]);
  const range=()=> {
    const a=Number(start),b=Number(end);
    if(!start.trim()||!end.trim()||!Number.isFinite(a)||!Number.isFinite(b)||b<=a)
      throw new Error('A/B 时间范围无效。');
    return {start:a,end:b};
  };
  async function zoom() {
    setError('');setLoading(true);
    try {setView(viewSchema.parse(await request('wave.read',{...range(),points:1200})));}
    catch(e){setError(String(e));} finally {setLoading(false);}
  }
  async function promote() {
    setError('');setMessage('');setLoading(true);
    try {
      if(!name.trim())throw new Error('请输入标准名称。');
      await request('wave.promote',{name:name.trim(),...range()},true);
      setMessage('标准已保存。原始采集证据保持不变。');setName('');
    } catch(e){setError(String(e));} finally {setLoading(false);}
  }
  const points=view?.points??[];
  const low=points.reduce((v,p)=>Math.min(v,p.value),Infinity);
  const high=points.reduce((v,p)=>Math.max(v,p.value),-Infinity);
  const first=points[0]?.seconds??0,last=points[points.length-1]?.seconds??1;
  const line=points.map(p=>`${24+752*(p.seconds-first)/(last-first||1)},${176-152*(p.value-low)/(high-low||1)}`).join(' ');
  return <section className="wave-view">
    <h2>波形证据 · {view?.name??'读取中'}</h2>
    {error&&<p role="alert" className="error">{error}</p>}
    {message&&<p role="status">{message}</p>}
    {view&&<>
      <p>{view.signal} · {view.canId} · {view.unit} · {view.source} · {view.total} 个原始样本</p>
      <p>时间质量 {view.quality.code} · {view.quality.reason}</p>
      <svg viewBox="0 0 800 200" role="img" aria-label="波形曲线" className="wave-chart">
        <path d="M24 16 V176 H776" fill="none" stroke="currentColor"/>
        <polyline points={line} fill="none" stroke="#2875bc" strokeWidth="2"/>
      </svg>
      <div className="wave-controls">
        <label>A 时间 (s)<input type="number" step="any" value={start} onChange={e=>setStart(e.target.value)}/></label>
        <label>B 时间 (s)<input type="number" step="any" value={end} onChange={e=>setEnd(e.target.value)}/></label>
        <button disabled={loading} onClick={()=>void zoom()}>查看区间</button>
        <button disabled={!view.suggestion.reliable} onClick={()=>{
          setStart(String(view.suggestion.startSeconds));setEnd(String(view.suggestion.endSeconds));
        }}>采用建议区间</button>
      </div>
      <p>{view.suggestion.reason}</p>
      {view.kind==='Capture'&&<div className="wave-controls">
        <label>标准名称<input maxLength={128} value={name} onChange={e=>setName(e.target.value)}/></label>
        <button disabled={loading||!view.quality.canJudge||!name.trim()} onClick={()=>void promote()}>保存标准波形</button>
      </div>}
    </>}
  </section>;
}
