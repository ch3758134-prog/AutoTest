import {spawnSync,execFileSync} from "node:child_process";
import {mkdirSync,readFileSync,writeFileSync,renameSync,existsSync} from "node:fs";
import {randomUUID,createHash} from "node:crypto";
import path from "node:path";
import {scenes,groups,select,collect,assess,compare} from "./ui-scenes.mjs";
process.chdir(path.resolve(import.meta.dirname,".."));
const [action="list",...args]=process.argv.slice(2);
function option(key){
 const i=args.indexOf("--"+key);
 if(i<0)return;
 if(!args[i+1]||args[i+1].startsWith("--"))throw Error("Missing --"+key);
 return args[i+1];
}
const base=path.resolve("artifacts/ui");
const json=f=>JSON.parse(readFileSync(f,"utf8"));
function load(id){
 if(!id||!/^[a-zA-Z0-9_-]+$/.test(id))throw Error("Missing or invalid run id");
 return json(path.join(base,id,"manifest.json"));
}
const git=(...args)=>execFileSync("git",args,{encoding:"utf8"}).trimEnd();
const hash=v=>createHash("sha256").update(v).digest("hex");
function source(){
 const files=git("ls-files","--cached","--others","--exclude-standard","-z").split("\0")
  .filter(p=>/^(apps\/|packages\/|scripts\/|tests\/|hosts\/|[^/]+\.(json|ts|cmd))/.test(p)&&existsSync(p))
  .sort().map(p=>[p,hash(readFileSync(p))]);
 return {head:git("rev-parse","HEAD"),dirty:!!git("status","--porcelain"),files,
  sourceDigest:hash(JSON.stringify(files)),
  testDigest:hash(JSON.stringify(files.filter(([p])=>/^(tests\/|scripts\/|.*\.test\.|[^/]+\.config\.|package-lock)/.test(p))))};
}
async function run(){
 const prior=action==="resume"?load(option("run")):null;
 const group=prior?.group??option("group")??"foundation";
 const selection=select(group);
 const id=new Date().toISOString().replace(/[:.]/g,"-")+"-"+randomUUID().slice(0,8);
 const dir=path.join(base,id);
 mkdirSync(dir,{recursive:true});
 const manifest={id,parent:prior?.id??null,group,selection,feedback:option("feedback")??prior?.feedback??"",
  started:new Date().toISOString(),...source(),result:"incomplete",tests:[],stages:[],
  environment:JSON.stringify([process.platform,process.arch,process.version,json("node_modules/playwright/package.json").version,
   process.env.PLAYWRIGHT_CHROMIUM_EXECUTABLE??"playwright","virtual-vite-preview","1366x768"])};
 function save(){
  writeFileSync(path.join(dir,"manifest.tmp"),JSON.stringify(manifest,null,2));
  renameSync(path.join(dir,"manifest.tmp"),path.join(dir,"manifest.json"));
 }
 console.log("run",id,group,dir);
 save();
 if(action==="checkpoint")return;
 function stage(name,argv,cwd=process.cwd()){
  manifest.next=name;save();
  const result=spawnSync(process.execPath,argv,{cwd,encoding:"utf8",maxBuffer:32*1024*1024,
   env:{...process.env,AUTOTEST_APPS:selection.apps.join(","),AUTOTEST_CYCLE_DIR:dir,AUTOTEST_VISUAL_DIR:path.join(dir,"visual")}});
  writeFileSync(path.join(dir,name+".log"),(result.stdout??"")+(result.stderr??"")+(result.error?.message??""));
  manifest.stages.push({name,exit:result.status});save();
  if(result.status!==0&&name!=="browser")throw Error("Check "+name+".log");
  return result.status;
 }
 try{
  stage("boundaries",["scripts/check-boundaries.mjs"]);
  for(const app of selection.apps)stage("build-"+app,[path.resolve("node_modules/vite/bin/vite.js"),"build"],path.resolve("apps",app));
  const code=stage("browser",["node_modules/@playwright/test/cli.js","test","--config","cycle.config.ts",...(selection.grep?["--grep",selection.grep]:[])]);
  const report=json(path.join(dir,"results.json"));
  manifest.tests=collect(report.suites);
  Object.assign(manifest,assess(selection,manifest.tests,code));
  if(source().sourceDigest!==manifest.sourceDigest)throw Error("Sources changed during this run");
  manifest.next=null;
 }catch(error){manifest.result="incomplete";manifest.error=String(error)}
 manifest.finished=new Date().toISOString();save();
 console.log(manifest.result,manifest.tests.map(t=>[t.title,t.status]),manifest.error??"");
 if(manifest.result!=="passed")process.exitCode=1;
}
if(action==="list")console.log({groups,scenes,all:"all browser tests"});
else if(action==="compare")console.log(JSON.stringify(compare(load(option("base")),load(option("candidate"))),null,2));
else if(["observe","resume","checkpoint"].includes(action))await run();
else throw Error("Use list, observe, checkpoint, resume or compare");
