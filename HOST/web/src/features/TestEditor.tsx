import { useEffect, useMemo, useRef, useState, type DragEvent, type KeyboardEvent, type MouseEvent } from 'react';
import { useVirtualizer } from '@tanstack/react-virtual';
import type { Catalog, Step, TestDocument, MappingPage, FlowParameter, TestPlan, DocumentRows, RealRun } from '../core/contracts';

type Phase=keyof TestDocument['phases'];
type Place={phase:Phase;parentId:string|null;slot:string|null;index:number};
type Row={kind:'phase'|'slot'|'step';key:string;depth:number;place:Place;step?:Step;label:string};
const phases:Record<Phase,string>={prepare:'准备',test:'测试',cleanup:'后续操作'};
const slots:Record<string,string>={then:'THEN',else:'ELSE',cases:'CASE',body:'步骤体'};
function rowsFor(doc:TestDocument,collapsed:Set<string>):Row[] {
  const rows:Row[]=[];
  function visit(nodes:Step[],phase:Phase,parentId:string|null,slot:string|null,depth:number) {
    nodes.forEach((step,index)=>{
      const place={phase,parentId,slot,index};
      rows.push({kind:'step',key:step.id,depth,place,step,label:step.name});
      if(collapsed.has(step.id))return;
      for(const [name,children] of Object.entries(step.slots)) {
        const key=step.id+':'+name;
        const target={phase,parentId:step.id,slot:name,index:children.length};
        rows.push({kind:'slot',key,depth:depth+1,place:target,label:slots[name]??name});
        if(!collapsed.has(key))visit(children,phase,step.id,name,depth+2);
      }
    });
  }
  for(const phase of (doc.kind==='flow'?['test'] as Phase[]:Object.keys(phases) as Phase[])) {
    rows.push({kind:'phase',key:phase,depth:0,place:{phase,parentId:null,slot:null,index:doc.phases[phase].length},label:phases[phase]});
    if(!collapsed.has(phase))visit(doc.phases[phase],phase,null,null,1);
  }
  return rows;
}
const after=(p:Place):Place=>({...p,index:p.index+1});
const sameList=(a:Place,b:Place)=>a.phase===b.phase&&a.parentId===b.parentId&&a.slot===b.slot;
export type EditorLocation={stepId:string;scrollTop:number};
export function TestEditor({doc,catalog,busy,change,stepDraft,copySteps,clipboardCount,queryRows,queryMappings,flows,openFlow,restore,describeFlow,preparePlan,runRequest}:{doc:TestDocument;catalog:Catalog;busy:boolean;
  stepDraft:(action:'read'|'write'|'clear',stepId:string,name?:string,properties?:Record<string,string>)=>Promise<{stepId:string;name:string;properties:Record<string,string>}|null>;
  copySteps:(ids:string[])=>Promise<boolean>;clipboardCount:number;
  queryRows:(ids:string[])=>Promise<DocumentRows>;
  preparePlan:(stepId?:string)=>Promise<TestPlan>;
  runRequest:(action:'current'|'start'|'status'|'stop',payload?:unknown)=>Promise<RealRun|null>;
  flows:{assetId:string;name:string;revision:number}[];openFlow:(id:string,location:EditorLocation)=>void;
  restore?:EditorLocation|undefined;
  describeFlow:(id:string)=>Promise<{name:string;revision:number;parameters:FlowParameter[]}>;
  queryMappings:(query:string,offset:number)=>Promise<MappingPage>;
  change:(name:string,payload:unknown)=>Promise<boolean>}) {
  const [selected,setSelected]=useState('');
  const [selection,setSelection]=useState<Set<string>>(new Set());
  const anchor=useRef('');
  const dragIds=useRef<string[]>([]);
  const [drop,setDrop]=useState<{id:string;after:boolean}|null>(null);
  const [rowCache,setRowCache]=useState<{revision:string;values:Record<string,Record<string,string>>}>({revision:'',values:{}});
  const [rowError,setRowError]=useState(''),[rowRetry,setRowRetry]=useState(0);
  const [collapsed,setCollapsed]=useState<Set<string>>(new Set());
  const [palette,setPalette]=useState<Place|null>(null);
  const [query,setQuery]=useState('');
  const [editing,setEditing]=useState<Step|null>(null);
  const [menu,setMenu]=useState<{row:Row;x:number;y:number}|null>(null);
  const [name,setName]=useState('');
  const [properties,setProperties]=useState<Record<string,string>>({});
  const draftChanged=useRef(false);
  const [draftStatus,setDraftStatus]=useState('');
  const draftQueue=useRef<Promise<unknown>>(Promise.resolve());
  const draftTimer=useRef<ReturnType<typeof setTimeout>|undefined>(undefined);
  useEffect(()=>{
    if(!editing||!draftChanged.current)return;
    const timer=setTimeout(()=>{
      draftQueue.current=draftQueue.current.then(()=>stepDraft('write',editing.id,name,properties))
        .then(()=>setDraftStatus('临时草稿已保留，尚未应用。'))
        .catch(e=>{setDraftStatus('临时草稿未确认，请核对输入。'+String(e));});
    },200);
    draftTimer.current=timer;
    return ()=>clearTimeout(timer);
  },[editing,name,properties]);
  async function cancelEdit() {
    if(!editing)return;
    clearTimeout(draftTimer.current);
    try {await draftQueue.current;await stepDraft('clear',editing.id);setEditing(null);draftChanged.current=false;}
    catch(e){setRowError('无法清除临时草稿：'+String(e));}
  }
  const [binding,setBinding]=useState<Step|null>(null);
  const [flowBinding,setFlowBinding]=useState<Step|null>(null);
  const [flowChoice,setFlowChoice]=useState<{id:string;parameters:FlowParameter[]}|null>(null);
  const [inputs,setInputs]=useState<Record<string,string>>({});
  const [outputs,setOutputs]=useState<Record<string,string>>({});
  const [flowError,setFlowError]=useState('');
  const [parameterDraft,setParameterDraft]=useState<FlowParameter[]|null>(null);
  const [plan,setPlan]=useState<TestPlan|null>(null);
  const [planOpen,setPlanOpen]=useState(false),[planError,setPlanError]=useState('');
  const [planTarget,setPlanTarget]=useState('');
  const [confirmation,setConfirmation]=useState(''),[dutIdentity,setDutIdentity]=useState('');
  const [realRun,setRealRun]=useState<RealRun|null>(null);
  const [runBusy,setRunBusy]=useState(false);
  const runRequestRef=useRef(runRequest);runRequestRef.current=runRequest;
  useEffect(()=>{
    let active=true;
    void runRequestRef.current('current').then(r=>{if(active)setRealRun(r);}).catch(()=>{});
    return ()=>{active=false;};
  },[doc.documentId]);
  const activeRun=realRun!==null&&['starting','running','stopping'].includes(realRun.state);
  useEffect(()=>{
    if(!activeRun||!realRun)return;
    let active=true;
    const id=realRun.runId;
    const timer=setInterval(()=>{
      void runRequestRef.current('status',{runId:id}).then(r=>{if(active&&r)setRealRun(r);})
        .catch(e=>{if(active)setPlanError('运行状态待核实：'+String(e));});
    },1000);
    return ()=>{active=false;clearInterval(timer);};
  },[activeRun,realRun?.runId]);
  async function startRealRun() {
    if(!plan?.fingerprint||!plan.canExecute||runBusy)return;
    setRunBusy(true);setPlanError('');
    try {
      const r=await runRequest('start',{fingerprint:plan.fingerprint,confirmation,dutIdentity});
      if(r){setRealRun(r);setPlanOpen(false);setConfirmation('');}
    } catch(e){setPlanError(String(e));}
    finally{setRunBusy(false);}
  }
  async function stopRealRun() {
    if(!realRun)return;
    try {await runRequest('stop',{runId:realRun.runId});}
    catch(e){setPlanError('停止请求未确认：'+String(e));}
  }
  async function inspectPlan(step?:Step) {
    setPlanTarget(step?.name??'');
    setPlanOpen(true);setPlan(null);setPlanError('');setConfirmation('');
    try {setPlan(await preparePlan(step?.id));}
    catch(e){setPlanError(e instanceof Error?e.message:String(e));}
  }
  async function bindFlow(assetId:string,ins:Record<string,string>={},outs:Record<string,string>={}) {
    if(flowBinding && await change('test.apply',{action:'bindFlow',stepId:flowBinding.id,assetId,inputs:ins,outputs:outs})) {
      setFlowBinding(null);setFlowChoice(null);
    }
  }
  async function chooseFlow(id:string) {
    try {
      setFlowError('');
      const flow=await describeFlow(id);
      if(!flow.parameters.length){await bindFlow(id);return;}
      setFlowChoice({id,parameters:flow.parameters});
      setInputs(Object.fromEntries(flow.parameters.filter(p=>p.direction==='Input'&&p.defaultValue!==null).map(p=>[p.name,p.defaultValue!])));
      setOutputs({});
    } catch(e){setFlowError(e instanceof Error?e.message:String(e));}
  }
  const [mappingQuery,setMappingQuery]=useState('');
  const [mappingPage,setMappingPage]=useState<MappingPage|null>(null);
  const [mappingError,setMappingError]=useState('');
  const [mappingOffset,setMappingOffset]=useState(0);
  useEffect(()=>{
    if(!binding)return;
    let active=true;
    setMappingPage(null);setMappingError('');
    void queryMappings(mappingQuery,mappingOffset).then(p=>{if(active)setMappingPage(p);})
      .catch(e=>{if(active)setMappingError(e instanceof Error?e.message:String(e));});
    return ()=>{active=false;};
  },[binding,mappingQuery,mappingOffset]);
  function openBinding(step:Step) {
    setMenu(null);setMappingQuery('');setMappingOffset(0);setBinding(step);
  }
  const canBind=(step:Step)=>catalog.types.find(t=>t.type===step.type)?.parameters.some(p=>p.kind==='Mapping')??false;
  async function bind(choiceId:string) {
    if(binding && await change('test.apply',{action:'bindMapping',stepId:binding.id,choiceId}))setBinding(null);
  }

  const scroll=useRef<HTMLDivElement>(null);
  const restored=useRef(false);
  const focusKey=useRef<string|null>(null);
  const pendingIds=useRef<Set<string>|null>(null);
  const rows=useMemo(()=>rowsFor(doc,collapsed),[doc,collapsed]);
  const virtual=useVirtualizer({count:rows.length,getScrollElement:()=>scroll.current,
    estimateSize:()=>38,getItemKey:i=>rows[i]?.key??i,overscan:8});
  const visibleIds=virtual.getVirtualItems().flatMap(item=>rows[item.index]?.step?[rows[item.index]!.key]:[]).slice(0,200).join(',');
  function cachedProperties(id:string) {return rowCache.revision===doc.revision?rowCache.values[id]:undefined;}
  function cacheRows(result:DocumentRows) {
    if(result.revision!==doc.revision)throw new Error('步骤行修订已变化。');
    setRowCache(old=>{
      const values={...(old.revision===result.revision?old.values:{}),...Object.fromEntries(result.rows.map(r=>[r.id,r.properties]))};
      return {revision:result.revision,values:Object.fromEntries(Object.entries(values).slice(-1200))};
    });
  }
  useEffect(()=>{
    if(!restore||restored.current)return;
    selectOnly(restore.stepId);
    // Restore after the virtual list has measured the new document.
    const frame=requestAnimationFrame(()=>{restored.current=true;if(scroll.current)scroll.current.scrollTop=restore.scrollTop;});
    return ()=>cancelAnimationFrame(frame);
  },[restore]);
  useEffect(()=>{
    if(!doc.indexed||!visibleIds)return;
    let active=true;
    const missing=visibleIds.split(',').filter(id=>!cachedProperties(id));
    if(!missing.length)return;
    setRowError('');
    void queryRows(missing).then(result=>{if(active)cacheRows(result);})
      .catch(e=>{if(active)setRowError(e instanceof Error?e.message:String(e));});
    return ()=>{active=false;};
  },[doc.indexed,doc.revision,visibleIds,rowRetry]);
  async function fullStep(step:Step):Promise<Step> {
    if(!doc.indexed)return step;
    const cached=cachedProperties(step.id);
    if(cached)return {...step,properties:cached};
    const result=await queryRows([step.id]);cacheRows(result);
    const found=result.rows.find(r=>r.id===step.id);
    if(!found)throw new Error('步骤行不存在。');
    return {...step,properties:found.properties};
  }
  const selectedRow=rows.find(r=>r.key===selected&&r.kind==='step');
  const descriptor=editing?catalog.types.find(t=>t.type===editing.type):undefined;
  function selectOnly(id:string) {
    setSelected(id);setSelection(new Set(id?[id]:[]));anchor.current=id;
  }
  function selectRow(row:Row,extend:boolean,add:boolean) {
    if(!row.step)return;
    const origin=rows.find(r=>r.key===anchor.current&&r.step);
    if(extend&&origin&&sameList(origin.place,row.place)) {
      const lo=Math.min(origin.place.index,row.place.index),hi=Math.max(origin.place.index,row.place.index);
      const ids=rows.filter(r=>r.step&&sameList(r.place,row.place)&&r.place.index>=lo&&r.place.index<=hi).map(r=>r.key);
      if(ids.length<=200){setSelection(new Set(add?[...selection,...ids]:ids));setSelected(row.key);return;}
    }
    const current=selectedRow;
    if(add&&current&&sameList(current.place,row.place)) {
      const next=new Set(selection);
      if(next.has(row.key))next.delete(row.key);else if(next.size<200)next.add(row.key);
      setSelection(next);setSelected(next.has(row.key)?row.key:next.values().next().value??'');anchor.current=row.key;return;
    }
    selectOnly(row.key);
  }
  useEffect(()=>{
    if(pendingIds.current) {
      const added=rows.find(r=>r.step&&!pendingIds.current!.has(r.key));
      if(added){selectOnly(added.key);focusKey.current=added.key;virtual.scrollToIndex(rows.indexOf(added),{align:'auto'});}
      pendingIds.current=null;
    }
    const visible=new Set(rows.filter(r=>r.step).map(r=>r.key));
    if(selected&&!visible.has(selected)){selectOnly('');return;}
    setSelection(old=>{const next=new Set([...old].filter(id=>visible.has(id)));return next.size===old.size?old:next;});
  },[rows,selected,virtual]);
  useEffect(()=>{
    if(editing||!focusKey.current)return;
    const id=focusKey.current;
    const element=scroll.current?.querySelector<HTMLElement>('[data-step-id="'+id+'"]');
    if(element){element.focus();focusKey.current=null;}
    else {const index=rows.findIndex(r=>r.key===id);if(index>=0)virtual.scrollToIndex(index,{align:'auto'});else focusKey.current=null;}
  });
  function toggle(key:string) {
    setCollapsed(old=>{const next=new Set(old);if(next.has(key))next.delete(key);else next.add(key);return next;});
  }
  function openPalette(p:Place){setMenu(null);setQuery('');setPalette(p);}
  async function edit(row:Row) {
    if(!row.step)return;
    try {
      const step=await fullStep(row.step);
      const draft=await stepDraft('read',step.id);
      setMenu(null);selectOnly(row.key);focusKey.current=row.key;setEditing(step);
      draftChanged.current=false;
      setDraftStatus(draft?'已恢复临时草稿，请核对输入。':'');
      setName(draft?.name??step.name);setProperties({...((draft?.properties)??step.properties)});
    } catch(e){setRowError(e instanceof Error?e.message:String(e));}
  }
  async function openStep(row:Row) {
    if(!row.step)return;
    if(row.step.type==='CallPublicFlow') {
      try {const step=await fullStep(row.step);if(step.properties.flowAssetId){
        openFlow(step.properties.flowAssetId,{stepId:step.id,scrollTop:scroll.current?.scrollTop??0});return;}}
      catch(e){setRowError(e instanceof Error?e.message:String(e));return;}
    }
    await edit(row);
  }
  async function insert(key:string) {
    if(!palette)return;
    const p=palette;
    pendingIds.current=new Set(rows.filter(r=>r.step).map(r=>r.key));
    const ok=await change('test.apply',{action:'insert',key,...p});
    if(ok)setPalette(null);else pendingIds.current=null;
  }
  async function duplicate(row:Row) {
    setMenu(null);pendingIds.current=new Set(rows.filter(r=>r.step).map(r=>r.key));
    const ids=selection.has(row.key)?[...selection]:[row.key];
    const ok=await change('test.apply',ids.length>1?{action:'copySelection',stepIds:ids}:{action:'copy',stepId:row.key,...after(row.place)});
    if(!ok)pendingIds.current=null;
  }
  function move(row:Row,direction:number) {
    const target=rows.find(r=>r.step&&sameList(r.place,row.place)&&r.place.index===row.place.index+direction);
    setMenu(null);
    if(selection.has(row.key)&&selection.size>1)void change('test.apply',{action:'moveSelection',stepIds:[...selection],direction});
    else if(target)void change('test.apply',{action:'moveRelative',stepId:row.key,targetId:target.key,after:direction>0});
  }
  function remove(row:Row) {
    const ids=selection.has(row.key)?[...selection]:[row.key];setMenu(null);
    void change('test.apply',ids.length>1?{action:'deleteSelection',stepIds:ids}:{action:'delete',stepId:row.key});
  }
  function toggleBreakpoint(row:Row) {
    setMenu(null);if(row.place.phase==='test'&&doc.kind==='test')
      void change('test.apply',{action:'toggleBreakpoint',stepId:row.key});
  }
  function copyToSession(row:Row) {
    setMenu(null);void copySteps(selection.has(row.key)?[...selection]:[row.key]);
  }
  function pasteAt(place:Place) {
    setMenu(null);if(!clipboardCount)return;
    pendingIds.current=new Set(rows.filter(r=>r.step).map(r=>r.key));
    void change('test.apply',{action:'pasteClipboard',...place}).then(ok=>{if(!ok)pendingIds.current=null;});
  }
  function dragStart(e:DragEvent,row:Row) {
    if(busy){e.preventDefault();return;}
    if(!selection.has(row.key))selectOnly(row.key);
    dragIds.current=selection.has(row.key)?[...selection]:[row.key];
    e.dataTransfer.effectAllowed='move';e.dataTransfer.setData('text/plain',row.key);
  }
  function dragOver(e:DragEvent,row:Row) {
    const first=rows.find(r=>r.key===dragIds.current[0]&&r.step);
    if(!first||!sameList(first.place,row.place)||dragIds.current.includes(row.key))return;
    e.preventDefault();e.dataTransfer.dropEffect='move';
    const rect=e.currentTarget.getBoundingClientRect();setDrop({id:row.key,after:e.clientY>=rect.top+rect.height/2});
  }
  function dropOn(e:DragEvent,row:Row) {
    e.preventDefault();const ids=dragIds.current;
    if(drop?.id===row.key&&ids.length&&!ids.includes(row.key))
      void change('test.apply',{action:'moveSelectionRelative',stepIds:ids,targetId:row.key,after:drop.after});
    dragIds.current=[];setDrop(null);
  }
  function showMenu(e:MouseEvent,row:Row) {
    e.preventDefault();if(!selection.has(row.key))selectOnly(row.key);
    setMenu({row,x:Math.max(0,Math.min(e.clientX,window.innerWidth-205)),y:Math.max(0,Math.min(e.clientY,window.innerHeight-280))});
  }
  function navigate(e:KeyboardEvent,row:Row) {
    if(e.target!==e.currentTarget)return;
    if(e.key==='F9'&&row.place.phase==='test'&&doc.kind==='test') {e.preventDefault();if(!busy)toggleBreakpoint(row);return;}
    if(e.ctrlKey||e.metaKey) {
      const key=e.key.toLowerCase();
      if(['c','v','z','y'].includes(key)) {
        e.preventDefault();if(busy)return;
        if(key==='c')copyToSession(row);
        else if(key==='v')pasteAt(after(row.place));
        else void change('test.apply',{action:key==='y'||e.shiftKey?'redo':'undo'});
        return;
      }
    }
    if(e.key==='Enter'){e.preventDefault();edit(row);return;}
    if(e.key==='Insert'){e.preventDefault();openPalette(after(row.place));return;}
    if(e.key==='ArrowLeft'||e.key==='ArrowRight'){
      e.preventDefault();if(row.step&&Object.keys(row.step.slots).length) {
        const want=e.key==='ArrowLeft';
        if(collapsed.has(row.key)!==want)toggle(row.key);
      } return;
    }
    if(e.key==='ArrowUp'||e.key==='ArrowDown'){
      e.preventDefault();const steps=rows.filter(r=>r.kind==='step');
      const index=steps.findIndex(r=>r.key===row.key)+(e.key==='ArrowDown'?1:-1);
      const next=steps[index];if(!next)return;
      selectRow(next,e.shiftKey,e.ctrlKey||e.metaKey);focusKey.current=next.key;virtual.scrollToIndex(rows.indexOf(next),{align:'auto'});
      requestAnimationFrame(()=>scroll.current?.querySelector<HTMLElement>('[data-step-id="'+next.key+'"]')?.focus());
    }
  }
  const available=catalog.actions.filter(a=>!a.hiddenFromPalette &&
    (a.contextualOnly ? a.stepType==='Case'&&palette?.slot==='cases' : palette?.slot!=='cases') &&
    (a.title+' '+a.category+' '+a.key).toLowerCase().includes(query.toLowerCase()));
  return <>
    <div className="toolbar"><h1>{doc.name}</h1><span className="badge">{doc.dirty?'未保存':'已保存'}</span><span className="spacer"/>
      <button disabled={busy||!doc.canUndo} onClick={()=>void change('test.apply',{action:'undo'})}>撤销</button>
      <button disabled={busy||!doc.canRedo} onClick={()=>void change('test.apply',{action:'redo'})}>重做</button>
      <button disabled={busy} onClick={()=>openPalette(selectedRow?after(selectedRow.place):{phase:'test',parentId:null,slot:null,index:doc.phases.test.length})}>插入步骤</button>
      <button disabled={busy||!selectedRow} onClick={()=>selectedRow&&edit(selectedRow)}>编辑属性</button>
      <button disabled={busy||!clipboardCount} onClick={()=>pasteAt(selectedRow?after(selectedRow.place):{phase:'test',parentId:null,slot:null,index:doc.phases.test.length})}>粘贴步骤</button>
      <button disabled={busy||!selectedRow?.step||!canBind(selectedRow.step)} onClick={()=>selectedRow?.step&&openBinding(selectedRow.step)}>绑定对象</button>
      <button disabled={busy||selectedRow?.step?.type!=='CallPublicFlow'} onClick={()=>setFlowBinding(selectedRow!.step!)}>选择公共流程</button>
      {doc.kind==='flow'&&<button disabled={busy||doc.dirty} onClick={()=>setParameterDraft(doc.parameters.map(p=>({...p})))}>参数定义</button>}
      {doc.kind==='test'&&<button disabled={busy} onClick={()=>void inspectPlan()}>运行预检</button>}
      {doc.kind==='test'&&<button disabled={busy||!selectedRow?.step} onClick={()=>selectedRow?.step&&void inspectPlan(selectedRow.step)}>所选步骤预检</button>}
      <button className="primary" disabled={busy||!doc.dirty} onClick={()=>void change('document.save',null)}>保存</button>
    </div>
    <div className="tablehead step-grid"><span>序号</span><span>步骤</span><span>对象与参数</span><span>时序 / 类型</span></div>
    {rowError&&<div className="error" role="alert">步骤读取失败：{rowError}<button onClick={()=>setRowRetry(n=>n+1)}>重试</button></div>}
    <div className="step-scroll" ref={scroll} role="treegrid" aria-label="测试步骤">
      <div style={{height:virtual.getTotalSize(),position:'relative'}}>
        {virtual.getVirtualItems().map(item=>{
          const row=rows[item.index];if(!row)return null;
          const s=row.step, hasChildren=s&&Object.keys(s.slots).length>0;
          const properties=s?(doc.indexed?cachedProperties(s.id):s.properties):undefined;
          const summary=properties?Object.entries(properties).filter(([k,v])=>v&&!k.startsWith('editor.')&&!k.startsWith('result.')).map(([k,v])=>k+'='+v).join(' · '):'';
          return <div key={row.key} data-index={item.index} ref={virtual.measureElement}
            className={'tree-row '+row.kind+(selection.has(row.key)?' selected':'')+(drop?.id===row.key?(drop.after?' drop-after':' drop-before'):'')}
            style={{position:'absolute',top:0,left:0,width:'100%',transform:'translateY('+item.start+'px)'}}
            {...(s?{role:'row',tabIndex:selected===row.key?0:-1,'data-step-id':s.id,
              'aria-label':s.name+' '+s.type,'aria-selected':selection.has(s.id),draggable:!busy,
              onDragStart:(e:DragEvent)=>dragStart(e,row),onDragOver:(e:DragEvent)=>dragOver(e,row),
              onDrop:(e:DragEvent)=>dropOn(e,row),onDragEnd:()=>{dragIds.current=[];setDrop(null);},
              onKeyDown:(e:KeyboardEvent)=>navigate(e,row),
              onClick:(e:MouseEvent)=>selectRow(row,e.shiftKey,e.ctrlKey||e.metaKey),onDoubleClick:()=>void openStep(row),onContextMenu:(e:MouseEvent)=>showMenu(e,row)}:{})}>
            {s ? <div className="step-grid">
              <span className="step-index">{properties?.['editor.breakpoint']==='true'&&<span title="工程断点" aria-label="工程断点">◆ </span>}{item.index+1}</span>
              <span className="step-name" style={{paddingInlineStart:row.depth*12}}>
                {hasChildren&&<button className="disclosure" aria-label={(collapsed.has(row.key)?'展开 ':'折叠 ')+s.name}
                  onClick={e=>{e.stopPropagation();toggle(row.key);}}>{collapsed.has(row.key)?'▸':'▾'}</button>}
                {s.name}</span><span className="step-summary">{properties?summary||'—':'加载参数…'}</span><span>{s.type}</span>
            </div> : <div className="group-row" style={{paddingInlineStart:12+row.depth*12}}>
              <button className="disclosure" onClick={()=>toggle(row.key)} aria-label={(collapsed.has(row.key)?'展开 ':'折叠 ')+row.label}>{collapsed.has(row.key)?'▸':'▾'}</button>
              <strong>{row.label}</strong><span className="spacer"/>
              <button disabled={busy} onClick={()=>openPalette(row.place)}>添加步骤</button>
            </div>}
          </div>;
        })}
      </div>
    </div>
    <footer className="statusbar">{selection.size>1?'已选择 '+selection.size+' 个步骤':selectedRow?.step?.name??'未选择步骤'} · {doc.dirty?'有未保存修改':'文档已保存'} · 修订 {doc.revision}</footer>
    {realRun&&<section className="run-status" aria-label="真实测试运行结果">
      <strong>真实测试 · {realRun.state} {realRun.verdict??''}</strong>
      {activeRun&&<button onClick={()=>void stopRealRun()}>停止本次测试</button>}
      {realRun.error&&<p role="alert">{realRun.error}</p>}
      {realRun.recordFailure&&<p role="alert">{realRun.recordFailure}</p>}
      {realRun.evidence&&<p>记录 {realRun.evidence}</p>}
      <details><summary>步骤结果 · {realRun.steps.length}{realRun.truncated?'（显示已截断）':''}</summary>
        <table><tbody>{realRun.steps.map((s,i)=><tr key={i}><td>{s.executionPath||s.stepId}</td>
          <td>{s.type}</td><td>{s.status}</td><td>{s.expected}</td><td>{s.actual}</td><td>{s.detail}</td></tr>)}</tbody></table>
      </details>
    </section>}
    {planOpen&&<div className="modal-backdrop"><section role="dialog" aria-modal="true" aria-label="运行预检" className="dialog">
      <h2>运行预检 · {planTarget||doc.name}</h2>
      {planError?<p role="alert">{planError}</p>:!plan?<p role="status">正在检查 TEST 计划…</p>:<>
        <p>修订 {plan.revision} · {plan.dirty?'包含未保存修改':'已保存'} · {plan.requiresPhysicalWrite?'包含物理写入步骤':'无物理写入步骤'}</p>
        {plan.fingerprint&&<p className="hash">计划 SHA-256 {plan.fingerprint}</p>}
        {plan.diagnosticCount?<><p>预检发现 {plan.diagnosticCount} 项问题</p>
          <ul>{plan.diagnostics.map((d,i)=><li key={i}>{d}</li>)}</ul>
          {plan.diagnosticCount>plan.diagnostics.length&&<p>仅显示前 {plan.diagnostics.length} 项。</p>}</>:<p>计划结构预检通过。</p>}
        <p>{plan.reason}</p>
        {plan.canExecute&&plan.fingerprint&&!planTarget&&<fieldset><legend>本次真实运行授权</legend>
          <label>ECU 编号（可选，未填将记录为未绑定诊断）<input value={dutIdentity} onChange={e=>setDutIdentity(e.target.value)}/></label>
          <p>核对计划及物理操作后，输入以下完整文本以授权本次运行。</p>
          <p className="hash">AUTHORIZE TEST RUN {plan.fingerprint}</p>
          <label>运行授权文本<input value={confirmation} onChange={e=>setConfirmation(e.target.value)} autoComplete="off"/></label>
        </fieldset>}
      </>}
      <div className="dialog-actions"><button disabled={!plan?.canExecute||!plan.fingerprint||!!planTarget||runBusy||confirmation!=='AUTHORIZE TEST RUN '+plan.fingerprint}
        onClick={()=>void startRealRun()}>开始真实测试</button>
        <button onClick={()=>setPlanOpen(false)}>关闭</button></div>
    </section></div>}
    {menu&&<><div className="menu-dismiss" onClick={()=>setMenu(null)}/>
      <div className="context-menu" role="menu" style={{left:menu.x,top:menu.y}} onKeyDown={e=>{if(e.key==='Escape')setMenu(null);}}>
        <button role="menuitem" onClick={()=>edit(menu.row)}>编辑属性</button>
        {menu.row.step&&canBind(menu.row.step)&&<button role="menuitem" onClick={()=>menu.row.step&&openBinding(menu.row.step)}>绑定对象</button>}
        <button role="menuitem" onClick={()=>openPalette(after(menu.row.place))}>在后面插入</button>
        <button role="menuitem" onClick={()=>void duplicate(menu.row)}>复制步骤</button>
        <button role="menuitem" onClick={()=>copyToSession(menu.row)}>复制到编辑会话</button>
        <button role="menuitem" disabled={!clipboardCount} onClick={()=>pasteAt(after(menu.row.place))}>粘贴步骤</button>
        {doc.kind==='test'&&menu.row.place.phase==='test'&&<button role="menuitem" onClick={()=>toggleBreakpoint(menu.row)}>切换断点 · F9</button>}
        <button role="menuitem" onClick={()=>move(menu.row,-1)}>上移</button>
        <button role="menuitem" onClick={()=>move(menu.row,1)}>下移</button>
        <button role="menuitem" onClick={()=>remove(menu.row)}>删除</button>
      </div></>}
    {flowBinding&&<div className="modal-backdrop"><section role="dialog" aria-modal="true" aria-label="选择公共流程" className="dialog">
      <h2>选择公共流程</h2><p>调用固定到所选资源的当前修订。</p>
      {flowError&&<p role="alert">{flowError}</p>}
      {flowChoice ? <form onSubmit={e=>{e.preventDefault();void bindFlow(flowChoice.id,inputs,outputs);}}>
        {flowChoice.parameters.map(p=><label key={p.name}>{p.name} · {p.direction} · {p.type}
          <input required={p.direction==='Output'||p.required} value={(p.direction==='Input'?inputs:outputs)[p.name]??''}
            placeholder={p.direction==='Input'?'字面值或 $变量':'目标变量名'}
            onChange={e=>(p.direction==='Input'?setInputs:setOutputs)(v=>({...v,[p.name]:e.target.value}))}/></label>)}
        <button className="primary" disabled={busy}>绑定参数</button>
        <button type="button" onClick={()=>setFlowChoice(null)}>返回流程列表</button>
      </form> : <div className="palette-list">{flows.map(f=><button key={f.assetId} disabled={busy} onClick={()=>void chooseFlow(f.assetId)}>
        {f.name} · r{f.revision}</button>)}{!flows.length&&<p>工程中没有可调用的公共流程。</p>}</div>}
      <div className="dialog-actions"><button onClick={()=>{setFlowBinding(null);setFlowChoice(null);setFlowError('');}}>取消</button></div>
    </section></div>}
    {parameterDraft&&<div className="modal-backdrop"><form className="dialog" role="dialog" aria-modal="true" aria-label="公共流程参数定义"
      onSubmit={e=>{e.preventDefault();void change('document.saveFlowParameters',{parameters:parameterDraft})
        .then(ok=>{if(ok)setParameterDraft(null);});}}>
      <h2>公共流程参数定义</h2>
      <div className="palette-list">{parameterDraft.map((p,i)=><div key={i} className="inspector-fields">
        <label>名称<input required value={p.name} onChange={e=>setParameterDraft(a=>(a??[]).map((x,j)=>j===i?{...x,name:e.target.value}:x))}/></label>
        <label>类型<select value={p.type} onChange={e=>setParameterDraft(a=>(a??[]).map((x,j)=>j===i?{...x,type:e.target.value as FlowParameter['type'],defaultValue:null}:x))}>
          {(['string','number','integer','boolean'] as const).map(t=><option key={t}>{t}</option>)}</select></label>
        <label>方向<select value={p.direction} onChange={e=>setParameterDraft(a=>(a??[]).map((x,j)=>j===i?{...x,direction:e.target.value as FlowParameter['direction'],defaultValue:null}:x))}>
          <option>Input</option><option>Output</option></select></label>
        {p.direction==='Input'&&<label><input type="checkbox" checked={p.required} onChange={e=>setParameterDraft(a=>(a??[]).map((x,j)=>j===i?{...x,required:e.target.checked}:x))}/>必填</label>}
        {p.direction==='Input'&&<label>默认值（留空表示无）
          <input value={p.defaultValue??''} onChange={e=>setParameterDraft(a=>(a??[]).map((x,j)=>j===i?{...x,defaultValue:e.target.value||null}:x))}/></label>}
        <button type="button" onClick={()=>setParameterDraft(a=>a?.filter((_,j)=>j!==i)??null)}>删除参数</button>
      </div>)}</div>
      <button type="button" onClick={()=>setParameterDraft(a=>[...(a??[]),{name:'',type:'string',direction:'Input',required:true,defaultValue:null}])}>添加参数</button>
      <div className="dialog-actions"><button type="button" onClick={()=>setParameterDraft(null)}>取消</button>
        <button className="primary" disabled={busy}>保存参数定义</button></div>
    </form></div>}
    {binding&&<div className="modal-backdrop"><section role="dialog" aria-modal="true" aria-label="绑定测试对象" className="dialog">
      <h2>绑定测试对象 · {binding.name}</h2>
      <label>搜索工程对象<input autoFocus value={mappingQuery} onChange={e=>{setMappingQuery(e.target.value);setMappingOffset(0);}}/></label>
      {mappingError&&<p role="alert">{mappingError}</p>}
      <div className="palette-list">{mappingPage?.items.map(item=><button key={item.choiceId} disabled={busy}
        onClick={()=>void bind(item.choiceId)}><strong>{item.label}</strong><small>{item.kind}</small></button>)}
        {mappingPage?.total===0&&<p>没有匹配的工程对象。</p>}</div>
      <div className="dialog-actions">
        <button disabled={mappingOffset===0} onClick={()=>setMappingOffset(Math.max(0,mappingOffset-100))}>上一页</button>
        <button disabled={!mappingPage||mappingOffset+100>=mappingPage.total} onClick={()=>setMappingOffset(mappingOffset+100)}>下一页</button>
        <button onClick={()=>setBinding(null)}>取消</button>
      </div>
    </section></div>}
    {palette&&<div className="modal-backdrop"><section role="dialog" aria-modal="true" aria-label="插入步骤" className="dialog">
      <h2>插入步骤</h2><p>{phases[palette.phase]} · {palette.slot??'阶段'} · 位置 {palette.index+1}</p>
      <input autoFocus aria-label="搜索步骤" placeholder="搜索步骤" value={query} onChange={e=>setQuery(e.target.value)}/>
      <div className="palette-list">{available.map(a=><button key={a.key} disabled={busy} onClick={()=>void insert(a.key)}>
        <strong>{a.title}</strong><small>{a.category} · {a.description}</small></button>)}
        {!available.length&&<p>没有符合当前分支的步骤。</p>}</div>
      <div className="dialog-actions"><button onClick={()=>setPalette(null)}>取消</button></div>
    </section></div>}
    {editing&&descriptor&&<div className="modal-backdrop"><form role="dialog" aria-modal="true" aria-label="步骤属性" className="dialog"
      onKeyDown={e=>{if(e.key==='Escape'){e.preventDefault();void cancelEdit();}}}
      onSubmit={e=>{e.preventDefault();clearTimeout(draftTimer.current);const values=Object.fromEntries(descriptor.parameters.filter(p=>p.kind!=='Mapping'&&editing.type!=='CallPublicFlow').map(p=>[p.key,properties[p.key]??p.defaultValue]));
        void draftQueue.current.then(()=>change('test.apply',{action:'properties',stepId:editing.id,name,properties:values}))
          .then(ok=>{if(ok){setEditing(null);draftChanged.current=false;}});}}>
      <h2>步骤属性 · {editing.type}</h2>
      <label>步骤名称<input autoFocus required maxLength={200} value={name} onChange={e=>{draftChanged.current=true;setName(e.target.value);}}/></label>
      <div className="inspector-fields">{descriptor.parameters.map(p=><label key={p.key}>{p.label}
        {editing.type==='CallPublicFlow' ? <input readOnly value={properties[p.key]??''}/> :
          p.kind==='Mapping' ? <input readOnly value={properties[p.key]??''} placeholder="通过绑定对象选择"/> :
          p.kind==='Choice'&&p.choices.length ? <select value={properties[p.key]??p.defaultValue}
          onChange={e=>{draftChanged.current=true;setProperties(v=>({...v,[p.key]:e.target.value}));}}>{p.choices.map(c=><option key={c}>{c}</option>)}</select> :
          <input type={p.kind==='Integer'||p.kind==='Number'?'number':'text'} step={p.kind==='Integer'?1:'any'}
            {...(p.minimum!==null?{min:p.minimum}:{})} {...(p.maximum!==null?{max:p.maximum}:{})}
            value={properties[p.key]??p.defaultValue} onChange={e=>{draftChanged.current=true;setProperties(v=>({...v,[p.key]:e.target.value}));}}/>}
      </label>)}</div>
      {draftStatus&&<p role="status">{draftStatus}</p>}
      <div className="dialog-actions"><button type="button" onClick={()=>void cancelEdit()}>取消</button>
        <button className="primary" disabled={busy}>应用属性</button></div>
    </form></div>}
  </>;
}
