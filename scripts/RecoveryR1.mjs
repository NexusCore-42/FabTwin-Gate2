import assert from 'node:assert/strict'
import {randomUUID} from 'node:crypto'
import {writeFile} from 'node:fs/promises'
import {setTimeout as sleep} from 'node:timers/promises'
const [, ,port,out]=process.argv
const base='http://127.0.0.1:'+port+'/api/sessions'
let s
const results=[],requests=[]
const read=async()=> (await fetch(base+'/'+s.id)).json()
async function post(action,payload={},code=200,id=randomUUID(),version=s?.revision){
 const r=await fetch(action?base+'/'+s.id+'/'+action:base,{method:'POST',headers:{'Content-Type':'application/json'},
 body:JSON.stringify(action?{commandId:id,expectedVersion:version,runId:s.id,payload}:{scenarioId:'interior'})})
 const b=await r.json()
 requests.push({run:action?s.id:b.id,action:action||'create',commandId:action?id:undefined,version,payload,
   http:r.status,error:b.error,priorCommit:action?s.commitSequence:undefined,resultCommit:b.commitSequence})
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
let prior
for(const kind of ['equipment','chamber']){
 await init()
 const fields=kind==='chamber'?{...actor,chamberId:'ch-a'}:actor
 const legacy=kind+'-recover'
 const raise=async()=>{await post(kind+'-fault',fields);return tool().faultHistory.find(x=>!x.clearedAt)}
 const decision=f=>({...fields,confirmed:true,reason:'Inspection',cause:'A',faultId:f.id,version:f.version})
 const old=await raise()
 await post('clear-fault',decision(old))
 const next=await raise()
 assert.notEqual(next.id,old.id)
 const d=decision(next)
 for(const path of [legacy,'clear-fault','ack-fault']){
  for(const [change,code] of [[{confirmed:false},400],[{confirmed:undefined},400],[{operator:undefined},400],[{reason:''},400],[{operator:' '},400],[{faultId:undefined},400],[{version:0},409],[{faultId:old.id},409],[{cause:'wrong'},409],[{chamberId:'other'},409],[{equipmentId:'etch-b'},409]]){
   await post(path,{...d,...change},code)
  }
 }
 await post(legacy,{...decision(old),confirmed:false},400)
 if(prior)await post(legacy,{...d,faultId:prior},409)
 prior=next.id
 const id=randomUUID(),rev=s.revision
 await post('ack-fault',d,200,id)
 const seq=s.commitSequence
 await post('ack-fault',d,200,id,rev)
 assert.equal(s.commitSequence,seq)
 await post('ack-fault',{...d,reason:'other'},409,id,rev)
 await post(legacy,d,409)
 assert.equal(s.state['device-jobs/etch-a'].active.stage.isPaused,true)
 await post(legacy,{...d,version:2})
 assert.equal(tool().faultHistory.find(f=>f.id===next.id).reason,'Inspection')
 await post(legacy,{...d,version:2},409)
 await post('resume')
 assert.equal(s.status,'Completed')
 assert.equal(s.metrics.production.completedOperationVisitCount,1)
 assert.equal(s.metrics.production.linkedProcessingRunCount,2)
 results.push({kind,run:s.id,old:old.id,current:next.id,history:tool().faultHistory})
}
// Same scope in a second run. A foreign decision must fail even when cause and version match.
await init()
await post('equipment-fault',actor)
const local=tool().faultHistory[0]
for(const path of ['clear-fault','ack-fault','equipment-recover']){
 await post(path,{...actor,cause:'A',confirmed:true,version:local.version,faultId:results[0].current},409)
}
await post('clear-fault',{...actor,cause:'A',confirmed:true,version:local.version,faultId:local.id})
await writeFile(out+'/recovery-http.json',JSON.stringify(requests,null,2))
await writeFile(out+'/entries.json',JSON.stringify(results,null,2))
