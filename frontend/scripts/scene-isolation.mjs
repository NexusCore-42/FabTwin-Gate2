import {withBrowser} from './studio-browser.mjs'
import assert from 'node:assert/strict'
import {mkdir,writeFile,readFile} from 'node:fs/promises'
import {randomUUID,createHash} from 'node:crypto'
import {setTimeout as wait} from 'node:timers/promises'
const [, ,port,out]=process.argv
const base='http://127.0.0.1:'+Number(port)
await mkdir(out,{recursive:true})
async function api(path,data){
 const r=await fetch(base+'/api/sessions'+path,data&&{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(data)})
 assert.ok(r.ok,path+' '+r.status)
 return r.json()
}
let s
async function send(action,payload={}){
 s=await api('/'+s.id+'/'+action,{commandId:randomUUID(),runId:s.id,expectedVersion:s.revision,payload})
 for(let i=0;s.status==='Running'&&i<500;i++){await wait(80);s=await api('/'+s.id)}
 assert.ok(s.auditPassed)
}
async function open(page){
 await page.navigate(base+'/live#'+s.id)
 await page.waitFor(()=>!!document.querySelector('[data-object="etch-a"]'))
 await page.evaluate(()=>document.querySelector('[data-object="etch-a"]').click())
 await page.waitFor(()=>!!document.querySelector('[data-action=interior]:enabled'))
 await page.click('[data-action=interior]')
 return readScene(page)
}
async function readScene(page){
 await page.waitFor(([id,c])=>{
   const view=document.querySelector('.tool-stage canvas')?.inspectWaferScene?.()
   return view?.session===id&&view.commit===c
 },[s.id,s.commitSequence])
 return page.evaluate(()=>document.querySelector('.tool-stage canvas').inspectWaferScene())
}
async function start(){
 s=await api('',{scenarioId:'interior'})
 await send('speed',{speed:100,accelerated:true})
 await send('run-until',{until:42})
}
const results=[]
await withBrowser(1440,900,async page=>{
 await start()
 const first=await open(page)
 const actor={operator:'inspector',equipmentId:'etch-a',reason:'A'}
 await send('equipment-fault',actor)
 const fault=await readScene(page)
 const positions=v=>v.wafers.map(w=>[w.id,w.resource,w.world])
 assert.deepEqual(positions(first),positions(fault))
 for(const step of ['paused','restored']){
   if(step==='restored'){
     await send('checkpoint')
     await send('restore')
   }
   await page.command('Page.reload')
   await wait(750)
   const frame=await open(page)
   assert.deepEqual(positions(frame),positions(fault))
   assert.deepEqual(frame.forks,fault.forks)
   const actual=await api('/'+s.id)
   assert.equal(actual.revision,s.revision)
   assert.deepEqual(actual.state,s.state)
   assert.equal(actual.business,'RecoveryRequired')
   await page.screenshot(out+'/'+step+'.png')
 }
 const f=s.state['equipment/etch-a'].faultHistory[0]
 await send('clear-fault',{...actor,reason:'inspection',confirmed:true,faultId:f.id,version:f.version})
 await send('run-until',{until:56})
 const recovered=await readScene(page)
 assert.ok(recovered.wafers.some(w=>w.resource==='etch-a/buf'))
 await send('resume')
 assert.equal(s.status,'Completed')
 await writeFile(out+'/fault.json',JSON.stringify({first,fault,recovered,id:s.id}))
 for(const mode of ['normal','closed','unmounted','disconnected']){
   await start()
   await page.navigate('about:blank')
   const view=await open(page)
   assert.notEqual(view.session,first.session)
   if(mode==='closed')await page.click('[data-action=interior]')
   if(mode==='unmounted')await page.click('[data-action=render-scene]')
   if(mode==='disconnected')await page.navigate('about:blank')
   if(mode!=='normal')await page.waitFor(()=>!document.querySelector('.tool-stage canvas'))
   if(mode==='unmounted')assert.equal(await page.evaluate(()=>!!document.querySelector('canvas')),false)
   await send('resume')
   assert.equal(s.status,'Completed')
   const hash=createHash('sha256').update(await readFile('artifacts/gate3c/sessions/'+s.id+'/events.jsonl')).digest('hex')
   const proof={hash,stateHash:s.stateHash,metrics:s.metrics,commit:s.commitSequence}
   if(results.length)assert.deepEqual(proof,results[0].proof)
   results.push({id:s.id,mode,proof})
   await writeFile(out+'/modes.json',JSON.stringify(results,null,2))
 }
})
console.log(results.map(r=>[r.mode,r.proof.hash]))
