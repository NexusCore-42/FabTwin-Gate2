import test from "node:test"
import assert from "node:assert/strict"
import { caseSummary, engineeringEvents, evidenceTrace, incidents } from "../src/adapters/engineeringEvents.ts"

const data = {
  commits:[
    { at:5, eventId:"event:1", facts:[{type:"HostRequestSent",correlationId:"visit/A"}] },
    { at:5, eventId:"event:2", facts:[{type:"UnrelatedFaultLikeWord",correlationId:"visit/B"}] },
    { at:6, eventId:"event:3", parentCause:"event:1", facts:[
      {type:"HostRequestTimedOut",correlationId:"visit/A",causationId:"event:3"},
      {type:"RecoveryCaseOpened",evidence:{caseId:"case/A",version:1,status:"Investigating"}}] },
    { at:6, eventId:"event:4", parentCause:"fact/3/0", facts:[
      {type:"RecoveryCaseChanged",evidence:{caseId:"case/A",version:2,status:"AwaitingDisposition"}},
      {type:"LotProductionHeld",correlationId:"visit/A",subject:"lot/A",reason:"No evidence"}] },
    { at:9, facts:[{type:"RecoveryCaseClosed",evidence:{caseId:"case/A",version:3,status:"Closed"}}] },
    { at:9, command:"disposition", outcome:"Rejected", reason:"Stale", facts:[] },
  ],
  transactions:[{sequence:3,factIndex:0,request:{requestId:"start/A",equipment:{value:"eq/A"}}}],
}
const events = engineeringEvents(data)
const rows = incidents(events)

test("R1-16 · HostRequestTimedOut appears as a communication warning with its transaction", () => {
  const event = rows[0]
  assert.equal(event.eventType,"HostRequestTimedOut")
  assert.equal(event.category,"Communication")
  assert.equal(event.severity,"Warning")
  assert.equal(event.requiresAttention,true)
  assert.deepEqual(event.evidence.requestIds,["start/A"])
  assert.ok(event.objectIds.includes("eq/A"))
  assert.deepEqual(evidenceTrace(events,event).map(t => t.event.eventType),["HostRequestSent"])
})
test("R1-17 · LotProductionHeld is visible at the actual fact index, with the exact parent and no inferred loss", () => {
  const event = rows.find(e => e.eventType === "LotProductionHeld")
  assert.equal(event.category,"Production")
  assert.equal(event.severity,"Error")
  assert.equal(event.eventId,"fact/4/1")
  assert.equal(event.reason,"No evidence")
  assert.deepEqual(evidenceTrace(events,event).map(t => [t.event.eventType,t.link]), [
    ["HostRequestSent","Recorded parent"], ["HostRequestTimedOut","Recorded parent"],
  ])
})
test("case counts use only observed versions at the pinned commit, even at the same virtual time", () => {
  assert.equal(caseSummary(rows,3).Investigating,1)
  assert.deepEqual(caseSummary(rows,4),{Active:1,Investigating:0,Awaiting:1,Resolved:0})
  assert.deepEqual(caseSummary(rows,5),{Active:0,Investigating:0,Awaiting:0,Resolved:1})
  assert.equal(rows.find(e=>e.eventType==="RecoveryCaseClosed").requiresAttention,false)
})
test("command rejection is not a fact and unknown event names are not guessed from substrings", () => {
  assert.equal(rows.at(-1).factIndex,null)
  assert.equal(rows.at(-1).reason,"Stale")
  assert.ok(!rows.some(e=>e.eventType==="UnrelatedFaultLikeWord"))
})
