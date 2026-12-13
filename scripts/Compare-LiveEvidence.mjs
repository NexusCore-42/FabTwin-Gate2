import {readFile,writeFile} from 'node:fs/promises'
import {createReadStream} from 'node:fs'
import {createHash} from 'node:crypto'
import {strict as assert} from 'node:assert'
const [dir,network] = process.argv.slice(2)
const load=async path=>JSON.parse((await readFile(path,'utf8')).replace(/^\uFEFF/,''))
async function digest(path){
  const hash=createHash('sha256')
  for await(const chunk of createReadStream(path))hash.update(chunk)
  return hash.digest('hex')
}
const cli=await load(dir+'/cli/production-summary.json')
const reference=await digest(dir+'/cli.jsonl')
assert.equal(cli.invariantsPassed,true)
const reports={}
for(const label of ['fast','speed-1','speed-10','resume','fork','browser']){
  const data=await load(label==='browser'?network:dir+'/api/'+label+'.json')
  const path='artifacts/gate3c/sessions/'+data.id+'/events.jsonl'
  const hash=await digest(path)
  assert.equal(hash,reference,label+' journal mismatch')
  assert.equal(data.stateHash,cli.stateHash,label+' state mismatch')
  assert.equal(data.passed??data.audit,true)
  assert.deepEqual(data.production??data.metrics,cli.metrics.production)
  assert.deepEqual(data.domainMetrics,cli.metrics)
  reports[label]={session:data.id,hash}
}
const timings=await load(dir+'/api/timings.json')
const metrics={}
for(const op of ['create','start','pause','step-commit','checkpoint','restore','resume']){
  const values=timings.filter(x=>x.op===op&&x.status===200).map(x=>x.elapsed).sort((a,b)=>a-b)
  if(values.length)metrics[op]={samples:values.length,medianMs:values[Math.floor(values.length/2)],maxMs:values.at(-1)}
}
const summary={journalSha256:reference,stateHash:cli.stateHash,commitSequence:cli.commitSequence,reports,metrics}
console.log(JSON.stringify(summary,null,2))
await writeFile(dir+'/comparison.json',JSON.stringify(summary,null,2))
