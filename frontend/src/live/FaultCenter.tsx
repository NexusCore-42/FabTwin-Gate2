import {useState} from "react"
import {toolStations,locationName,type Alarm} from "./project"
import {useText} from "./language"
import type {Work} from "./Operations"

function Decision({work,f}:{work:Work;f:Alarm}){
  const t=useText()
  const [reason,setReason]=useState("")
  const [confirmed,setConfirmed]=useState(false)
  const tool=work.model.equipment.find(e=>e.definition.id.value===f.equipment.value)
  const verify=!f.acknowledgedAt&&!!tool?.environment
  const disabled=!work.enabled||!reason.trim()||!confirmed||!work.actor.trim()
  const send=(action:string)=>work.send(action,{operator:work.actor,reason,confirmed,equipmentId:f.equipment.value,
    faultId:f.id,version:f.version})
  return <div className="ls-actions">
    {verify&&<strong>{t(tool?.environment?.permit?"Verify wafer custody before acknowledgment":"Acknowledge the cluster fault before clearing")}</strong>}
    {f.acknowledgedAt&&<small role="status">{t("Acknowledged. Re-enter the reason and confirm clearance separately.")}</small>}
    <input aria-label={t("Reason")} placeholder={t("Reason")} value={reason} onChange={e=>setReason(e.target.value)}/>
    <label><input type="checkbox" checked={confirmed} onChange={e=>setConfirmed(e.target.checked)}/>{work.actor} · {t("Confirm decision")}</label>
    {!f.acknowledgedAt&&<button data-action="ack-fault" disabled={disabled} onClick={()=>void send("ack-fault")}>{t("Acknowledge")}</button>}
    <button data-action="clear-fault" disabled={disabled||verify} onClick={()=>void send("clear-fault")}>{t("Clear this fault")}</button>
    {!work.enabled&&t("Read only")}
  </div>
}

