import {spawn} from "node:child_process"
import {withBrowser} from "./studio-browser.mjs"
import {mkdir} from "node:fs/promises"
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
  let host
  try{
    await page.navigate(base+"/live")
    await wait("#scenario option[value=protocol]")
    await change("scenario","protocol")
    await action("create-session");await action("schedule")
    await wait("#hs-port")
    const port=process.argv[4]||"19503"
    await page.evaluate(value=>{
      const el=document.querySelector("#hs-port")
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,"value").set.call(el,value)
      el.dispatchEvent(new Event("input",{bubbles:true}))
      window.confirm=()=>true
    },port)
    await click("[data-hsms=start]")
    await wait("[data-connection=Listening]")
    host=spawn("py",["-3","-B","scripts/host_simulator.py","--port",port],{stdio:["pipe","inherit","inherit"]})
    await wait("[data-message=S1F18]")
    host.stdin.write("status 1001 1003 1004\nlist\n")
    await wait("[data-message=S7F20]")
    for(const lang of ["en","ja","zh-CN"]){
      await click(".ls-settings")
      await click('#ls-language button[lang="'+lang+'"]')
      await page.waitFor(v=>document.documentElement.lang===v,lang)
      console.log(lang,await page.evaluate(()=>document.querySelector(".hs-columns strong").innerText))
    }
    await action("start")
    await wait("[data-status=Paused] [data-message=S6F12]")
    await page.waitFor(()=>document.querySelector(".hs-lab").innerText.includes("wafer-a"))
    host.stdin.write("pause\n")
    await page.waitFor(()=>document.querySelector(".hs-bar:nth-child(2)").innerText.includes("Paused"))
    host.stdin.write("resume\n")
    await page.waitFor(()=>document.querySelector(".hs-bar:nth-child(2)").innerText.includes("Processing"))
    await click("[data-fault=equipment-fault]")
    await wait("[data-message=S5F2]")
    await click("[data-message=S5F1]")
    await screen("alarm")
    await click("[data-fault=ack-fault]")
    await click("[data-fault=clear-fault]")
    await wait("[data-fault=equipment-fault]")
    await page.evaluate(()=>{
      const el=document.querySelector("#hs-filter")
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,"value").set.call(el,"2301")
      el.dispatchEvent(new Event("input",{bubbles:true}))
    })
    await click("[data-message=S6F11]")
    await page.waitFor(()=>document.querySelector(".hs-columns pre").textContent.includes("2301"))
    await screen("monitor")
    await action("schedule")
    await wait(".ls-grid canvas")
    await sleep(900)
    await screen("tool")
    await action("schedule")
    await action("resume")
    await page.waitFor(()=>document.querySelector(".hs-lab").innerText.includes("wafer-a-second"))
    await action("resume")
    await wait("[data-status=Completed]")
    await click("[data-hsms=stop]")
    await wait("[data-connection=Stopped]")
    assert.equal(await page.evaluate(()=>document.querySelector(".ls-work").dataset.business),"Completed")
    console.log("PASS",await page.evaluate(()=>location.hash))
  }catch(e){
    console.log(await page.evaluate(()=>document.body.innerText.slice(0,900)))
    await screen("error")
    throw e
  }finally{host?.stdin.end("quit\n")}
})
