import {failure,success,type Outcome,type DbcDocument,type Id,type CanFrame} from "./index.js";
export function parseDbcSource(content:string,name:string,allocate:(kind:string)=>Id,now:number):Outcome<DbcDocument>{
 const messages:DbcDocument["messages"][number][]=[];let current:DbcDocument["messages"][number]|undefined;
 for(const raw of content.split(/\r?\n/)){const line=raw.trim();
  const bo=line.match(/^BO_\s+(\d+)\s+([^:]+):\s+(\d+)\s+(.+)$/);
  if(bo){const encoded=Number(bo[1]);const extended=(encoded&0x80000000)!==0;current={id:allocate("message"),name:bo[2]!.trim(),canId:extended?encoded&0x1fffffff:encoded,extended,dlc:Number(bo[3]),signals:[]};messages.push(current);continue;}
  const sg=line.match(/^SG_\s+([^\s:]+)(?:\s+[^:]+)?\s*:\s*(\d+)\|(\d+)@(0|1)([+-])\s*\(([-+\d.eE]+),\s*([-+\d.eE]+)\)\s*\[([-+\d.eE]+)\|([-+\d.eE]+)\]\s*"([^"]*)"/);
  if(sg&&current){current.signals=[...current.signals,{id:allocate("signal"),name:sg[1]!,startBit:Number(sg[2]),length:Number(sg[3]),byteOrder:sg[4]==="1"?"little":"big",factor:Number(sg[6]),offset:Number(sg[7]),minimum:Number(sg[8]),maximum:Number(sg[9]),unit:sg[10]!,isSigned:sg[5]==="-"}];}}
   if(!messages.length)return failure("invalid-input","未找到受支持的 BO_ 报文。当前支持常见 BO_/SG_ 定义，其他 DBC 扩展不会被静默忽略。");
 const document:DbcDocument={id:allocate("dbc"),name,revision:1,updatedAt:now,messages,rawText:content};
 return success(document);
}
export function decodeDbcMessage(message:DbcDocument["messages"][number],frame:CanFrame):Outcome<Readonly<Record<string,number>>>{
 if(frame.data.length<message.dlc)return failure("invalid-input","帧 DLC 短于 DBC 定义");
 const values:Record<string,number>={};
 for(const signal of message.signals){
  if(signal.length>64)return failure("unsupported","不支持超过 64 bit 的信号");
  let raw=0n;
  if(signal.byteOrder==="big"){
   let position=signal.startBit;
   for(let bit=0;bit<signal.length;bit++){
    const byte=Math.floor(position/8),bitInByte=position%8;
    if(byte>=frame.data.length)return failure("invalid-input","信号位超出 DATA 范围");
    raw=(raw<<1n)|BigInt((frame.data[byte]!>>(7-bitInByte))&1);
    position=bitInByte===0?position+15:position-1;
   }
  }else{
   for(let bit=0;bit<signal.length;bit++){
    const position=signal.startBit+bit,byte=Math.floor(position/8),bitInByte=position%8;
    if(byte>=frame.data.length)return failure("invalid-input","信号位超出 DATA 范围");
    if((frame.data[byte]!>>bitInByte)&1)raw|=1n<<BigInt(bit);
   }
  }
  let numeric=Number(raw);
  if(signal.isSigned&&(raw&(1n<<BigInt(signal.length-1))))numeric=Number(raw-(1n<<BigInt(signal.length)));
  values[signal.name]=numeric*signal.factor+signal.offset;
 }
 return success(values);
}
