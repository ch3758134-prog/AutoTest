import type {CaptureSample} from "@autotest/contracts";

// Return the zero samples on either side of the excursion. Only operate on
// complete current traces. Idle traces, gaps at the ends and other units stay manual.
export function currentWindow(samples:readonly CaptureSample[]){
 if(!samples.length||samples.some(s=>s.unit!=="A"))return;
 const byTime=new Map<number,number>();
 for(const sample of samples)byTime.set(sample.at,Math.max(byTime.get(sample.at)??0,Math.abs(sample.value)));
 const points=[...byTime].sort((a,b)=>a[0]-b[0]);
 const first=points.findIndex(([,a])=>a>0);
 let last=points.length-1;
 while(last>=0&&points[last]![1]===0)last--;
 if(first<=0||last<first||last+1>=points.length)return;
 return {start:points[first-1]![0],end:points[last+1]![0]};
}
