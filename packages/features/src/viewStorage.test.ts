import {it,expect} from "vitest";
import {id,type Scope} from "@autotest/contracts";
import {viewStorage} from "./viewStorage.js";
it("keeps lab edits across remounts but not across runtimes with the same seed",()=>{
 const a:Scope={app:"module-lab",instanceId:id("same"),sessionId:id("same")};
 const b={...a};
 for(const key of ["draft","layout","diagnostic","wave"]){
  viewStorage(a).setItem(key,"one");
  viewStorage(b).setItem(key,"two");
  expect(viewStorage(a).getItem(key)).toBe("one");
  expect(viewStorage(b).getItem(key)).toBe("two");
  expect(viewStorage({...a}).getItem(key)).toBeNull();
  expect(localStorage.getItem(key)).toBeNull();
 }
});
