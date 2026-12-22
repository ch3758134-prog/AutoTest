import { useEffect, useState } from 'react';
import { z } from 'zod';

export const standardList=z.array(z.object({standardId:z.string().uuid(),name:z.string(),
  channels:z.array(z.object({signal:z.string(),canId:z.string(),unit:z.string()}))}));
const standardView=z.object({standardId:z.string().uuid(),name:z.string(),
  channels:z.array(z.object({signal:z.string(),canId:z.string(),unit:z.string(),
    quality:z.object({canJudge:z.boolean(),code:z.string(),reason:z.string()}),
    points:z.array(z.object({seconds:z.number(),value:z.number()}))}))});
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;
type Point={seconds:number;value:number};
export function WaveChart({points,label,timeRange}:{points:Point[];label:string;timeRange?:{first:number;last:number}}) {
  const low=points.reduce((v,p)=>Math.min(v,p.value),Infinity);
  const high=points.reduce((v,p)=>Math.max(v,p.value),-Infinity);
  const first=timeRange?.first??points[0]?.seconds??0,last=timeRange?.last??points[points.length-1]?.seconds??1;
  const line=points.map(p=>`${24+752*(p.seconds-first)/(last-first||1)},${176-152*(p.value-low)/(high-low||1)}`).join(' ');
  return <svg viewBox="0 0 800 200" role="img" aria-label={label} className="wave-chart">
    <path d="M24 16 V176 H776" fill="none" stroke="currentColor"/>
    <polyline points={line} fill="none" stroke="#2875bc" strokeWidth="2"/>
  </svg>;
}
export function WaveStandards({request}:{request:Request}) {
  const [groups,setGroups]=useState<z.infer<typeof standardList>>([]);
  const [view,setView]=useState<z.infer<typeof standardView>|null>(null);
  const [error,setError]=useState('');
  useEffect(()=>{
    let live=true;
    void request('workspace.waveStandards').then(v=>{if(live)setGroups(standardList.parse(v));})
      .catch(e=>{if(live)setError(String(e));});
    return ()=>{live=false;};
  },[request]);
  async function open(id:string) {
    setError('');setView(null);
    try {setView(standardView.parse(await request('workspace.waveStandard',{standardId:id})));}
    catch(e){setError(String(e));}
  }
  return <section className="wave-view"><h2>标准波形 · 只读</h2>
    {error&&<p role="alert" className="error">{error}</p>}
    {!groups.length&&<p>当前工程没有已登记的标准波形。</p>}
    <div className="wave-controls">{groups.map(g=><button key={g.standardId} onClick={()=>void open(g.standardId)}>
      {g.name} · {g.channels.length} 路</button>)}</div>
    {view&&<><h3>{view.name}</h3>{(()=>{
      const times=view.channels.flatMap(c=>c.points.map(p=>p.seconds));
      const timeRange=times.length?{first:Math.min(...times),last:Math.max(...times)}:undefined;
      return view.channels.map((c,i)=><section key={i}>
      <h3>{c.signal} · {c.canId} · {c.unit}</h3><p>{c.quality.code} · {c.quality.reason}</p>
      <WaveChart points={c.points} label={c.signal+' 标准曲线'} {...(timeRange?{timeRange}:{})}/>
    </section>);
    })()}</>}
  </section>;
}
