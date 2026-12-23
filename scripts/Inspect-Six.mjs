import assert from 'node:assert/strict'
import {writeFile} from 'node:fs/promises'
const [, ,port,id,out]=process.argv
const f=await (await fetch('http://127.0.0.1:'+Number(port)+'/api/sessions/'+id)).json()
assert.equal(f.id,id)
assert.equal(f.status,'Completed')
assert.equal(f.auditPassed,true)
assert.equal(f.metrics.production.wip,0)
const s=f.state,mes=s['cim/mes'],fleet=s['amhs/fleet'],mat=s['material/ledger'],orders=s['cim/mcs'].orders
function unique(ids,n){
 assert.equal(ids.length,n)
 assert.equal(new Set(ids).size,n)
 assert.ok(ids.every(Boolean))
}
const key=p=>JSON.stringify([p.kind,p.owner,p.slot])
unique(mes.lots.map(l=>l.definition.id),6)
unique(mat.carriers.map(c=>c.id.value),6)
unique(mat.carriers.map(c=>key(c.location)),6)
unique(mat.wafers.map(w=>w.id.value),150)
unique(mat.wafers.map(w=>key(w.location)),150)
unique(mes.visits.map(v=>v.id),72)
unique(mes.visits.map(v=>v.lotId+'/'+v.index),72)
unique(orders.map(o=>o.demand.orderId),144)
unique(fleet.executions.map(e=>e.id),144)
unique(fleet.vehicles.map(v=>v.id),3)
assert.equal(mes.routes.length,2)
assert.equal(mes.tools.length,9)
assert.ok(!mes.recoveryCases?.some(c=>c.status!=='Closed'))
assert.equal(mat.waferReservations.length+mat.carrierReservations.length,0)
assert.ok(fleet.vehicles.every(v=>v.motion==='Idle'&&!v.executionId&&!v.segment&&!v.permit))
assert.ok(fleet.executions.every(e=>e.phase==='Completed'))
assert.ok(orders.every(o=>o.status==='Completed'))
for(const lot of mes.lots){
 assert.equal(lot.status,'Completed')
 const c=mat.carriers.find(c=>c.id.value===lot.definition.carrier.value)
 assert.ok(['StockerSlot','BufferSlot'].includes(c.location.kind))
 const finalVisit=mes.visits.filter(v=>v.lotId===lot.definition.id).sort((a,b)=>b.index-a.index)[0]
 assert.equal(key(c.location),key(finalVisit.completion.deliverySlot))
 assert.equal(key(c.location),key(lot.home))
 assert.equal(lot.definition.wafers.length,25)
 for(const w of lot.definition.wafers){
   const loc=mat.wafers.find(v=>v.id.value===w.value).location
   assert.equal(loc.kind,'CarrierSlot')
   assert.equal(loc.owner,c.id.value)
   assert.ok(loc.slot>=1&&loc.slot<=c.capacity)
 }
 assert.equal(mes.visits.filter(v=>v.lotId===lot.definition.id).length,12)
}
const runs=[]
for(const v of mes.visits){
 assert.equal(v.status,'Completed')
 assert.ok(v.completion)
 for(const orderId of [v.inboundOrderId,v.outboundOrderId])assert.ok(orders.some(o=>o.demand.orderId===orderId))
 const jobs=s['device-jobs/'+v.equipment.value]
 assert.ok(!jobs.active)
 const pj=jobs.processJobs.find(p=>p.id===v.processJobId)
 assert.equal(pj.controlId,v.controlJobId)
 assert.equal(pj.status,'Completed')
 assert.equal(jobs.controlJobs.find(c=>c.id===v.controlJobId).status,'Completed')
 assert.equal(pj.material.length,25)
 for(const pair of pj.material){
   const w=mat.wafers.find(w=>w.id.value===pair.wafer.value)
   assert.equal(key(w.location),key(pair.origin))
 }
 assert.equal(pj.processed.length,25)
 assert.equal(pj.processingRuns.length,25)
 runs.push(...pj.processingRuns)
}
unique(runs,1800)
for(const tool of mes.tools){
 const e=s['equipment/'+tool.equipment.value]
 assert.equal(e.faults.length,0)
 assert.ok(e.chambers.every(c=>c.faults.length===0))
 assert.ok(!(e.faultHistory??[]).some(f=>!f.clearedAt))
 assert.ok(e.robots.every(r=>!r.transfer))
 assert.ok(e.chambers.every(c=>!c.work))
 assert.ok(e.loadPorts.every(p=>!p.reservationId&&!p.handoffCarrier))
}
await writeFile(out+'/terminal.json',JSON.stringify({id,commit:f.commitSequence,stateHash:f.stateHash,metrics:f.metrics,
 lots:mes.lots,carriers:mat.carriers,wafers:mat.wafers,visits:mes.visits,orders,vehicles:fleet.vehicles,runs,
 waferReservations:mat.waferReservations,carrierReservations:mat.carrierReservations,tools:mes.tools.map(t=>s['equipment/'+t.equipment.value])},null,2))
console.log('Verified all lots, slots, jobs, tools, orders, fleet permits and reservations',f.commitSequence)
