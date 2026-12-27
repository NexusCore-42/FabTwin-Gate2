import {useState} from "react"
import {useText} from "./language"
import {request} from "./useSession"
import type {Frame,Meta} from "./project"
import {fmt,metrics,processView} from "./process"
import {Trend} from "./Trend"

async function experiment(mode:string){
  let f=await request<Frame>("sessions",{scenarioId:"process",mode})
  const path="sessions/"+f.id
  for(const [action,payload] of [["speed",{speed:100,accelerated:true}],["start",{}]] as const)
    f=await request<Frame>(path+"/"+action,{runId:f.id,commandId:crypto.randomUUID(),expectedVersion:f.revision,payload})
  while(f.status==="Running"){
    await new Promise(resolve=>window.setTimeout(resolve,600))
    const info=(await request<Meta[]>("sessions")).find(s=>s.id===f.id)
    if(info?.status!=="Running")f=await request<Frame>(path)
  }
  if(f.status!=="Completed"||!f.auditPassed)throw Error(f.business)
  const view=processView(f)
  return {...view,k:metrics(view.runs,view.p)}
}
type Result=Awaited<ReturnType<typeof experiment>>
export function EtchCompare(){
 const t=useText()
 const [pair,setPair]=useState<Result[]>([])
 const [busy,setBusy]=useState(""),[error,setError]=useState("")
 async function compare(){
   setPair([]);setError("")
   try{
     setBusy("Off");const a=await experiment("Off")
     setBusy("Auto");const b=await experiment("Auto")
     if(!a.key||a.key!==b.key||a.id===b.id)throw Error("Mismatch")
     setPair([a,b])
   }catch(e){setError(String(e))}finally{setBusy("")}
 }
 const [a,b]=pair
 return <div>
   <div className="pc-row"><button className="blue" data-action="etch-compare" disabled={!!busy} onClick={()=>void compare()}>
     {busy?t("Running")+" · "+busy:t("Compare")+" OFF / AUTO"}</button>
     {t("Two fresh runs from the drift preset. Live changes are excluded.")}</div>
   {error&&<p role="alert">{error}</p>}
   {a&&b&&<div className="pc-grid" data-compared={a.id}>
     <div>
       {(a.k.Valid!==b.k.Valid||a.k.Processed!==b.k.Processed)&&<p role="alert">{t("Different coverage")}</p>}
       <Trend title={t("Etch depth")} unit="nm" labels={a.runs.map(r=>r.number+" · "+r.wafer)}
        series={pair.map((v,i)=>({name:v.p.mode,color:i?"#00866e":"#336abc",values:v.runs.map(r=>r.result?.measured)}))}
        lines={[[t("Target"),a.p.target],["LSL",a.p.lsl,"#c84a3e"],["USL",a.p.usl,"#c84a3e"]]}/>
       <Trend title={t("Applied RF")} unit="W" labels={a.runs.map(r=>r.number+" · "+r.wafer)}
        series={pair.map((v,i)=>({name:v.p.mode,color:i?"#00866e":"#336abc",values:v.runs.map(r=>r.input)}))}/>
       <div className="pc-row">{pair.map(v=><a href={"#"+v.id} key={v.id}>{v.p.mode} · {v.id.slice(0,10)}</a>)}</div>
     </div>
     <table><thead><tr><th>KPI</th><th>OFF</th><th>AUTO</th><th>Δ</th></tr></thead>
       <tbody>{(Object.keys(a.k) as (keyof typeof a.k)[]).map(k=><tr key={k} data-kpi={k}>
         <td>{t(k)}</td><td>{fmt(a.k[k])}</td><td>{fmt(b.k[k])}</td><td>{fmt(b.k[k]-a.k[k])}</td>
       </tr>)}</tbody></table>
   </div>}
 </div>
}
