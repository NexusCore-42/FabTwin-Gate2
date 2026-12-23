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
const mes=()=>s.state['cim/mes']
async function proof(label){
 const q=base+'/'+s.id
 const n=s.commitSequence
 const past=await(await fetch(q+'/history/'+n)).json()
 const ref=await(await fetch(q+'/history-reference?commits='+n)).json()
 assert.ok(ref[n])
 assert.equal(past.historyProof,ref[n])
 assert.deepEqual(past.state,s.state)
 assert.deepEqual(past.production,s.production)
 assert.equal(past.business,s.business)
 assert.deepEqual(past.metrics,s.metrics)
 results.push({label,run:s.id,n,time:s.virtualTime,summary:s.production,proof:ref[n],lots:mes().lots.map(l=>l.status),cases:mes().recoveryCases})
 console.log(label,n,s.virtualTime,s.business,s.production.progressCapable,s.production.waiting,mes().lots.map(l=>l.status))
 await writeFile(out+'/classification-rc02.json',JSON.stringify(results,null,2))
}
await init() // PS-10
await post('create-lot',create)
await post('release-lot',{lotId:'idle',version:1})
await post('run-until',{until:140})
await proof('PS10')
assert.equal(s.business,'ProductionRunning')
assert.equal(s.production.progressCapable,1)
assert.equal(s.production.waiting,1)
assert.ok(tool().chambers[0].work)
await post('resume') // Continue via the real planner
assert.equal(s.status,'Completed')
assert.equal(mes().visits.length,2)
assert.equal(new Set(mes().visits.map(v=>v.lotId)).size,2)
assert.equal(s.metrics.production.completedLotCount,2)
await proof('PS10 completed')
await post('',{scenarioId:'mixed'})
await post('speed',{speed:100,accelerated:true})
await post('run-until',{until:65})
await proof('PS17')
assert.equal(s.business,'PartiallyRunning')
assert.equal(s.production.awaitingDisposition,1)
assert.equal(s.production.progressCapable,1)
assert.ok(s.state['equipment/etch-b'].chambers[0].work)
const held=structuredClone(s.state)
await post('checkpoint')
await post('restore')
assert.deepEqual(s.state,held)
await proof('PS17 restored')
await post('run-until',{until:120})
await proof('PS17 other completed')
assert.equal(s.business,'AwaitingDisposition')
assert.equal(s.production.completed,1)
const c=mes().recoveryCases[0]
assert.equal(c.status,'AwaitingDisposition')
await post('authorize-recovery',{caseId:c.id,action:c.allowedAction,version:c.version,operator:'engineer',reason:'Read back original evidence',confirmed:true})
await post('resume')
await proof('PS17 resolved')
assert.equal(s.status,'Completed')
assert.equal(mes().recoveryCases[0].status,'Closed')
assert.equal(s.metrics.production.completedLotCount,2)
assert.equal(s.metrics.production.linkedProcessingRunCount,3)
assert.equal(s.metrics.production.completedOperationVisitCount,2)
