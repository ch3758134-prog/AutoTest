import assert from "node:assert/strict";
import test from "node:test";
import {select,assess,compare,collect} from "./ui-scenes.mjs";

const rows=collect([{suites:[{specs:[{file:"a",title:"扫码后改号",tests:[{results:[{status:"passed",duration:1}]}]}]}]}]);
const selection=select("station");
const ok={...assess(selection,rows,0),tests:rows,id:"one",group:"station",testDigest:"A",environment:"A"};
test("recognizes passes, missing routes, skipped cases and nonzero exit codes",()=>{
 assert.equal(ok.result,"passed");
 assert.equal(assess(selection,[],0).result,"incomplete");
 assert.equal(assess(select("foundation"),rows,0).result,"incomplete");
 assert.equal(assess(selection,[{...rows[0],status:"skipped"}],0).result,"incomplete");
 assert.equal(assess(selection,rows,1).result,"incomplete");
 assert.throws(()=>select("bogus"));
});
test("shows failures and refuses conclusions when the evidence changes",()=>{
 const failed=[{...rows[0],status:"failed"}];
 const bad={...ok,...assess(selection,failed,1),tests:failed,id:"two"};
 const delta=compare(bad,ok);
 assert.equal(delta.comparable,true);
 assert.equal(delta.changes[0].from,"failed");
 assert.equal(delta.changes[0].to,"passed");
 for(const update of [{environment:"B"},{testDigest:"B"},{tests:[]},{result:"incomplete"},{group:"project"}]){
  assert.equal(compare(bad,{...ok,...update}).comparable,false);
 }
});
