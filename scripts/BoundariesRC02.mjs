import assert from 'node:assert/strict'
import {readFile,writeFile} from 'node:fs/promises'
const [, ,port,out]=process.argv
const load=async name=>JSON.parse(await readFile(out+'/'+name+'.json','utf8'))
const results=[]
const runs=[...(await load('entries')).map(r=>r.run),...(await load('fault-results')).slice(0,2).map(r=>r.id)]
for(const id of runs){
 const get=async path=>{
   const response=await fetch('http://127.0.0.1:'+Number(port)+'/api/sessions/'+id+path)
   assert.ok(response.ok)
   return response.json()
 }
 const before=await get('')
 const records=(await readFile('artifacts/gate3c/sessions/'+id+'/events.jsonl','utf8')).trim().split('\n')
   .map(s=>JSON.parse(s).payload.record).filter(Boolean)
 const targets=new Set([before.commitSequence])
 for(const r of records)for(const f of r.facts){
   if(f.type==='EquipmentFaultRecorded'){
     targets.add(r.commitSequence-1)
     targets.add(r.commitSequence)
   }
   if(['ChamberWorkResumed','ProcessingCompleted','RobotWaferTransferCompleted','OperationVisitCompleted','LotCompleted'].includes(f.type))
     targets.add(r.commitSequence)
 }
 const reference=await get('/history-reference?commits='+[...targets].join(','))
 for(const n of targets){
   const frame=await get('/history/'+n)
   assert.equal(frame.id,id)
   assert.equal(frame.commitSequence,n)
   assert.ok(frame.historyProof)
   assert.equal(frame.historyProof,reference[n])
   results.push({id,n,time:frame.virtualTime,proof:frame.historyProof,events:records[n-1].facts.map(f=>f.type)})
 }
 const after=await get('')
 for(const k of ['revision','commitSequence','state','metrics','pendingCount'])assert.deepEqual(after[k],before[k])
}
assert.ok(results.some(r=>r.events.includes('ProcessingCompleted')))
await writeFile(out+'/boundaries.json',JSON.stringify(results,null,2))
console.log(results.length,'verified historical frames')
