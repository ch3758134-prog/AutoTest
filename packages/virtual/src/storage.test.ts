import { describe,expect,it } from "vitest";
import { MemoryStore } from "./storage.js";
describe("isolated store",()=>{it("keeps namespaced records separate",async()=>{const a=new MemoryStore("storage-a"),b=new MemoryStore("storage-b");await a.put("project/1",{name:"A"});expect(await a.get("project/1")).toEqual({name:"A"});expect(await b.get("project/1")).toBeUndefined();});});
