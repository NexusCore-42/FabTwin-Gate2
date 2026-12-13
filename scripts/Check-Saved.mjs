// Run after a restart with a single-lot checkpoint and archive from LiveChecks.
import {strict as assert} from 'node:assert'
import {randomUUID} from 'node:crypto'
import {writeFile} from 'node:fs/promises'
const base='http://127.0.0.1:'+Number(process.argv[2]||7319)+'/api/sessions'
const sessions=await (await fetch(base)).json()
const find=status=>sessions.find(s=>s.scenarioId==='single' && s.status===status)
const read=async path=>{
  const response=await fetch(base+'/'+path)
  assert.equal(response.status,200)
  return response.json()
}
const saved=await read(find('Saved').id)
const archive=await read(find('Archived').id)
const action=async (s,name,status)=> {
  const response=await fetch(base+'/'+s.id+'/'+name,{method:'POST',headers:{'content-type':'application/json'},
    body:JSON.stringify({commandId:randomUUID(),runId:s.id,expectedVersion:s.revision,payload:{}})})
  assert.equal(response.status,status)
  return response.json()
}
await action(saved,'start',409)
await action(archive,'step',409)
const past=await read(archive.id+'/history/'+archive.commitSequence)
assert.deepEqual(past.state,archive.state)
assert.equal(past.stateHash,archive.stateHash)
const restored=await action(saved,'restore',200)
assert.notEqual(saved.id,restored.id)
assert.deepEqual(saved.state,restored.state)
assert.equal(saved.commitSequence,restored.commitSequence)
await action(restored,'stop',200)
const report={saved:saved.id,restored:restored.id,commit:saved.commitSequence,archive:archive.id,hash:past.stateHash,readOnly:true}
console.log(report)
if(process.argv[3])await writeFile(process.argv[3],JSON.stringify(report,null,2))
