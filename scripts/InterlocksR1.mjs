import assert from 'node:assert/strict'
import {randomUUID} from 'node:crypto'
import {writeFile} from 'node:fs/promises'
import {setTimeout as sleep} from 'node:timers/promises'
const [, ,port,out]=process.argv
const base='http://127.0.0.1:'+port+'/api/sessions'
let s
const results=[]
const read=async()=> (await fetch(base+'/'+s.id)).json()
async function post(action,payload={},code=200,id=randomUUID(),version=s?.revision){
 const r=await fetch(action?base+'/'+s.id+'/'+action:base,{method:'POST',headers:{'Content-Type':'application/json'},
 body:JSON.stringify(action?{commandId:id,expectedVersion:version,runId:s.id,payload}:{scenarioId:payload.scenarioId??'interior'})})
 const b=await r.json()
 assert.equal(r.status,code,action+' '+JSON.stringify(payload)+' '+(b.error??''))
 if(code!==200){
  const fresh=await read()
  for(const key of ['state','revision','commitSequence','pendingCount','metrics','business','virtualTime'])assert.deepEqual(fresh[key],s[key],key)
  return
 }
 s=b
 for(let i=0;i<500&&s.status==='Running';i++){await sleep(50);s=await read()}
 assert.equal(s.auditPassed,true)
}
const tool=()=>s.state['equipment/etch-a']
const init=async()=>{await post();await post('speed',{speed:100,accelerated:true});await post('run-until',{until:85})}
const actor={equipmentId:'etch-a',operator:'reader',reason:'A'}

const create={...actor,lotId:'idle',routeId:'route-a',routeRevision:1,product:'product-a',priority:3,carrierId:'foup-b',autoRelease:false}
const log=()=>results.push({run:s.id,commit:s.commitSequence,time:s.virtualTime,state:s.production})
for(const interlock of ['maintenance-on','equipment-local']){
 await init()
 await post('equipment-fault',actor)
 const f=tool().faultHistory[0]
 await post(interlock,actor)
 await post('clear-fault',{...actor,faultId:f.id,version:f.version,confirmed:true})
 log()
 assert.equal(s.business,'RecoveryRequired')
 assert.equal(s.state['device-jobs/etch-a'].active.stage.isPaused,true)
 assert.equal(tool().faults.length,0)
}
await init()
await post('equipment-fault',actor)
await post('create-lot',create)
await post('release-lot',{lotId:'idle',version:1})
log()
assert.equal(s.business,'RecoveryRequired')
assert.equal(s.production.progressCapable,0)
await post('',{scenarioId:'six'})
await post('speed',{speed:100,accelerated:true})
await post('run-until',{until:330})
const jobs=Object.entries(s.state).filter(([key,j])=>key.startsWith('device-jobs/')&&j.active)
console.log('active',jobs.map(([k])=>k),s.production)
assert.ok(jobs.length>=2)
await post('equipment-fault',{...actor,equipmentId:jobs[0][0].slice('device-jobs/'.length)})
log()
console.log('mixed',s.production)
assert.equal(s.business,'PartiallyRunning')
assert.ok(s.production.progressCapable>0&&s.production.blockers.length>0)
for(const until of [470,676]){
await post('',{scenarioId:'six'})
await post('speed',{speed:100,accelerated:true})
await post('run-until',{until})
const vehicle=s.state['amhs/fleet'].vehicles.find(v=>v.executionId&&v.segment)
assert.ok(vehicle)
await post('oht-fault',{operator:'inspector',reason:'isolation',vehicleId:vehicle.id})
console.log('vehicle',until,s.production)
if(until===470){
 assert.ok(s.state['amhs/fleet'].vehicles.some(v=>v.motion==='WaitingForTraffic'))
 assert.ok(!Object.entries(s.state).some(([k,j])=>k.startsWith('device-jobs/')&&j.active))
 assert.equal(s.business,'RecoveryRequired')
}else{
 assert.ok(Object.entries(s.state).some(([k,j])=>k.startsWith('device-jobs/')&&j.active))
 assert.equal(s.business,'PartiallyRunning')
}
assert.ok(s.production.blockers.some(b=>b.action.startsWith('Recover transport')))
log()
}
await writeFile(out+'/interlocks.json',JSON.stringify(results,null,2))
