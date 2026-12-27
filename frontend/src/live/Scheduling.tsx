import {useState} from "react"
import {useText} from "./language"
import type {Frame,Meta} from "./project"
import {request} from "./useSession"
import {schedule,policies,rule,type Schedule} from "./schedule"
import "./scheduling.css"

const fmt=(v:number|null|undefined)=>v==null?"—":Number(v.toFixed(2)).toString()
const labels={completed:"Completed lots",completedWafers:"Completed wafers",makespan:"Makespan",cycle:"Cycle time",queue:"Queue time",
  setups:"Setup count",setupTime:"Setup time",violations:"CQT violations",utilization:"Utilization %",setupRatio:"Setup %",throughput:"Lots / 1000 µs",
  wip:"WIP",waferWip:"Wafer WIP",held:"Held",released:"Released",total:"Lots"}
type Metric=keyof typeof labels
export function Policy({id,value,onChange}:{id:string;value:string;onChange:(s:string)=>void}){
  const t=useText()
  return <select aria-label={t("Policy")} id={id} value={value} onChange={e=>onChange(e.target.value)}>
    {policies.map(p=><option key={p} value={p}>{p} · {t(rule[p])}</option>)}
  </select>
}

async function experiment(scenarioId:string,policy:string){
  let f=await request<Frame>("sessions",{scenarioId,policy})
  const path="sessions/"+f.id
  async function act(action:string,payload:object){
    f=await request<Frame>(path+"/"+action,{runId:f.id,commandId:crypto.randomUUID(),expectedVersion:f.revision,payload})
  }
  await act("speed",{speed:100,accelerated:true})
  await act("start",{})
  while(f.status==="Running"){
    await new Promise(resolve=>setTimeout(resolve,900))
    const info=(await request<Meta[]>("sessions")).find(s=>s.id===f.id)
    if(info?.status!=="Running")f=await request<Frame>(path)
  }
  const data=schedule(f)
  if(!data||!f.auditPassed||data.kpi.makespan==null||data.policy!==policy)throw new Error(f.status)
  return {...data,id:f.id,key:f.comparisonKey}
}

function Compare({scenario}:{scenario:string}){
  const t=useText()
  const [a,A]=useState("FIFO"),[b,B]=useState("FAB_BALANCED")
  const [result,setResult]=useState<Awaited<ReturnType<typeof experiment>>[]>([])
  const [busy,setBusy]=useState(""),[error,setError]=useState(false)
  async function run(){
    setError(false);setResult([])
    try{
      const entries=[]
      for(const p of [a,b]){setBusy(p);entries.push(await experiment(scenario,p))}
      if(!entries[0].key||entries[0].key!==entries[1].key)throw new Error("Mismatch")
      setResult(entries)
    }catch{setError(true)}finally{setBusy("")}
  }
  const [x,y]=result
  return <section className="sc-card">
    <p data-note="preset">{t("Both runs start from the scenario preset. Manual actions in the live session are excluded.")}</p>
    <div className="sc-bar"><strong>{t("Isolated runs")}</strong>{scenario}
      <fieldset disabled={!!busy}><Policy id="policy-a" value={a} onChange={v=>{A(v);setResult([])}}/>
        <Policy id="policy-b" value={b} onChange={v=>{B(v);setResult([])}}/></fieldset>
      <button className="blue" data-action="compare" disabled={!!busy||a===b} onClick={run}>{busy?t("Running")+" · "+busy:t("Compare")}</button>
      {a===b&&t("Choose different policies")}{error&&<b role="alert">{t("Incomplete experiment")}</b>}
    </div>
    {x&&y&&<div className="sc-columns" data-result="complete">
      <table><thead><tr><th>KPI · µs</th><th>A · {x.policy}</th><th>B · {y.policy}</th><th>Δ B − A</th></tr></thead>
        <tbody>{(Object.keys(labels) as Metric[]).map(k=>{
          const l=x.kpi[k],r=y.kpi[k]
          return <tr key={k}><td>{t(labels[k])}</td><td>{fmt(l)}</td><td>{fmt(r)}</td><td>{fmt(l==null||r==null?null:r-l)}</td></tr>
        })}</tbody></table>
      <div><h3>{t("Dispatch order")}</h3>{result.map(item=><p key={item.id}><a target="_blank" rel="noreferrer" href={"/live#"+item.id}>{item.policy} ↗</a></p>)}
      <table><thead><tr><th>#</th><th>A</th><th>B</th></tr></thead><tbody>{x.decisions.map((d,i)=>
        <tr key={d.id} className={d.id===y.decisions[i]?.id?"":"changed"}><td>{i+1}</td>{result.map(r=>{
          const choice=r.decisions[i]
          return <td key={r.id}>{choice?.selected.lotId} → {choice?.selected.equipment?.value} · {choice?.at.microseconds}</td>
        })}</tr>)}</tbody></table></div>
    </div>}
  </section>
}

