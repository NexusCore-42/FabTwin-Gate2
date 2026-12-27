import {useText} from "./language"
import {useEffect,useState,type ReactNode} from "react"
import {ChevronRight, Crosshair, Database, FlaskConical, Info, X} from "lucide-react"
import {FaultCenter, StationInspector} from "./FaultCenter"
import {locationName,type Frame,type LiveEvent,type Projection,type Recovery,type Send} from "./project"
import {catalog} from "../adapters/engineeringEvents"

export type Sheet="lot"|"fault"|"session"|"transport"|"admit"
export type Work = {
  frame:Frame;model:Projection;selection?:string;openTool:(id:string)=>void;select:(id:string)=>void;inspect:(commit?:number)=>void
  send:Send;enabled:boolean;open:(s:Sheet)=>void;actor:string;setPanel:(v:string)=>void;follow:boolean;setFollow:(value:boolean)=>void
}
const idOf=(x:{value:string})=>x.value
const stateFields = new Set(["Health","Processing","Control","Maintenance","Mode","E84 readiness",
  "Recovery","Handoff","Motion","Phase","Audit","Cycle time","Observation age","Occupants","State hash"])
function Fields({rows}:{rows:Record<string,ReactNode>}){
  const t=useText()
  function display(key:string,value:ReactNode){
    if(value==null) return t("Unknown")
    if(typeof value==="boolean") return t(value?"Yes":"No")
    if(typeof value==="string" && stateFields.has(key)) return t(value)
    return value
  }
  return <dl>{Object.entries(rows).map(([key,value])=><div key={key}><dt>{t(key)}</dt>
    <dd>{display(key,value)}</dd></div>)}</dl>
}
function Raw({data,title="Evidence"}:{data:unknown;title?:string}){
  const t=useText()
  const [shown,setShown]=useState(false)
  return <details className="ls-raw" onToggle={e=>setShown(e.currentTarget.open)}><summary>{t(title)}</summary>
    {shown&&<pre>{JSON.stringify(data,null,2)}</pre>}</details>
}
function Link({id,work}:{id?:string;work:Work}){
  return id?<button className="ls-link" onClick={()=>work.select(id)}>{id}<ChevronRight/></button>:<>—</>
}
function Use({work,action,title,data={},blocked=false}:{work:Work;action:string;title:string;data?:Record<string,unknown>;blocked?:boolean}){
  const t=useText()
  return <button data-action={action} disabled={!work.enabled||blocked}
    onClick={()=>void work.send(action,{...data,operator:work.actor,reason:"Studio · "+title})}>{t(title)}</button>
}
function Case({item,work}:{item:Recovery;work:Work}){
  const t=useText()
  const [reason,setReason]=useState("")
  const [user,setUser]=useState(work.actor)
  const physical=work.model.jobs.find(j=>j.id===item.controlJobId)
  const host=work.model.host?.jobs.find(j=>j.jobId===item.controlJobId)
  const tx=work.model.host?.transactions.find(t=>t.request.requestId===item.originalRequestId)
  const held=work.model.carriers.find(c=>c.id.value===item.carrierId.value)
  return <div className="ls-case">
    <strong>{item.lotId} · {t(item.status)} · v{item.version}</strong> <Link id={item.equipmentId?.value} work={work}/>
    <p>{item.reason}</p>
    <p>{t("Case")} {item.id} · <Link id={item.carrierId.value} work={work}/> · {locationName(held?.location)}</p>
    <p>{t("Physical CJ")} {t(physical?.status??"Unknown")} · {t("Host CJ")} {t(host?.status??"Unknown")} · {t("Request")} {t(tx?.state??"Unknown")}</p>
    {item.inspection?.map(w=><p key={w.wafer.value}><Link id={w.wafer.value} work={work}/> · {t(w.outcome)} · {locationName(w.confirmedLocation)}</p>)}
    {item.status==="AwaitingDisposition"&&item.allowedAction&&<>
      <p>{t("Next action")} · {t(item.allowedAction)}</p>
      <small>{t("Local simulation operator")}</small>
      <input aria-label={t("Operator")} value={user} onChange={e=>setUser(e.target.value)}/>
      <input aria-label={t("Decision reason")} value={reason} placeholder={t("Decision reason")} onChange={e=>setReason(e.target.value)}/>
      <button data-action="authorize-recovery" disabled={!work.enabled||!reason.trim()||!user.trim()||item.allowedAction==="EngineeringReview"}
        onClick={()=>void work.send("authorize-recovery",{caseId:item.id,version:item.version,action:item.allowedAction,reason,operator:user,confirmed:true})}>
        Confirm {t(item.allowedAction)} · v{item.version}</button></>}
    {tx&&<Raw title="Original transaction" data={tx}/>}
    <Raw data={item} title="Case evidence"/>
  </div>
}
function Slots({work,id}:{work:Work;id:string}){
  const t=useText()
  const {model}=work
  const carrier=model.carriers.find(c=>c.id.value===id)
  if(!carrier)return null
  const assigned=model.lots.find(l=>l.definition.carrier.value===id)?.manifest?.assignments
  return <div className="ls-slots"><h3>{t("Slot map")} · {id}</h3>
    {Array.from({length:carrier.capacity},(_,i)=>carrier.capacity-i).map(n=>{
      const current=model.wafers.find(w=>w.location.kind==="CarrierSlot"&&w.location.owner===id&&w.location.slot===n)
      const original=assigned?.find(a=>a.slot===n)?.wafer.value
      const away=!current&&original&&model.wafers.find(w=>w.id.value===original)
      return <button key={n} disabled={!current&&!original} onClick={()=>work.select(current?.id.value??original!)}>
        <code>{String(n).padStart(2,"0")}</code>{current?"● "+current.id.value:t("○ Empty")}{away&&<small> {original} → {locationName(away.location)}</small>}</button>
    })}
  </div>
}

