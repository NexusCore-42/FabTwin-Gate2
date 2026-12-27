import {useState} from "react"
import {useText} from "./language"
import type {Work} from "./Operations"
import {fmt,metrics,processView,type Run} from "./process"
import {Trend} from "./Trend"
import {EtchCompare} from "./EtchCompare"
import "./process.css"

const names={pressure:["Pressure","mTorr"],temperature:["Temperature","°C"],rf:["RF","W"],flow:["Flow","sccm"]} as const
const label=(r:Run)=>r.number+" · "+r.wafer+" · "+(r.result?.time??r.started)+" µs · "+(r.result?.spc?.rules.join(",")??"")+" · "+r.runId
export function ProcessPanel({frame,model,enabled,send,actor,readOnly,select:selectObject,selection}:Work&{readOnly:boolean}){
 const t=useText()
 const [tab,setTab]=useState("Overview"),[chosen,setChosen]=useState<number|undefined|null>(undefined)
 const [showSpec,spec]=useState(true),[last,limit]=useState(25)
 if(!frame.state["etch/control"])return <div>#{frame.commitSequence}</div>
 const {state,runs,p}=processView(frame)
 const choose=(number?:number)=>{
   setChosen(number??null)
   const run=runs.find(x=>x.number===number)
   if(run)selectObject(run.wafer)
 }
 const r=runs.find(x=>chosen===undefined?x.wafer===selection:x.number===chosen)??runs.at(-1)
 const lot=model.lots.find(x=>x.definition.id===r?.lot)
 const decision=r?.result?.decision
 const subset=runs.slice(-last),labels=subset.map(label)
 const k=metrics(runs,p),sigma=p.mrBar/1.128
 const alerts=runs.flatMap(run=>run.detections.map(d=>({run,d})))
 const select={labels,selected:subset.findIndex(x=>x===r),pick:(i:number)=>choose(subset[i].number)}
 const colors=subset.map(x=>x.result?.spc?.oos?"#d03737":x.result?.spc?.ooc?"#dc880a":"#3167b5")
 const target:[string,number]=[t("Target"),p.target]
 const guides:[string,number,string?][]=[target,["CL",p.center,"#058471"],["UCL",p.center+3*sigma],["LCL",p.center-3*sigma]]
 if(showSpec)guides.push(["USL",p.usl,"#bc4444"],["LSL",p.lsl,"#bc4444"])
 const depth=<Trend {...select} title={t("Etch depth")} unit="nm" colors={colors}
   series={[{name:t("Measured"),values:subset.map(x=>x.result?.measured)}]} lines={tab==="SPC"?guides:[target]}/>
 return <section className="pc" data-pc={tab}>
   <div className="pc-row pc-tabs"><strong>{t("Process Control")}</strong>
     {["Overview","FDC","SPC","R2R","Compare"].map(x=><button key={x} data-pc-tab={x} aria-pressed={tab===x}
       disabled={readOnly&&x==="Compare"} onClick={()=>setTab(x)}>{t(x)}</button>)}
     <span className="ls-grow"/><small>{t("Synthetic etch")} · {p.recipe}@{p.revision} · R2R {t(p.mode)}</small>
   </div>
   {tab!=="Compare"&&<>
    <div className="pc-row pc-metrics">
      {[["Processed",k.Processed],["Valid",k.Valid],["FDC",alerts.length],["OOC",k.OOC],["OOS",k.OOS],["MAE",fmt(k.MAE)+" nm"],["Pass %",fmt(k["Pass %"])],["Applied RF",fmt(r?.input??p.nominal)+" W"]].map(([key,value])=>
        <div key={key}><small>{t(String(key))}</small><b>{value}</b></div>)}
    </div>
    <div className="pc-row">
      <select aria-label={t("Wafer")} id="pc-wafer" value={chosen===undefined?(runs.find(x=>x.wafer===selection)?.number??0):chosen??0} onChange={e=>choose(+e.target.value||undefined)}>
       <option value={0}>{t("Follow latest")}</option>{runs.map(x=><option value={x.number} key={x.number}>#{x.number} · {x.wafer}</option>)}
      </select>
      {r&&<span data-pc-run={r.number}>{r.wafer} · {t(r.status)} · {fmt(r.result?.measured)} nm</span>}
      {tab==="SPC"&&<><label><input type="checkbox" checked={showSpec} onChange={()=>spec(!showSpec)}/> USL / LSL</label>
        <select aria-label={t("Recent samples")} value={last} onChange={e=>limit(+e.target.value)}>{[10,25,50].map(n=><option key={n} value={n}>{t("Recent samples")} · {n}</option>)}</select></>}
      {tab==="FDC"&&<>
        <span>{t("Next run")} · {t(state.disturbance)}</span>
        {["Pressure","Spike","Dropout","Drift","None"].map(kind=><button key={kind} data-inject={kind} disabled={!enabled}
          onClick={()=>void send("process-inject",{kind})}>{t("Inject "+kind)}</button>)}</>}
      {state.blocked!=null&&lot&&<button className="amber" data-action="pc-release" disabled={!enabled||lot.status!=="Held"}
        onClick={()=>{if(confirm(t("Review complete?")+" "+lot.reason))void send("release-hold",{lotId:lot.definition.id,version:lot.version,operator:actor,reason:"FDC review"})}}>
        MES · {t(lot.status)} · {t("Release hold")}</button>}
    </div>
    {!r&&<p>{t("Run to collect wafer data.")}</p>}
    {r&&<div className="pc-grid">
     <div>
       {tab==="Overview"&&<>{depth}
         <table><thead><tr>{["Wafer","Applied RF","Actual","Measured","SPC","FDC"].map(h=><th key={h}>{t(h)}</th>)}</tr></thead>
           <tbody>{[...runs].reverse().map(x=><tr key={x.number} onClick={()=>choose(x.number)} aria-selected={x===r}>
             <td>{x.wafer}</td><td>{fmt(x.input)} W</td><td>{fmt(x.actual)}</td><td>{fmt(x.result?.measured)}</td>
             <td>{x.result?.spc?.rules.join(" · ")||"—"}</td><td>{x.detections.map(d=>t(d.code)).join(", ")||"—"}</td></tr>)}</tbody></table></>}
       {tab==="FDC"&&<>
         <div className="pc-signals">{(Object.keys(names) as (keyof typeof names)[]).map(key=>{
           const [name,unit]=names[key]
           const high=r.samples.filter(s=>r.detections.some(d=>d.signal===name&&s.index>=d.first&&s.index<=d.last)).map(s=>s.index)
           return <Trend key={key} title={r.wafer} unit={unit} labels={r.samples.map(s=>s.index+" · "+s.time+" µs")}
             series={[{name:t(name),values:r.samples.map(s=>s[key])}]} highlight={high}
             lines={key==="pressure"?[["Hi",p.pressureHigh],["Lo",p.pressureLow]]:[]}/>
         })}</div>
         <table><thead><tr>{["Wafer","Classification","Samples","Evidence","Action"].map(h=><th key={h}>{t(h)}</th>)}</tr></thead>
         <tbody>{alerts.map(({run,d})=><tr key={run.runId+d.code+d.first} data-alert={d.code} aria-selected={r===run} onClick={()=>choose(run.number)}>
           <td>{run.wafer}</td><td>{t(d.code)}</td><td>#{d.first}–{d.last} · {run.samples[d.first].time} µs</td>
           <td>{fmt(d.observed)} / {fmt(d.limit)}</td><td>{t(d.action)}</td></tr>)}</tbody></table>
       </>}
       {tab==="SPC"&&<>{depth}<Trend title="MR" unit="nm" {...select} series={[{name:"MR",values:subset.map(x=>x.result?.spc?.mr)}]}
         lines={[["CL",p.mrBar],["UCL",p.mrBar*3.267],["LCL",0]]}/>
         <p>{t("Fixed simulated baseline")} · {t("Mean")} {fmt(k.Mean)} · {t("Std dev")} {fmt(k["Std dev"])} · {t("Range")} {fmt(k.Range)} · {t("Invalid")} {k.Invalid}</p></>}
       {tab==="R2R"&&<>{depth}
         <Trend {...select} title="RF" unit="W" lines={[[t("Nominal"),p.nominal]]}
           series={[{name:t("Applied RF"),values:subset.map(x=>x.input)},{name:t("Requested next"),color:"#ae680b",values:subset.map(x=>x.result?.decision.requested)}]}/>
         <Trend {...select} title="EWMA" unit="nm" series={[{name:t("Error"),values:subset.map(x=>x.result?.measured!=null?x.result.measured-p.target:null)},
           {name:t("Estimate"),color:"#008674",values:subset.map(x=>x.result?.decision.estimate)}]}/></>}
     </div>
     <aside>
       <div className="pc-row"><strong>#{r.number} · {r.wafer}</strong><button onClick={()=>setTab("FDC")}>{t("Trace")}</button></div>
       <p>{r.snapshot.body.equipment} / {r.snapshot.body.chamber} · {r.lot} · {r.carrier}</p>
       <p>{r.started} → {r.completed??"…"} µs · {r.samples.length}/12</p>
       <p>{t("Target")} {p.target} · {t("Actual")} {fmt(r.actual)} · {t("Measured")} {fmt(r.result?.measured)} nm</p>
       <b>{r.result?.spc?(r.result.spc.ooc?"OOC":"IC")+" · "+(r.result.spc.oos?"OOS":t("In spec")):t("Unavailable")}</b>
       <p>{r.result?.spc?.rules.join(" · ")} {r.detections.map(d=>t(d.code)).join(" · ")}</p>
       <hr/><strong>R2R · {t(p.mode)}</strong>
       <p>RF {p.nominal} W · [{p.min}, {p.max}] · Δ ≤ {p.step} W</p>
       <p>K {p.gain} nm/W · λ {p.lambda} · {t("Applied RF")} {fmt(r.input)} W {r.source?"← #"+r.source:r.input!==p.nominal?t("Retained input"):""}</p>
       {decision&&<><p>{t("Estimate")} {fmt(decision.previous)} → {fmt(decision.estimate)} nm</p>
         <p>{t("Requested next")} {fmt(decision.requested)} → {fmt(decision.limited)} W · {t(decision.reason)}</p>
         <p>{t("Next run")} {fmt(decision.next)} W → {runs[r.number]?.wafer??"—"}</p></>}
       <details><summary>{t("Evidence")}</summary><pre>{[r.runId,r.snapshot.visitId,r.snapshot.processJobId,r.snapshot.controlJobId,r.snapshot.digest].join("\n")}</pre></details>
     </aside>
    </div>}
   </>}
   {!readOnly&&<div hidden={tab!=="Compare"}><EtchCompare/></div>}
 </section>
}
