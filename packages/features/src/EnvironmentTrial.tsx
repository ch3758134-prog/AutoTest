import {useEffect,useMemo,useState} from "react";
import {App,Button,Checkbox,Input,Modal} from "antd";
import {copyTestSteps,environmentStep,id,type CanFrame,type CaptureSignalBinding,type DemoProject,type PeriodicTask,type Scope,type TestStep,type WaveSignalComparison,type WaveSignalTolerance} from "@autotest/contracts";
import type {CapabilityContext} from "./registry.js";
import {WaveDetail,verdictText} from "./CaseEvidence.js";
import {bytes,hex} from "./CanSignals.js";

type Check={caption:string;capture:TestStep;compare:TestStep};
type Trial=Check&{signals:readonly WaveSignalComparison[];frame?:CanFrame|undefined;verdict:string};
type Batch={tasks:readonly PeriodicTask[];trials:Trial[]};
const sessions=new WeakMap<Scope,{project:string;batch:Batch}>();
const keyName=(mask:unknown)=>["","K1","K2","K1 + K2"][Number(mask)];
const allocate=()=>id("step-"+crypto.randomUUID());
const same=(a:readonly PeriodicTask[],b:readonly PeriodicTask[])=>a.length===b.length&&a.every(t=>b.some(x=>t.taskId===x.taskId));
function checksFor(p:DemoProject){
 const checks:Check[]=[];
 function visit(steps:readonly TestStep[],title:string){
  for(const [i,compare] of steps.entries()){
   if(compare.children)visit(compare.children,title);
   compare.branches?.forEach(b=>visit(b.children,title));
   if(compare.kind!=="wave.compare"||compare.input.captureId||!["pass","fail"].includes(String(compare.input.expectedVerdict)))continue;
   const capture=steps.slice(0,i).find(s=>s.kind==="wave.capture"&&s.id===compare.input.captureStepId);
   if(!capture||!keyName(capture.input.keyMask)||!Array.isArray(capture.input.signalBindings))continue;
   const ref=p.waveReferences.find(r=>r.id===compare.input.referenceId);
   if(!ref)continue;
   const caption=title.includes(capture.name.replace(/^采集\s*/,""))?title:title+" · "+capture.name.replace(/^采集\s*/,"");
   checks.push({caption,capture,compare});
  }
 }
 for(const c of p.cases)visit(c.steps,c.name);
 return checks;
}

function TaskLabel({t}:{t:PeriodicTask}){
 return <code>{t.frame.channel}　0x{hex(t.frame.canId)}{t.frame.extended?" 扩":" 标"}　{bytes(t.frame.data)}　<b>{t.intervalMs} ms</b></code>
}

