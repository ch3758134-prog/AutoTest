import { useEffect, useState } from 'react';
import { z } from 'zod';

const signal=z.object({role:z.string(),canId:z.number().int(),signalName:z.string(),unit:z.string()});
const channel=z.object({signal,panel:z.number().int(),color:z.string(),width:z.number(),visible:z.boolean(),
  minimum:z.number().nullable().optional(),maximum:z.number().nullable().optional()});
const view=z.object({id:z.string().uuid(),name:z.string(),channels:z.array(channel)});
const document=z.object({schema:z.literal(1),views:z.array(view)});
const snapshot=z.object({document,sha256:z.string().nullable()});
const rendering=z.object({originUtc:z.string(),channels:z.array(z.object({channel,
  assetId:z.string().nullable(),quality:z.object({canJudge:z.boolean(),code:z.string(),reason:z.string()}).nullable(),
  points:z.array(z.object({seconds:z.number(),value:z.number()}))}))});
type View=z.infer<typeof view>;
type Channel=z.infer<typeof channel>;
type Key=z.infer<typeof signal>;
type Render=z.infer<typeof rendering>;
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;
const colors=['#2875BC','#BC5328','#258657','#8255AD','#B22F63','#397E83'];
const same=(a:Key,b:Key)=>a.role===b.role&&a.canId===b.canId&&a.signalName===b.signalName&&a.unit===b.unit;
const label=(s:Key)=>s.signalName+' · '+s.role+' 0x'+s.canId.toString(16).toUpperCase()+' · '+s.unit;

function Plot({items,range}:{items:Render['channels'];range:{first:number;last:number}}) {
  const points=items.flatMap(c=>c.points);
  const low=items[0]?.channel.minimum??points.reduce((v,p)=>Math.min(v,p.value),Infinity);
  const high=items[0]?.channel.maximum??points.reduce((v,p)=>Math.max(v,p.value),-Infinity);
  if(!points.length||!Number.isFinite(low)||!Number.isFinite(high))return <p>当前坐标轴没有匹配数据。</p>;
  const x=(t:number)=>32+736*(t-range.first)/(range.last-range.first||1);
  const y=(v:number)=>176-152*(v-low)/(high-low||1);
  return <svg viewBox="0 0 800 200" role="img" aria-label="多路波形图" className="wave-chart">
    <path d="M32 16 V176 H768" fill="none" stroke="currentColor"/>
    {items.map(c=>c.quality?.canJudge?<polyline key={label(c.channel.signal)}
      points={c.points.map(p=>`${x(p.seconds)},${y(p.value)}`).join(' ')} fill="none"
      stroke={c.channel.color} strokeWidth={c.channel.width}/>:
      <g key={label(c.channel.signal)} fill={c.channel.color}>{c.points.map((p,i)=><circle key={i} cx={x(p.seconds)} cy={y(p.value)} r="1.5"/>)}</g>)}
  </svg>;
}

