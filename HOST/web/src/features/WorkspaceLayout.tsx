import { useEffect, useRef, useState, type ReactNode } from 'react';
import type { CanState } from '../core/contracts';
const clamp=(n:number,min:number,max:number)=>Math.max(min,Math.min(max,n));
export function WorkspaceLayout({navigation,monitor,children}:{navigation:ReactNode;monitor:ReactNode;children:ReactNode}) {
  const root=useRef<HTMLDivElement>(null);
  const [width,setWidth]=useState(1280);
  const [wantCan,setWantCan]=useState(true);
  const [navOpen,setNavOpen]=useState(false);
  const [canOverlay,setCanOverlay]=useState(false);
  const [preferred,setPreferred]=useState<number|null>(null);
  const drag=useRef<{x:number;initial:number}|null>(null);
  useEffect(()=>{
    const el=root.current;if(!el)return;
    const observer=new ResizeObserver(()=>setWidth(Math.round(el.getBoundingClientRect().width)));
    observer.observe(el);setWidth(Math.round(el.getBoundingClientRect().width));
    return ()=>observer.disconnect();
  },[]);
  const nav=width>=1020?clamp(Math.round(width*.15),184,242):0;
  const can=wantCan&&width>=836?clamp(preferred??Math.round(width*.26),320,Math.min(460,width-nav-516)):0;
  const navDrawer=nav===0&&navOpen;
  const canDrawer=can===0&&canOverlay;
  const adjust=(n:number)=>setPreferred(clamp(n,320,Math.min(460,width-nav-516)));
  return <div className="workspace" ref={root}>
    <div className="workspace-bar">
      {nav===0&&<button onClick={()=>setNavOpen(v=>!v)} aria-expanded={navOpen}>工程资源</button>}
      <span className="spacer"/>
      <button onClick={()=>{if(width<836)setCanOverlay(v=>!v);else{setWantCan(v=>!v);setCanOverlay(false);}}}
        aria-expanded={!!can||canDrawer}>CAN 监视</button>
    </div>
    <div className="layout" style={{gridTemplateColumns:[nav?nav+'px':null,'minmax(0,1fr)',can?'6px':null,can?can+'px':null].filter(Boolean).join(' ')}}>
      {nav>0&&<aside className="navigation">{navigation}</aside>}
      <section className="editor">{children}</section>
      {can>0&&<>
        <div className="divider" role="separator" aria-label="调整 CAN 监视宽度" aria-orientation="vertical"
          aria-valuemin={320} aria-valuemax={Math.min(460,width-nav-516)} aria-valuenow={can} tabIndex={0}
          onPointerDown={e=>{drag.current={x:e.clientX,initial:can};e.currentTarget.setPointerCapture(e.pointerId);}}
          onPointerMove={e=>{if(drag.current)adjust(drag.current.initial+drag.current.x-e.clientX);}}
          onPointerUp={e=>{drag.current=null;e.currentTarget.releasePointerCapture(e.pointerId);}}
          onPointerCancel={()=>{drag.current=null;}}
          onKeyDown={e=>{if(e.key==='ArrowLeft'||e.key==='ArrowRight'){e.preventDefault();adjust(can+(e.key==='ArrowLeft'?16:-16));}}}/>
        <aside className="monitor">{monitor}</aside>
      </>}
    </div>
    {navDrawer&&<aside className="drawer left"><button onClick={()=>setNavOpen(false)}>关闭工程资源</button>{navigation}</aside>}
    {canDrawer&&<aside className="drawer right"><button onClick={()=>setCanOverlay(false)}>关闭 CAN 监视</button>{monitor}</aside>}
    {can===0&&wantCan&&width>=836&&<button onClick={()=>setCanOverlay(v=>!v)}>展开监视</button>}
    {!wantCan&&canDrawer&&<button onClick={()=>setWantCan(true)}>恢复固定监视</button>}
  </div>;
}
export function CanMonitor({state,onPage}:{state:CanState|null;onPage:(offset:number,query:string,mode:'aggregate'|'frames')=>Promise<void>}) {
  const [paused,setPaused]=useState(false);
  const [held,setHeld]=useState<CanState|null>(null);
  const [query,setQuery]=useState(''),[error,setError]=useState('');
  const visible=paused?held:state;
  async function page(offset:number,filter:string,mode:'aggregate'|'frames'=state?.mode??'aggregate') {
    setError('');
    try {await onPage(offset,filter,mode);} catch(e){setError(e instanceof Error?e.message:String(e));}
  }
  return <>
    <div className="monitor-title"><h2>CAN 监视</h2><button onClick={()=>{if(!paused)setHeld(state);setPaused(v=>!v);}}>{paused?'恢复':'暂停显示'}</button></div>
    <p className="caption">{visible?.fault?'订阅异常：'+visible.fault:visible?.connected?'实时接收':'设备离线 · 等待真实接收'}</p>
    <div className="can-filter">
      <button disabled={!state||paused||state.mode==='aggregate'} onClick={()=>void page(0,query.trim(),'aggregate')}>聚合</button>
      <button disabled={!state||paused||state.mode==='frames'} onClick={()=>void page(0,query.trim(),'frames')}>逐帧</button>
    </div>
    <form className="can-filter" onSubmit={e=>{e.preventDefault();void page(0,query.trim());}}>
      <input aria-label="筛选 CAN ID 或通道" placeholder="ID / 通道" maxLength={64} value={query}
        onChange={e=>setQuery(e.target.value)}/>
      <button disabled={!state||paused}>筛选</button>
    </form>
    {error&&<p role="alert">{error}</p>}
    {visible&&<div className="can-filter">
      <button disabled={paused||visible.offset===0} onClick={()=>void page(Math.max(0,visible!.offset-visible!.pageSize),visible!.query)}>上一页</button>
      <small>{visible.total?visible.offset+1:0}–{Math.min(visible.offset+visible.rows.length,visible.total)} / {visible.total}</small>
      <button disabled={paused||visible.offset+visible.pageSize>=visible.total} onClick={()=>void page(visible!.offset+visible!.pageSize,visible!.query)}>下一页</button>
    </div>}
    {visible&&visible.evicted!=='0'&&<p className="caption">聚合条目已淘汰 {visible.evicted} 次，原始证据请查记录。</p>}
    <div className="can-list" role="table" aria-label="CAN 接收">
      {visible?.rows.length ? visible.rows.map(r=><div className="can-frame" key={r.sequence} role="row">
        <strong>{r.id}</strong><code>{r.data.match(/.{1,2}/g)?.join(' ')??''}</code>
        <small>{r.role} RX · {r.extended?'扩展':'标准'} · {r.time} · {r.count} 次{r.observedPeriodMs!==null?' · 到达间隔 '+r.observedPeriodMs.toFixed(1)+' ms':''}{r.lost!=='0'?' · 丢帧 '+r.lost:''}</small>
      </div>):<p>暂无接收数据</p>}
    </div>
  </>;
}
