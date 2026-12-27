import assert from 'node:assert/strict'
import {readFile,mkdir,writeFile} from 'node:fs/promises'
import {randomUUID,createHash} from 'node:crypto'
import {setTimeout as wait} from 'node:timers/promises'
import {execFileSync} from 'node:child_process'
const base='http://127.0.0.1:'+Number(process.argv[2]||7319)+'/api/sessions'
const dir='artifacts/gate3d/verify-'+randomUUID()
console.log(dir)
await mkdir(dir,{recursive:true})
const reports={}
async function request(path,body) {
  const res=await fetch(base+path,body&&{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(body)})
  assert.equal(res.status,200)
  return res.json()
}
for(const [scenarioId,file] of [['single','gate3b_single_lot'],['interior','gate3d_internal_transfer'],['cluster','gate3d2_cluster']]){
  const cli=(...args)=>execFileSync('dotnet',['src/FabTwin.Server/bin/Release/net10.0/FabTwin.Cli.dll',...args],{stdio:['ignore','ignore','inherit']})
  const prefix=dir+'/'+scenarioId
  cli('gate3b-run','scenarios/acceptance/'+file+'.yaml',prefix+'.jsonl','--report-dir',prefix)
  const reference=JSON.parse(await readFile(prefix+'/production-summary.json','utf8'))
  let s=await request('',{scenarioId})
  async function send(action,payload){
    s=await request('/'+s.id+'/'+action,{commandId:randomUUID(),expectedVersion:s.revision,runId:s.id,payload})
  }
  await send('speed',{speed:100,accelerated:true})
  await send('start',{})
  for(let i=0;i<400&&s.status==='Running';i++){await wait(100);s=await request('/'+s.id)}
  assert.equal(s.status,'Completed',s.error)
  const journal='artifacts/gate3c/sessions/'+s.id+'/events.jsonl'
  const sha=async file=>createHash('sha256').update(await readFile(file)).digest('hex')
  const hash=await sha(journal)
  assert.equal(hash,await sha(prefix+'.jsonl'))
  cli('gate3b-replay',journal,'--report-dir',prefix+'-replay')
  const replay=JSON.parse(await readFile(prefix+'-replay/production-summary.json','utf8'))
  assert.equal(s.auditPassed,true)
  for(const run of [reference,replay]){
    assert.equal(run.invariantsPassed,true)
    assert.equal(s.stateHash,run.stateHash)
    assert.equal(s.commitSequence,run.commitSequence)
    assert.deepEqual(s.metrics,run.metrics)
  }
  reports[scenarioId]={id:s.id,hash,commit:s.commitSequence,stateHash:s.stateHash,metrics:s.metrics.production,audit:true,replay:true}
  console.log(scenarioId,s.commitSequence,hash)
}
await writeFile(dir+'/comparison.json',JSON.stringify(reports,null,2))
