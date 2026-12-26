import {inspectProgram,type DemoProject,type ProjectPort,type Scope,type Id} from "@autotest/contracts";
import {createStore} from "./storage.js";

export interface ProjectFile {
 readonly projectId:Id;
 readonly updatedAt:number;
 readonly name:string;
 readonly count:number;
 readonly text:string;
}

// Only the exchange file crosses this boundary. Each app keeps its own runtime and database.
export const browserExchange="virtual-project-files-v1";

export function browserSender(namespace:string,projects:ProjectPort,scope:Scope){
 const files=createStore(namespace);
 return async(projectId:Id)=>{
  const content=await projects.exportJson(scope,projectId);
  if(!content.ok)throw new Error(content.error.message);
  const p=JSON.parse(content.value) as DemoProject;
  const issue=inspectProgram(p).errors[0];
  if(issue)throw new Error(issue);
  const file:ProjectFile={projectId:p.projectId,name:p.name,updatedAt:p.updatedAt,count:p.cases.length,text:content.value};
  const key="export/"+p.projectId;
  const previous=await files.get<ProjectFile>(key);
  if(previous&&previous.updatedAt>p.updatedAt)throw new Error("已有更新的工程，请重新打开后再交接");
  await files.put(key,file);
  return file;
 };
}
export function browserReceiver(namespace:string){
 const files=createStore(namespace);
 return async()=>{
  const rows=await files.entries<ProjectFile>("export/");
  return rows.map(([,file])=>file).sort((a,b)=>b.updatedAt-a.updatedAt);
 };
}
