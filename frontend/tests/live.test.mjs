import test from "node:test"
import assert from "node:assert/strict"
import {canSend,mergeFrame,project} from "../src/live/project.ts"
import {segmentProgress} from "../src/app/replay.ts"
import {sceneNodes} from "../src/visualization/layout.ts"

const frame={id:"s",runId:"run-a",status:"Running",revision:4,commitSequence:2,virtualTime:16,
  state:{"cim/mes":{lots:[],visits:[]}},events:[{commitSequence:2,factIndex:0}]}
test("C01/C03 · historical, offline and archive command surfaces are read-only",()=>{
  assert.ok(canSend(frame,true,false))
  assert.ok(!canSend(frame,true,true))
  assert.ok(!canSend({...frame,status:"Archived"},true,false))
  assert.ok(!canSend(frame,false,false))
})
test("C04 · delta retains unchanged modules, ignores stale arrivals and deduplicates facts by coordinate",()=>{
  const delta={...frame,delta:true,previousVersion:4,revision:7,commitSequence:5,state:{"material/ledger":{carriers:[]}},
    events:[...frame.events,{commitSequence:2,factIndex:1},{commitSequence:5,factIndex:0}]}
  const merged=mergeFrame(frame,delta)
  assert.ok(merged.state["cim/mes"])
  assert.deepEqual(merged.events,delta.events)
  assert.deepEqual(mergeFrame(merged,merged),merged)
  assert.throws(()=>mergeFrame(merged,delta),/delta base/)
  assert.equal(mergeFrame(merged,frame),merged)
  assert.throws(()=>mergeFrame(merged,{...delta,commitSequence:1}))
})
test("C01/C04 · no state leaks across a restore or a new session",()=>{
  const other={...frame,revision:1,runId:"run-b",events:[],state:{}}
  assert.deepEqual(mergeFrame(frame,other),other)
  assert.throws(()=>mergeFrame(frame,{...other,delta:true}))
  assert.throws(()=>mergeFrame(frame,{...frame,id:"s2",delta:true}))
  assert.throws(()=>mergeFrame(undefined,{...frame,delta:true}))
})
test("C05/C07 · OHT and carrier positions use committed permits and ledger only",()=>{
  const frozen={...frame,state:{
    "amhs/fleet":{
      definition:{nodes:[],segments:[],zones:[],endpoints:[]},
      vehicles:[{id:"oht",health:"Faulted",segment:"s1",executionId:"e",permit:{
        enteredAt:{microseconds:10},due:{microseconds:20},loaded:true,zones:["z"]
      }}],executions:[{id:"e",remainingTravel:{microseconds:6}}]
    },
    "material/ledger":{carriers:[{id:{value:"c"},location:{kind:"Oht",owner:"oht",slot:1}}],
      wafers:[{id:{value:"w"},location:{kind:"ChamberSlot",owner:"eq",position:"c1",slot:1}}]},
    "eap/host":{wafers:[{wafer:{value:"w"},location:{kind:"CarrierSlot",owner:"c",slot:1}}]}
  }}
  const before=JSON.stringify(frozen)
  for(const time of [16,20,100]){
    const {replay}=project({...frozen,virtualTime:time})
    assert.deepEqual(replay.occupied.get("z"),["oht"])
    assert.deepEqual(replay.occupied.get("s1"),["oht"])
    assert.equal(segmentProgress(replay.states.get("oht"),time),.4)
    assert.equal(replay.states.get("c").location.owner,"oht")
    assert.equal(replay.states.get("w").location.owner,"eq")
  }
  assert.equal(JSON.stringify(frozen),before)
})
test("The schematic ring follows track connections independently of sorted node IDs",()=>{
  const topology={nodes:["s","b","q","a"].map(id=>({id})),
    segments:["sa","ab","bq","qs"].map(([from,to])=>({from,to})),
    endpoints:[{kind:"StockerSlot",nodeId:"s"}]}
  const layout=sceneNodes(topology)
  assert.deepEqual(layout,sceneNodes({...topology,nodes:topology.nodes.slice().reverse()}))
})
