import test from "node:test"
import assert from "node:assert/strict"
import {fmt,metrics} from "../src/live/process.ts"
const profile={target:100,nominal:100}
test("Coverage excludes invalid and pending measurements from pass rate",()=>{
 const k=metrics([{completed:1,result:{measured:null,decision:{}}},{completed:2}],profile)
 assert.deepEqual([k.Processed,k.Invalid,k.Unmeasured,k.Valid,fmt(k["Pass %"])],[2,1,1,0,"—"])
})
test("Statistical signals are independent of specification failures",()=>{
 const k=metrics([99,101].map((measured,i)=>({completed:i,result:{measured,decision:{},spc:{ooc:true,oos:false}}})),profile)
 assert.deepEqual([k.OOC,k.OOS,k.MAE,k.RMSE,k["Pass %"],k["Std dev"]],[2,0,1,1,100,Math.sqrt(2)])
})
test("Count completed wafers using non-nominal RF including held inputs",()=>{
 const applied={completed:110,input:100.0539,source:1}
 const held={completed:149,input:applied.input,source:null}
 const nominal={completed:71,input:100,source:null}
 const active={completed:null,input:99.913,source:3}
 assert.equal(metrics([nominal,applied,held],profile).Adjustments,2)
 assert.equal(metrics([active],profile).Adjustments,0)
 assert.equal(metrics([nominal],profile).Adjustments,0)
})
