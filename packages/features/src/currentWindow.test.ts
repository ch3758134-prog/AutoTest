import {it,expect} from "vitest";
import {id} from "@autotest/contracts";
import {currentWindow} from "./currentWindow.js";
const trace=(values:number[],unit="A")=>values.map((value,index)=>({at:1000+20*index,value,unit,signalId:id("measured")}));
it("截取保留离零前和回零后的边界采样，原始时间不被改写",()=>{
 const raw=trace([0,0,0,2,4,1,0,0,0]);
 expect(currentWindow(raw)).toEqual({start:1040,end:1120});expect(raw).toHaveLength(9);
 expect(currentWindow(trace([0,0,-2,-1,0,0]))).toEqual({start:1020,end:1080});
});
it("不完整或无电流时保留原视图",()=>{
 for(const raw of [trace([0,0,0]),trace([2,1,0]),trace([0,1,2]),trace([0,1,0],"bar")])
  expect(currentWindow(raw)).toBeUndefined();
});
