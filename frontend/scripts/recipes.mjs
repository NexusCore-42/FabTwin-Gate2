import {withBrowser} from "./studio-browser.mjs"
import {mkdir,writeFile} from "node:fs/promises"
import {setTimeout as sleep} from "node:timers/promises"
import assert from "node:assert/strict"


const [,,port,out]=process.argv
const base="http://127.0.0.1:"+Number(port)
await mkdir(out,{recursive:true})
await withBrowser(1440,900,async page=>{
  const change=(id,value)=>page.evaluate((id,value)=>{
    const el=document.getElementById(id)
    el.value=value;el.dispatchEvent(new Event("change",{bubbles:true}))
  },id,value)
  const wait=async(selector,n=40)=>{
    for(let i=0;i<n;i++){
      if(await page.evaluate(s=>!!document.querySelector(s),selector))return
      await sleep(500)
    }
    throw Error("Timeout "+selector)
  }
  const click=async selector=>{await wait(selector,30);await page.click(selector)}

  const action=k=>click('[data-action="'+k+'"]:enabled')
  const screen=k=>page.screenshot(out+"/"+k+".png")
  const api=async p=>(await fetch(base+"/api/sessions"+p)).json()
  const fill=(selector,value)=>page.evaluate((s,v)=>{
    const el=document.querySelector(s)
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,"value").set.call(el,v)
    el.dispatchEvent(new Event("input",{bubbles:true}))
  },selector,value)
  try{
    for(const version of [2,3]){
      await page.navigate(base+"/live")
      await wait("#scenario option[value=rms]")
      await change("scenario","rms");await wait("#recipe-version")
      await change("recipe-version",String(version));await action("create-session")
      await action("schedule")
      const id=await page.evaluate(()=>location.hash.slice(1))
      console.log("version",version,id)
      await change("speed","max");await sleep(300)
      if(version===2){
        await action("session")
        await wait('input[type=number]')
        await fill('input[type=number]',"50")
        await page.evaluate(()=>document.querySelector('input[type=number]').closest("label").nextElementSibling.querySelector("button").click())
        await wait('[data-status=Paused] [data-bound="2"]')
        await fill("#recipe-reason","QA containment")
        await click("#recipe-confirm");await action("withdraw")
        await wait("[data-withdrawn]");await screen("bound")
        await action("resume");await wait("[data-status=Completed]")
        await wait('[data-job=Completed] [data-bound="2"]')
      }else{
        await action("start")
        await wait("[data-denial=RMS_NOT_APPROVED]")
        await wait("[data-business=AwaitingDisposition]")
      }
      await screen("v"+version)
      const session=await api("/"+id)
      const history=await api("/"+id+"/history/"+session.commitSequence)
      const rms=history.state["process-control/rms"]
      assert.deepEqual(rms,session.state["process-control/rms"])
      assert.equal(rms.catalog.selectedRevision,version)
      const jobs=history.state["device-jobs/etch-a"]
      assert.deepEqual(jobs,session.state["device-jobs/etch-a"])
      if(version===2){
        assert.equal(jobs.processJobs[0].processed.length,2)
        assert.equal(jobs.processJobs[0].snapshot.digest,rms.withdrawals[0].request.digest)
      }else assert.equal(jobs?.processJobs.length??0,0)
      await writeFile(out+"/history"+version+".json",JSON.stringify(history))
      console.log(session.business,history.commitSequence,history.stateHash)
    }
  }catch(error){
    console.log(await page.evaluate(()=>document.body.innerText.slice(0,700)))
    await screen("failure")
    throw error
  }
})
