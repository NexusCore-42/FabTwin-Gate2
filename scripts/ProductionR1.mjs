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
await post('',{scenarioId:'manual'})
await post('create-lot',{...create,carrierId:'foup-a'})
assert.equal(s.business,'WaitingForExternalInput')
log()
await init()
assert.equal(s.business,'ProductionRunning')
log()
await post('create-lot',create)
await post('equipment-fault',actor)
assert.equal(s.virtualTime,85)
assert.equal(s.business,'RecoveryRequired')
assert.equal(s.production.created,1)
assert.equal(s.production.progressCapable,0)
log()
const unchanged=structuredClone(s.state)
await post('transport',{...actor,carrierId:'foup-a',owner:'stock',slot:2},400)
assert.deepEqual(s.state,unchanged)
const past=await (await fetch(base+'/'+s.id+'/history/'+s.commitSequence)).json()
assert.deepEqual(past.production,s.production)
await post('checkpoint')
await post('restore')
assert.deepEqual(s.production,past.production)
const f=tool().faultHistory[0]
await post('clear-fault',{...actor,faultId:f.id,version:f.version,confirmed:true})
await post('speed',{speed:100,accelerated:true})
await post('resume')
assert.equal(s.business,'WaitingForExternalInput')
assert.equal(s.production.completed,1)
log()
await writeFile(out+'/production.json',JSON.stringify(results,null,2))
