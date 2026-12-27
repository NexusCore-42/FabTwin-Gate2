import type { ReplayKey, StudioLocation, StudioObject, StudioTopology } from "../adapters/contracts"
import type { ReplayFrame } from "../app/replay"

type Identifier = { value:string }
type Duration = { microseconds:number }
export type Scenario = { id:string; name:string; description:string; recipes?:Catalog }
export type Release={body:{id:string;revision:number;durationUs:number;product:string;operation:string;equipment:string;chamber:string};digest:string;approved:boolean}
export type Catalog={selectedRevision:number;releases:Release[]}
export type Meta = {
  comparisonKey?:string; id:string; runId:string; scenarioId:string; status:string; business:string; revision:number
  commitSequence:number; stateVersion:number; virtualTime:number; pendingCount:number
  speed:number; actualSpeed:number; unitsPerSecond:number;accelerated:boolean; realTime:boolean; checkpoint:boolean; horizon:number; error?:string
}
export type LiveEvent = {
  commitSequence:number; factIndex:number; virtualTime:number; type:string; subject:string
  payload:Record<string, unknown>; correlationId?:string; causationId?:string; module?:string
}
export type Route = { id:string; revision:number; products:string[]; operations:{id:string;equipmentGroup:string;recipeId:string}[] }
export type Frame = Meta & {
  faultCommits?:Record<string,number>
  production?:{progressCapable:number;waiting:number;awaitingDisposition:number}
  blockers?:{lot:string;equipment?:string;reason:string;action:string}[]
  pickPoints?:Record<string,StudioLocation>
  auditPassed:boolean; metrics:unknown; stateHash?:string
  events:LiveEvent[]; state:Record<string,unknown>
  delta?:boolean;previousVersion?:number
  options:{routes:Route[];carriers:{id:string;owner:string;slot:number;wafers:string[]}[];destinations:StudioLocation[];stock?:StudioLocation[]}
}
export type Send = (action:string,payload?:Record<string,unknown>) => Promise<boolean>

type Vehicle = { id:string; health:string; motion:string; executionId?:string; segment?:string;node?:string; version:number
  permit?:{ enteredAt:Duration;due:Duration;loaded:boolean;orderId:string;zones:string[] } }
type Fleet = {
  definition:{nodes:StudioTopology["nodes"];zones:StudioTopology["zones"]
    segments:{id:string;from:string;to:string;zone?:string;capacity:number;duration:Duration}[]
    endpoints:{location:StudioLocation;node:string;port?:{equipment:Identifier}}[] }
  vehicles:Vehicle[];executions:{id:string;phase:string;failure?:string;remainingTravel?:Duration;demand:Demand;vehicleId:string}[]
  unavailableEndpoints:StudioLocation[]
}
type Demand = {orderId:string;carrier:Identifier;source:StudioLocation;destination:StudioLocation;priority:number}
type Order = {demand:Demand;status:string;version:number;lastProgress?:{reason?:string;phase:string;executionId:string}}
type Lot = { definition:{id:string;product:string;routeId:string;routeRevision:number;carrier:Identifier;wafers:Identifier[];priority:number}
  releasedAt?:Duration;finishedAt?:Duration;currentVisitId?:string;reason?:string;status:string;version:number;beforeHold?:string
  manifest?:{assignments:{wafer:Identifier;slot:number}[]} }
type Visit = {id:string;lotId:string;index:number;status:string;equipment?:Identifier;port?:Identifier;operationId:string;controlJobId?:string
  processJobId?:string;inboundOrderId?:string;outboundOrderId?:string;readySince:Duration;startedAt?:Duration;finishedAt?:Duration;reason?:string}
export type Recovery = {id:string;lotId:string;equipmentId:Identifier;reason:string;status:string;version:number;allowedAction:string;visitId:string;waferIds:Identifier[];controlJobId?:string;queryId?:string
  carrierId:Identifier;originalRequestId?:string;inspection?:{wafer:Identifier;outcome:string;confirmedLocation?:StudioLocation}[]}
type Candidate = {visitId:string;lotId:string;equipment?:Identifier;rejection?:string}
type Mes = {routes:Route[];lots:Lot[];visits:Visit[];tools:{equipment:Identifier;group:string}[];recoveryCases?:Recovery[]
  decisions:{id:string;at:Duration;selected?:Candidate;candidates:Candidate[]}[];waits:Candidate[]}
