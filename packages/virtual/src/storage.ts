export interface KeyValueStore { get<T>(key:string):Promise<T|undefined>; put<T>(key:string,value:T):Promise<void>; delete(key:string):Promise<void>; entries<T>(prefix:string):Promise<readonly (readonly [string,T])[]>; }
const memory=new Map<string,Map<string,unknown>>();
export class MemoryStore implements KeyValueStore{
 private values:Map<string,unknown>;constructor(readonly namespace:string){let v=memory.get(namespace);if(!v){v=new Map();memory.set(namespace,v);}this.values=v;}
 async get<T>(key:string){return this.values.get(key) as T|undefined}
 async put<T>(key:string,value:T){this.values.set(key,structuredClone(value))}
 async delete(key:string){this.values.delete(key)}
 async entries<T>(prefix:string){return [...this.values.entries()].filter(([k])=>k.startsWith(prefix)).map(([k,v])=>[k,v as T] as const)}
}
export class IndexedDbStore implements KeyValueStore{
 private dbPromise:Promise<IDBDatabase>;
 constructor(readonly namespace:string){this.dbPromise=new Promise((resolve,reject)=>{const request=indexedDB.open(`autotest-ui-rebuild:${namespace}`,1);request.onupgradeneeded=()=>request.result.createObjectStore("entries");request.onsuccess=()=>resolve(request.result);request.onerror=()=>reject(request.error??new Error("IndexedDB open failed"));});}
 private async tx(mode:IDBTransactionMode,run:(store:IDBObjectStore)=>IDBRequest){const db=await this.dbPromise;return await new Promise<unknown>((resolve,reject)=>{const t=db.transaction("entries",mode);const request=run(t.objectStore("entries"));request.onsuccess=()=>resolve(request.result);request.onerror=()=>reject(request.error??new Error("IndexedDB request failed"));});}
 async get<T>(key:string){return await this.tx("readonly",s=>s.get(key)) as T|undefined}
 async put<T>(key:string,value:T){await this.tx("readwrite",s=>s.put(structuredClone(value),key))}
 async delete(key:string){await this.tx("readwrite",s=>s.delete(key))}
 async entries<T>(prefix:string){const db=await this.dbPromise;return await new Promise<readonly (readonly [string,T])[]>((resolve,reject)=>{const out:(readonly [string,T])[]=[];const request=db.transaction("entries","readonly").objectStore("entries").openCursor();request.onsuccess=()=>{const cursor=request.result;if(!cursor){resolve(out);return;}const key=String(cursor.key);if(key.startsWith(prefix))out.push([key,cursor.value as T]);cursor.continue();};request.onerror=()=>reject(request.error??new Error("IndexedDB cursor failed"));});}
}
export function createStore(namespace:string):KeyValueStore{return typeof indexedDB==="undefined"?new MemoryStore(namespace):new IndexedDbStore(namespace);}
