import {withBrowser} from "./studio-browser.mjs"
import {mkdir,writeFile} from "node:fs/promises"
import {setTimeout as sleep} from "node:timers/promises"
import assert from "node:assert/strict"
import {schedule} from "../src/live/schedule.ts"

const [,,port,out]=process.argv
const base="http://127.0.0.1:"+Number(port)
await mkdir(out,{recursive:true})
await withBrowser(1440,900,async page=>{
  const change=(id,value)=>page.evaluate((id,value)=>{
    const el=document.getElementById(id)
    el.value=value;el.dispatchEvent(new Event("change",{bubbles:true}))
  },id,value)
  const wait=async(selector,n=240)=>{
    for(let i=0;i<n;i++){
      if(await page.evaluate(s=>!!document.querySelector(s),selector))return
      await sleep(500)
    }
    throw Error("Timeout "+selector)
  }
  const click=async selector=>{await wait(selector,30);await page.click(selector)}
  const tab=k=>click('[data-tab="'+k+'"]')
  const action=k=>click('[data-action="'+k+'"]:enabled')
  const screen=k=>page.screenshot(out+"/"+k+".png")
  const api=async p=>(await fetch(base+"/api/sessions"+p)).json()
  try{
    await page.navigate(base+"/live")
    await wait('#scenario option[value=lab]',25)
    await change("scenario","lab");await wait("#policy");await change("policy","FIFO")
    await action("create-session");await action("start");await action("schedule")
    await wait("[data-lot=lot-c]",40)
    await page.waitFor(()=>Number(document.querySelector(".ls-work").dataset.time)>6)
    await action("pause")
    await wait("[data-action=resume]")
    const id=await page.evaluate(()=>location.hash.slice(1))
    console.log("paused",id)
    await click("[data-lot=lot-c]");await screen("wip")
    await tab("Dispatch");await screen("dispatch")
    await tab("Equipment");await screen("tools")
    for(const lang of ["zh-CN","ja","en"]){
      await click(".ls-settings");await click('#ls-language button[lang="'+lang+'"]')
      await page.waitFor(l=>document.documentElement.lang===l,lang)
      assert.equal(await page.evaluate(()=>location.hash.slice(1)),id)
      const [demand,preset]={
        "zh-CN":["请勿跨设备相加","不继承当前会话中的人工操作"],
        ja:["合算しないでください","手動操作は引き継ぎません"],
        en:["do not sum these counts","Manual actions in the live session are excluded"]
      }[lang]
      await page.waitFor(text=>document.querySelector('[data-note="demand"]')?.innerText.includes(text),demand)
      await screen("schedule-"+lang)
      await tab("Compare")
      await page.waitFor(text=>{
        const el=document.querySelector('[data-note="preset"]')
        return el?.offsetHeight>0 && el.innerText.includes(text)
      },preset)
      await screen("preset-"+lang)
      await tab("Equipment")
      console.log("Verified candidate demand and preset origin",lang)
    }
    await change("speed","max")
    await page.waitFor(()=>document.querySelector("#speed").value==="max")
    async function until(at) {
      await action("session")
      await wait('.ls-modal input[type="number"]',10)
      await page.evaluate(n=>{
        const input=document.querySelector('.ls-modal input[type="number"]')
        Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(input,String(n))
        input.dispatchEvent(new Event('input',{bubbles:true}))
      },at)
      await click('.ls-modal .ls-row button:first-child:enabled')
      await wait('[data-status="Paused"][data-time="'+at+'"]',90)
    }
    await until(70);await screen("setup")
    await tab("CQT");await until(245)
    await wait('[data-risk="Warning"]',12);await screen("warning")
    await until(310);await wait('[data-risk="Violated"]',12);await screen("violation")
    await action("resume")
    await wait('[data-status="Completed"]')
    const source=await api("/"+id)
    assert.ok(source.auditPassed)
    await tab("KPI");await screen("kpi")
    await tab("CQT");await screen("cqt")
    console.log("source",id,JSON.stringify(schedule(source).kpi))
    await tab("Compare")
    await change("policy-a","FIFO");await change("policy-b","FAB_BALANCED")
    await action("compare")
    await wait('[data-result="complete"]',650)
    await screen("compare")
    const ids=await page.evaluate(()=>[...document.querySelectorAll(".sc-columns a")].map(a=>a.hash.slice(1)))
    assert.equal(new Set([id,...ids]).size,3)
    const runs=[]
    for(const key of ids){
      const f=await api("/"+key),data=schedule(f)
      assert.ok(f.auditPassed&&f.status==="Completed")
      assert.equal(f.comparisonKey,source.comparisonKey)
      assert.ok(f.comparisonKey)
      runs.push({id:key,comparisonKey:f.comparisonKey,hash:f.stateHash,policy:data.policy,kpi:data.kpi,order:data.decisions.map(d=>d.selected.lotId),windows:data.windows})
    }
    assert.equal(runs[0].hash,source.stateHash)
    assert.notDeepEqual(runs[0].order,runs[1].order)
    const after=await api("/"+id)
    assert.equal(after.revision,source.revision)
    assert.equal(after.stateHash,source.stateHash)
    await writeFile(out+"/comparison.json",JSON.stringify({id,runs},null,2))
    await action("schedule")
    await wait(".ls-grid canvas")
    await page.navigate(base+"/live")
    await wait('#scenario option[value=mix]',25)
    await change("scenario","mix")
    await wait("#policy")
    await change("policy","SPT")
    await action("create-session")
    await action("schedule")
    await change("speed","max")
    await page.waitFor(()=>document.querySelector("#speed").value==="max")
    await action("start")
    await tab("Batch")
    await wait('[data-status="Completed"]',300)
    const mix=await api("/"+await page.evaluate(()=>location.hash.slice(1)))
    const data=schedule(mix)
    assert.ok(mix.auditPassed&&data.policy==="SPT"&&data.kpi.completed===6)
    const process=data.intervals.filter(i=>!i.setup)
    assert.equal(process.length,18)
    assert.ok(process.some(i=>i.wafers.length===3))
    await screen("batch")
    await writeFile(out+"/mix-browser.json",JSON.stringify({id:mix.id,policy:data.policy,kpi:data.kpi,process},null,2))
    console.log("PASS",ids,mix.id)
  }catch(e){
    console.log(await page.evaluate(()=>document.body.innerText.slice(0,700)))
    await screen("browser-error");throw e
  }
})
