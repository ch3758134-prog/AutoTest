// Synthetic CAN1 0x321, Intel U16, 0.01 A/bit. The source has no access to
// reference samples, tolerances, signal names or the requested verdict.
const left=[0,0,125,480,860,714,570,480,420,392,386,380,375,374,375,376,379,380,384,390,410,462,515,392,220,82,18,0,0,0,0];
export const motorPeriod=20;
export const motorDuration=(left.length-1)*motorPeriod;
export type VirtualPart="正常样件"|"左侧无电流"|"右侧电流偏高";
export function currentBytes(mask:number,tick:number,part:VirtualPart="正常样件"){
 const a=part!=="左侧无电流"&&(mask&1)?left[tick]??0:0;
 const b=mask&2?Math.round((left[tick-1]??0)*(part==="右侧电流偏高"?1.1:0.9)):0;
 return [a&255,a>>8,b&255,b>>8,mask&255,(mask>>8)&255,(mask>>16)&15,0];
}
