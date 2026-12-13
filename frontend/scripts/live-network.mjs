import assert from 'node:assert/strict'
import {mkdir,writeFile} from 'node:fs/promises'
import {setTimeout as delay} from 'node:timers/promises'
import {withBrowser} from './studio-browser.mjs'
const base='http://127.0.0.1:'+Number(process.argv[2]||7319)
const output=process.argv[3]||'artifacts/gate3c/performance/'+Date.now()
await mkdir(output,{recursive:true})
await withBrowser(1440,900,async page=>{
  await page.command('Network.enable')
  await page.navigate(base+'/live')
  await page.waitFor(()=>document.querySelector('#scenario')?.value==='single')
  const started=performance.now()
  await page.click('[data-action=create-session]')
  await page.waitFor(()=>document.querySelector('canvas')&&!document.querySelector('[data-action=start]').disabled)
  const firstMs=performance.now()-started
  const id=await page.evaluate(()=>location.hash.slice(1))
  const server=async()=>await (await fetch(base+'/api/sessions/'+id)).json()
  const boot=await server()
  assert.equal(boot.status,'Ready')
  const start=performance.now()
  await page.click('[data-action=start]')
  await page.waitFor(()=>document.querySelector('main').dataset.status==='Running')
  const startMs=performance.now()-start
  const fps=await page.evaluate(()=>new Promise(resolve=>{
    let frames=0
    const t=performance.now()
    function tick(now){
      frames++
      if(now-t>=1000)resolve(frames*1000/(now-t))
      else requestAnimationFrame(tick)
    }
    requestAnimationFrame(tick)
  }))
  await page.click('[data-action=pause]')
  await page.waitFor(()=>document.querySelector('main').dataset.status==='Paused')
  const pause=await server()
  const offline=offline=>page.command('Network.emulateNetworkConditions',{offline,latency:0,downloadThroughput:-1,uploadThroughput:-1})
  await offline(true)
  const startStep=performance.now()
  const result=await fetch(base+'/api/sessions/'+id+'/step',{method:'POST',headers:{'Content-Type':'application/json'},
    body:JSON.stringify({runId:id,commandId:crypto.randomUUID(),expectedVersion:pause.revision,payload:{}})})
  assert.ok(result.ok)
  const stepped=await result.json()
  const stepMs=performance.now()-startStep
  await page.waitFor(()=>document.querySelector('main').dataset.mode==='Disconnected')
  assert.ok(await page.evaluate(()=>document.querySelector('[data-action=resume]').disabled))
  await delay(500)
  const reconnect=performance.now()
  await offline(false)
  await page.waitFor(commit=>Number(document.querySelector('main').dataset.commit)===commit&&!document.querySelector('[data-action=resume]').disabled,stepped.commitSequence)
  const reconnectMs=performance.now()-reconnect
  await page.click('[data-action=resume]')
  await page.waitFor(()=>document.querySelector('main').dataset.status==='Completed')
  const end=await server()
  const wire=await page.evaluate(()=>performance.getEntriesByType('resource').filter(e=>e.name.includes('/api/')).reduce((sum,e)=>sum+e.transferSize,0))
  const data={id,firstMs,startMs,stepMs,reconnectMs,fps,wire,paused:pause.commitSequence,resynced:stepped.commitSequence,
    actualSpeed:end.actualSpeed,stateHash:end.stateHash,production:end.metrics.production,domainMetrics:end.metrics,passed:end.auditPassed}
  console.log(data)
  assert.ok(end.auditPassed&&end.stateHash)
  await writeFile(output+'/browser.json',JSON.stringify(data,null,2))
})