export function Inspector(work:Work){
  const t=useText()
  const {model:m,frame:f,selection:id,follow,setFollow}=work
  const obj=m.objects.find(o=>o.id===id)
  const lot=m.lots.find(l=>l.definition.id===id), visit=m.visits.find(v=>v.id===lot?.currentVisitId)
  const route=m.mes?.routes.find(r=>r.id===lot?.definition.routeId&&r.revision===lot.definition.routeRevision)
  const lotCommand={lotId:id,version:lot?.version}
  const eq=m.equipment.find(t=>t.definition.id.value===(obj?.parentId??id))
  const tool=eq?.definition.id.value, ports=eq?.loadPorts??[]
  const port=ports.find(p=>p.definition.id.value===id)
  const verification=tool&&id?m.verify(tool,id):undefined
  const observed=m.host?.carriers.find(c=>c.equipment.value===tool&&c.port.value===id)
  const carrier=m.carriers.find(c=>c.id.value===id)
  const atPort=m.carriers.find(c=>c.location.owner===id&&c.location.kind==="LoadPort")
  const wafer=m.wafers.find(w=>w.id.value===id)
  const reported=m.host?.wafers.find(w=>w.wafer.value===id)
  const vehicle=m.vehicles.find(v=>v.id===id)
  const execution=m.fleet?.executions.find(e=>e.id===vehicle?.executionId)
  const order=m.orders.find(o=>o.demand.orderId===id)
  const track=m.topology.segments.find(s=>s.id===id)
  const data={equipmentId:tool}
  const link=(key?:string)=><Link id={key} work={work}/>
  const actions=(name:string,title:string,payload:Record<string,unknown>=data,blocked=false)=>
    <Use work={work} action={name} title={title} data={payload} blocked={blocked}/>
  const elapsed=(t?:{microseconds:number})=>t?(f.virtualTime-t.microseconds)+" µs":"Awaiting observation"
  return <>
    <h2><Info/> {t("Inspector")} <span className="ls-grow"/><button aria-pressed={follow} onClick={()=>setFollow(!follow)}><Crosshair/>{t("Follow")}</button></h2>
    <div className="ls-scroll" key={id}>
      <div className="ls-title"><small>{t(obj?.kind??"Session")}</small><strong>{id??f.scenarioId}</strong>
        <span><i className="ls-dot" data-state={obj?.status}/>{t(obj?.status??f.status)}</span></div>
      {lot&&<>
        <Fields rows={{Product:lot.definition.product,Route:route?.id+" · r"+route?.revision,Priority:lot.definition.priority,
          Carrier:link(lot.definition.carrier.value),Wafers:lot.definition.wafers.length,Operation:visit?.operationId??"—",
          Progress:m.visits.filter(v=>v.lotId===id&&v.status==="Completed").length+" / "+route?.operations.length,
          Equipment:link(visit?.equipment?.value),Job:visit?.controlJobId??"—",Transport:link(visit?.outboundOrderId??visit?.inboundOrderId),
          "Cycle time":lot.releasedAt?((lot.finishedAt?.microseconds??f.virtualTime)-lot.releasedAt.microseconds)+" µs":"Not released",
          Reason:lot.reason??visit?.reason??m.mes?.waits.find(w=>w.lotId===id)?.rejection??"—"}}/>
        <div className="ls-actions">{actions("release-lot","Release",lotCommand,lot.status!=="Created")}
          {lot.status==="Held"?actions("release-hold","Release hold",lotCommand,!lot.beforeHold||lot.reason==="CQT_EXPIRED"):actions("hold-lot","Hold",lotCommand,!["Released","WaitingDispatch","InProduction"].includes(lot.status))}
          {actions("cancel-lot","Cancel",lotCommand,!["Created","Released","WaitingDispatch"].includes(lot.beforeHold??lot.status))}</div>
        {m.cases.filter(c=>c.lotId===id).map(c=><Case work={work} item={c} key={c.id+c.version}/>)}
        <h3>{t("Wafer locations")} · #{f.commitSequence}</h3>
        {lot.definition.wafers.map(w=>{
          const at=m.wafers.find(x=>x.id.value===w.value)?.location
          return <p key={w.value} data-wafer-at={w.value}>{link(w.value)} · {t(at?.kind)} {locationName(at)}</p>
        })}
        <h3>{t("Process route")}</h3>
        {route?.operations.map((op,i)=>{
          const v=m.visits.find(x=>x.lotId===id&&x.index===i)
          return <details key={op.id} className="ls-op"><summary>{v?.status==="Completed"?"✓":v?"●":"○"} {i+1} · {op.id}<small>{t(v?.status)}</small></summary>
            <Fields rows={{Group:op.equipmentGroup,Recipe:op.recipeId,Equipment:link(v?.equipment?.value),
              "Wait time":v?.startedAt?v.startedAt.microseconds-v.readySince.microseconds+" µs":"—"}}/>{v&&<Raw data={v} title="Operation visit"/>}</details>
        })}
      </>}
      {eq&&<>
        <h3>{t("Physical state")} · {tool}</h3>
        <Fields rows={{Health:eq.health,Processing:eq.processing,Control:eq.control,Maintenance:eq.maintenance,
          "Load ports":ports.map(p=><Link key={p.definition.id.value} id={p.definition.id.value} work={work}/>)}}/>
        {port&&<>
          <Fields rows={{Mode:port.accessMode,"E84 readiness":port.readiness,Recovery:port.recovery,Reservation:port.reservationId??"—",
            Carrier:link(atPort?.id.value),"ID verified":verification?.carrierVerified,"Map verified":verification?.slotMapVerified,Access:verification?.accessGranted}}/>
          <h3>{t("Host observed state")}</h3>
          <Fields rows={{Carrier:observed?.carrier?.value??"Awaiting observation","ID verified":observed?.carrierVerified,
            "Map verified":observed?.slotMapVerified,Access:observed?.accessGranted,Handoff:observed?.handoff,"Observation age":elapsed(observed?.observedAt)}}/>
          <div className="ls-actions">{actions("query-carrier","Query carrier",{...data,portId:id})}</div>
          {atPort&&<Slots id={atPort.id.value} work={work}/>}
        </>}
        <div className="ls-actions">
          {eq.faults.length===0?actions("equipment-fault","Inject fault"):
          <button onClick={()=>work.setPanel("faults")}>{t("Review faults")}</button>}
          {eq.control==="Remote"?actions("equipment-local","Set local"):actions("equipment-remote","Set remote")}
          {eq.maintenance==="Clear"?actions("maintenance-on","Maintenance"):actions("maintenance-off","Clear maintenance")}
        </div>
        <h3>{t("Chambers & robots")}</h3>
        {eq.chambers.map(c=><section className="ls-sub" key={c.definition.id.value}>
          {link(tool+"/"+c.definition.id.value)} · {t(c.processing)} · {t(c.fault)}
          <p>{c.currentRecipe??t("No current recipe")} {c.work?.wafers?.map(idOf).join(", ")}</p>
          {c.fault==="Clear"?actions("chamber-fault","Chamber fault",{...data,chamberId:c.definition.id.value}):
            <button onClick={()=>work.setPanel("faults")}>{t("Review faults")}</button>}
          <Raw data={c} title="Work and recipes"/></section>)}
        {eq.robots.map(r=><Raw key={r.definition.id.value} title={r.definition.id.value+" · "+t(r.transfer?"Transferring":"Idle")} data={r}/>)}
        <button onClick={()=>work.setPanel("jobs")}>{t("Process & control jobs")}</button>
        <StationInspector {...work} tool={tool!}/>
        <Raw data={eq.faults} title="Equipment alarms"/>
      </>}
      {vehicle&&<>
        <Fields rows={{Health:vehicle.health,Motion:vehicle.motion,Position:vehicle.segment??vehicle.node,Execution:vehicle.executionId??"—",
          Order:link(execution?.demand.orderId),Phase:execution?.phase??"—",Carrier:link(m.carriers.find(c=>c.location.owner===id)?.id.value),
          Destination:locationName(execution?.demand.destination),Zones:vehicle.permit?.zones?.join(", ")??"—",Failure:execution?.failure??"—"}}/>
        <div className="ls-actions">{vehicle.health==="Available"?actions("oht-fault","OHT breakdown",{vehicleId:id}):actions("oht-recover","Recover OHT",{vehicleId:id})}
          {execution?.phase==="RecoveryRequired"&&actions("recover-transport","Resume transport",{orderId:execution.demand.orderId},vehicle.health!=="Available")}</div>
        <Raw data={vehicle} title="Vehicle & permit"/>{execution&&<Raw data={execution} title="Execution"/>}
      </>}
      {order&&<>
        <Fields rows={{Carrier:link(order.demand.carrier.value),Source:locationName(order.demand.source),Destination:locationName(order.demand.destination),
          Phase:order.lastProgress?.phase,Reason:order.lastProgress?.reason??"—"}}/>
        {id?.startsWith("manual/")&&actions("cancel-transport","Cancel transport",{orderId:id,version:order.version})}
        <Raw data={order}/>
      </>}
      {(carrier||wafer)&&<>
        <Fields rows={{Location:locationName(obj?.location),Owner:link(obj?.location?.position?obj.location.owner+"/"+obj.location.position:obj?.location?.owner),
          Version:(carrier??wafer)?.version,Lot:link(m.lots.find(l=>carrier?l.definition.carrier.value===id:l.definition.wafers.some(w=>w.value===id))?.definition.id)}}/>
        {carrier&&<Slots work={work} id={carrier.id.value}/>}
        {wafer&&<>
          <h3>{t("Host observed state")}</h3>
          <Fields rows={{Location:locationName(reported?.location),"Observation age":elapsed(reported?.observedAt)}}/>
          {Object.entries(f.state).filter(([k])=>k.startsWith("device-wafer/")&&k.endsWith("/"+id)).map(([k,v])=><Raw key={k} data={v} title={k}/>)}
        </>}
      </>}
      {id&&(track||obj?.kind==="zone")&&<>
        <Fields rows={{Occupants:m.replay.occupied.get(id)?.map(v=><Link id={v} key={v} work={work}/>)??"Empty"}}/>
        <Raw data={track??m.topology.zones.find(z=>z.id===id)} title="Traffic resource"/>
      </>}
      {id&&m.topology.endpoints.filter(e=>e.owner===id).map(e=><div className="ls-sub" key={e.slot}>
        {e.nodeId} · {e.slot} {link(m.carriers.find(c=>c.location.owner===id&&c.location.slot===e.slot)?.id.value)}
        <div className="ls-actions">{[true,false].map(value=><Use key={String(value)} work={work} action="set-endpoint" title={value?"Enable":"Disable"} data={{...e,available:value}}/>)}</div>
      </div>)}
      <h3>{t("Observation")}</h3>
      <Fields rows={{Commit:f.commitSequence,Time:f.virtualTime+" µs","State version":f.stateVersion,"Audit":f.auditPassed===true?"Passed":f.auditPassed===false?"Failed":"Unknown"}}/>
    </div>
  </>
}

