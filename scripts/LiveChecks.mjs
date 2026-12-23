import {strict as assert} from 'node:assert'
import {setTimeout as delay} from 'node:timers/promises'
import {mkdir,writeFile} from 'node:fs/promises'
import {randomUUID} from 'node:crypto'
const base = 'http://127.0.0.1:'+Number(process.argv[2] || 7319)+'/api/sessions'
const output = process.argv[3] || 'artifacts/gate3c/api/'+Date.now()
await mkdir(output,{recursive:true})
const samples = []
async function request(path='',body,expected=200){
  const start=performance.now()
  const res=await fetch(base+path,body?{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(body)}:{})
  const text=await res.text()
  samples.push({op:path.split('/').at(-1)||'create',elapsed:performance.now()-start,bytes:Buffer.byteLength(text),status:res.status})
  assert.equal(res.status,expected,path+' '+text.slice(0,280))
  return JSON.parse(text)
}
const create=scenarioId=>request('',{scenarioId})
const read=s=>request('/'+s.id)
const intent=(s,payload)=>({runId:s.id,expectedVersion:s.revision,commandId:randomUUID(),payload})
const send=(s,a,p={},status=200)=>request('/'+s.id+'/'+a,intent(s,p),status)
async function finish(s,until){
  s=await send(s,until?'run-until':'start',until?{until}:{})
  const t=Date.now()
  while(s.status==='Running'){
    assert.ok(Date.now()-t<3600000)
    await delay(s.scenarioId==='six'?20000:100)
    s=await read(s)
  }
  assert.notEqual(s.status,'Faulted',s.error)
  return s
}
const fast=s=>send(s,'speed',{speed:100,accelerated:true})
const mes=s=>s.state['cim/mes']
async function save(s,label){
  const summary={id:s.id,scenario:s.scenarioId,status:s.status,business:s.business,commit:s.commitSequence,
    audit:s.auditPassed,stateHash:s.stateHash,metrics:s.metrics.production,domainMetrics:s.metrics,cases:mes(s).recoveryCases}
  console.log(label,s.status,s.business,s.id,s.commitSequence,s.stateHash)
  await writeFile(output+'/'+label+'.json',JSON.stringify(summary,null,2))
  assert.equal(s.auditPassed,true)
}
if(process.argv[4]==='six'){
 const s=await finish(await fast(await create('six')))
 await save(s,'six')
 assert.equal(s.status,'Completed')
 assert.equal(s.metrics.production.linkedProcessingRunCount,1800)
 assert.equal(s.metrics.production.completedLotCount,6)
 assert.equal(s.metrics.production.completedWaferCount,150)
 assert.equal(new Set(mes(s).visits.map(v=>v.id)).size,72)
 assert.equal(mes(s).visits.length,72)
 assert.equal(s.state['cim/mcs'].orders.length,144)
 assert.ok(s.state['cim/mcs'].orders.every(o=>o.status==='Completed'))
}else{
 const original=await create('single')
 const a=await finish(await fast(original))
 await save(a,'fast')
 assert.equal(a.status,'Completed')
 const boundary=await finish(await fast(await create('single')),4)
 assert.equal(boundary.virtualTime,4)
 assert.equal(boundary.status,'Paused')
 const atFour=await request('/'+boundary.id+'/history/'+boundary.commitSequence)
 assert.equal(atFour.virtualTime,4)
 await send(atFour,'step',{},409)
 assert.equal((await read(boundary)).commitSequence,boundary.commitSequence)
 const event=await send(boundary,'step')
 const delta=await request('/'+boundary.id+'?since='+boundary.revision)
 assert.equal(delta.delta,true)
 assert.deepEqual({...boundary.state,...delta.state},event.state)
 await send(event,'stop')
 for(const speed of [1,10]){
   let s=await create('single')
   s=await send(s,'speed',{speed})
   s=await finish(s)
   await save(s,'speed-'+speed)
   assert.equal(s.stateHash,a.stateHash)
 }
 let b=await create('single')
 b=await send(b,'start')
 await delay(800)
 b=await send(b,'pause')
 await delay(200)
 assert.equal((await read(b)).commitSequence,b.commitSequence)
 const next=await send(b,'step-commit')
 assert.equal(next.commitSequence,b.commitSequence+1)
 const saved=await send(next,'checkpoint')
 const fork=await send(saved,'restore')
 assert.notEqual(fork.id,saved.id)
 assert.deepEqual(fork.state,saved.state)
 for(const [run,name] of [[await read(saved),'resume'],[fork,'fork']]){
   const done=await finish(await fast(run))
   assert.equal(done.stateHash,a.stateHash)
   await save(done,name)
 }
 const archive=await send(a,'archive')
 assert.equal(archive.status,'Archived')
 await send(archive,'start',{},409)
 const past=await request('/'+a.id+'/history/'+original.commitSequence)
 assert.deepEqual(past.state,original.state)
 assert.equal((await read(a)).stateHash,a.stateHash)
 const m=await create('manual')
 const lot={lotId:'live-a',carrierId:'foup-a',product:'product-a',routeId:'route-a',routeRevision:1,quantity:2}
 await send(m,'create-lot',{...lot,quantity:3},400)
 const add=intent(m,lot)
 const created=await request('/'+m.id+'/create-lot',add)
 assert.equal(mes(created).lots[0].status,'Created')
 assert.equal((await request('/'+m.id+'/create-lot',add)).commitSequence,created.commitSequence)
 await send(m,'step',{},409)
 await request('/'+m.id+'/start',{...intent(created,{}),runId:a.id},400)
 const released=await send(created,'release-lot',{lotId:'live-a',version:1})
 const resumed=await send(await send(released,'checkpoint'),'restore')
 const done=await finish(await fast(resumed))
 await save(done,'manual')
 assert.equal(done.status,'Completed')
 for(const name of ['carrier','equipment','loaded','partial','communication','contention']){
   let s=await finish(await fast(await create(name)))
   await save(s,name)
   if(name==='carrier'){
     assert.equal(s.business,'AwaitingDisposition')
     assert.equal(s.metrics.production.linkedProcessingRunCount,0)
   }
   if(name==='equipment'||name==='loaded'){
     assert.equal(s.business,'RecoveryRequired')
     if(name==='loaded'){
       const e=s.state['amhs/fleet'].executions.find(e=>e.phase==='RecoveryRequired')
       assert.ok(e)
       s=await send(s,'oht-recover',{vehicleId:e.vehicleId})
       s=await send(s,'recover-transport',{orderId:e.demand.orderId})
     }else {
       const f=s.state['equipment/etch-a'].faultHistory.find(i=>!i.clearedAt&&i.chamber?.value==='ch-a')
       s=await send(s,'chamber-recover',{equipmentId:'etch-a',chamberId:'ch-a',operator:'test',reason:'inspected',confirmed:true,faultId:f.id,version:f.version})
     }
     s=await finish(s)
     await save(s,name+'-recovered')
     assert.equal(s.status,'Completed')
     assert.equal(s.metrics.production.linkedProcessingRunCount,2)
   }
   if(name==='partial'){
     for(const action of ['MaterialInspection','ControlledTermination']){
       const c=mes(s).recoveryCases[0]
       assert.equal(c.allowedAction,action)
       s=await send(s,'authorize-recovery',{caseId:c.id,action,version:c.version,operator:'engineer',reason:'Inspect affected wafers',confirmed:true})
     }
     s=await finish(s)
     await save(s,'terminated')
     assert.equal(s.business,'Failed')
     assert.equal(s.metrics.production.completedOperationVisitCount,0)
   }
   if(name==='communication'){
     const c=mes(s).recoveryCases[0]
     s=await send(s,'authorize-recovery',{caseId:c.id,action:c.allowedAction,version:c.version,operator:'engineer',reason:'Read back original evidence',confirmed:true})
     s=await finish(s)
     await save(s,'authorized')
     assert.equal(s.status,'Completed')
   }
 }
}
await writeFile(output+'/timings.json',JSON.stringify(samples,null,2))
