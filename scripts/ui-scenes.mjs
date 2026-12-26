// Select complete user journeys. A case has one stable id and an explicit set of apps.
export const scenes={
 delivery:{ids:["S03","S10","S11","S12","S13","S15","S16","S17","S18","S19"],apps:["engineering","production"],match:"从零建工程"},
 handoff:{ids:["S03","S10","S11","S13"],apps:["engineering"],match:"手动帧从空会话"},
 draft:{ids:["S11","S13"],apps:["engineering"],match:"编辑器重开后恢复"},
 station:{ids:["S16","S17","S18"],apps:["production"],match:"扫码后改号"},
 isolation:{ids:["S01","S14"],apps:["module-lab"],match:"registered capability instances"},
 exchange:{ids:["S15","S17"],apps:["engineering","production"],match:"工程调试导出的项目交换件"},
 visual:{ids:["S01","S20"],apps:["engineering","production"],match:"two applications fill supported"},
 load:{ids:["S20"],apps:["module-lab"],match:"module-lab streams a 100k"}
};
export const groups={
 release:["delivery","station","exchange","draft"],
 foundation:["handoff","station","isolation"],
 project:["handoff","draft","exchange"],
 lifecycle:["isolation","station","exchange"]
};
export function select(name){
 const keys=groups[name]??(name==="all"?Object.keys(scenes):[name]);
 if(!Array.isArray(keys)||!keys.length||keys.some(key=>!Object.hasOwn(scenes,key)))throw Error("Unknown group "+name);
 return {keys,apps:[...new Set(keys.flatMap(k=>scenes[k].apps))],
  ids:[...new Set(keys.flatMap(k=>scenes[k].ids))].sort(),
  grep:name==="all"?null:keys.map(k=>scenes[k].match).join("|")};
}
export function collect(suites){
 return suites.flatMap(s=>[...(s.specs??[]).flatMap(spec=>spec.tests.map(t=>({
   file:spec.file,title:spec.title,status:t.results.at(-1)?.status??"missing",
   duration:t.results.reduce((n,v)=>n+v.duration,0),
   error:t.results.at(-1)?.errors?.[0]?.message?.slice(0,1400)
 }))),...collect(s.suites??[])]);
}
export function assess(selection,rows,exit){
 const missing=selection.keys.filter(k=>!rows.some(r=>r.title.includes(scenes[k].match)));
 const passed=rows.length>0&&!missing.length&&exit===0&&rows.every(r=>r.status==="passed");
 return {missing,result:passed?"passed":rows.some(r=>r.status==="failed"||r.status==="timedOut")?"failed":"incomplete"};
}
export function compare(a,b){
 const key=t=>t.file+" / "+t.title;
 const before=new Map(a.tests.map(t=>[key(t),t.status]));
 const after=new Map(b.tests.map(t=>[key(t),t.status]));
 const changes=[...new Set([...before.keys(),...after.keys()])].filter(k=>before.get(k)!==after.get(k))
  .map(k=>({case:k,from:before.get(k)??"absent",to:after.get(k)??"absent"}));
 const comparable=a.group===b.group&&a.environment===b.environment&&a.testDigest===b.testDigest
  &&[a,b].every(m=>["passed","failed"].includes(m.result)&&m.tests.length&&!m.missing?.length)
  &&!changes.some(x=>x.from==="absent"||x.to==="absent");
 return {base:a.id,candidate:b.id,comparable,results:[a.result,b.result],changes};
}