const panels={events:"Events",production:"Production",amhs:"AMHS",jobs:"PJ / CJ",communication:"Communication",faults:"Incidents",recovery:"Recovery",dispatch:"Dispatch",metrics:"KPI"}
function Fact({event:e,work:w}:{event:LiveEvent;work:Work}){
  return <tr>
    <td><button data-history={e.commitSequence} onClick={()=>w.inspect(e.commitSequence)}>#{e.commitSequence}.{e.factIndex}</button></td>
    <td>{e.virtualTime} µs</td><td>{e.type}</td><td>{e.subject}</td>
    <td>{e.correlationId??"—"}</td><td><Raw data={e}/></td>
  </tr>
}
function Table({columns,children}:{columns:string[];children:ReactNode}){
  const t=useText()
  return <table><thead><tr>{columns.map(c=><th key={c}>{t(c)}</th>)}</tr></thead><tbody>{children}</tbody></table>
}
export function MonitorPanel(work:Work & {panel:string}){
  const t=useText()
  const {model:m,frame:f,panel}=work
  const [query,setQuery]=useState("")
  const matches=(s:string)=>s.toLowerCase().includes(query.toLowerCase())
  const facts=f.events.filter(e=>matches(e.type+" "+e.subject+" "+e.correlationId)&&
    (panel!=="faults"||catalog.has(e.type))).reverse()
  const link=(id?:string)=><Link work={work} id={id}/>
  return <section className="ls-monitor">
    <div className="ls-tabs">
      {Object.entries(panels).map(([key,name])=><button key={key} data-panel={key} aria-pressed={key===panel}
        onClick={()=>{work.setPanel(key);setQuery("")}}>{t(name)}</button>)}
      <span className="ls-grow"/>
      {["events","faults","communication"].includes(panel)&&<input value={query} onChange={e=>setQuery(e.target.value)} placeholder={t("Filter…")} aria-label={t("Filter evidence")}/>}
      {panel==="amhs"&&<button disabled={!work.enabled} data-action="open-transport" onClick={()=>work.open("transport")}>{t("New order")}</button>}
      {panel==="production"&&<button disabled={!work.enabled} data-action="admit" onClick={()=>work.open("admit")}>{t("Admit material")}</button>}
    </div>
    <div className="ls-scroll" key={panel}>
      {panel==="faults"&&<FaultCenter {...work} query={query}/>}
      {panel==="events"||panel==="faults"?<>
        {!facts.length?<p className="ls-empty">{t("No matching events in the current window.")}</p>:
          <Table columns={["Commit","Time","Event · recent window","Subject","Correlation ID","Fact"]}>
            {facts.map(e=><Fact work={work} key={e.commitSequence+"."+e.factIndex} event={e}/>)}
          </Table>}
      </>:panel==="jobs"?
        <Table columns={["Type","Job ID","Equipment","Physical","Host CJ","Carrier","Operations","Evidence"]}>
          {m.jobs.slice().reverse().map(j=>{
            const control=!!j.processJobs
            const obs=m.host?.jobs.find(o=>o.jobId===(j.controlId??j.id))
            return <tr key={j.id}><td>{control?"CJ":"PJ"}</td><td>{j.id}</td><td>{link(j.tool)}</td><td>{t(j.status)}</td>
              <td>{t(obs?.status??"Awaiting observation")}</td><td>{link(j.carrier.value)}</td>
              <td>{control&&<><Use work={work} action="query-job" title="Query" data={{equipmentId:j.tool,controlJobId:j.id}}/>
                <Use work={work} action="abort-job" blocked={j.status!=="Running"} title="Abort" data={{equipmentId:j.tool,controlJobId:j.id}}/></>}</td>
              <td><Raw data={{physical:j,host:obs}}/></td></tr>
          })}
        </Table>:panel==="communication"?<>
          <Raw data={m.host} title="EAP · Host observations and reconciliation"/>
          <Table columns={["Request","Equipment","Service","State","Reason","Transaction"]}>
          {m.host?.transactions.filter(t=>matches(t.request.requestId+t.request.service+t.state)).reverse().map(tx=>
            <tr key={tx.request.requestId}><td>{tx.request.requestId}</td><td>{link(tx.request.equipment.value)}</td><td>{tx.request.service}</td><td>{t(tx.state)}</td><td>{tx.response?.reason??"—"}</td><td><Raw data={tx}/></td></tr>)}
          </Table></>:panel==="recovery"?<>
            {m.cases.length?m.cases.map(c=><Case work={work} item={c} key={c.id+c.version}/>):<p className="ls-empty">{t("No production recovery cases. Inspect interrupted vehicles or chambers to recover physical faults.")}</p>}
          </>:panel==="production"?<>
            <Table columns={["Lot","Product","Route","FOUP","State","Operation","Tool","Hold reason"]}>
              {m.lots.map(l=>{const v=m.visits.find(v=>v.id===l.currentVisitId);return <tr key={l.definition.id}>
                <td>{link(l.definition.id)}</td><td>{l.definition.product}</td><td>{l.definition.routeId}</td>
                <td>{link(l.definition.carrier.value)}</td><td>{t(l.status)}</td><td>{v?.operationId}</td><td>{link(v?.equipment?.value)}</td><td>{l.reason}</td>
              </tr>})}
            </Table>
            <Raw title="Products, routes and recipes" data={m.mes?.routes}/><Raw title="Visit history" data={m.visits}/>
          </>:panel==="amhs"?<>
            <Table columns={["Order","FOUP","Source","Destination","Vehicle","Status","Execution"]}>
            {m.orders.slice().reverse().map(o=>{const e=m.fleet?.executions.find(e=>e.id===o.lastProgress?.executionId);return <tr key={o.demand.orderId}>
              <td>{link(o.demand.orderId)}</td><td>{link(o.demand.carrier.value)}</td>
              <td>{locationName(o.demand.source)}</td><td>{locationName(o.demand.destination)}</td>
              <td>{link(e?.vehicleId)}</td><td>{t(o.status)}</td><td><Raw data={e??o}/></td></tr>})}
            </Table>
            <Raw title="Fleet, route segments and reservations" data={m.fleet}/>
          </>:panel==="dispatch"?<>
            <Raw title="Waiting candidates" data={m.mes?.waits}/>
            <Table columns={["Time","Lot","Visit","Selected tool","Candidates & rejections"]}>
            {m.mes?.decisions.slice().reverse().map(d=><tr key={d.id}><td>{d.at.microseconds} µs</td><td>{link(d.selected?.lotId)}</td>
              <td>{d.selected?.visitId}</td><td>{link(d.selected?.equipment?.value)}</td><td><Raw data={d}/></td></tr>)}
            </Table>
          </>:<><Fields rows={{"Audit passed":f.auditPassed,"State hash":f.stateHash??"Available at completion"}}/><pre>{JSON.stringify(f.metrics,null,2)}</pre></>}
    </div>
  </section>
}

