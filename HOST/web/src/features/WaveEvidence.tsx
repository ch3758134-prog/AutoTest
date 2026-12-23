import { useEffect, useMemo, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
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

type Range={start:number;end:number};

function WaveRangeChart({points,range,onCommit}:{points:View['points'];range:Range|null;onCommit:(range:Range)=>void}) {
  const drag=useRef<{handle:'start'|'end';range:Range;pointer:number}|null>(null);
  const [preview,setPreview]=useState<Range|null>(null);
  const first=points[0]?.seconds??0,last=points[points.length-1]?.seconds??1;
  const x=(seconds:number)=>24+752*(seconds-first)/(last-first||1);
  const line=useMemo(()=>{
    const low=points.reduce((v,p)=>Math.min(v,p.value),Infinity);
    const high=points.reduce((v,p)=>Math.max(v,p.value),-Infinity);
    return points.map(p=>`${24+752*(p.seconds-first)/(last-first||1)},${176-152*(p.value-low)/(high-low||1)}`).join(' ');
  },[points,first,last]);
  const shown=preview??range;
  const clamp=(n:number)=>Math.min(last,Math.max(first,n));
  function update(base:Range,handle:'start'|'end',value:number):Range {
    const gap=Math.max((last-first)/10000,Number.EPSILON);
    return handle==='start'?{start:Math.min(clamp(value),base.end-gap),end:base.end}:
      {start:base.start,end:Math.max(clamp(value),base.start+gap)};
  }
  function down(e:PointerEvent<SVGRectElement>,handle:'start'|'end') {
    if(!shown||last<=first)return;
    e.preventDefault();e.stopPropagation();
    drag.current={handle,range:shown,pointer:e.pointerId};
    e.currentTarget.setPointerCapture(e.pointerId);
    setPreview(shown);
  }
  function move(e:PointerEvent<SVGRectElement>) {
    const d=drag.current;
    if(!d||d.pointer!==e.pointerId)return;
    const box=e.currentTarget.ownerSVGElement?.getBoundingClientRect();
    if(!box||!box.width)return;
    const value=first+((e.clientX-box.left)/box.width*800-24)/752*(last-first);
    d.range=update(d.range,d.handle,value);setPreview(d.range);
  }
  function finish(e:PointerEvent<SVGRectElement>,commit:boolean) {
    const d=drag.current;
    if(!d||d.pointer!==e.pointerId)return;
    drag.current=null;setPreview(null);
    if(e.currentTarget.hasPointerCapture(e.pointerId))e.currentTarget.releasePointerCapture(e.pointerId);
    if(commit)onCommit(d.range);
  }
  function key(e:KeyboardEvent<SVGRectElement>,handle:'start'|'end') {
    if(!shown||!['ArrowLeft','ArrowRight','Home','End'].includes(e.key))return;
    e.preventDefault();
    const value=e.key==='Home'?first:e.key==='End'?last:
      shown[handle]+(e.key==='ArrowLeft'?-1:1)*(last-first)/100;
    onCommit(update(shown,handle,value));
  }
  return <svg viewBox="0 0 800 200" preserveAspectRatio="none" role="group" aria-label="波形区间" className="wave-chart">
    <g role="img" aria-label="波形曲线">
      <path d="M24 16 V176 H776" fill="none" stroke="currentColor"/>
      <polyline points={line} fill="none" stroke="#2875bc" strokeWidth="2"/>
    </g>
    {shown&&last>first&&(['start','end'] as const).map(handle=><rect key={handle}
      x={x(clamp(shown[handle]))-4} y="10" width="8" height="170" rx="2"
      fill={handle==='start'?'#bd6720':'#7257aa'}
      style={{cursor:'ew-resize',touchAction:'none'}}
      role="slider" tabIndex={0} aria-label={handle==='start'?'拖动 A 时间':'拖动 B 时间'}
      aria-valuemin={first} aria-valuemax={last} aria-valuenow={shown[handle]}
      onPointerDown={e=>down(e,handle)} onPointerMove={move}
      onPointerUp={e=>finish(e,true)} onPointerCancel={e=>finish(e,false)}
      onLostPointerCapture={e=>finish(e,false)} onKeyDown={e=>key(e,handle)}/>)}
  </svg>;
}

export function WaveEvidence({assetId,assets,request,projectRequest}:{assetId:string;assets:{assetId:string;name:string}[];request:Request;projectRequest:Request}) {
  const [view,setView]=useState<View|null>(null);
  const [start,setStart]=useState('0'),[end,setEnd]=useState('0');
  const [name,setName]=useState(''),[error,setError]=useState(''),[message,setMessage]=useState('');
  const [loading,setLoading]=useState(false);
  const [extraAssets,setExtraAssets]=useState<string[]>([]);
  const [standards,setStandards]=useState<z.infer<typeof standardList>>([]);
  const [standard,setStandard]=useState(''),[comparison,setComparison]=useState('');
  const [maxGap,setMaxGap]=useState(''),[interval,setInterval]=useState('');
  const [limits,setLimits]=useState({absoluteTolerance:'',relativeTolerance:'',minimumCoverage:'1',
    fixedTimeOffsetSeconds:'0',maximumSampleGapSeconds:'',minimumCoveredDurationSeconds:'0'});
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
      Object.assign(config,{minimumPassRatio:1,maximumShiftSeconds:0,maximumGapFactor:1.6,
        maximumOutOfToleranceSeconds:0});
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
  async function calculateInterval() {
    setError('');setInterval('');setLoading(true);
    try {
      const bounds=range(), gap=Number(maxGap);
      if(!maxGap.trim()||!Number.isFinite(gap)||gap<=0)throw new Error('请填写最大有效采样间隔。');
      const result=z.object({available:z.boolean(),code:z.string(),reason:z.string(),
        durationSeconds:z.number().nullable(),minimum:z.number().nullable(),maximum:z.number().nullable(),
        peakToPeak:z.number().nullable(),timeWeightedMean:z.number().nullable(),integral:z.number().nullable(),
        unit:z.string()}).parse(await request('wave.interval',{...bounds,maximumGapSeconds:gap}));
      setInterval(result.available?
        `时长 ${result.durationSeconds} s · 最小 ${result.minimum} · 最大 ${result.maximum} · 峰峰值 ${result.peakToPeak} · 时间加权均值 ${result.timeWeightedMean} ${result.unit} · 积分 ${result.integral} ${result.unit}·s`:
        `${result.code} · ${result.reason}`);
    } catch(e){setError(String(e));} finally{setLoading(false);}
  }
  async function zoom(selected?:Range) {
    setError('');setLoading(true);
    try {
      const r=selected??range();
      if(selected){setStart(String(r.start));setEnd(String(r.end));}
      setView(viewSchema.parse(await request('wave.read',{...r,points:1200})));
    }
    catch(e){setError(String(e));} finally {setLoading(false);}
  }
  async function restoreFull() {
    setError('');setLoading(true);
    try {
      const full=viewSchema.parse(await request('wave.read'));
      setView(full);setStart(String(full.start));setEnd(String(full.end));
    } catch(e){setError(String(e));} finally {setLoading(false);}
  }
  async function promote() {
    setError('');setMessage('');setLoading(true);
    try {
      if(!name.trim())throw new Error('请输入标准名称。');
      const selection=extraAssets.length?{assetIds:[assetId,...extraAssets]}:range();
      await request('wave.promote',{name:name.trim(),...selection},true);
      setMessage('标准已保存。原始采集证据保持不变。');setName('');setExtraAssets([]);
    } catch(e){setError(String(e));} finally {setLoading(false);}
  }
  const selectedRange=start.trim()&&end.trim()&&Number.isFinite(Number(start))&&
    Number.isFinite(Number(end))&&Number(end)>Number(start)?{start:Number(start),end:Number(end)}:null;
  return <section className="wave-view">
    <h2>波形证据 · {view?.name??'读取中'}</h2>
    {error&&<p role="alert" className="error">{error}</p>}
    {message&&<p role="status">{message}</p>}
    {view&&<>
      <p>{view.signal} · {view.canId} · {view.unit} · {view.source} · {view.total} 个原始样本</p>
      <p>时间质量 {view.quality.code} · {view.quality.reason}</p>
      <WaveRangeChart points={view.points} range={selectedRange} onCommit={r=>{if(!loading)void zoom(r);}}/>
      <div className="wave-controls">
        <label>A 时间 (s)<input type="number" step="any" value={start} onChange={e=>{setStart(e.target.value);setInterval('');}}/></label>
        <label>B 时间 (s)<input type="number" step="any" value={end} onChange={e=>{setEnd(e.target.value);setInterval('');}}/></label>
        <button disabled={loading} onClick={()=>void zoom()}>查看区间</button>
        <button disabled={loading} onClick={()=>void restoreFull()}>恢复全段</button>
        <button disabled={!view.suggestion.reliable} onClick={()=>{
          setStart(String(view.suggestion.startSeconds));setEnd(String(view.suggestion.endSeconds));
        }}>采用建议区间</button>
      </div>
      <p>{view.suggestion.reason}</p>
      <section className="payload-editor"><h3>原始区间计算</h3>
        <label>区间最大有效采样间隔 (s)<input type="number" min="0" step="any" value={maxGap}
          onChange={e=>{setMaxGap(e.target.value);setInterval('');}}/></label>
        <button disabled={loading||!maxGap.trim()} onClick={()=>void calculateInterval()}>计算 A/B 区间</button>
        {interval&&<p role="status">{interval}</p>}
      </section>
      {view.kind==='Capture'&&<div className="wave-controls">
        <label>标准名称<input maxLength={128} value={name} onChange={e=>setName(e.target.value)}/></label>
        <button disabled={loading||!view.quality.canJudge||!name.trim()} onClick={()=>void promote()}>保存标准波形</button>
      </div>}
      {view.kind==='Capture'&&assets.length>1&&<fieldset className="wave-controls">
        <legend>标准通道</legend>
        <span>当前证据已选。多路标准使用共同观测区间，须具有一致的 DBC 和时间来源。</span>
        {assets.filter(a=>a.assetId!==assetId).map(a=><label key={a.assetId}>
          <input type="checkbox" checked={extraAssets.includes(a.assetId)}
            disabled={extraAssets.length>=11&&!extraAssets.includes(a.assetId)}
            onChange={e=>setExtraAssets(old=>e.target.checked?[...old,a.assetId]:old.filter(id=>id!==a.assetId))}/>
          {a.name}
        </label>)}
      </fieldset>}
      {view.kind==='Capture'&&<section className="payload-editor"><h3>标准比较 · 离线预览</h3>
        <p>使用完整原始采集与相同 DBC 信号比较。预览不会写入测试判定或修改证据。</p>
        <label>标准<select value={standard} onChange={e=>{setStandard(e.target.value);setComparison('');}}>
          <option value="">选择标准</option>{standards.filter(g=>g.channels.some(c=>c.signal===view.signal&&c.canId===view.canId))
            .map(g=><option key={g.standardId} value={g.standardId}>{g.name}</option>)}
        </select></label>
        <div className="wave-controls">{Object.entries(limits).map(([key,value])=><label key={key}>{({
          absoluteTolerance:'绝对容差',relativeTolerance:'相对容差',minimumCoverage:'最小覆盖率',
          fixedTimeOffsetSeconds:'固定时间偏移 (s)',maximumSampleGapSeconds:'比较最大有效采样间隔 (s)',
          minimumCoveredDurationSeconds:'最小覆盖时间 (s)'
        } as Record<string,string>)[key]}<input type="number" step="any" value={value}
          onChange={e=>setLimits(old=>({...old,[key]:e.target.value}))}/></label>)}</div>
        <button disabled={loading||!standard} onClick={()=>void compare()}>比较预览</button>
        {comparison&&<p role="status">{comparison}</p>}
      </section>}
    </>}
  </section>;
}
