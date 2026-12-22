import { useEffect, useState } from 'react';
import { z } from 'zod';
import { standardList } from './WaveStandards';

const viewSchema=z.object({
  name:z.string(),revision:z.number().int(),kind:z.string(),signal:z.string(),unit:z.string(),
  canId:z.string(),source:z.string(),total:z.number().int(),start:z.number(),end:z.number(),
  quality:z.object({canJudge:z.boolean(),code:z.string(),reason:z.string()}),
  points:z.array(z.object({seconds:z.number(),value:z.number()})),
  suggestion:z.object({startSeconds:z.number().nullable(),endSeconds:z.number().nullable(),reason:z.string(),reliable:z.boolean()})
});
type View=z.infer<typeof viewSchema>;
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;

export function WaveEvidence({assetId,request,projectRequest}:{assetId:string;request:Request;projectRequest:Request}) {
  const [view,setView]=useState<View|null>(null);
  const [start,setStart]=useState('0'),[end,setEnd]=useState('0');
  const [name,setName]=useState(''),[error,setError]=useState(''),[message,setMessage]=useState('');
  const [loading,setLoading]=useState(false);
  const [standards,setStandards]=useState<z.infer<typeof standardList>>([]);
  const [standard,setStandard]=useState(''),[comparison,setComparison]=useState('');
  const [limits,setLimits]=useState({absoluteTolerance:'0',relativeTolerance:'0',minimumCoverage:'1',
    minimumPassRatio:'1',maximumShiftSeconds:'0',maximumGapFactor:'1.6',
    maximumOutOfToleranceSeconds:'0',minimumCoveredDurationSeconds:'0'});
  useEffect(()=>{
    let active=true;
    void projectRequest('workspace.waveStandards').then(v=>{if(active)setStandards(standardList.parse(v));})
      .catch(e=>{if(active)setError(String(e));});
    return ()=>{active=false;};
  },[projectRequest]);
  async function compare() {
    setError('');setComparison('');setLoading(true);
    try {
      const config=Object.fromEntries(Object.entries(limits).map(([k,v])=>{
        if(!v.trim()||!Number.isFinite(Number(v)))throw new Error('比较参数必须是有限数字。');
        return [k,Number(v)];
      }));
      const r=z.object({name:z.string(),verdict:z.string(),code:z.string(),reason:z.string(),
        coverage:z.number(),passRatio:z.number(),rmse:z.number()})
        .parse(await request('wave.comparePreview',{standardId:standard,config}));
      setComparison(`${r.name} · ${r.verdict} · ${r.code} · 覆盖率 ${r.coverage} · 容差内比例 ${r.passRatio} · RMSE ${r.rmse} · ${r.reason}`);
    } catch(e){setError(String(e));} finally {setLoading(false);}
  }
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
      {view.kind==='Capture'&&<section className="payload-editor"><h3>标准比较 · 离线预览</h3>
        <p>使用完整原始采集与相同 DBC 信号比较。预览不会写入测试判定或修改证据。</p>
        <label>标准<select value={standard} onChange={e=>{setStandard(e.target.value);setComparison('');}}>
          <option value="">选择标准</option>{standards.filter(g=>g.channels.some(c=>c.signal===view.signal&&c.canId===view.canId))
            .map(g=><option key={g.standardId} value={g.standardId}>{g.name}</option>)}
        </select></label>
        <div className="wave-controls">{Object.entries(limits).map(([key,value])=><label key={key}>{({
          absoluteTolerance:'绝对容差',relativeTolerance:'相对容差',minimumCoverage:'最小覆盖率',
          minimumPassRatio:'最小容差内比例',maximumShiftSeconds:'最大偏移 (s)',maximumGapFactor:'最大间隔倍数',
          maximumOutOfToleranceSeconds:'最大超差时间 (s)',minimumCoveredDurationSeconds:'最小覆盖时间 (s)'
        } as Record<string,string>)[key]}<input type="number" step="any" value={value}
          onChange={e=>setLimits(old=>({...old,[key]:e.target.value}))}/></label>)}</div>
        <button disabled={loading||!standard} onClick={()=>void compare()}>比较预览</button>
        {comparison&&<p role="status">{comparison}</p>}
      </section>}
    </>}
  </section>;
}
