import {withBrowser} from './studio-browser.mjs'
import assert from 'node:assert/strict'
import {mkdir,writeFile} from 'node:fs/promises'
import {randomUUID} from 'node:crypto'
import {setTimeout as delay} from 'node:timers/promises'
const dir='artifacts/gate3d/'+randomUUID()
await mkdir(dir,{recursive:true})
console.log(dir)
const base='http://127.0.0.1:'+Number(process.argv[2]||7319)
async function api(path,body){
  const r=await fetch(base+'/api/sessions'+path,body&&{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify(body)})
  assert.ok(r.ok)
  return r.json()
}
let s=await api('',{scenarioId:'equipment'})
const path='/'+s.id
const command=(name,payload={})=>api(path+'/'+name,{runId:s.id,expectedVersion:s.revision,commandId:randomUUID(),payload})
s=await command('speed',{speed:100,accelerated:true})
s=await command('start')
for(let i=0;i<100&&s.status==='Running';i++){await delay(100);s=await api(path)}
assert.equal(s.business,'RecoveryRequired')
await withBrowser(1440,900,async page=>{
  await page.navigate(base+'/live#'+s.id)
  await page.waitFor(()=>!!document.querySelector('[data-object="etch-a"]'))
  await page.evaluate(()=>document.querySelector('[data-object="etch-a"]').click())
  await page.waitFor(()=>!document.querySelector('[data-action=interior]').disabled)
  await page.click('[data-action=interior]')
  await page.waitFor(()=>document.querySelector('[data-tool="etch-a"] canvas')?.width>300)
  await delay(700)
  const read=()=>page.evaluate(()=>Array.from(document.querySelectorAll('[data-wafer]'),w=>[w.closest('[data-station]').dataset.station,w.dataset.wafer]))
  const items=await read()
  console.log(items)
  assert.ok(items.some(([k])=>k==='etch-a/ch-a'))
  assert.equal(await page.evaluate(()=>document.querySelector('[data-station="etch-a/ch-a"] small').dataset.condition),'Fault')
  assert.equal(new Set(items.map(x=>x[1])).size,2)
  await page.screenshot(dir+'/fault.png')
  await page.click('[data-station="etch-a/ch-a"] [data-wafer]')
  await page.evaluate(()=>Array.from(document.querySelectorAll('.ls-work button')).find(b=>b.textContent.trim()==='#'+document.querySelector('main').dataset.commit).click())
  await page.waitFor(()=>!!document.querySelector('input[type=range]'))
  await page.evaluate(()=>{
    const e=document.querySelector('input[type=range]')
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(e,'14')
    e.dispatchEvent(new Event('input',{bubbles:true}))
  })
  await page.waitFor(()=>document.querySelector('main').dataset.commit==='14')
  assert.deepEqual(await read(),[])
  await page.screenshot(dir+'/history.png')
  assert.equal((await api(path)).commitSequence,s.commitSequence)
  assert.equal(page.consoleMessages.filter(m=>m.severity==='error').length,0)
  await writeFile(dir+'/checks.json',JSON.stringify({id:s.id,commit:s.commitSequence,items},null,2))
})
