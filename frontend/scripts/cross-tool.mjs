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
await withBrowser(1280,720,async page=>{
 const inspect=async(frame,tool)=>{
   await page.evaluate(key=>document.querySelector('[data-object="'+key+'"]').click(),tool)
   await page.waitFor(([key,n])=>{
     const v=document.querySelector('.tool-stage canvas')?.inspectWaferScene?.()
     return v?.equipment===key&&v.commit===n
   },[tool,frame.commitSequence])
   const view=await page.evaluate(()=>document.querySelector('.tool-stage canvas').inspectWaferScene())
   assert.equal(view.session,frame.id)
   assert.equal(view.run,frame.runId)
   assert.equal(view.scenario,frame.scenarioId)
   const ledger=frame.state['material/ledger']
   const ports=frame.state['equipment/'+tool].loadPorts.map(p=>p.definition.id.value)
   const expected=[]
   for(const {id,location:p} of ledger.wafers){
     if(p.kind==='CarrierSlot'){
       const c=ledger.carriers.find(c=>c.id.value===p.owner)
       if(c.location.kind==='LoadPort'&&ports.includes(c.location.owner))expected.push([id.value,c.location.owner,p.slot])
     }else if(p.owner===tool)expected.push([id.value,p.owner+'/'+p.position,p.slot])
   }
   assert.deepEqual(view.wafers.map(w=>[w.id,w.resource,w.slot]).sort(),expected.sort())
   for(const w of view.wafers)assert.ok(w.visible&&w.uuid&&w.parent&&w.world.every(Number.isFinite))
   assert.equal(new Set(view.wafers.map(w=>w.id)).size,view.wafers.length)
   assert.equal(await page.evaluate(()=>document.querySelector('main').dataset.business),frame.business)
   results.push(view)
   console.log(view.equipment,frame.commitSequence,expected)
   await writeFile(out+'/views.json',JSON.stringify(results,null,2))
 }
 const seek=async frame=>{
   if(!await page.evaluate(()=>!!document.querySelector('input[type=range]'))){
     await page.evaluate(()=>Array.from(document.querySelectorAll('button[title]')).find(b=>b.textContent.startsWith('#')).click())
     await page.waitFor(()=>!!document.querySelector('input[type=range]'))
   }
   await page.evaluate(n=>{
     const e=document.querySelector('input[type=range]')
     Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(e,String(n))
     e.dispatchEvent(new Event('input',{bubbles:true}))
   },frame.commitSequence)
   await page.waitFor(c=>Number(document.querySelector('main').dataset.commit)===c,frame.commitSequence)
 }
 await start()
 await send('create-lot',{operator:'reader',reason:'queue',lotId:'idle',routeId:'route-a',routeRevision:1,product:'product-a',priority:3,carrierId:'foup-b',autoRelease:false})
 await send('release-lot',{lotId:'idle',version:1,operator:'reader',reason:'queue'})
 await send('run-until',{until:140})
 await open(page)
 await inspect(s,'etch-a')
 assert.equal(s.business,'ProductionRunning')
 assert.deepEqual(await page.evaluate(()=>document.querySelector('[data-production-summary]').textContent.match(/[0-9]+/g).map(Number)),[1,1,0])
 await page.navigate('about:blank')
 await start()
 const moving=s
 await send('run-until',{until:140})
 const etch=s
 await open(page)
 await page.evaluate(()=>document.querySelector('[data-wafer="wafer-a"]').click())
 await inspect(s,'etch-b')
 await inspect(s,'etch-a')
 await send('run-until',{until:260})
 const before=s
 await inspect(s,'etch-a')
 for(const h of [moving,etch]){
   await seek(h)
   await inspect(h,'etch-a')
   await inspect(h,'etch-b')
   await inspect(h,'etch-a')
 }
 await page.click('[data-action=return-live]')
 await inspect(s,'etch-b')
 await inspect(s,'etch-a')
 assert.equal((await api('/'+before.id)).revision,before.revision)
 await page.navigate('about:blank')
 s=await api('',{scenarioId:'mixed'})
 await send('speed',{speed:100,accelerated:true})
 await send('run-until',{until:65})
 await open(page)
 const mixed=s
 const summary=async()=>{
   await page.waitFor(()=>!!document.querySelector('[data-production-summary]'))
   const values=await page.evaluate(()=>document.querySelector('[data-production-summary]').textContent.match(/[0-9]+/g).map(Number))
   assert.deepEqual(values,[1,0,1])
 }
 await summary()
 await inspect(s,'etch-a')
 await inspect(s,'etch-b')
 assert.ok(results.at(-1).wafers.some(w=>w.id==='wafer-b'))
 await page.screenshot(out+'/mixed.png')
 await send('checkpoint')
 await send('restore')
 await page.navigate('about:blank')
 await open(page)
 await summary()
 await inspect(s,'etch-b')
 await send('run-until',{until:120})
 await inspect(s,'etch-b')
 const restoredPast=await api('/'+s.id+'/history/'+mixed.commitSequence)
 assert.deepEqual(restoredPast.state,mixed.state)
 await seek(restoredPast)
 await summary()
 await inspect(restoredPast,'etch-b')
 await page.click('[data-action=return-live]')
 await inspect(s,'etch-a')
 assert.equal((await api('/'+s.id)).revision,s.revision)
})
