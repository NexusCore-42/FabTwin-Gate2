import {strict as assert} from 'node:assert'
import {createHash} from 'node:crypto'
import {createReadStream} from 'node:fs'
import {readFile,writeFile} from 'node:fs/promises'
const dir=process.argv[2]
const online=JSON.parse(await readFile(dir+'/six.json','utf8'))
const replay=JSON.parse(await readFile(dir+'/replay/production-summary.json','utf8'))
assert.equal(online.scenario,'six')
assert.equal(online.audit,true)
assert.equal(replay.invariantsPassed,true)
assert.equal(online.status,'Completed')
assert.equal(online.stateHash,replay.stateHash)
assert.equal(online.commit,replay.commitSequence)
assert.deepEqual(online.domainMetrics,replay.metrics)
assert.equal(online.metrics.completedLotCount,6)
assert.equal(online.metrics.completedWaferCount,150)
assert.equal(online.metrics.completedOperationVisitCount,72)
assert.equal(online.metrics.linkedProcessingRunCount,1800)
const hash=createHash('sha256')
let bytes=0
for await(const b of createReadStream('artifacts/gate3c/sessions/'+online.id+'/events.jsonl')){
  bytes+=b.length
  hash.update(b)
}
const comparison={id:online.id,commit:online.commit,bytes,sha256:hash.digest('hex'),stateHash:online.stateHash,
  audit:true,replayAudit:true,domainMetricsEqual:true,production:online.metrics}
console.log(comparison)
await writeFile(dir+'/comparison.json',JSON.stringify(comparison,null,2))
