import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { createInterface } from 'node:readline';
import { resolve } from 'node:path';
import { readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import type { BrowserContext, Page } from '@playwright/test';
const dist=resolve(import.meta.dirname,'../dist');
export async function attach(context:BrowserContext,page:Page,role:'desktop'|'production'='desktop') {
  const manifest=JSON.parse(await readFile(resolve(dist,'manifest.json'),'utf8')) as {buildId:string;files:Record<string,string>};
  const bytes=new Map<string,Buffer>();
  for(const [name,hash] of Object.entries(manifest.files)) {
    const data=await readFile(resolve(dist,name));
    if(createHash('sha256').update(data).digest('hex')!==hash) throw new Error('Resource hash mismatch: '+name);
    bytes.set('/'+name,data);
  }
  const child:ChildProcessWithoutNullStreams=spawn('dotnet',[
    resolve(import.meta.dirname,'../../tests/AutoTest.UiDriver/bin/Release/net10.0-windows/AutoTest.UiDriver.dll'),manifest.buildId,role
  ],{stdio:'pipe',windowsHide:true});
  let stderr='';child.stderr.on('data',b=>{stderr+=String(b).slice(0,2000);});
  const waiting:{resolve:(v:unknown)=>void;reject:(e:Error)=>void}[]=[];
  const traffic={sentBytes:0,receivedBytes:0,requests:0,events:0};
  const lines=createInterface({input:child.stdout});
  lines.on('line',line=>{
    traffic.receivedBytes+=Buffer.byteLength(line,'utf8');
    let parsed:unknown;
    try {parsed=JSON.parse(line);} catch { /* handled as a reply below */ }
    if(parsed && typeof parsed==='object' && 'kind' in parsed && parsed.kind==='event') {
      traffic.events++;
      void page.evaluate(data=>window.dispatchEvent(new CustomEvent('__autotest-test-event',{detail:data})),parsed).catch(()=>{});
      return;
    }
    const next=waiting.shift();if(!next) return;
    try {const value=JSON.parse(line) as {controlError?:string};if(value.controlError) next.reject(new Error(value.controlError)); else next.resolve(value);}
    catch(e){next.reject(e instanceof Error?e:new Error(String(e)));}
  });
  child.on('exit',code=>{for(const w of waiting.splice(0)) w.reject(new Error('Driver exited '+code+' '+stderr));});
  function send(value:unknown):Promise<unknown> {
    return new Promise((resolve,reject)=>{
      const line=JSON.stringify(value)+'\n';traffic.requests++;traffic.sentBytes+=Buffer.byteLength(line,'utf8');
      waiting.push({resolve,reject});child.stdin.write(line);
    });
  }
  await send({control:'init'});
  await context.route('**/*',async route=>{
    const req=route.request(), url=new URL(req.url());
    if(url.origin!=='https://autotest.example'||url.search||url.hash||req.isNavigationRequest()&&req.frame()!==page.mainFrame()) {
      await route.abort();return;
    }
    const data=bytes.get(url.pathname);
    if(!data){await route.abort();return;}
    const ext=url.pathname.split('.').pop();
    await route.fulfill({status:200,body:data,contentType:ext==='html'?'text/html; charset=utf-8':ext==='js'?'text/javascript':ext==='css'?'text/css':ext==='json'?'application/json':'application/octet-stream'});
  });
  await context.routeWebSocket('**/*',ws=>ws.close());
  await context.exposeBinding('__autoTestTransport',async (source,message:unknown)=>{
    if(source.frame!==page.mainFrame()||source.frame.url()!=='https://autotest.example/'+role+'.html')
      throw new Error('Untrusted frame');
    return await send({message});
  });
  await context.addInitScript(()=>{
    type Listener=(event:MessageEvent)=>void;
    const listeners=new Set<Listener>();
    window.addEventListener('__autotest-test-event',e=>{
      const event=new MessageEvent('message',{data:(e as CustomEvent<unknown>).detail});
      for(const listener of listeners)listener(event);
    });
    const port={
      postMessage(message:unknown) {
        const send=(window as unknown as {__autoTestTransport:(m:unknown)=>Promise<unknown>}).__autoTestTransport;
        void send(message).then(data=>{const event=new MessageEvent('message',{data});for(const l of listeners) l(event);});
      },
      addEventListener(_type:string,listener:Listener){listeners.add(listener);},
      removeEventListener(_type:string,listener:Listener){listeners.delete(listener);}
    };
    Object.defineProperty(window.chrome??(window as unknown as {chrome:object}).chrome,'webview',{value:port,configurable:true});
  });
  return {send,traffic,buildId:manifest.buildId,async close(){child.stdin.end();await new Promise<void>((resolve,reject)=>{
    if(child.exitCode!==null){resolve();return;}
    const timer=setTimeout(()=>{child.kill();reject(new Error('Driver did not exit'));},10000);
    child.once('exit',()=>{clearTimeout(timer);resolve();});
  });}};
}