const faults:Record<string,string>={
  "equipment-fault":"Equipment down","chamber-fault":"Chamber interruption","oht-fault":"OHT breakdown",
  dropResponse:"Drop next response",dropCompletion:"Drop completion report",delayResponse:"Delay response",
  duplicate:"Duplicate message",queryTimeout:"Query timeout",carrierMismatch:"Carrier ID mismatch",
  slotMismatch:"Slot map mismatch",carrierReadFailure:"Carrier read failure",unknownObservation:"Unknown observation",clear:"Clear link rule",
}
type DialogProps = Work & {kind:Sheet;close:()=>void;notice:string;setActor:(s:string)=>void;children:ReactNode}
export function Modal({kind,close,notice,actor,setActor,frame,model,selection,enabled,send,children}:DialogProps){
  const t=useText()
  const {routes,carriers,destinations,stock=[]}=frame.options
  const [newId,setNewId]=useState("")
  const [quantity,setQuantity]=useState(25)
  const [lotId,setLot]=useState("")
  const [routeIndex,setRoute]=useState(0)
  const route=routes[routeIndex]
  const [product,setProduct]=useState(route?.products[0]??"")
  const [carrierId,setCarrier]=useState(carriers[0]?.id??"")
  const carrier=carriers.find(c=>c.id===carrierId)
  const [priority,setPriority]=useState(3)
  const [destination,setDestination]=useState(0)
  const [fault,setFault]=useState("equipment-fault")
  const [trigger,setTrigger]=useState("immediate")
  const [atUs,setAtUs]=useState(frame.virtualTime+1)
  const [target,setTarget]=useState("")
  const [reason,setReason]=useState("")
  const [service,setService]=useState("")
  const [delay,setDelay]=useState(40)
  const physical=fault.endsWith("-fault")
  const targets=fault==="oht-fault"?model.vehicles.map(v=>v.id):fault==="chamber-fault"?
    model.equipment.flatMap(t=>t.chambers.map(c=>t.definition.id.value+"/"+c.definition.id.value)):model.equipment.map(t=>t.definition.id.value)
  const chosen=target||targets.find(t=>t===selection)||targets[0]||""
  const [equipmentId,chamberId]=chosen.split("/")
  useEffect(()=>{
    function escape(e:KeyboardEvent){if(e.key==="Escape")close()}
    window.addEventListener("keydown",escape);return()=>window.removeEventListener("keydown",escape)
  },[close])
  const duplicate=model.lots.some(l=>l.definition.id===lotId.trim())
  const ready=enabled&&!!actor.trim()
  async function submit(release=false){
    const fields={operator:actor,reason:reason||"Studio · "+kind}
    const ok=kind==="admit"?await send("admit-material",{...fields,carrierId:newId.trim(),quantity,...stock[destination]}):
      kind==="lot"?await send("create-lot",{...fields,lotId:lotId.trim(),product,routeId:route.id,routeRevision:route.revision,
      priority,carrierId,quantity:carrier?.wafers.length,autoRelease:release}):kind==="transport"?
      await send("transport",{...fields,carrierId,priority,...destinations[destination]}):
      await send(physical?fault:"link-fault",{...fields,mode:fault,equipmentId,chamberId,vehicleId:chosen,
        trigger,atUs:trigger==="atTime"?atUs:undefined,service:service||undefined,delayUs:delay})
    if(ok)close()
  }
  return <div className="ls-shade">
    <section role="dialog" aria-modal="true" className="ls-modal">
      <h2>{kind==="fault"?<FlaskConical/>:<Database/>}
        {t({lot:"Create production lot",fault:"Inject fault",transport:"Manual transport order",session:"Session controls",admit:"External material admission"}[kind])}
        <span className="ls-grow"/><button aria-label={t("Close")} onClick={close}><X/></button></h2>
      <div className="ls-form">
      {kind==="session"?children:<>
        {kind==="admit"&&<>
          <label>{t("New carrier ID")}<input id="carrier-id" maxLength={100} value={newId} onChange={e=>setNewId(e.target.value)}/></label>
          <label>{t("Wafer quantity")}<input id="quantity" type="number" min="1" max="25" value={quantity} onChange={e=>setQuantity(Number(e.target.value))}/></label>
          <label>{t("Free stocker slot")}<select value={destination} onChange={e=>setDestination(Number(e.target.value))}>
            {stock.map((s,i)=><option value={i} key={i}>{locationName(s)}</option>)}</select></label>
          {!stock.length&&<p role="alert">{t("No available stocker slot in this session.")}</p>}
        </>}
        {kind==="lot"&&<>
          <label>{t("Lot ID")}<input id="lot-id" autoFocus placeholder="LOT-0001" value={lotId} maxLength={128} onChange={e=>setLot(e.target.value)}/></label>
          {duplicate&&<p role="alert">{t("This lot ID is already in use.")}</p>}
          <label>{t("Route & revision")}<select value={routeIndex} onChange={e=>{const n=Number(e.target.value);setRoute(n);setProduct(routes[n].products[0])}}>
            {routes.map((r,i)=><option value={i} key={i}>{r.id} · r{r.revision}</option>)}</select></label>
          <label>{t("Product")}<select value={product} onChange={e=>setProduct(e.target.value)}>{route?.products.map(p=><option key={p}>{p}</option>)}</select></label>
          <small>{route?.operations.map(o=>o.recipeId).join(" → ")}</small>
        </>}
        {(kind==="lot"||kind==="transport")&&<>
          <label>{t("Existing material")}<select value={carrierId} onChange={e=>setCarrier(e.target.value)}>
            {carriers.map(c=><option value={c.id} key={c.id}>{c.id} · {c.owner} / {c.slot} · {c.wafers.length} {t("wafers")}</option>)}
          </select></label>
          {carrier?<small>{carrier.wafers.join(", ")}</small>:<p role="alert">{t("No unclaimed stock. Choose a manual production scenario.")}</p>}
          {kind==="transport"&&<label>{t("Destination")}<select value={destination} onChange={e=>setDestination(Number(e.target.value))}>
            {destinations.map((d,i)=><option value={i} key={i}>{t(d.kind)} · {locationName(d)}</option>)}</select></label>}
          <label>{t("Priority")}<input type="number" min="0" value={priority} onChange={e=>setPriority(Number(e.target.value))}/></label>
        </>}
        {kind==="fault"&&<>
          <label>{t("Fault type")}<select id="fault-type" value={fault} onChange={e=>{setFault(e.target.value);setTarget("");setService("");setTrigger("immediate")}}>
            {Object.entries(faults).map(([k,v])=><option value={k} key={k}>{t(v)}</option>)}</select></label>
          <label>{t("Target")}<select id="fault-target" value={chosen} onChange={e=>setTarget(e.target.value)}>
            {targets.map(t=><option key={t}>{t}</option>)}</select></label>
          {!physical&&<label>{t("Service")}<select value={service} onChange={e=>setService(e.target.value)}>
            <option value="">{t("Next match")}</option>{["job.control.start","carrier.verify-id","carrier.verify-slots","carrier.access"].map(s=><option key={s}>{s}</option>)}</select></label>}
          {fault==="delayResponse"&&<label>{t("Delay (µs)")}<input type="number" value={delay} onChange={e=>setDelay(Number(e.target.value))}/></label>}
          <label>{t("Trigger")}<select id="fault-trigger" value={trigger} onChange={e=>setTrigger(e.target.value)}>
            <option value="immediate">{t(physical?"Immediately":"Arm next match")}</option><option value="atTime">{t("At virtual time")}</option>
            {physical&&(fault==="oht-fault"?<option value="ohtPickup">{t("On pickup")}</option>:<>
              <option value="processingStart">{t("On processing start")}</option><option value="carrierArrival">{t("On carrier arrival")}</option>
              <option value="robotTransfer">{t("On robot transfer")}</option><option value="hostRequest">{t("On Host request")}</option>
            </>)}</select></label>
          {trigger==="atTime"&&<label>{t("Virtual time (µs)")}<input id="fault-at" type="number" min={frame.virtualTime} max={frame.horizon} value={atUs} onChange={e=>setAtUs(Number(e.target.value))}/></label>}
          <small>{t(physical?"Until manual recovery":"Link rule · check Host transactions for the outcome")}</small>
          <label>{t("Reason")}<input id="fault-reason" placeholder={t("Engineering experiment")} value={reason} onChange={e=>setReason(e.target.value)}/></label>
        </>}
      </>}
      <label>{t("Operator")}<input value={actor} onChange={e=>setActor(e.target.value)}/></label>
      {notice&&<small role="status">{notice}</small>}
      <div className="ls-actions">
        <button onClick={close}>{t("Cancel")}</button>
        {kind==="lot"&&<button data-action="submit-lot" disabled={!ready||!carrier||!lotId.trim()||duplicate||!product} onClick={()=>void submit()}>{t("Create")}</button>}
        {kind==="admit"&&<button data-action="admit-material" className="blue" disabled={!ready||!newId.trim()||!stock[destination]||!Number.isInteger(quantity)||quantity<1||quantity>25}
          onClick={()=>void submit()}>{t("Admit material")}</button>}
        {kind!=="session"&&kind!=="admit"&&<button data-action={kind==="lot"?"submit-release":kind==="fault"?"submit-fault":"submit-transport"} className="blue"
          disabled={!ready||(kind!=="fault"&&!carrier)||(kind==="lot"&&(!lotId.trim()||duplicate||!product))||(kind==="fault"&&(!chosen||!reason.trim()))}
          onClick={()=>void submit(true)}>{t(kind==="lot"?"Create & release":kind==="fault"?"Apply fault":"Request transport")}</button>}
      </div>
      </div>
    </section>
  </div>
}
