// Measure local HTTP and notification latency without inserting wall time into the engine.
import { strict as assert } from 'node:assert'
import { randomUUID } from 'node:crypto'
import { writeFile } from 'node:fs/promises'
const url = 'http://127.0.0.1:' + Number(process.argv[2] || 7319) + '/api/sessions'
const now = () => performance.now()
async function read(path, body) {
  const res = await fetch(url+path, body && {
    method:'POST', headers:{'content-type':'application/json'},body:JSON.stringify(body)
  })
  assert.equal(res.status,200)
  return res.json()
}
const start=now()
let frame=await read('',{scenarioId:'single'})
const createdMs=now()-start
const path='/'+frame.id
const controller=new AbortController()
const stream=(await fetch(url+path+'/stream',{signal:controller.signal})).body.pipeThrough(new TextDecoderStream()).getReader()
let pending=''
async function notice(version) {
  for(;;) {
    while(!pending.includes('\n\n')){
      const {done,value}=await stream.read()
      assert.ok(!done)
      pending+=value
    }
    const i=pending.indexOf('\n\n')
    const data=JSON.parse(pending.slice(0,i).split('data: ')[1])
    pending=pending.slice(i+2)
    if(data.revision>=version) return now()
  }
}
const timeout=setTimeout(()=>controller.abort(),30000)
try {
  const initialMs=(await notice(frame.revision))-start
  const samples=[]
  for(let n=0;n<12;n++){
    const before=frame
    const t=now()
    const push=notice(before.revision+1)
    frame=await read(path+'/step-commit',{commandId:randomUUID(),runId:before.id,expectedVersion:before.revision,payload:{}})
    const ack=now()
    assert.equal(frame.commitSequence,before.commitSequence+1)
    const arrival=await push
    const delta=await read(path+'?since='+before.revision)
    assert.deepEqual({...before.state,...delta.state},frame.state)
    samples.push({commit:frame.commitSequence,ackMs:ack-t,notificationMs:arrival-t,syncedMs:now()-t})
  }
  const result={id:frame.id,createdMs,initialMs,samples}
  console.log(result)
  if(process.argv[3]) await writeFile(process.argv[3],JSON.stringify(result,null,2))
} finally { clearTimeout(timeout); controller.abort() }
