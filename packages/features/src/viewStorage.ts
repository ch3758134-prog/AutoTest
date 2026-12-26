import type {Scope} from "@autotest/contracts";

// Lab session identities can be deterministic. Use object identity so a fresh
// runtime with the same seed does not inherit the previous experiment's input.
const labStores=new WeakMap<Scope,Map<string,string>>();
export function viewStorage(scope:Scope):Pick<Storage,"getItem"|"setItem">{
 if(scope.app!=="module-lab")return localStorage;
 const values=labStores.get(scope)??new Map<string,string>();
 labStores.set(scope,values);
 return {
  getItem:key=>values.get(key)??null,
  setItem:(key,value)=>{values.set(key,value)}
 };
}