type Material = {id:Identifier;location:StudioLocation;version:number}
type Ledger = {waferReservations:{id:string;wafer:Identifier;destination:StudioLocation}[];carrierReservations:unknown[];wafers:Material[];carriers:(Material & {capacity:number})[]}
type Clocked={due:Duration;remaining:Duration;isPaused:boolean}
type Chamber = {definition:{id:Identifier;recipes:{recipeId:string;processingDuration:Duration;setupDuration:Duration;phases?:{name:string;duration:Duration}[]}[]};fault:string;processing:string;currentRecipe?:string;work?:Clocked & {operatorHold?:boolean;operationId:string;kind:string;recipeId:string;phaseIndex:number;wafers:Identifier[]}}
type Port = {definition:{id:Identifier};accessMode:string;readiness:string;handoffCarrier?:Identifier;recovery:string;reservationId?:string}
export type Alarm={id:string;cause:string;equipment:Identifier;chamber?:Identifier;raisedBy:string;raisedAt:Duration;
  acknowledgedAt?:Duration;acknowledgedBy?:string;clearedAt?:Duration;clearedBy?:string;reason?:string;version:number;
  wafers:Identifier[];commandId:string;correlationId?:string;controlId?:string}
type Environment = {pressure:string;door:string;version:number;permit?:{operation:string;robot:Identifier;wafer:Identifier;reservationId:string}}
type Equipment = {environment?:Environment;faultHistory?:Alarm[];definition:{id:Identifier;modules?:{id:string;kind:string;capacity:number}[]};health:string;processing:string;control:string;maintenance:string
  robots:{definition:{id:Identifier;vacuum?:boolean;endEffectors:number;transferDuration:Duration};transfer?:Clocked & {custodyUnverified?:boolean;operationId:string;source?:StudioLocation;wafer:Identifier;destination:StudioLocation}}[];chambers:Chamber[];loadPorts:Port[];faults:unknown[]}
type Job = {id:string;carrier:Identifier;status:string;recipeId?:string;processJobs?:string[];controlId?:string;reason?:string}
type JobBook = {controlJobs:Job[];processJobs:Job[];revision:number;active?:{controlId:string;phase:string;stage?:Clocked & {duration:Duration;wafer:Identifier;location:StudioLocation}}}
type Verification = {carrier?:Identifier;carrierVerified:boolean;slotMapVerified:boolean;accessGranted:boolean}
type Host = {
  transactions:{request:{requestId:string;equipment:Identifier;service:string};state:string;response?:{reason?:string}}[]
  carriers:(Verification & {equipment:Identifier;port:Identifier;observedAt:Duration;handoff:string})[]
  jobs:{jobId:string;status:string;equipment:Identifier;version:number;source?:{observedAt:Duration}}[]
  wafers:{wafer:Identifier;location:StudioLocation;observedAt:Duration}[]
  recoveries?:{purpose:string;decision:string;queryId:string;reason:string;at:Duration}[]
}

export const locationName = (p?:StudioLocation) => p ? [p.owner,p.position,p.slot].filter(Boolean).join(" / ") : "Unknown"

