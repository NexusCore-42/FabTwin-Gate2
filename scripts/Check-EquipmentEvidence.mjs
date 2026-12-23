// Mutations are made only to detached observations. The server never accepts a modified snapshot.
import {isDeepStrictEqual} from 'node:util'
import assert from 'node:assert/strict'
import {randomUUID} from 'node:crypto'
import {writeFile,mkdir} from 'node:fs/promises'
import {setTimeout as delay} from 'node:timers/promises'
import {project,toolStations} from '../frontend/src/live/project.ts'
const [, ,port,out]=process.argv
const url='http://127.0.0.1:'+Number(port)+'/api/sessions'
await mkdir(out,{recursive:true})
async function call(path,data){
  const res=await fetch(url+path,data&&{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(data)})
  const body=await res.json()
  assert.equal(res.status,200,path+' '+body.error)
  assert.equal(body.auditPassed,true)
  return body
}
async function send(s,action,payload={}){
  let r=await call('/'+s.id+'/'+action,{commandId:randomUUID(),runId:s.id,expectedVersion:s.revision,payload})
  for(let i=0;i<800&&r.status==='Running';i++){await delay(100);r=await call('/'+r.id)}
  assert.notEqual(r.status,'Running')
  return r
}
const start=async speed=>send(await call('',{scenarioId:'interior'}),'speed',{speed,accelerated:speed===100})
const moving=await send(await start(100),'run-until',{until:42})
const fault=reason=>({operator:'inspector',equipmentId:'etch-a',reason})
const a=await send(moving,'equipment-fault',fault('A'))
const both=await send(a,'equipment-fault',fault('B'))
const resolve=(frame,cause)=>{const f=eqTool(frame).faultHistory.find(x=>x.cause===cause&&!x.clearedAt);return {confirmed:true,faultId:f.id,version:f.version}}
function eqTool(frame){return frame.state['equipment/etch-a']}
const held=await send(both,'equipment-recover',{...fault('verified A'),...resolve(both,'A'),cause:'A'})
const past=await call('/'+held.id+'/history/'+moving.commitSequence)
const after=await call('/'+held.id)
const saved=await send(after,'checkpoint')
const restored=await send(saved,'restore')
const stale=await send(restored,'run-until',{until:60})
const released=await send(stale,'equipment-recover',{...fault('verified B'),...resolve(stale,'B'),cause:'B'})
const end=await send(await send(released,'speed',{speed:100,accelerated:true}),'resume')
const run=async speed=>send(await start(speed),'start')
const fast=await run(100),normal=await run(10)
const eq=f=>f.state['equipment/etch-a'],flight=f=>eq(f).robots[0].transfer
const ledger=f=>f.state['material/ledger'],same=isDeepStrictEqual
const stations=toolStations(project(past),'etch-a')
await writeFile(out+'/frames.json',JSON.stringify({moving,a,both,held,past,after,saved,restored,stale,released,end,normal,fast}))
const results=[]
function check(label,data,test,corrupt){
 const id='INV-3DR-'+String(results.length+1).padStart(2,'0')
 assert.ok(test(data),id+' '+label)
 const copy=structuredClone(data)
 corrupt(copy)
 assert.ok(!test(copy),id+' accepted counterexample')
 results.push({id,label,positive:true,mutationDetected:true})
}
const t=flight(moving),l=ledger(moving)
check('registered wafer identities',l.wafers,w=>w.length===ledger(end).wafers.length&&new Set(w.map(x=>x.id.value)).size===w.length&&w.every(x=>ledger(end).wafers.some(y=>y.id.value===x.id.value)),w=>w.pop())
check('exclusive physical slots',l.wafers,w=>new Set(w.map(x=>JSON.stringify(x.location))).size===w.length,w=>w[0].location=w[1].location)
check('reservation owner',l.waferReservations,r=>r.length===1&&r[0].id===t.reservationId&&same(r[0].destination,t.destination)&&same(r[0].wafer,t.wafer),r=>r[0].id+='-orphan')
check('effector custody',l.wafers,w=>w.some(x=>same(x.id,t.wafer)&&same(x.location,t.effector)&&x.version===t.waferVersion),w=>w.find(x=>same(x.id,t.wafer)).location=t.destination)
check('B remains after A',eq(held),e=>same(e.faults,['B'])&&e.faultHistory.filter(f=>!f.clearedAt).length===1,e=>e.faults=[])
check('no movement under interlock',flight(held),x=>x.isPaused&&!flight(released).isPaused,x=>x.isPaused=false)
check('preserve remaining time',flight(stale),x=>x.remaining.microseconds===t.due.microseconds-moving.virtualTime&&flight(released).due.microseconds===stale.virtualTime+x.remaining.microseconds,x=>x.remaining.microseconds++)
check('old completion has no effect',flight(stale),x=>same(x,flight(held))&&x.version>t.version,x=>x.version=t.version)
check('settlement and process count',end.metrics.production,x=>x.linkedProcessingRunCount===2&&x.completedOperationVisitCount===1&&x.completedLotCount===1,x=>x.completedOperationVisitCount++)
check('host cannot move wafer during hold',ledger(stale),x=>same(x,l),x=>x.wafers[0].location=t.destination)
check('commit projection',stations,x=>x.flatMap(s=>s.wafers).filter(w=>same(w.id,t.wafer)).length===1&&x.some(s=>s.key==='etch-a/robot-a'&&s.motion?.wafer===t.wafer.value),x=>x.find(s=>s.motion).motion=undefined)
check('restore state',restored.state,x=>same(x,saved.state),x=>delete x['equipment/etch-a'])
check('history is read only',after,x=>x.revision===held.revision&&same(x.state,held.state)&&same(past.state,moving.state),x=>x.revision++)
check('speed-independent final state',normal,x=>!!x.stateHash&&x.stateHash===fast.stateHash&&same(x.metrics,fast.metrics),x=>x.stateHash='changed')
check('identified recovery owner',held,x=>x.blockers.some(b=>b.equipment==='etch-a'&&b.action&&b.reason)&&eq(x).faultHistory.every(f=>f.raisedBy&&f.commandId),x=>x.blockers=[])
check('legal progress',end,x=>x.status==='Completed'&&x.business==='Completed'&&!x.pendingCount,x=>x.status='Paused')
await writeFile(out+'/checks.json',JSON.stringify(results,null,2))
console.log(results.length,'real observation checks and detached negative controls')
