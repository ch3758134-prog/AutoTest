import {expect,it} from "vitest";
import {composeEngineering} from "../../apps/engineering/src/composition.js";
import {composeProduction} from "../../apps/production/src/composition.js";
import {buildExample} from "../../apps/engineering/src/Example.js";
import type {DemoProject} from "@autotest/contracts";

it("hands off explicit files only, never shares the editor or replaces station content on save",async()=>{
 const a=composeEngineering("web-dev","web-outbox");
 const p=composeProduction("","web-receiver","web-settings","web-outbox");
 const isolated=composeProduction("","web-other","web-other-settings","separate-outbox");
 try{
  expect(a).not.toHaveProperty("receive");
  expect(p).not.toHaveProperty("send");
  const file=buildExample();
  const saved=await a.runtime.projects.importJson(a.runtime.scope,JSON.stringify(file));
  expect(saved.ok).toBe(true);
  expect(await p.receive!()).toEqual([]);
  await a.send!(file.projectId);
  const [item]=await p.receive!();
  expect(await isolated.receive!()).toEqual([]);
  expect(item?.name).toBe(file.name);
  expect(JSON.parse(item!.text)).toEqual(file);
  expect(await p.runtime.projects.list(p.runtime.scope)).toMatchObject({ok:true,value:[]});
  expect((await p.runtime.projects.importJson(p.runtime.scope,item!.text)).ok).toBe(true);
  const edit=await a.runtime.projects.save(a.runtime.scope,{...file,name:"调试改名"});
  expect(edit.ok).toBe(true);
  expect((await p.receive!())[0]?.text).toBe(item!.text);
  await a.send!(file.projectId);
  const files=await p.receive!();
  expect(files).toHaveLength(1);
  expect(files[0]?.name).toBe("调试改名");
  const line=await p.runtime.projects.get(p.runtime.scope,file.projectId);
  expect(line.ok&&line.value.name).toBe(file.name);
  const empty:DemoProject={...file,cases:[]};
  await a.runtime.projects.save(a.runtime.scope,empty);
  await expect(a.send!(file.projectId)).rejects.toThrow(/用例/);
  expect((await p.receive!())[0]?.text).toBe(files[0]!.text);
 }finally{await Promise.all([a.runtime.shutdown(),p.runtime.shutdown(),isolated.runtime.shutdown()])}
});
