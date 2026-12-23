import assert from 'node:assert/strict'
import {randomUUID} from 'node:crypto'
import {setTimeout as delay} from 'node:timers/promises'
import {writeFile} from 'node:fs/promises'
const [port,out]=process.argv.slice(2)
const base='http://127.0.0.1:'+port+'/api/sessions'
let state
const results=[]
async function request(action,payload={},status=200,requestId=randomUUID()){
 const data=action?{commandId:requestId,runId:state.id,expectedVersion:state.revision,payload}:{scenarioId:'interior'}
 const url=action?base+'/'+state.id+'/'+action:base
 const res=await fetch(url,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)})
 const body=await res.json()
 assert.equal(res.status,status,action+' '+(body.error||''))
 if(status!==200)return
 state=body
 for(let i=0;i<400&&state.status==='Running';i++){
  await delay(50);state=await (await fetch(base+'/'+state.id)).json()
 }
 assert.equal(state.auditPassed,true)
}
const tool=()=>state.state['equipment/etch-a']
const stage=()=>state.state['device-jobs/etch-a'].active.stage
const fields={operator:'test',equipmentId:'etch-a',confirmed:true}
const add=reason=>request('equipment-fault',{...fields,reason})
const clear=(f,code=200)=>request('clear-fault',{...fields,faultId:f.id,version:f.version,reason:'Inspection confirmed'},code)
for(const order of ['AB','BA']){
 await request()
 await request('speed',{speed:100,accelerated:true})
 await request('run-until',{until:85})
 await add('A');await add('B')
 assert.equal(stage().isPaused,true)
 console.log('double fault',state.id,state.business,tool().faults)
 assert.equal(state.business,'RecoveryRequired')
 const first=tool().faultHistory.find(f=>f.cause===order[0])
 const other=tool().faultHistory.find(f=>f.cause===order[1])
 const paused=stage()
 await request('equipment-recover',fields,400)
 await clear({...first,id:'missing'},409)
 await clear({...first,version:0},409)
 await request('ack-fault',{...fields,faultId:first.id,version:first.version,reason:'Reviewed'})
 await clear(first,409)
 await clear({...first,version:2})
 assert.deepEqual(tool().faults,[other.cause])
 assert.deepEqual(stage(),paused)
 assert.deepEqual(tool().faultHistory.find(f=>f.id===other.id),other)
 await clear(first,409)
 await add(first.cause)
 const again=tool().faultHistory.find(f=>f.cause===first.cause&&!f.clearedAt)
 assert.notEqual(again.id,first.id)
 await clear(other)
 assert.deepEqual(stage(),paused)
 await request('maintenance-on',fields)
 await clear(again)
 assert.deepEqual(stage(),paused)
 await request('maintenance-off',fields)
 assert.equal(stage().isPaused,false)
 await request('resume')
 assert.equal(state.status,'Completed')
 assert.equal(state.metrics.production.linkedProcessingRunCount,2)
 assert.equal(state.metrics.production.completedOperationVisitCount,1)
 results.push({id:state.id,order,status:state.status,history:tool().faultHistory})
}
await request()
await request('speed',{speed:100,accelerated:true})
await request('run-until',{until:42})
await request('equipment-fault',{...fields,equipmentId:'etch-b',reason:'Independent'})
assert.equal(state.business,'ProductionRunning')
await add('Service')
assert.equal(state.business,'RecoveryRequired')
await clear(tool().faultHistory[0])
assert.equal(state.business,'ProductionRunning')
await request('resume')
assert.equal(state.status,'Completed')
assert.deepEqual(state.state['equipment/etch-b'].faults,['Independent'])
results.push({id:state.id,order:'independent',status:state.status})
await writeFile(out+'/fault-results.json',JSON.stringify(results,null,2))