type Score=NonNullable<Schedule["waits"][number]["rank"]>
function reason(policy:string,a:Score,b:Score){
  if(policy==="FAB_BALANCED"){
    if(a.aged!==b.aged||a.aged&&a.ready!==b.ready)return "Aging"
    if(a.urgent!==b.urgent)return "CQT"
  }
  if(["PRIORITY","FAB_BALANCED"].includes(policy)&&a.priority!==b.priority)return "priority"
  if(policy==="FAB_BALANCED"&&a.setupUs!==b.setupUs)return "Setup µs"
  if(["EDD","FAB_BALANCED"].includes(policy)&&a.due!==b.due)return "Due"
  if(["SPT","FAB_BALANCED"].includes(policy)&&a.processUs!==b.processUs)return "Process µs"
  return "FIFO"
}

export function Scheduling({frame,locate}:{frame:Frame;locate:(tool:string)=>void}){
  const t=useText(),s=schedule(frame)
  const [tab,setTab]=useState("WIP"),[lot,setLot]=useState(""),[filter,setFilter]=useState("")
  const [sort,setSort]=useState("wait"),[decision,setDecision]=useState("")
  if(!s)return <div className="ls-empty">{t("Waiting for MES")}</div>
  const rows=s.rows.filter(r=>!filter||filter===r.status).sort((a,b)=>sort==="wait"?b.wait-a.wait:sort==="priority"?b.priority-a.priority:
    sort==="CQT"?(a.cqt?.left??Infinity)-(b.cqt?.left??Infinity):sort==="operation"?a.operation.localeCompare(b.operation):sort==="tool"?a.tool.localeCompare(b.tool):a.id.localeCompare(b.id))
  const row=rows.find(r=>r.id===lot)??rows[0]
  const d=s.decisions.find(v=>v.id===decision)??s.decisions.findLast(v=>v.candidates.some(c=>c.visitId===row?.visit))??s.decisions.at(-1)
  const list=tab==="WIP"&&row&&s.waits.some(w=>w.visitId===row.visit)?s.waits:d?.candidates??[]
  const selected=list===s.waits?null:d?.selected
  const metrics=(Object.keys(labels) as Metric[])
  const top:Metric[]=tab==="KPI"?metrics:["wip","waferWip","completed","queue","setups","violations","utilization"]
  return <main className="sc">
    <div className="sc-bar"><strong>{t("Scheduling")} / {s.policy}</strong>
      {["WIP","Dispatch","Equipment","CQT","Batch","KPI","Compare"].map(k=>
      <button key={k} data-tab={k} aria-pressed={tab===k} onClick={()=>setTab(k)}>{t(k)}</button>)}
      <span>{t("Window")} 0 – {s.window} µs</span></div>
    <div hidden={tab!=="Compare"}><Compare scenario={frame.scenarioId}/></div>
    {tab!=="Compare"&&<>
    <div className="sc-metrics">{top.map(k=><div key={k}><span>{t(labels[k])}</span><b>{fmt(s.kpi[k])}</b></div>)}</div>
    {tab==="WIP"&&<section className="sc-card"><div className="sc-bar">
      <select aria-label={t("State")} value={filter} onChange={e=>setFilter(e.target.value)}><option value="">{t("All")}</option>
        {[...new Set([...s.rows.map(r=>r.status),filter])].filter(Boolean).map(v=><option key={v} value={v}>{t(v)}</option>)}</select>
      <select aria-label={t("Sort")} value={sort} onChange={e=>setSort(e.target.value)}>{["wait","priority","CQT","tool","operation","Lot"].map(k=><option key={k} value={k}>{t(k)}</option>)}</select>
      {row&&<><b>{row.id} · {row.carrier}</b>{row.visit} {t(row.reason)}{row.tool!=="—"&&<button onClick={()=>locate(row.tool)}>3D ↗ {row.tool}</button>}</>}</div>
      <table><thead><tr>{["Lot","priority","Wafers","operation","State","Location","Equipment","Recipe","wait","CQT","Due"].map(k=><th key={k}>{t(k)}</th>)}</tr></thead>
      <tbody>{rows.map(r=><tr key={r.id} data-lot={r.id} aria-selected={row===r} onClick={()=>{setLot(r.id);setDecision("")}}>
        <td>{r.id}</td><td>P{r.priority}</td><td>{r.waferCount}</td><td>{r.operation}</td><td>{t(r.status)}</td>
        <td title={r.carrier}>{r.location}</td><td>{r.tool}</td><td>{r.recipe}</td><td>{r.wait}</td><td data-risk={r.cqt?.status}>{r.cqt?.left??"—"}</td><td>{r.due??"—"}</td></tr>)}</tbody></table></section>}
    {["Dispatch","WIP"].includes(tab)&&<section className="sc-card">
      <div className="sc-bar"><strong>{selected?t("Dispatch"):t("Waiting dispatch")}</strong>
        {tab==="Dispatch"&&<select value={d?.id??""} onChange={e=>setDecision(e.target.value)}>{s.decisions.map(v=><option key={v.id} value={v.id}>{v.at.microseconds} µs · {v.id}</option>)}</select>}
        {t(rule[s.policy])} · {t("FIFO ties")} {s.policy==="FAB_BALANCED"&&" · ↑ "+s.aging+" µs"}</div>
      <table><thead><tr>{["Lot","Equipment","Recipe","priority","Ready","Due","Process µs","Setup µs","CQT","Reason"].map(k=><th key={k}>{t(k)}</th>)}</tr></thead>
      <tbody>{list.map((c,i)=><tr key={i} aria-selected={c.visitId===row?.visit}><td>{c.lotId}</td><td>{c.equipment?.value}</td>
        <td>{c.rank?.recipe}</td><td>{c.rank?.priority}</td><td>{c.rank?.ready} {c.rank?.aged?"↑":""}</td><td>{c.rank?.due??"—"}</td>
        <td>{c.rank?.processUs??"—"}</td><td>{c.rank?.setupUs??"—"}</td><td>{c.rank?.urgent?"⚠ ":""}{c.rank?.deadline??"—"}</td>
        <td>{t(c.rejection??(c.visitId===selected?.visitId&&c.equipment?.value===selected.equipment?.value?"Selected":"Lower rank"))}
        {!c.rejection&&selected?.rank&&c.rank&&c.visitId!==selected.visitId&&
          <small> · {t(reason(s.policy,selected.rank,c.rank))}</small>}</td></tr>)}</tbody></table>
    </section>}
    {tab==="CQT"&&<section className="sc-card"><h3>{t("Visit window")}</h3><table><thead><tr>{["Lot","operation","Total","Elapsed","Remaining","State","Action"].map(k=><th key={k}>{t(k)}</th>)}</tr></thead>
      <tbody>{s.windows.map(q=><tr key={q.visit} data-risk={q.status}><td>{q.lot}</td><td>{q.from} → {q.to}</td><td>{q.maxUs}</td><td>{q.elapsed}</td><td>{q.left}</td><td>{t(q.status)}</td><td>{t(q.action)} {q.status==="Violated"&&" · "+t("CQT_EXPIRED")}</td></tr>)}</tbody></table></section>}
    {tab==="Batch"&&<section className="sc-card"><h3>{t("Wafer batches")}</h3>{!s.rows.some(r=>r.batch)&&t("No batch recipe")}
      {s.rows.filter(r=>r.batch).map(r=><p key={r.id}>{r.carrier} · {r.recipe} · {r.members.join(", ")} · {r.waferCount} / {r.batch?.maximum} · {t("Minimum")} {r.batch?.minimum} · {t("wait")} {r.wait} µs · {t("Partial timeout")} {r.batch?.partial?r.batch.waitUs+" µs":"—"} · {t(r.status)}</p>)}</section>}
    {["Equipment","KPI","Batch"].includes(tab)&&<Resources data={s} locate={locate}/>}
    </>}
  </main>
}

