import { readdir, readFile, writeFile, unlink } from "node:fs/promises";
import { join, relative, resolve } from "node:path";

const root=resolve(import.meta.dirname,"..");
const files=[];
async function walk(dir){for(const item of await readdir(dir,{withFileTypes:true})){const full=join(dir,item.name);if(item.isDirectory()){if(!["dist","node_modules","coverage","bin","obj"].includes(item.name))await walk(full);}else if(/\.[cm]?[jt]sx?$/.test(item.name))files.push(full);}}
for(const area of ["apps","packages"])await walk(join(root,area));
function importsOf(source){return[...source.matchAll(/(?:from\s*|import\s*\()\s*["']([^"']+)["']/g)].map(x=>x[1]);}
function areaOf(rel){const parts=rel.replaceAll("\\","/").split("/");return parts.length>1?`${parts[0]}/${parts[1]}`:parts[0]??"unknown";}
function forbidden(rel,spec){
 const bad=[];
 if(/^apps\/(engineering|production)\/src\//.test(rel)&&!/(?:\/composition|\.test)\.tsx?$/.test(rel)&&spec.startsWith("@autotest/virtual"))bad.push("only the application composition root may construct virtual services");
 if(spec.startsWith(".")){
  const target=relative(root,resolve(root,rel,"..",spec)).replaceAll("\\","/");
  if(areaOf(rel)!==areaOf(target)&&/^(apps|packages)\//.test(target))bad.push("use a public package entry, never another module's source path");
 }
 if(rel.startsWith("packages/contracts/")&&/(^react$|^react-dom$|^antd$|^vite$|@autotest\/(virtual|features|ui))/.test(spec))bad.push("contracts must remain framework and feature free");
 if(rel.startsWith("packages/virtual/")&&/(^react$|^react-dom$|^antd$|@autotest\/(features|ui)|^apps\/)/.test(spec))bad.push("virtual services must depend only on contracts and runtime libraries");
 if(rel.startsWith("packages/ui/")&&/@autotest\/(features|virtual)|^apps\//.test(spec))bad.push("shared UI must not depend on business features or app composition");
 if(rel.startsWith("packages/features/")&&spec.startsWith("@autotest/")&&!["@autotest/contracts","@autotest/ui"].some(x=>spec===x||spec.startsWith(x+"/")))bad.push("features may import only contracts and UI packages");
 if(rel.startsWith("apps/engineering/")&&spec.startsWith("@autotest/production"))bad.push("Engineering cannot import Production");
 if(rel.startsWith("apps/production/")&&spec.startsWith("@autotest/engineering"))bad.push("Production cannot import Engineering");
 if(rel.startsWith("hosts/windows/")&&/@autotest\/(features|virtual|ui)/.test(spec))bad.push("thin Windows host cannot import business UI");
 return bad;
}
function targetArea(spec){const match=spec.match(/^@autotest\/([^/]+)/);return match?`packages/${match[1]}`:undefined;}
function findCycle(graph){const visiting=new Set(),visited=new Set(),stack=[];let cycle;const visit=node=>{if(cycle||visited.has(node))return;if(visiting.has(node)){const at=stack.indexOf(node);cycle=[...stack.slice(at),node];return;}visiting.add(node);stack.push(node);for(const next of graph.get(node)??[])visit(next);stack.pop();visiting.delete(node);visited.add(node);};for(const node of graph.keys())visit(node);return cycle;}

const violations=[];const dependencyGraph=new Map();
for(const file of files){
 const rel=relative(root,file).replaceAll("\\","/");
 const source=await readFile(file,"utf8");
 const from=areaOf(rel);if(from.startsWith("packages/"))dependencyGraph.set(from,dependencyGraph.get(from)??new Set());
 for(const spec of importsOf(source)){
  for(const reason of forbidden(rel,spec))violations.push(`${rel} -> ${spec}: ${reason}`);
  const to=targetArea(spec);if(from.startsWith("packages/")&&to){const edges=dependencyGraph.get(from)??new Set();edges.add(to);dependencyGraph.set(from,edges);}
 }
}
const cycle=findCycle(dependencyGraph);
if(cycle)violations.push(`Package dependency cycle: ${cycle.join(" -> ")}`);

// Prove the import analyzer using an actual temporary source file and remove it in all cases.
const probePath=join(root,"packages","contracts","src",".boundary-negative-control.ts");
let importProbeRejected=false;
try{await writeFile(probePath,'import React from "react";\n');const probeSource=await readFile(probePath,"utf8");importProbeRejected=importsOf(probeSource).some(spec=>forbidden("packages/contracts/src/.boundary-negative-control.ts",spec).length>0);}finally{await unlink(probePath).catch(()=>undefined);}
const cycleProbe=findCycle(new Map([["packages/contracts",new Set(["packages/features"])],["packages/features",new Set(["packages/contracts"])]]));
if(!importProbeRejected)violations.push("Dependency boundary negative control did not reject an injected contracts -> React source file.");
if(!cycleProbe)violations.push("Dependency cycle negative control did not reject an injected package cycle.");
if(violations.length){console.error("Dependency boundary violations\n"+violations.join("\n"));process.exit(1);}
console.log(`Dependency boundaries passed for ${files.length} source files. Temporary contracts -> React import and injected package cycle were both rejected, then the temp source was removed.`);