export function WaveViews({request,assets,onDirty}:{request:Request;assets:{assetId:string;name:string}[];onDirty:(v:boolean)=>void}) {
  const [views,setViews]=useState<View[]>([]),[sha,setSha]=useState<string|null>(null);
  const [selected,setSelected]=useState(''),[bindings,setBindings]=useState<Record<string,string>>({});
  const [source,setSource]=useState(''),[render,setRender]=useState<Render|null>(null);
  const [dirty,setDirty]=useState(false),[busy,setBusy]=useState(false),[error,setError]=useState('');
  const [remove,setRemove]=useState(false);
  const current=views.find(v=>v.id===selected);
  function changed(next:View[]) {setViews(next);setDirty(true);onDirty(true);setRender(null);}
  function loaded(data:unknown) {const s=snapshot.parse(data);setViews(s.document.views);setSha(s.sha256);
    setSelected(old=>s.document.views.some(v=>v.id===old)?old:s.document.views[0]?.id??'');
    setDirty(false);onDirty(false);setRender(null);}
  useEffect(()=>{let live=true;void request('workspace.waveViewsOpen').then(v=>{if(live)loaded(v);})
    .catch(e=>{if(live)setError(String(e));});return ()=>{live=false;};},[request]);
  function edit(update:(v:View)=>View) {if(current)changed(views.map(v=>v.id===selected?update(v):v));}
  function editChannel(index:number,fields:Partial<Channel>) {edit(v=>({...v,channels:v.channels.map((c,i)=>i===index?{...c,...fields}:c)}));}
  async function act(fn:()=>Promise<void>) {setBusy(true);setError('');try{await fn();}catch(e){setError(String(e));}finally{setBusy(false);}}
  function make(copy=false) {const id=crypto.randomUUID();const next:View={id,name:copy&&current?current.name+' 副本':'新建视图',
    channels:copy&&current?current.channels.map(c=>({...c})):[]};changed([...views,next]);setSelected(id);setBindings({});}
  async function bind(index:number|null,id:string) {
    if(!current||!id)return;
    await act(async()=>{const key=signal.parse(await request('workspace.waveViewsBind',{assetId:id}));
      if(index===null){if(current.channels.some(c=>same(c.signal,key)))throw new Error('此信号已在视图中。');
        edit(v=>{const axis=v.channels.find(c=>c.panel===0&&c.signal.unit===key.unit);return {...v,channels:[...v.channels,{signal:key,panel:0,color:colors[v.channels.length%colors.length]!,width:2,visible:true,minimum:axis?.minimum??null,maximum:axis?.maximum??null}]};});
        setBindings(old=>({...old,[JSON.stringify(key)]:id}));setSource('');
      }else{const c=current.channels[index]!;if(!same(c.signal,key))throw new Error('所选文件的物理信号身份与此通道不同。');
        setBindings(old=>({...old,[JSON.stringify(c.signal)]:id}));setRender(null);}
    });
  }
  async function save() {await act(async()=>{loaded(await request('workspace.waveViewsSave',{sha256:sha,document:{schema:1,views}},true));});}
  async function preview() {if(!current)return;await act(async()=>{
    const ids=current.channels.map(c=>bindings[JSON.stringify(c.signal)]).filter((id):id is string=>!!id);
    setRender(rendering.parse(await request('workspace.waveViewsRender',{view:current,assetIds:ids})));
  });}
  function axis(index:number,key:'minimum'|'maximum',value:string) {if(!current)return;const c=current.channels[index]!;
    const n=value.trim()?Number(value):null;if(n!==null&&!Number.isFinite(n))return;
    edit(v=>({...v,channels:v.channels.map(x=>x.panel===c.panel&&x.signal.unit===c.signal.unit?{...x,[key]:n}:x)}));}
  const times=render?.channels.flatMap(c=>c.points.map(p=>p.seconds))??[];
  const range={first:times.reduce((a,b)=>Math.min(a,b),Infinity),last:times.reduce((a,b)=>Math.max(a,b),-Infinity)};
  const groups=new Map<string,Render['channels']>();
  for(const c of render?.channels??[]){if(!c.channel.visible||!c.assetId)continue;const key=c.channel.panel+' · '+c.channel.signal.unit;
    groups.set(key,[...(groups.get(key)??[]),c]);}
  return <section className="wave-view"><h2>波形命名视图</h2><p>视图只保存显示配置。每次明确选择已保存的数据来源，缺路保持缺失。</p>
    {error&&<p role="alert" className="error">{error}</p>}
    <div className="wave-controls"><label>视图<select value={selected} onChange={e=>{setSelected(e.target.value);setBindings({});setRender(null);}}>
      <option value="">选择视图</option>{views.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label>
      <button disabled={busy||views.length>=64} onClick={()=>make()}>新建视图</button>
      <button disabled={busy||!current||views.length>=64} onClick={()=>make(true)}>复制视图</button>
      <button disabled={busy||!dirty} onClick={()=>void save()}>保存视图</button>
      <button disabled={busy||!dirty} onClick={()=>void act(async()=>{loaded(await request('workspace.waveViewsOpen'));setBindings({});})}>放弃修改</button>
    </div>
    {current&&<><div className="wave-controls"><label>视图名称<input value={current.name} onChange={e=>edit(v=>({...v,name:e.target.value}))}/></label>
      <button onClick={()=>setRemove(true)}>删除视图</button></div>
      {remove&&<div role="dialog" aria-label="删除视图"><p>删除当前命名视图？</p>
        <button onClick={()=>{const next=views.filter(v=>v.id!==selected);changed(next);setSelected(next[0]?.id??'');setBindings({});setRemove(false);}}>确认删除</button>
        <button onClick={()=>setRemove(false)}>取消</button></div>}
      <div className="wave-controls"><label>已保存波形<select value={source} onChange={e=>setSource(e.target.value)}><option value="">选择数据</option>
        {assets.map(a=><option key={a.assetId} value={a.assetId}>{a.name}</option>)}</select></label>
        <button disabled={busy||!source||current.channels.length>=12} onClick={()=>void bind(null,source)}>添加信号</button>
        <button disabled={busy||!current.channels.length||!Object.values(bindings).length} onClick={()=>void preview()}>显示所选数据</button></div>
      {current.channels.map((c,i)=><fieldset className="wave-controls" key={label(c.signal)}><legend>{label(c.signal)}</legend>
        <label><input type="checkbox" checked={c.visible} onChange={e=>editChannel(i,{visible:e.target.checked})}/>显示</label>
        <label>颜色<input type="color" value={c.color} onChange={e=>editChannel(i,{color:e.target.value})}/></label>
        <label>线宽<input type="number" min="1" max="5" value={c.width} onChange={e=>editChannel(i,{width:Number(e.target.value)})}/></label>
        <label>图号<select value={c.panel} onChange={e=>{const panel=Number(e.target.value);const axis=current.channels.find(x=>x!==c&&x.panel===panel&&x.signal.unit===c.signal.unit);editChannel(i,{panel,minimum:axis?.minimum??null,maximum:axis?.maximum??null});}}>
          {[0,1,2,3].map(n=><option key={n} value={n}>{n+1}</option>)}</select></label>
        {(['minimum','maximum'] as const).map(k=><label key={k}>{k==='minimum'?'轴下限':'轴上限'}<input type="number" step="any" value={c[k]??''}
          onChange={e=>axis(i,k,e.target.value)}/></label>)}
        <label>数据来源<select value={bindings[JSON.stringify(c.signal)]??''} onChange={e=>{const id=e.target.value;if(id)void bind(i,id);else {setBindings(old=>{const next={...old};delete next[JSON.stringify(c.signal)];return next;});setRender(null);}}}>
          <option value="">未映射</option>{assets.map(a=><option key={a.assetId} value={a.assetId}>{a.name}</option>)}</select></label>
        <button onClick={()=>edit(v=>({...v,channels:v.channels.filter((_,n)=>n!==i)}))}>移除通道</button>
      </fieldset>)}
      {render&&<><p>共同时间原点 {render.originUtc}</p>
        {render.channels.map(c=><p key={label(c.channel.signal)}>{label(c.channel.signal)} · {c.assetId?c.quality?.code:'缺少对应来源'}</p>)}
        {[...groups].map(([key,items])=><section key={key}><h3>图 / 单位 {key}</h3><Plot items={items} range={range}/></section>)}</>}
    </>}
  </section>;
}
