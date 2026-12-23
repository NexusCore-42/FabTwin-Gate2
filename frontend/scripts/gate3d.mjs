import {withBrowser} from './studio-browser.mjs'
import assert from 'node:assert/strict'
import {mkdir,writeFile} from 'node:fs/promises'
import {randomUUID} from 'node:crypto'
import {setTimeout as delay} from 'node:timers/promises'
const dir=process.argv[3]||'artifacts/gate3d/'+randomUUID()
await mkdir(dir,{recursive:true})
console.log(dir)
const base='http://127.0.0.1:'+Number(process.argv[2]||7319)
async function api(path,body){
  const r=await fetch(base+'/api/sessions'+path,body&&{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(body)})
  if(!r.ok)throw Error(await r.text())
  return r.json()
}
let s=await api('',{scenarioId:'interior'})
console.log(s.id)
const path='/'+s.id
async function send(name,payload={}){
  s=await api(path+'/'+name,{runId:s.id,expectedVersion:s.revision,commandId:randomUUID(),payload})
}
async function until(time){
  await send(time?'run-until':'resume',time?{until:time}:{})
  for(let i=0;i<200&&s.status==='Running';i++){await delay(80);s=await api(path)}
  assert.equal(s.auditPassed,true)
  if(time){assert.equal(s.status,'Paused',s.error);assert.equal(s.virtualTime,time)}
}
const samples=[]
await send('speed',{speed:100,accelerated:true})
await until(42)
await withBrowser(1280,720,async page=>{
  const open=async()=>{
  await page.navigate(base+'/live#'+s.id)
  await page.waitFor(()=>!!document.querySelector('[data-object="etch-a"]'))
  await page.evaluate(()=>document.querySelector('[data-object="etch-a"]').click())
  await page.waitFor(()=>!document.querySelector('[data-action=interior]').disabled)
  await page.click('[data-action=interior]')
  await page.waitFor(()=>document.querySelector('[data-tool="etch-a"] canvas')?.width>300)
  }
  await open()
  const phase=async (label,station,wafer='wafer-a')=>{
    await page.waitFor(c=>Number(document.querySelector('main').dataset.commit)===c,s.commitSequence)
    if([42,85,140].includes(s.virtualTime)){
      await page.command('Page.reload')
      await delay(650)
      await open()
      await page.waitFor(c=>Number(document.querySelector('main').dataset.commit)===c,s.commitSequence)
      assert.equal((await api(path)).revision,s.revision)
    }
    await page.waitFor(c=>document.querySelector('.tool-stage canvas')?.inspectWaferScene?.().commit===c,s.commitSequence)
    await delay(350)
    const sample=await page.evaluate(()=>({
      scene:document.querySelector('.tool-stage canvas').inspectWaferScene(),
      items:Array.from(document.querySelectorAll('[data-wafer]'),w=>[w.closest('[data-station]').dataset.station,w.dataset.wafer]),
      phase:document.querySelector('[data-phase]')?.dataset.phase,
      fraction:document.querySelector('.tool-stage canvas')?.dataset.transfer,
      overflow:document.documentElement.scrollWidth>innerWidth
    }))
    const view=sample.scene
    assert.deepEqual([view.session,view.run,view.scenario,view.equipment],[s.id,s.runId,s.scenarioId,'etch-a'])
    const ledger=s.state['material/ledger'].wafers
    assert.equal(view.wafers.length,2)
    assert.equal(new Set(view.wafers.map(w=>w.id)).size,2)
    assert.equal(view.forks.length,2)
    for(const m of view.wafers){
      const loc=ledger.find(w=>w.id.value===m.id).location
      assert.ok(m.visible&&m.parent&&m.uuid&&m.world.every(Number.isFinite))
      assert.equal(m.slot,loc.slot)
      if(loc.kind==='CarrierSlot')assert.equal(m.resource,s.state['material/ledger'].carriers.find(c=>c.id.value===loc.owner).location.owner)
      else assert.equal(m.resource,'etch-a/'+loc.position)
      if(loc.kind==='RobotEndEffector'){
        const center=m.world.map((_,i)=>(view.forks[0].world[i]+view.forks[1].world[i])/2)
        // Blade center is 0.66 from wrist, wafer center 1.02, fork top offset 0.028.
        const [,qy,,qw]=view.forks[0].rotation
        const expected=[center[0]+.36*(1-2*qy*qy),center[1]+.028,center[2]-.72*qw*qy]
        assert.ok(Math.hypot(...expected.map((c,i)=>c-m.world[i]))<1e-6)
      }
    }
    console.log(s.virtualTime,view.wafers)
    await page.screenshot(dir+'/'+s.virtualTime+'-'+label+'.png')
    assert.equal(sample.phase,label)
    assert.equal(sample.overflow,false)
    assert.equal(sample.items.length,2)
    assert.equal(new Set(sample.items.map(i=>i[1])).size,2)
    assert.ok(sample.items.some(([k,w])=>k===station&&w===wafer))
    samples.push({time:s.virtualTime,commit:s.commitSequence,...sample})
  }
  await phase('Transferring','etch-a/robot-a')
  assert.ok(Math.abs(Number(samples[0].fraction)-.4)<1e-6)
  await until(56);await phase('BufferIn','etch-a/buf')
  await until(85);await phase('PumpDown','etch-a/ll')
  await until(120);await phase('Stabilize','etch-a/ch-a')
  await until(140);await phase('Etch','etch-a/ch-a')
  await until(165);await phase('Purge','etch-a/ch-a')
  await until(196);await phase('Vent','etch-a/ll')
  await until(230);await phase('BufferOut','etch-a/buf')
  await until(260);await phase('Transferring','etch-a/robot-a','wafer-a-second')
  await send('speed',{speed:.5})
  await send('resume')
  await page.waitFor(()=>document.querySelector('main').dataset.status==='Running')
  const pos=()=>page.evaluate(()=>Number(document.querySelector('.tool-stage canvas').dataset.transfer))
  const a=await pos()
  await page.waitFor(previous=>Number(document.querySelector('.tool-stage canvas').dataset.transfer)>previous,a)
  const b=await pos()
  assert.ok(b>a)
  await send('pause')
  await page.waitFor(()=>document.querySelector('main').dataset.status==='Paused')
  await delay(250)
  const frozen=await pos()
  const robot=s.state["equipment/etch-a"].robots[0]
  assert.equal(frozen,1-(robot.transfer.due.microseconds-s.virtualTime)/robot.definition.transferDuration.microseconds)
  await delay(300)
  assert.equal(await pos(),frozen)
  await page.click('[data-action=render-scene]')
  await page.waitFor(()=>!document.querySelector('.tool-stage canvas,[data-viewport] canvas'))
  await send('speed',{speed:100,accelerated:true})
  await until()
  assert.equal(s.status,'Completed')
  assert.equal(s.metrics.production.linkedProcessingRunCount,2)
  assert.equal(s.metrics.production.completedOperationVisitCount,1)
  assert.equal(page.consoleMessages.filter(m=>m.severity==='error').length,0)
  await writeFile(dir+'/checks.json',JSON.stringify({id:s.id,a,b,frozen,samples,metrics:s.metrics,hash:s.stateHash,audit:s.auditPassed},null,2))
})