export function EnvironmentTrial({context,project,connected}:{context:CapabilityContext;project:DemoProject;connected:boolean}){
 const {ports,scope}=context;
 const {message}=App.useApp();
 const checks=useMemo(()=>checksFor(project),[project]);
 const [selected,select]=useState(0);
 const check=checks[selected]??checks[0];
 const [key,setKey]=useState<number>();
 const mask=key??Number(check?.capture.input.keyMask);
 const projectKey=project.projectId+"/"+project.updatedAt;
 const [batch,setBatch]=useState<Batch|undefined>(()=>{const saved=sessions.get(scope);return saved?.project===projectKey?saved.batch:undefined});
 const save=(batch?:Batch)=>{
  if(batch)sessions.set(scope,{project:projectKey,batch});
  else sessions.delete(scope);
  setBatch(batch);inspect(-1);
 };
 const manual=()=>ports.can.periodicTasks(scope).filter(t=>!t.ownerRunId);
 const [tasks,refresh]=useState(manual);
 const [excluded,exclude]=useState<string[]>([]);
 const chosen=(list:readonly PeriodicTask[])=>list.filter(t=>!excluded.includes(t.taskId));
 const active=batch?tasks.filter(t=>batch.tasks.some(x=>x.taskId===t.taskId)):chosen(tasks);
 const [busy,work]=useState(false),[minimized,collapse]=useState(false);
 const [mode,show]=useState<"review"|"pick"|"discard">();
 const [index,inspect]=useState(-1);
 const trial=batch?.trials.at(index);
 const [name,rename]=useState("");
 useEffect(()=>ports.events.subscribe(scope,["can.periodic.started","can.periodic.stopped","can.periodic.interrupted","can.periodic.stop-all"],()=>refresh(manual())),[scope,ports]);
 if(!check)return <div className="can-tools trial-empty"><span>按键采集</span><span className="space"/><button onClick={()=>context.navigateTo?.({capabilityId:"capture.wave"})}>选择 DBC 信号与参考波形</button></div>;
 const collect=async()=>{
  const group=batch?.tasks??chosen(manual());
  const lost=()=>group.some(t=>!manual().some(x=>x.taskId===t.taskId));
  if(lost()){message.warning("周期已变化，请先生成用例或清空本组试调");return}
  if(Number(ports.bench.get(scope).keys)){message.warning("先在工位控制中释放全部按键");return}
  const capture={...check.capture,input:{...check.capture.input,keyMask:mask}};
  const bindings=check.capture.input.signalBindings as readonly CaptureSignalBinding[];
  const spec=check.compare.input;
  work(true);
  try{
   const started=await ports.captures.start(scope,bindings.map(b=>b.signalId),String(check.capture.input.source),bindings.map(b=>b.signalName),bindings,project.projectId);
   if(!started.ok)throw Error(started.error.message);
   const cid=started.value.id;
   try{
    const pulse=await ports.captures.press(scope,cid,mask,lost);
    if(!pulse.ok)throw Error(pulse.error.message);
   }finally{
    const ended=await ports.captures.stop(scope,cid);
    if(!ended.ok&&ended.error.code!=="conflict")throw Error(ended.error.message);
   }
   if(lost())throw Error("周期已中断，未加入本次采集");
   const result=ports.waves.evaluate(scope,id(String(spec.referenceId)),cid,Number(spec.targetTimeZeroMs??0),spec.tolerances as readonly WaveSignalTolerance[]|undefined,project.projectId);
   if(!result.ok)throw Error(result.error.message);
   const {signals,verdict}=result.value;
   const peak=ports.captures.querySamples(scope,cid,0,Number.MAX_SAFE_INTEGER,10000).filter(s=>s.sourceFrameSequence).sort((a,b)=>Math.abs(b.value)-Math.abs(a.value))[0];
   const seq=peak?.sourceFrameSequence;
   const frame=seq?ports.can.queryFrames(scope,seq-1,1).find(f=>f.sequence===seq&&f.direction==="rx"):undefined;
   const outcome=verdict==="not-run"?verdict:spec.expectedVerdict===verdict?"pass":"fail";
   save({tasks:group,trials:[...batch?.trials??[],{...check,capture,signals,verdict:outcome,frame}]});
  }catch(e){message.warning(e instanceof Error?e.message:"采集中断")}
  finally{work(false)}
 };
 const stop=async()=>{
  if(!batch)return;
  for(const task of batch.tasks){
   if(!manual().some(t=>t.taskId===task.taskId))continue;
   const r=await ports.can.stopPeriodic(scope,task.taskId);
   if(!r.ok){message.warning(r.error.message);return false}
  }
  return true;
 };
 const commit=async(append=false)=>{
  if(!batch||!context.addSequenceToTest)return;
  work(true);
  try{
   const children=batch.trials.flatMap(t=>copyTestSteps([t.capture,t.compare],allocate));
   const steps=batch.tasks.length?[environmentStep(batch.tasks,children,allocate())]:children;
   if(!await stop())return;
   if(await context.addSequenceToTest(steps,{...append?{}:{newCaseName:name.trim()},definitions:[],waveReferences:[]})){save();show(undefined)}
  }finally{work(false)}
 };
 const review=()=>{
  let title=batch?.tasks.length?"环境报文与电机电流":"按键与电机电流",n=1;
  while(project.cases.some(c=>c.name===title))title="电机电流测试 "+(++n);
  rename(title);show("review");
 };
 const remove=()=>{
  if(!batch)return;
  const trials=batch.trials.filter(t=>t!==trial);
  save(trials.length?{...batch,trials}:undefined);
 };
 const blocked=batch&&!same(batch.tasks,active);
 const taken=project.cases.some(c=>c.name===name.trim());
 return <section className="can-trial" aria-label="按键与波形">
  <div className="can-tools">
   <strong>按键与波形</strong>
   <button disabled={busy||!!batch||!tasks.length} onClick={()=>show("pick")}>{batch&&batch.tasks.length&&!active.length?"本组已停":("环境报文 "+active.length+" 条")}</button>
   <small>600 ms · 自动释放</small><span className="space"/>
   <button onClick={()=>collapse(!minimized)}>{minimized?"展开":"收起"}</button>
  </div>
  {!minimized&&<>
   <div className="can-tools">
    <select aria-label="波形判据" disabled={busy} value={checks.indexOf(check)} onChange={e=>{select(Number(e.target.value));setKey(undefined)}}>
     {checks.map((c,i)=><option key={c.compare.id} value={i}>{c.caption}{c.compare.input.expectedVerdict==="fail"?" · 预期超差":""}</option>)}
    </select>
    <select aria-label="采集按键" disabled={busy} value={mask} onChange={e=>setKey(Number(e.target.value))}>{[1,2,3].map(k=><option key={k} value={k}>{keyName(k)}</option>)}</select>
    <button className="accent" title={blocked?"环境报文已停止，生成用例或清空试调后可开始下一组":"按所选判据先采集，再按键并自动释放"} disabled={!connected||busy||blocked} onClick={()=>void collect()}>{busy?"处理中…":"按键采集并判定"}</button>
   </div>
   {trial&&batch&&<>
    <div className="can-tools">
     <select aria-label="试调记录" value={batch.trials.indexOf(trial)} onChange={e=>inspect(Number(e.target.value))}>
      {batch.trials.map((t,i)=><option key={i} value={i}>{i+1} · {keyName(t.capture.input.keyMask)} {verdictText(t.verdict)} · {t.caption}</option>)}
     </select>
     {trial.frame&&<button title={bytes(trial.frame.data)} onClick={()=>context.navigateTo?.({capabilityId:"can.observe",frameSequence:trial.frame!.sequence})}>{trial.signals.some(s=>s.peak)?"峰值":"采样"} RX 0x{hex(trial.frame.canId)} #{trial.frame.sequence}</button>}
     <button disabled={busy} onClick={remove}>移除此条</button>
    </div>
    <div className="trial-plot">{trial.signals.map(s=><WaveDetail key={s.signalId} signal={s}/>)}</div>
    <div className="can-tools">
     <button disabled={busy} onClick={()=>show("discard")}>清空试调</button><span className="space"/>
     {!!active.length&&<button disabled={busy} className="danger" onClick={()=>void stop()}>停止本组周期</button>}
     <button disabled={busy} className="accent" onClick={review}>生成用例 · {batch.trials.length} 次</button>
    </div>
   </>}
  </>}
  <Modal open={mode==="pick"} title="参与本组试调的周期报文" cancelButtonProps={{style:{display:"none"}}} onCancel={()=>show(undefined)} onOk={()=>show(undefined)} okText="完成" width={610}>
   {tasks.map(t=><p key={t.taskId}><Checkbox checked={!excluded.includes(t.taskId)} onChange={e=>exclude(e.target.checked?excluded.filter(x=>x!==t.taskId):[...excluded,t.taskId])}><TaskLabel t={t}/></Checkbox></p>)}
   未选中的周期仍在发送，不会写进用例或随本组停止。
  </Modal>
  <Modal open={mode==="discard"} title="清空试调记录？" onCancel={()=>show(undefined)} onOk={()=>{save();show(undefined)}}>保留原始采集，正在发送的周期继续运行。</Modal>
  <Modal open={mode==="review"} width={640} title="核对用例顺序" onCancel={()=>show(undefined)} footer={<>
   <Button onClick={()=>show(undefined)}>返回</Button>
   {context.caseName&&<Button disabled={busy} onClick={()=>void commit(true)}>{active.length?"停发并":""}加入「{context.caseName}」</Button>}
   <Button type="primary" disabled={busy||!name.trim()||taken} onClick={()=>void commit()}>{active.length?"停止并新建用例":"新建用例"}</Button>
  </>}>
   <Input aria-label="试调生成的用例名称" value={name} status={taken?"error":""} onChange={e=>rename(e.target.value)}/>
   {taken&&<p>用例名称已存在</p>}
   {!!batch?.tasks.length&&<><p><b>启动 {batch.tasks.length} 条周期报文</b></p>{batch.tasks.map(t=><div key={t.taskId}><TaskLabel t={t}/></div>)}</>}
   {batch?.trials.map((t,i)=><p key={i}><b>{i+1}. {keyName(t.capture.input.keyMask)} · 600 ms · {t.caption}</b>　试调 {verdictText(t.verdict)}<br/>
    {t.signals.map(s=>s.signalName+" ±"+s.allowedDelta+" "+s.unit).join(" / ")} · {t.compare.input.expectedVerdict==="fail"?"预期超差":"预期范围内"}</p>)}
   {!!batch?.tasks.length&&<p><b>停止本组周期</b>　中断时也会停发</p>}
   {batch?.trials.some(t=>t.verdict!=="pass")&&<p role="alert">含未通过的试调。保留原判据，重新运行时重新采集。</p>}
  </Modal>
 </section>;
}
