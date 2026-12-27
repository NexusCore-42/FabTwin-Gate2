import {useState} from "react"
import type {Catalog,Release} from "./project"
import type {Work} from "./Operations"
import {useText} from "./language"
import "./recipes.css"

type Rms={
  catalog:Catalog
  withdrawals:{request:{digest:string;actor:string;reason:string};at:{microseconds:number}}[]
  denials:{code:string;equipment:string;job:string;at:{microseconds:number}}[]
}
type Jobs={processJobs:{id:string;status:string;recipeId:string;processed:unknown[]
  snapshot?:Pick<Release,"body"|"digest">&{visitId:string;controlJobId:string;boundAt:{microseconds:number}}}[]}

export function RecipePanel({frame,actor,enabled,send}:Work){
  const t=useText()
  const [reason,setReason]=useState("")
  const [operator,setOperator]=useState(actor)
  const [confirm,setConfirm]=useState(false)
  const state=frame.state["process-control/rms"] as Rms|undefined
  if(!state)return <section className="ls-recipes">RMS · {t("No binding yet")}</section>
  const {catalog,withdrawals,denials}=state
  const jobs=Object.entries(frame.state).filter(([k])=>k.startsWith("device-jobs/")).flatMap(([,v])=>(v as Jobs).processJobs)
  return <section className="ls-recipes">
    <h2>{t("Recipe Lab")} · #{frame.commitSequence} · {frame.virtualTime} µs</h2>
    {denials.map((d,i)=><p key={i} role="alert" data-denial={d.code}>{d.at.microseconds} µs · {d.code} · {d.equipment} · {d.job}</p>)}
    <div className="recipe-grid">
      <article><h3>RMS · {t("Recipes")}</h3>
        {catalog.releases.map(({body:b,digest,approved})=>{
          const withdrawn=withdrawals.find(w=>w.request.digest===digest)
          const selected=b.revision===catalog.selectedRevision
          return <div key={digest} data-selected={selected}>
            <strong>{b.id} · v{b.revision} · {b.durationUs} µs</strong> · {t(withdrawn?"Withdrawn":approved?"Approved":"Unapproved")}
            <p>{b.product} / {b.operation} → {b.equipment} / {b.chamber}</p>
            <code>{digest}</code>
            {withdrawn?<p data-withdrawn>{withdrawn.at.microseconds} µs · {withdrawn.request.actor} · {withdrawn.request.reason}</p>:
              selected&&approved&&enabled&&<form onSubmit={async e=>{
                e.preventDefault()
                if(confirm&&await send("withdraw-recipe",{recipeId:b.id,revision:b.revision,digest,operator,reason,confirmed:true}))setConfirm(false)
              }}>
                <input aria-label={t("Operator")} value={operator} onChange={e=>setOperator(e.target.value)}/>
                <input id="recipe-reason" maxLength={256} placeholder={t("Reason")} aria-label={t("Reason")} value={reason} onChange={e=>setReason(e.target.value)}/>
                <label><input id="recipe-confirm" type="checkbox" checked={confirm} onChange={e=>setConfirm(e.target.checked)}/>{t("Started jobs keep their snapshot.")}</label>
                <button data-action="withdraw" disabled={!confirm||!operator.trim()||!reason.trim()}>{t("Withdraw revision")}</button>
              </form>}
          </div>
        })}
      </article>
      <article><h3>{t("Job snapshot")}</h3>
        {!jobs.length&&<p>{t("No binding yet")}</p>}
        {jobs.map(({id,status,snapshot:s,processed})=><div key={id} data-job={status}>
          <strong>{id} · {t(status)}</strong>
          {s?<div data-bound={s.body.revision}>
            <p>{s.visitId} → {s.controlJobId}</p>
            <p>{s.body.id} · v{s.body.revision} · {s.body.durationUs} µs × {processed.length} {t("Wafers")}</p>
            <p>{s.body.equipment} / {s.body.chamber} · @{s.boundAt.microseconds} µs</p>
            <code>SHA-256 · {s.digest}</code>
          </div>:<p>{t("No binding yet")}</p>}
        </div>)}
      </article>
    </div>
  </section>
}
