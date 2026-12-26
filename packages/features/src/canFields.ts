import type {SendFrameInput} from "@autotest/contracts";

type Fields={channel:"CAN0"|"CAN1";canId:string;extended:boolean;data:string};

export function canFields(input:Readonly<Record<string,unknown>>):Fields{
 const {canId,data,channel,extended}=input;
 return {
  channel:channel==="CAN0"?"CAN0":"CAN1",
  extended:extended===true,
  canId:typeof canId==="number"?canId.toString(16).toUpperCase():String(canId??""),
  data:Array.isArray(data)?data.map(x=>typeof x==="number"?x.toString(16).padStart(2,"0").toUpperCase():"?").join(" "):String(data??"")
 };
}

export function parseCanFields(draft:Fields):SendFrameInput|undefined{
 const raw=draft.canId.trim().replace(/^0x/i,"");
 if(!/^[0-9a-f]+$/i.test(raw))return;
 const canId=Number.parseInt(raw,16);
 if(canId>(draft.extended?0x1fffffff:0x7ff))return;
 const bytes=draft.data.trim().split(/[\s,]+/).filter(Boolean);
 if(!bytes.length||bytes.length>8||bytes.some(x=>!/^(?:0x)?[0-9a-f]{1,2}$/i.test(x)))return;
 return {channel:draft.channel,canId,extended:draft.extended,data:bytes.map(x=>Number.parseInt(x,16))};
}