export function FaultCenter(work:Work & {query:string}){
  const t=useText()
  const {frame,model}=work
  const [history,setHistory]=useState(false)
  const all=model.equipment.flatMap(e=>e.faultHistory??[])
  const [severity,setSeverity]=useState("")
  const lotOf=(f:Alarm)=>f.controlId?model.visits.find(v=>v.controlJobId===f.controlId&&v.equipment?.value===f.equipment.value)?.lotId:undefined
  // Display classification by impact at occurrence. This is not a device alarm code.
  const impact=(f:Alarm)=>f.controlId||f.wafers.length?"Error":"Warning"
  const active=all.filter(f=>!f.clearedAt)
  return <>
    <button aria-pressed={history} onClick={()=>setHistory(!history)}>{t("Review faults")} · {active.length} / {all.length} · {t("History")}</button>
    <label>{t("Job impact")} <select value={severity} onChange={e=>setSeverity(e.target.value)}>
      <option value="">—</option><option value="Error">{t("Error")}</option><option value="Warning">{t("Warning")}</option>
    </select></label>
    {frame.blockers?.map(b=><p key={b.lot}>{b.lot} · {b.equipment} · {b.reason} → {t(b.action)}</p>)}
    <table><tbody>{(history?all:active).filter(f=>(!severity||impact(f)===severity)&&JSON.stringify([f,lotOf(f)]).toLowerCase().includes(work.query.toLowerCase())).map(f=>{
      const commit=frame.faultCommits?.[f.id],id=f.equipment.value
      const tool=model.equipment.find(e=>e.definition.id.value===id)!
      const others=active.filter(a=>a.id!==f.id&&a.equipment.value===id)
      const env=tool.environment,job=model.books[id]?.active
      const arm=tool.robots.find(r=>r.transfer)
      const wafer=arm?.transfer?.wafer??job?.stage?.wafer??f.wafers[0]
      const actual=model.wafers.find(w=>w.id.value===wafer?.value)?.location
      return <tr key={f.id} data-fault={f.cause}>
        <td><button onClick={()=>{work.select(f.chamber?id+"/"+f.chamber.value:id);work.openTool(id)}}>{id} {f.chamber?.value}</button>
          <strong>{f.cause}</strong> · {t(f.clearedAt?"Cleared":f.acknowledgedAt?"Acknowledged":"Active")}
          <br/>{f.raisedAt.microseconds} µs · {f.raisedBy}
          {commit!=null&&<button onClick={()=>work.inspect(commit)}>#{commit}</button>}</td>
        <td>{t(impact(f))} · {lotOf(f)} {f.controlId}
          {!f.clearedAt&&<p>{t("Other alarms")} {others.length} · {others.map(a=>a.cause).join(", ")} · {t(tool.maintenance)} / {t(tool.control)}</p>} {f.wafers.map(w=><button key={w.value} onClick={()=>work.select(w.value)}>{w.value}</button>)}
          {env&&!f.clearedAt&&<details data-recovery-evidence><summary>{t("Check custody and reservation")}</summary>
            <p>{id} · {f.chamber?.value} · {arm?.definition.id.value} · {wafer?.value} · {job&&t(job.phase)}</p>
            <p>{locationName(actual)} → {locationName(arm?.transfer?.destination??job?.stage?.location??actual)}</p>
            <p>{t(env.pressure)} · {t(env.door==="Neither"?"Doors closed":env.door==="Vacuum"?"Vacuum door open":"Atmospheric door open")}</p>
            <p>{arm?.transfer?.custodyUnverified?t("Verify wafer custody before acknowledgment"):t("Committed locations")}</p>
            <code>{env.permit?.reservationId}</code>
          </details>}
          <details><summary>{f.id} · v{f.version}</summary><pre>{JSON.stringify(f,null,2)}</pre></details></td>
        <td>{f.clearedAt?f.clearedBy+" · "+f.clearedAt.microseconds+" µs · "+f.reason:
          <Decision key={frame.id+":"+frame.revision+":"+f.version} f={f} work={work}/>}</td>
      </tr>
    })}</tbody></table>
  </>
}

export function StationInspector({tool,selection,model:m,select,frame}:Work & {tool:string}){
  const t=useText()
  const s=toolStations(m,tool).find(a=>a.key===selection)
  if(!s||s.kind==="LoadPort")return null
  const reservations=m.ledger?.waferReservations.filter(({destination:d})=>d.owner===tool&&d.kind===s.kind&&d.position===s.name)??[]
  const equipment=m.equipment.find(e=>e.definition.id.value===tool)!
  const transfers=equipment.robots.map(r=>r.transfer).filter(x=>x&&(x.destination.position===s.name||
    x.source?.position===s.name||x.wafer.value===s.motion?.wafer))
  const job=m.books[tool]?.active
  const remaining=s.animation&&(s.animation.paused?s.animation.remaining:Math.max(0,s.animation.due-frame.virtualTime))
  const free=Array.from({length:s.capacity},(_,i)=>i+1).filter(slot=>
    !s.wafers.some(w=>w.location.slot===slot)&&!reservations.some(r=>r.destination.slot===slot))
  const alarms=equipment.faultHistory?.filter(f=>!f.clearedAt&&(!f.chamber||s.kind!=="ChamberSlot"||f.chamber.value===s.name))
  const recent=frame.events.filter(e=>e.subject===tool&&e.module==="equipment").slice(-4)
  return <section className="ls-sub" data-inspector-station={s.key}>
    {frame.blockers?.filter(b=>b.equipment===tool).map(b=><p key={b.lot}>{b.lot} · {b.reason} → {t(b.action)}</p>)}
    <h3>{t(s.kind)} · {s.name} · {t(s.status)}</h3>
    <p>{t("Wafers")} {s.wafers.length}/{s.capacity} · {t("Reservation")} {reservations.length} · {t("Available")} {free.join(", ")||"—"}</p>
    <p>{s.key} · {job?.controlId} · {alarms?.map(a=>a.cause).join(", ")}</p>
    {Array.from({length:s.capacity},(_,i)=>{
      const w=s.wafers.find(w=>w.location.slot===i+1)
      const res=reservations.find(r=>r.destination.slot===i+1)
      return <div key={i} data-slot={s.key+"/"+(i+1)}>{s.key} #{i+1} {w?<button onClick={()=>select(w.id.value)}>{w.id.value}</button>:res?.id??"—"}</div>
    })}
    {s.animation&&<p>{t(s.animation.label)} · {remaining} µs / {s.animation.duration} µs · {Math.round(100*(1-Math.min(1,remaining!/s.animation.duration)))}%</p>}
    {transfers.map(x=>x&&<p key={x.operationId}>{x.operationId} · {locationName(x.source)} → {locationName(x.destination)}</p>)}
    <details><summary>{t("Evidence")} #{frame.commitSequence}</summary><pre>{JSON.stringify({job,transfers,reservations,alarms,recent,
      processJobs:m.books[tool]?.processJobs.filter(p=>p.controlId===job?.controlId),
      observations:m.host?.jobs.filter(j=>j.equipment.value===tool&&j.jobId===job?.controlId),
      targetReservations:m.ledger?.waferReservations.filter(r=>transfers.some(t=>t?.wafer.value===r.wafer.value)),
      chamber:equipment.chambers.find(c=>c.definition.id.value===s.name),blockers:frame.blockers?.filter(b=>b.equipment===tool)},null,2)}</pre></details>
  </section>
}
