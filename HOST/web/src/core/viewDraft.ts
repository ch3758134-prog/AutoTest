import { useEffect } from 'react';
import { z } from 'zod';

type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;
type Kind='uds'|'flash'|'keys'|'manual'|'dbc';
const reply=z.object({value:z.unknown().nullable()});

export async function readViewDraft(request:Request,kind:Kind,token:string) {
  return reply.parse(await request('view.draftRead',{kind,token,value:null})).value;
}
export async function clearViewDraft(request:Request,kind:Kind,token:string) {
  await request('view.draftClear',{kind,token,value:null});
}

// Cache only presentation input. The corresponding save command still performs
// all domain validation and revision checks. A rejected cache is visible.
export function useViewDraft(request:Request,kind:Kind,token:string|null,dirty:boolean,value:unknown,
  onError:(message:string)=>void,onSaved:(message:string)=>void) {
  const serialized=JSON.stringify(value);
  useEffect(()=>{
    if(!token||!dirty||!serialized)return;
    let active=true;
    const timer=setTimeout(()=>{
      void request('view.draftWrite',{kind,token,value:JSON.parse(serialized) as unknown})
        .then(()=>{if(active)onSaved('临时草稿已保留，尚未保存。');})
        .catch(e=>{if(active)onError('临时草稿未确认，请核对输入。'+String(e));});
    },200);
    return ()=>{active=false;clearTimeout(timer);};
  },[request,kind,token,dirty,serialized,onError,onSaved]);
}