// Only Material establishes physical presence. A work list or a reservation is not custody.
export function toolStations(model:Pick<Projection,"equipment"|"wafers"|"carriers"> & Partial<Pick<Projection,"books"|"pickPoints">>,id:string) {
  const tool=model.equipment.find(e=>e.definition.id.value===id)
  if(!tool)return []
  function station(kind:string,name:string,status:string,capacity=1){
    const port=kind==="LoadPort"
    const carrier=port?model.carriers.find(c=>c.location.kind==="LoadPort"&&c.location.owner===name)?.id.value:undefined
    const wafers=model.wafers.filter(({location:p})=>port
      ? carrier!==undefined&&p.kind==="CarrierSlot"&&p.owner===carrier
      : p.kind===kind&&p.owner===id&&p.position===name)
      .sort((a,b)=>a.location.slot-b.location.slot)
    const robot=kind==="RobotEndEffector"?tool?.robots.find(r=>r.definition.id.value===name):undefined
    const chamber=kind==="ChamberSlot"?tool?.chambers.find(c=>c.definition.id.value===name):undefined
    const transfer=robot?.transfer,work=chamber?.work
    const job=model.books?.[id]?.active
    const stage=job?.stage?.location.position===name?job.stage:undefined
    const recipe=chamber?.definition.recipes?.find(r=>r.recipeId===work?.recipeId)
    const phase=work?.kind==="Process"?recipe?.phases?.[work.phaseIndex]:undefined
    const clock=stage??work??transfer
    const duration=stage?.duration??robot?.definition.transferDuration??phase?.duration??
      (work?.kind==="Setup"?recipe?.setupDuration:recipe?.processingDuration)
    const animation=clock&&duration&&duration.microseconds>0?{
      duration:duration.microseconds,due:clock.due.microseconds,remaining:clock.remaining.microseconds,
      paused:clock.isPaused,label:stage?job!.phase:phase?.name??work?.kind??"Transferring"
    }:undefined
    const motion=transfer?.wafer&&wafers.some(w=>w.id.value===transfer.wafer.value)?{
      source:transfer.source??model.pickPoints?.[transfer.operationId],destination:transfer.destination,
      sampled:!!transfer.source,wafer:transfer.wafer.value}:undefined
    return {kind,name,vacuum:robot?.definition.vacuum,environment:kind==="LoadLockSlot"?tool?.environment:undefined,status:stage?.isPaused?"Paused":stage?job!.phase:status,carrier,wafers,
      capacity:port?(model.carriers.find(c=>c.id.value===carrier)?.capacity??capacity):capacity,animation,motion,key:port?name:id+"/"+name}
  }
  return [
    ...tool.loadPorts.map(p=>station("LoadPort",p.definition.id.value,p.readiness)),
    ...(tool.definition.modules??[]).filter(m=>["BufferSlot","LoadLockSlot","AlignerSlot"].includes(m.kind))
      .map(m=>station(m.kind,m.id,"Idle",m.capacity)),
    ...tool.robots.map(r=>station("RobotEndEffector",r.definition.id.value,r.transfer?.isPaused?"Paused":r.transfer?"Transferring":"Idle",r.definition.endEffectors??1)),
    ...tool.chambers.map(c=>station("ChamberSlot",c.definition.id.value,c.fault!=="Clear"?"Fault":c.work?.isPaused?"Paused":c.processing))
  ]
}
export function canSend(meta:Meta, connected:boolean, inspecting:boolean) {
  return connected && !inspecting && meta.status !== "Archived"
}
export function mergeFrame(previous:Frame | undefined, incoming:Frame) {
  if (!previous || incoming.id !== previous.id || incoming.runId !== previous.runId) {
    if(incoming.delta) throw new Error("Missing matching session baseline")
    return incoming
  }
  if (incoming.revision < previous.revision) return previous
  if (incoming.commitSequence < previous.commitSequence) throw new Error("Commit sequence regressed")
  if (incoming.delta) {
    if(incoming.previousVersion!==previous.revision)throw new Error("Missing delta base revision")
    incoming={...incoming,state:{...previous.state,...incoming.state},delta:false}
  }
  // The server's event strip is bounded. Preserve every distinct received coordinate, without reordering.
  const previousEvents = previous.events
  const last = previousEvents.at(-1)
  if (!last) return incoming
  const extra = incoming.events.filter(e => e.commitSequence > last.commitSequence ||
    (e.commitSequence === last.commitSequence && e.factIndex > last.factIndex))
  return { ...incoming, events:[...previousEvents,...extra].slice(-300) }
}
export type Projection = ReturnType<typeof project>
export function project(frame:Frame) {
  const state = frame.state
  const fleet = state["amhs/fleet"] as Fleet | undefined
  const ledger = state["material/ledger"] as Ledger | undefined
  const mes = state["cim/mes"] as Mes | undefined
  const host = state["eap/host"] as Host | undefined
  const orders = (state["cim/mcs"] as {orders:Order[]} | undefined)?.orders ?? []
  const entries = Object.entries(state)
  const equipment = entries.filter(([k]) => k.startsWith("equipment/")).map(([,v]) => v as Equipment)
  const books = Object.fromEntries(entries.filter(([k]) => k.startsWith("device-jobs/")).map(([k,v]) => [k.slice(12),v as JobBook]))
  const jobs = Object.entries(books).flatMap(([tool,b]) => [...b.controlJobs,...b.processJobs].map(job => ({...job,tool})))
  const verify = (tool:string,port:string) => state["device-verification/"+tool.length+"/"+tool+"/"+port] as Verification | undefined
  const carriers = ledger?.carriers ?? [], wafers = ledger?.wafers ?? [], lots = mes?.lots ?? [], visits = mes?.visits ?? []
  const cases = mes?.recoveryCases ?? [], vehicles = fleet?.vehicles ?? [], endpoints = fleet?.definition.endpoints ?? []
  const topology:StudioTopology = {
    nodes:fleet?.definition.nodes ?? [], zones:fleet?.definition.zones ?? [],
    segments:fleet?.definition.segments.map(s => ({...s,durationMicroseconds:s.duration.microseconds})) ?? [],
    endpoints:endpoints.map(e => ({...e.location,nodeId:e.node,equipmentId:e.port?.equipment.value})),
  }
  const objects:StudioObject[] = []
  const replay:ReplayFrame = {time:frame.virtualTime,sequence:frame.commitSequence,states:new Map(),occupied:new Map(),processing:new Set()}
  function add(kind:StudioObject["kind"],id:string,status:string,props:Partial<StudioObject>={},key:Partial<ReplayKey>={}) {
    objects.push({id,name:id,kind,status,source:"Commit "+frame.commitSequence,domainId:id,fields:{},...props})
    replay.states.set(id,{at:frame.virtualTime,sequence:frame.commitSequence,factIndex:0,status,...key})
  }
  for(const t of equipment) {
    const id = t.definition.id.value
    const group = mes?.tools.find(r => r.equipment.value === id)?.group
    const status = t.health !== "Up" ? t.health : t.chambers.some(c => c.fault !== "Clear") ? "Fault" :
      t.environment?.permit ? (t.robots.some(r=>r.transfer?.isPaused)?"Paused":"Transferring") :
      t.environment&&books[id]?.active?.stage ? (books[id].active!.stage!.isPaused?"Paused":books[id].active!.phase) : t.processing
    add("equipment",id,status,{group})
    for (const c of t.chambers) {
      const name = c.definition.id.value
      const code = c.fault !== "Clear" ? "Fault" : c.processing
      add("chamber",id+"/"+name,code,{name,domainId:name,parentId:id})
      if (code === "Processing") replay.processing.add(id)
    }
    for (const r of t.robots) {
      const name = r.definition.id.value
      add("robot",id+"/"+name,r.transfer ? "Transferring" : "Idle",{name,domainId:name,parentId:id})
    }
    for(const mod of t.definition.modules??[]){
      if(!["BufferSlot","LoadLockSlot","AlignerSlot"].includes(mod.kind))continue
      const stage=books[id]?.active?.stage
      const status=stage?.location.position===mod.id?(stage.isPaused?"Paused":books[id].active!.phase):
        wafers.some(w=>w.location.owner===id&&w.location.position===mod.id)?"Occupied":"Idle"
      add("buffer",id+"/"+mod.id,status,{name:mod.id,domainId:mod.id,parentId:id})
    }
    for (const p of t.loadPorts) add("loadPort",p.definition.id.value,p.readiness,{parentId:id})
  }
  const stores = new Set<string>()
  for(const e of topology.endpoints) {
    if (!["StockerSlot","BufferSlot"].includes(e.kind) || stores.has(e.owner)) continue
    stores.add(e.owner)
    const n = carriers.filter(c=>c.location.owner === e.owner).length
    add(e.kind==="StockerSlot"?"stocker":"buffer",e.owner,n+" / "+topology.endpoints.filter(p=>p.owner===e.owner).length,{nodeId:e.nodeId})
  }
  for(const v of vehicles) {
    const phase = fleet?.executions.find(e=>e.id===v.executionId)
    const permit = v.permit
    const due = permit?.due.microseconds
    const entered = permit?.enteredAt.microseconds
    const paused = v.health !== "Available" && phase?.remainingTravel != null && due != null && entered != null
    // Preserve the frozen fraction during a vehicle breakdown, even if unrelated commits advance time.
    const offset = paused ? frame.virtualTime - (due! - phase!.remainingTravel!.microseconds) : 0
    add("oht",v.id,v.health !== "Available"? v.health:v.motion,{nodeId:v.node,segmentId:v.segment},{
      node:v.node,segment:v.segment,health:v.health,entered:entered==null?undefined:entered+offset,
      due:due==null?undefined:due+offset,execution:v.executionId })
    const occupied = [v.segment,...(permit?.zones ?? [])]
    for(const id of new Set(occupied)) if (id) replay.occupied.set(id,[...(replay.occupied.get(id)??[]),v.id])
  }
  for(const s of topology.segments) add("track",s.id,(replay.occupied.get(s.id)?.length??0)+" / "+s.capacity)
  for(const z of topology.zones) add("zone",z.id,(replay.occupied.get(z.id)?.length??0)+" / "+z.capacity)
  for(const c of carriers) add("carrier",c.id.value,c.location.kind,{location:c.location},{location:c.location})
  for(const w of wafers) add("wafer",w.id.value,w.location.kind,{location:w.location},{location:w.location})
  for(const lot of lots) add("lot",lot.definition.id,lot.status,{fields:{Carrier:lot.definition.carrier.value}})
  for(const order of orders) add("transport",order.demand.orderId,order.status,{parentId:order.demand.carrier.value})
  return {objects,topology,replay,mes,host,fleet,vehicles,cases,lots,visits,orders,equipment,books,jobs,verify,carriers,wafers,ledger,pickPoints:frame.pickPoints}
}
