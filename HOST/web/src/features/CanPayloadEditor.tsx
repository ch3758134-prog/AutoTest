import { useEffect, useRef, useState } from 'react';
import { z } from 'zod';

const previewSchema=z.object({hex:z.string(),canEditSignals:z.boolean(),signals:z.array(z.object({
  name:z.string(),value:z.number(),unit:z.string(),minimum:z.number(),maximum:z.number()
}))});
type Preview=z.infer<typeof previewSchema>;
type Request=(name:string,payload?:unknown,mutate?:boolean)=>Promise<unknown>;

// A local frame draft only. Encoding and decoding run against the current C#
// DBC document; this component has no device command or transmission permission.
export function CanPayloadEditor({id,dlc,request}:{id:number;dlc:number;request:Request}) {
  const [hex,setHex]=useState('00'.repeat(dlc));
  const [preview,setPreview]=useState<Preview|null>(null);
  const [values,setValues]=useState<Record<string,string>>({});
  const [error,setError]=useState('');
  const sequence=useRef(0);
  async function update(raw:string,signal?:string,value?:number) {
    const n=++sequence.current;setError('');
    try {
      const result=previewSchema.parse(await request('dbc.preview',{id,hex:raw,signal:signal??null,value:value??null}));
      if(n!==sequence.current)return;
      setHex(result.hex);setPreview(result);
      setValues(Object.fromEntries(result.signals.map(s=>[s.name,String(s.value)])));
    } catch(e){if(n===sequence.current)setError(String(e));}
  }
  useEffect(()=>{void update('00'.repeat(dlc));return ()=>{sequence.current++;};},[id,dlc]);
  return <section className="payload-editor"><h3>CAN 数据预览</h3>
    <p className="caption">仅编辑本地帧草稿。发送须在获准的台架工作区单独执行。</p>
    <label>DATA (HEX)<input value={hex} onChange={e=>{sequence.current++;setHex(e.target.value);setPreview(null);}}/></label>
    <button onClick={()=>void update(hex)}>解析数据</button>
    {error&&<p role="alert">{error}</p>}
    {preview&&!preview.canEditSignals&&<p>复用报文请使用完整 HEX 数据。</p>}
    {preview?.canEditSignals&&<div className="payload-signals">{preview.signals.map(s=><div key={s.name}>
      <label>{s.name} {s.unit&&'· '+s.unit}<input type="number" step="any" min={s.minimum} max={s.maximum}
        value={values[s.name]??''} onChange={e=>setValues(v=>({...v,[s.name]:e.target.value}))}/></label>
      <button onClick={()=>{const raw=values[s.name]??'';const value=Number(raw);
        if(!raw.trim()||!Number.isFinite(value)){setError('请输入有限物理值。');return;}
        void update(preview.hex,s.name,value);}}>编码信号</button>
    </div>)}</div>}
  </section>;
}
