import {withBrowser} from './studio-browser.mjs'
import assert from 'node:assert/strict'
import {mkdir,writeFile} from 'node:fs/promises'
import {randomUUID} from 'node:crypto'
import {setTimeout as wait} from 'node:timers/promises'

const [, ,port,out]=process.argv
const base='http://127.0.0.1:'+Number(port)
await mkdir(out,{recursive:true})
async function api(path,data){
  const r=await fetch(base+'/api/sessions'+path,data&&{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(data)})
  assert.ok(r.ok,path+' '+r.status+' '+(!r.ok?await r.text():''))
  return r.json()
}
let s=await api('',{scenarioId:'cluster'})
const get=path=>api('/'+s.id+path)
async function send(action,payload={}){
  s=await api('/'+s.id+'/'+action,{commandId:randomUUID(),runId:s.id,expectedVersion:s.revision,payload})
  for(let i=0;s.status==='Running'&&i<500;i++){await wait(50);s=await get('')}
  assert.ok(s.auditPassed)
}
const results=[]
const equipment=()=>s.state['equipment/etch-a']
await send('speed',{speed:100,accelerated:true})
await withBrowser(1440,900,async page=>{
  async function inspect(label){
    if(results.at(-1)?.scene.session!==s.id){
      await page.navigate(base+'/live?inspect='+label+'#'+s.id)
      await page.waitFor(()=>!!document.querySelector('[data-object="etch-a"]'))
      await page.evaluate(()=>document.querySelector('[data-object="etch-a"]').click())
      await page.waitFor(()=>!!document.querySelector('[data-action=interior]:enabled'))
      await page.click('[data-action=interior]')
    }
    await page.waitFor(([id,n])=>{
      const scene=document.querySelector('.tool-stage canvas')?.inspectWaferScene?.()
      return scene?.session===id&&scene.commit===n
    },[s.id,s.commitSequence])
    const scene=await page.evaluate(()=>({
      ...document.querySelector('.tool-stage canvas').inspectWaferScene(),
      ...document.querySelector('.cluster-state').dataset
    }))
    const env=equipment().environment
    assert.equal(scene.session,s.id)
    assert.equal(scene.pressure,env.pressure)
    assert.equal(scene.door,env.door)
    assert.equal(scene.forks.length,4)
    assert.equal(scene.permit,env.permit?.operation)
    assert.equal(scene.unverified,String(label==='fault'||label==='restored'))
    if(env.permit){
      const id=env.permit.robot.value
      const blade=scene.blades.find(b=>b.robot===id)
      assert.equal(blade.resource,'etch-a/'+id)
      const carried=scene.wafers.find(w=>w.id===env.permit.wafer.value)
      assert.equal(carried.resource,blade.resource)
      assert.ok(Math.hypot(...blade.anchor.map((v,i)=>v-carried.world[i]))<1e-5)
    }
    const loc=s.state['material/ledger'].wafers.find(w=>w.id.value==='wafer-a').location
    const wafer=scene.wafers.filter(w=>w.id==='wafer-a')
    assert.equal(wafer.length,1)
    assert.equal(wafer[0].resource,'etch-a/'+loc.position)
    assert.ok(wafer[0].visible&&wafer[0].world.every(Number.isFinite))
    await page.screenshot(out+'/'+label+'.png')
    const n=s.commitSequence
    const ref=await get('/history-reference?commits='+n),past=await get('/history/'+n)
    assert.ok(ref[n])
    assert.equal(past.historyProof,ref[n])
    assert.deepEqual(past.state,s.state)
    assert.equal((await get('')).revision,s.revision)
    results.push({label,scene})
    console.log(label,n,env.pressure,env.door,loc.position)
  }
  for(const until of [84,97,114,131]){
    await send('run-until',{until})
    await inspect(String(until))
  }
  const actor={operator:'reviewer',equipmentId:'etch-a',reason:'End effector inspection',confirmed:true}
  await send('equipment-fault',actor)
  await inspect('fault')
  assert.deepEqual(results.at(-1).scene.wafers.map(w=>w.world),results.at(-2).scene.wafers.map(w=>w.world))
  const prior=s
  const fault=equipment().faultHistory.at(-1)
  const rejected=await fetch(base+'/api/sessions/'+s.id+'/clear-fault',{method:'POST',
    headers:{'content-type':'application/json'},body:JSON.stringify({commandId:randomUUID(),runId:s.id,
      expectedVersion:s.revision,payload:{...actor,faultId:fault.id,version:fault.version}})})
  assert.ok([400,409,422].includes(rejected.status))
  s=await get('')
  assert.deepEqual(s.state,prior.state)
  for(const lang of ['zh-CN','ja','en']){
    await page.click('.ls-settings')
    await page.click('#ls-language button[lang="'+lang+'"]')
    await page.waitFor(code=>document.documentElement.lang===code,lang)
    assert.ok(await page.evaluate(()=>document.querySelector('.cluster-state strong')?.textContent))
    await page.screenshot(out+'/'+lang+'.png')
  }
  await send('checkpoint')
  await send('restore')
  await send('speed',{speed:100,accelerated:true})
  await inspect('restored')
  await page.click('[data-panel="faults"]')
  await page.waitFor(()=>!!document.querySelector('[data-action="ack-fault"]'))
  for(const action of ['ack-fault','clear-fault']){
    if(action==='clear-fault'){
      await page.waitFor(()=>!!document.querySelector('[data-fault] [role="status"]'))
      assert.ok(await page.evaluate(()=>document.querySelector('[data-action="clear-fault"]').disabled))
      await page.screenshot(out+'/acknowledged.png')
    }
    await page.evaluate(()=>{
      const reason=document.querySelector('[data-fault] input:not([type="checkbox"])')
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,"value").set.call(reason,"Verified held wafer and reservation")
      reason.dispatchEvent(new Event('input',{bubbles:true}))
      document.querySelector('[data-fault] input[type="checkbox"]').click()
    })
    await page.waitFor(key=>!!document.querySelector('[data-action="'+key+'"]:enabled'),action)
    if(action==='ack-fault')assert.ok(await page.evaluate(()=>document.querySelector('[data-action="clear-fault"]').disabled))
    await page.click('[data-action="'+action+'"]')
    await page.waitFor(key=>!document.querySelector('[data-action="'+key+'"]'),action)
    s=await get('')
    assert.ok(s.auditPassed)
    const incident=equipment().faultHistory.at(-1)
    assert.ok(action==='ack-fault'?incident.acknowledgedAt:incident.clearedAt)
  }
  for(const until of [158,223,240]){
    await send('run-until',{until})
    await inspect(String(until))
  }
  await send('resume')
  assert.equal(s.status,'Completed')
  assert.equal(s.metrics.production.linkedProcessingRunCount,2)
})
await writeFile(out+'/frames.json',JSON.stringify(results,null,2))
