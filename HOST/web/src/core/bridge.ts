import { z } from 'zod';
import { catalogSchema, canState, type CanState } from './contracts';
declare const __BUILD_ID__: string;
export const buildId = __BUILD_ID__;
export type Role = 'desktop' | 'production';
export type MessagePort = {
  postMessage: (message: unknown) => void;
  addEventListener: (type: 'message', handler: (event: MessageEvent) => void) => void;
  removeEventListener: (type: 'message', handler: (event: MessageEvent) => void) => void;
};
declare global { interface Window { chrome?: { webview?: MessagePort } } }
const reply = z.discriminatedUnion('ok', [
  z.object({v:z.literal(1),kind:z.literal('reply'),sessionId:z.string(),requestId:z.string(),ok:z.literal(true),result:z.unknown()}).strict(),
  z.object({v:z.literal(1),kind:z.literal('reply'),sessionId:z.string(),requestId:z.string(),ok:z.literal(false),error:z.object({code:z.string(),message:z.string()}).strict()}).strict()
]);
const segment = z.object({transfer:z.object({token:z.string().regex(/^[a-f0-9]{32}$/),
  sha256:z.string().regex(/^[a-f0-9]{64}$/),total:z.number().int().positive().max(8*1024*1024),
  offset:z.number().int().nonnegative(),data:z.string().max(90000)})}).strict();
export class BridgeError extends Error { constructor(public readonly code: string, message: string) { super(message); } }
export class Bridge {
  private session: string | null = null;
  private pending = new Map<string, { resolve:(v:unknown)=>void; reject:(e:Error)=>void; timer: ReturnType<typeof setTimeout> }>();
  private readonly port: MessagePort;
  private listeners = new Set<(state:CanState)=>void>();
  constructor() {
    const port = window.chrome?.webview;
    if (!port) throw new BridgeError('OFFLINE','宿主消息通道不可用。');
    this.port = port;
    port.addEventListener('message', this.receive);
  }
  private receive = (event: MessageEvent) => {
    const notification=z.object({v:z.literal(1),kind:z.literal('event'),sessionId:z.string(),
      streamId:z.string(),seq:z.string(),name:z.literal('can.snapshot'),
      scope:z.object({topic:z.literal('can')}),payload:canState}).safeParse(event.data);
    if(notification.success) {
      const n=notification.data;
      if(n.sessionId===this.session && n.streamId===n.payload.streamId && n.seq===n.payload.seq)
        for(const listener of this.listeners) listener(n.payload);
      return;
    }
    const parsed = reply.safeParse(event.data);
    if (!parsed.success) return;
    const r = parsed.data, item = this.pending.get(r.requestId);
    if (!item || (this.session !== null && r.sessionId !== this.session)) return;
    clearTimeout(item.timer); this.pending.delete(r.requestId);
    if (r.ok) item.resolve(r.result); else item.reject(new BridgeError(r.error.code, r.error.message));
  };
  async hello(role: Role) {
    const data = z.object({sessionId:z.string(),role:z.enum(['desktop','production']),buildId:z.string(),capabilities:z.array(z.string()),catalog:catalogSchema.nullable()}).parse(
      await this.request('ui.hello', { buildId, entry: role }));
    if (data.role !== role || data.buildId !== buildId) throw new BridgeError('STALE_SESSION','入口版本不匹配。');
    this.session = data.sessionId;
    return data;
  }
  private async readSegments(value:unknown):Promise<unknown> {
    const parsed=segment.safeParse(value);
    if(!parsed.success)return value;
    const first=parsed.data.transfer;
    if(first.offset!==0)throw new BridgeError('INVALID_MESSAGE','分段起点无效。');
    const bytes=new Uint8Array(first.total);
    let current=first,offset=0;
    while(true) {
      if(current.token!==first.token||current.sha256!==first.sha256||current.total!==first.total||
        current.offset!==offset)throw new BridgeError('STALE_REVISION','分段身份或偏移不匹配。');
      let raw:string;
      try {raw=atob(current.data);} catch {throw new BridgeError('INVALID_MESSAGE','分段编码无效。');}
      if(raw.length!==Math.min(65536,first.total-offset))throw new BridgeError('INVALID_MESSAGE','分段长度无效。');
      for(let i=0;i<raw.length;i++)bytes[offset+i]=raw.charCodeAt(i);
      offset+=raw.length;
      if(offset===first.total)break;
      current=segment.parse(await this.request('response.read',
        {token:first.token,sha256:first.sha256,offset})).transfer;
    }
    const digest=new Uint8Array(await crypto.subtle.digest('SHA-256',bytes));
    const hash=Array.from(digest,b=>b.toString(16).padStart(2,'0')).join('');
    if(hash!==first.sha256)throw new BridgeError('STALE_REVISION','分段内容校验失败。');
    return JSON.parse(new TextDecoder('utf-8',{fatal:true}).decode(bytes)) as unknown;
  }
  subscribeCan(listener:(state:CanState)=>void) {
    this.listeners.add(listener);
    return () => { this.listeners.delete(listener); };
  }
  request(name: string, payload?: unknown, scope?: unknown, baseRevision?: string, operationId?: string): Promise<unknown> {
    const requestId = crypto.randomUUID();
    const response=new Promise<unknown>((resolve,reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(requestId);
        if (!operationId) {reject(new BridgeError('OFFLINE','宿主等待超时。'));return;}
        // Ask for the original outcome without ever resending the write.
        void this.request('operation.get',{operationId},scope).then(value=>{
          const status=z.object({status:z.enum(['completed','unknown']),result:z.unknown().optional()}).parse(value);
          if(status.status==='completed'&&'result' in status) resolve(status.result);
          else reject(new BridgeError('OUTCOME_UNKNOWN','操作结果尚未确认，请重新读取文档。'));
        }).catch(()=>reject(new BridgeError('OUTCOME_UNKNOWN','无法确认操作结果，请重新读取文档。')));
      }, 15000);
      this.pending.set(requestId,{resolve,reject,timer});
      try {
        this.port.postMessage({v:1,kind:'request',requestId,name,...(this.session ? {sessionId:this.session} : {}),
          ...(payload !== undefined ? {payload} : {}), ...(scope !== undefined ? {scope} : {}),
          ...(baseRevision !== undefined ? {baseRevision} : {}), ...(operationId !== undefined ? {operationId} : {})});
      } catch (e) {
        clearTimeout(timer); this.pending.delete(requestId); reject(e instanceof Error ? e : new Error(String(e)));
      }
    });
    return name==='response.read'?response:response.then(value=>this.readSegments(value));
  }
  dispose() {
    this.port.removeEventListener('message',this.receive);
    for (const p of this.pending.values()) { clearTimeout(p.timer); p.reject(new BridgeError('STALE_SESSION','页面已关闭。')); }
    this.pending.clear(); this.listeners.clear(); this.session = null;
  }
}
