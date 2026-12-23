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
await until(85)
await withBrowser(1600,1000,async page=>{
  await page.navigate(base+'/live#'+s.id)
  await page.waitFor(()=>!!document.querySelector('[data-object="etch-a"]'))
  const wait=delay
  const click=async sel=>{await page.waitFor(s=>document.querySelector(s)&&!document.querySelector(s).disabled,sel);await page.click(sel);await delay(300)}
   const action=a=>click('[data-action="'+a+'"]')
   const panel=p=>click('[data-panel="'+p+'"]')
   const select=async id=>{
     await page.evaluate(key=>{const d=document.querySelector('[data-object="'+key+'"]').closest('details');d.open=true},id)
     await click('[data-object="'+id+'"]')
   }
   const change=async (sel,value)=>{
     await page.waitFor(s=>document.querySelector(s)&&!document.querySelector(s).disabled,sel)
     await page.evaluate((s,v)=>{
       const e=document.querySelector(s)
       Object.getOwnPropertyDescriptor(Object.getPrototypeOf(e),'value').set.call(e,v)
       e.dispatchEvent(new Event(e.tagName==='SELECT'?'change':'input',{bubbles:true}))
     },sel,value)
     await wait(230)
   }

  try{
    await select('etch-a/ll')
    await page.waitFor(()=>!!document.querySelector('.ls-sub[data-inspector-station="etch-a/ll"]'))
    await action('interior')
    await page.waitFor(()=>document.querySelector('.tool-stage canvas')?.width>100)
    for(const name of ['robot-a','buf','ll','ch-a']){
      await click('.tool-stations [data-station="etch-a/'+name+'"] > button')
      await page.waitFor(k=>document.querySelector('.ls-title strong')?.textContent===k,'etch-a/'+name)
    }
    await click('.tool-stations [data-wafer="wafer-a"]')
    await page.waitFor(()=>document.querySelector('.ls-title strong')?.textContent==='wafer-a')
    await select('etch-a/ll')
    const get=()=>api('/'+s.id)
    let priorFault
    for(const [i,cause] of ['A','A','B'].entries()){
      await action('inject')
      await change('#fault-type','equipment-fault')
      await change('#fault-target','etch-a')
      await change('#fault-reason',cause)
      await action('submit-fault')
      await panel('faults')
      await page.waitFor(c=>!!document.querySelector('[data-fault="'+c+'"]'),cause)
      const row='[data-fault="A"] '
      if(i===0){
        priorFault=(await get()).state['equipment/etch-a'].faultHistory.at(-1).id
        for(const act of ['ack-fault','clear-fault']){
          await change(row+'input[placeholder]','checked A1')
          await click(row+'input[type=checkbox]')
          await click(row+'[data-action='+act+']')
          await page.waitFor(k=>!document.querySelector(k),row+'[data-action='+act+']')
        }
      }else if(i===1){
        const items=(await get()).state['equipment/etch-a'].faultHistory
        assert.equal(items.length,2)
        assert.notEqual(items.at(-1).id,priorFault)
        assert.equal(await page.evaluate(()=>document.querySelector('[data-fault="A"] [data-action=clear-fault]').disabled),true)
      }
    }
    assert.equal((await get()).business,'RecoveryRequired')
    await page.screenshot(dir+'/double.png')
    const live=await get()
    const first=live.faultCommits[live.state['equipment/etch-a'].faultHistory[1].id]
    await click('[data-fault="A"] td:first-child button:last-child')
    await page.waitFor(c=>Number(document.querySelector('main').dataset.commit)===c,first)
    await page.command('Page.reload')
    await delay(750)
    await page.waitFor(c=>Number(document.querySelector('main').dataset.commit)===c,first)
    await select('etch-a/ll')
    await action('interior')
    await page.waitFor(c=>document.querySelector('.tool-stage canvas')?.inspectWaferScene?.().commit===c,first)
    await panel('faults')
    for(const commit of [first-1,first+1]){
      await change('input[type=range]',String(commit))
      await page.waitFor(c=>Number(document.querySelector('main').dataset.commit)===c,commit)
      assert.equal(await page.evaluate(()=>!document.querySelector('[data-action=inject]:enabled,[data-action=clear-fault]:enabled,[data-action=ack-fault]:enabled')),true)
      await page.screenshot(dir+'/history-'+commit+'.png')
    }
    await action('return-live')
    assert.equal((await get()).revision,live.revision)
    await page.command('Page.reload')
    await delay(750)
    await page.waitFor(c=>Number(document.querySelector('main').dataset.commit)===c,live.commitSequence)
    await select('etch-a/ll')
    await action('interior')
    await panel('faults')
    assert.equal((await get()).revision,live.revision)
    const order=process.argv[4]||'AB'
    for(const cause of order){
      const row='[data-fault="'+cause+'"] '
      await change(row+'input[placeholder]','Verified '+cause)
      await click(row+'input[type=checkbox]')
      await click(row+'[data-action=clear-fault]')
      await page.waitFor(r=>!document.querySelector(r),row.trim())
      const frame=await get()
      assert.equal(frame.state['device-jobs/etch-a'].active.stage.isPaused,cause===order[0])
      assert.deepEqual(frame.state['equipment/etch-a'].faults,cause===order[0]?[order[1]]:[])
      await page.screenshot(dir+'/after-'+cause+'.png')
    }
    await action('interior')
    const prior=await get()
    await change('.fab-camera-control select','top')
    await page.waitFor(()=>document.querySelector('[data-viewport]')?.dataset.cameraMode==='top')
    await page.screenshot(dir+'/top.png')
    assert.equal((await get()).revision,prior.revision)
    await action('resume')
    for(let i=0;i<150;i++){s=await get();if(s.status==='Completed')break;await wait(100)}
    assert.equal(s.status,'Completed')
    assert.equal(s.metrics.production.linkedProcessingRunCount,2)
    assert.equal(s.auditPassed,true)
    await writeFile(dir+'/browser.json',JSON.stringify({id:s.id,status:s.status,metrics:s.metrics.production,errors:page.consoleMessages},null,2))
    await page.screenshot(dir+'/completed.png')
    assert.deepEqual(page.consoleMessages.filter(m=>m.severity==='error'),[])
  }catch(error){await page.screenshot(dir+'/failure.png');console.log(await page.evaluate(()=>[document.body.innerText.slice(0,380),document.querySelector(".ls-title")?.innerText,document.querySelector("dialog")?.innerText]));throw error}
})
