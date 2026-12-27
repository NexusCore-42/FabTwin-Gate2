import test from "node:test"
import assert from "node:assert/strict"
import {schedule} from "../src/live/schedule.ts"

function frame(now, start, pausedUs=0){
  const time=microseconds=>({microseconds})
  const lot={definition:{id:"A",priority:1,carrier:{value:"F"},wafers:[{value:"W"}],routeId:"r",routeRevision:1},
    releasedAt:time(1),status:"InProduction",currentVisitId:"v2"}
  const mes={lots:[lot],routes:[{id:"r",revision:1,operations:[{recipeId:"A"},{recipeId:"B"}]}],
    visits:[{id:"v1",index:0,operationId:"clean",lotId:"A",readySince:time(1),startedAt:time(4)},
      {id:"v2",index:1,operationId:"film",lotId:"A",readySince:time(100),startedAt:time(102),status:"AwaitingInbound"}],
    scheduling:{policy:"FIFO",limits:[{from:"clean",to:"film",maxUs:20,warningPercent:80,action:"Warn"}],
      capabilities:[{tool:"e"},{tool:"f"}],
      intervals:start==null?[]:[{visit:"v2",tool:"e",start,setup:false,pausedUs}]},decisions:[],waits:[]}
  return schedule({virtualTime:now,state:{"cim/mes":mes,"material/ledger":{carriers:[{id:{value:"F"},location:{kind:"Oht",owner:"oht",slot:1}}]}}})
}
test("CQT includes post-dispatch wait and closes only on first processing, inclusive deadline",()=>{
  assert.equal(frame(115).windows[0].status,"Active")
  assert.equal(frame(116).windows[0].status,"Warning")
  assert.equal(frame(120).windows[0].left,0)
  assert.equal(frame(130,120).windows[0].status,"Satisfied")
  assert.equal(frame(130,121).windows[0].status,"Violated")
  assert.equal(frame(130).kpi.violations,1)
})
test("one WIP despite an active transport, no invented cycle time, tool-time denominator",()=>{
  const data=frame(119)
  assert.equal(data.rows[0].status,"In transport")
  assert.equal(data.kpi.wip,1)
  assert.equal(data.kpi.waferWip,1)
  assert.equal(data.kpi.makespan,null)
  assert.equal(data.kpi.cycle,null)
  assert.equal(data.kpi.queue,2.5)
  assert.equal(frame(200,120).kpi.utilization,20)
  assert.equal(frame(200,120,20).kpi.utilization,15)
})