function Resources({data:s,locate}:{data:Schedule;locate:(id:string)=>void}){
  const t=useText()
  return <section className="sc-card"><h3>{t("Congestion")}</h3>
    <p data-note="demand">{t("Candidates include blocked requests before assignment. A lot can appear on several tools, so do not sum these counts. Queue time ends at assignment.")}</p>
    {s.tools.map(tool=><div key={tool.tool} className="sc-bar"><button onClick={()=>locate(tool.tool)}>{tool.tool} ↗</button>
      <b>{t(tool.current?.pausedAt!=null?"Paused":tool.current?.setup?"Setup":tool.current?"Processing":"Idle")}</b>
      <meter min="0" max={s.window||1} value={tool.busy}/>{tool.busy} µs ({fmt(s.window?100*tool.busy/s.window:null)}%) · {t("Setup")} ×{tool.setupCount} / {tool.setupTime} µs
      <span>{t("Paused")} {tool.paused} µs · {t("Queue time")} {fmt(tool.average)} µs · {t("Peak candidates")} {tool.maxQueue} · {t("Candidate demand")} ({tool.queue.length}) {tool.queue.map(c=>c.lotId).join(", ")}</span></div>)}
    <table><thead><tr>{["Equipment","Visit","Recipe","State","Start","End","Wafers"].map(k=><th key={k}>{t(k)}</th>)}</tr></thead>
      <tbody>{s.intervals.slice().reverse().map(i=><tr key={i.id} title={i.id}><td>{i.tool}</td><td>{i.visit}</td><td>{i.recipe}</td>
        <td>{t(i.pausedAt!=null?"Paused":i.setup?"Setup":"Processing")}</td><td>{i.start}</td><td>{i.end??"…"}</td><td>{i.wafers.length>1&&<details><summary>{t("Batch")} ×{i.wafers.length}</summary><code>{i.id}</code></details>}{i.wafers.join(", ")}</td></tr>)}</tbody></table>
  </section>
}
