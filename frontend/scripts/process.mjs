import {spawn} from "node:child_process"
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
  const screen=async k=>{
    await page.screenshot(out+"/"+k+".png")
    if(["overview","spc","r2r","hold","compare"].includes(k)){
      const dims=await page.evaluate(()=>Array.from(document.querySelectorAll(".pc-trend svg"),s=>[s.clientWidth,s.clientHeight]))
      console.log(k,dims)
      assert.ok(dims.length&&dims.every(([w,h])=>w>300&&h>90))
    }
  }
  const api=async p=>(await fetch(base+"/api/sessions"+p)).json()
  let host
  try{
    for(const scenario of ['process','fdc']){
      await page.navigate(base+"/live")
      await wait("#scenario option[value="+scenario+"]")
      await change("scenario",scenario);await wait("#control-mode")
      await change("control-mode",scenario==="process"?"MonitorOnly":"Auto")
      await action("create-session");await wait("#speed")
      await change("speed","max");await sleep(700)
      const id=await page.evaluate(()=>location.hash.slice(1))
      console.log(scenario,id)
      if(scenario==="fdc"){
        await action("protocol")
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
    
      }
      await action("process")
      await action("start")
      if(scenario==="process"){
        await wait("[data-status=Completed] [data-pc-run='25']",180)
        await screen("overview")
        for(const lang of ["ja","en","zh-CN"]){
          await click(".ls-settings");await click('#ls-language button[lang="'+lang+'"]')
          await page.waitFor(v=>document.documentElement.lang===v,lang)
          console.log(lang,await page.evaluate(()=>document.querySelector('.pc-tabs').innerText))
        }
        await click("[data-pc-tab=SPC]");await click('[data-point="6"]');await wait('[data-pc-run="7"]');await screen("spc")
        await click("[data-pc-tab=R2R]");await screen("r2r")
        const f=await api("/"+id)
        await click("[data-pc-tab=Compare]");await action("etch-compare")
        await wait("[data-compared]",300)
        const row=await page.evaluate(()=>document.querySelector('[data-kpi=MAE]').innerText)
        console.log(row);assert.match(row,/3.009/);assert.match(row,/0.464/)
        assert.equal((await api("/"+id)).revision,f.revision)
        await screen("compare")
        await action("process")
        await wait('[data-object="wafer-07"][aria-pressed=true]')
        await click('[data-object="lot-a"]')
        await wait('[data-wafer-at="wafer-07"]')
        await screen("locations")
        await page.command('Emulation.setDeviceMetricsOverride',{width:390,height:844,deviceScaleFactor:1,mobile:false})
        await page.waitFor(()=>document.querySelector(".ls-work>nav").clientWidth<=390)
        const sizes=await page.evaluate(()=>{const n=document.querySelector(".ls-work>nav");return [n.scrollWidth,n.clientWidth]})
        console.log("nav",sizes);assert.ok(sizes[0]<=sizes[1]+1)
        await screen("narrow")
        await page.command('Emulation.setDeviceMetricsOverride',{width:1440,height:900,deviceScaleFactor:1,mobile:false})
        await page.navigate(base+"/#/workspace")
        await page.waitFor(()=>document.documentElement.lang==="zh-CN"&&document.querySelector(".archived-badge")?.textContent.includes("归档"))
        await screen("archive-language")
      }else{
        await wait("[data-status=Paused] [data-pc-run='1']")
        host.stdin.write("status 1101 1105 1108 1110\n")
        await click("[data-pc-tab=FDC]");await click("[data-inject=Pressure]");await sleep(800)
        await action("resume")
        await wait("[data-alert=PressureHigh]")
        await wait("[data-action=pc-release]:enabled")
        await wait("[data-action=resume]:disabled")
        await screen("hold")
        await action("protocol");await wait("[data-message=S6F11]");await screen("protocol")
        await action("process");await page.evaluate(()=>{window.confirm=()=>true})
        await action("pc-release")
        await page.waitFor(()=>!document.querySelector("[data-action=pc-release]"))
        for(let i=0;i<10;i++){
          await sleep(1000)
          if(await page.evaluate(()=>!!document.querySelector("[data-status=Completed]")))break
          if(await page.evaluate(()=>!!document.querySelector("[data-action=resume]:enabled")))await action("resume")
        }
        await wait("[data-status=Completed]")
        await action("protocol")
        await wait("[data-message=S6F12]")
        const trace=await api("/"+id+"/protocol")
        await writeFile(out+"/trace.json",JSON.stringify(trace))
        assert.ok(trace.messages.some(m=>m.body.includes("Retained/wafer-03")))
        assert.equal(trace.variables[1114],"wafer-06")
        assert.equal(trace.variables[1116],"1")
        const replies=trace.messages.filter(m=>m.name==="S6F12"&&m.outcome==="Acknowledged")
        assert.ok(replies.length>0)
        for(const ack of replies){
          const tx=trace.messages.find(m=>m.systemBytes===ack.systemBytes&&m.name==="S6F11")
          assert.ok(tx.index<ack.index && tx.commit===ack.commit)
        }
        console.log("matched acknowledgements",replies.length)
        await click("[data-hsms=stop]")
      }
      const result=await api("/"+id)
      assert.ok(result.auditPassed)
      await writeFile(out+'/'+scenario+'.json',JSON.stringify(result))
      console.log('PASS',result.business)
    }
  }catch(e){
    console.log(await page.evaluate(()=>document.body.innerText.slice(0,950)))
    await screen("error");throw e
  }finally{host?.stdin.end("quit\n")}
})
