import type {Frame,Route} from "./project"

export const policies=["FIFO","PRIORITY","SPT","EDD","FAB_BALANCED"]
type Time={microseconds:number}
type Visit={id:string;lotId:string;operationId:string;index:number;readySince:Time;startedAt?:Time;equipment?:{value:string};status:string}
type Lot={definition:{id:string;priority:number;carrier:{value:string};wafers:{value:string}[];dueTime?:Time;routeId:string;routeRevision:number}
  currentVisitId?:string;status:string;reason?:string;releasedAt?:Time;finishedAt?:Time}
type Interval={id:string;visit:string;tool:string;recipe:string;start:number;end?:number;pausedUs?:number;pausedAt?:number;setup:boolean;wafers:string[]}
type Candidate={lotId:string;visitId:string;equipment?:{value:string};rejection?:string;rank?:{
  ready:number;priority:number;due?:number;processUs?:number;setupUs?:number;urgent:boolean;aged:boolean;recipe:string;deadline?:number}}
type Mes={lots:Lot[];visits:Visit[];routes:Route[];waits:Candidate[];
  decisions:{id:string;at:Time;selected:Candidate;candidates:Candidate[]}[]
  scheduling:{policy:string;agingUs:number;intervals:Interval[];limits:{from:string;to:string;maxUs:number;warningPercent:number;action:string}[]
    capabilities:{tool:string;recipe:string;maximum:number;minimum:number;waitUs:number;partial:boolean}[]}}
const sum=(a:number[])=>a.reduce((x,y)=>x+y,0)
export const rule:Record<string,string>={
  FIFO:"First ready at this visit",PRIORITY:"Higher priority first",SPT:"Shortest processing time",
  EDD:"Earliest due date",FAB_BALANCED:"Aging ↑ → CQT risk → priority → setup → due date → process time"
}
const avg=(a:number[])=>a.length?sum(a)/a.length:null

export function schedule(frame:Frame){
  const m=frame.state["cim/mes"] as Mes
  if(!m?.scheduling)return null
  const {intervals,limits,capabilities,policy}=m.scheduling,now=frame.virtualTime
  const carriers=(frame.state["material/ledger"] as {carriers:{id:{value:string};location:{kind:string;owner:string;slot:number}}[]}).carriers
  const windows=m.visits.flatMap(v=>{
    const prev=m.visits.find(p=>p.lotId===v.lotId&&p.index===v.index-1)
    const q=limits.find(l=>l.from===prev?.operationId&&l.to===v.operationId)
    if(!q)return []
    const start=intervals.find(i=>i.visit===v.id&&!i.setup)?.start
    const elapsed=(start??now)-v.readySince.microseconds,left=q.maxUs-elapsed
    const status=left<0?"Violated":start!=null?"Satisfied":elapsed*100>=q.warningPercent*q.maxUs?"Warning":"Active"
    return [{...q,elapsed,left,status,lot:v.lotId,visit:v.id}]
  })
  const rows=m.lots.map(l=>{
    const d=l.definition,v=m.visits.find(v=>v.id===l.currentVisitId)
    const loc=carriers.find(c=>c.id.value===d.carrier.value)?.location
    const interval=intervals.find(i=>i.visit===v?.id&&i.end==null)
    const op=m.routes.find(r=>r.id===d.routeId&&r.revision===d.routeRevision)?.operations[v?.index??0]
    const batch=capabilities.find(c=>c.recipe===op?.recipeId&&c.maximum>1&&(!v?.equipment||c.tool===v.equipment.value))
    const waiting=v?.status==="Ready"&&batch&&batch.minimum>d.wafers.length&&(!batch.partial||now-(v?.readySince.microseconds??now)<batch.waitUs)
    const status=["Held","Completed","Cancelled","Failed"].includes(l.status)?l.status:!l.releasedAt?"Waiting release":
      !v||v.status==="Ready"?waiting?"Waiting batch":"Waiting dispatch":
      interval?.pausedAt!=null?"Paused":interval?.setup?"Setup":interval?"Processing":loc?.kind==="Oht"?"In transport":
      ["Claimed","AwaitingInbound","AwaitingOutbound","ReadyToUnload"].includes(v.status)?"Waiting transport":"Waiting equipment"
    return {id:d.id,visit:v?.id,status,tool:v?.equipment?.value??"—",operation:v?.operationId??"—",recipe:op?.recipeId??"—",
      priority:d.priority,waferCount:d.wafers.length,carrier:d.carrier.value,due:d.dueTime?.microseconds,reason:l.reason,
      location:loc?loc.owner+" / "+loc.slot:"—",wait:v?(v.startedAt?.microseconds??now)-v.readySince.microseconds:0,
      cqt:windows.find(q=>q.visit===v?.id),batch,members:d.wafers.map(w=>w.value),released:!!l.releasedAt}
  })
  const active=rows.filter(r=>r.released&&!["Completed","Cancelled","Failed"].includes(r.status))
  const done=m.lots.filter(l=>l.status==="Completed")
  const finish=done.length>0&&done.length===rows.length?Math.max(...done.map(l=>l.finishedAt!.microseconds)):null
  const window=finish??now
  const duration=(i:Interval)=>(i.pausedAt??i.end??now)-i.start-(i.pausedUs??0)
  const tools=[...new Set(capabilities.map(c=>c.tool))].map(tool=>{
    const spans=intervals.filter(i=>i.tool===tool),setups=spans.filter(i=>i.setup)
    const queue=m.waits.filter(w=>w.equipment?.value===tool)
    const assigned=m.decisions.filter(d=>d.selected.equipment?.value===tool)
    const maxQueue=Math.max(queue.length,...m.decisions.map(d=>d.candidates.filter(c=>c.equipment?.value===tool).length))
    const average=avg(assigned.flatMap(d=>d.selected.rank?[d.at.microseconds-d.selected.rank.ready]:[]))
    const paused=sum(spans.map(i=>(i.pausedUs??0)+(i.pausedAt==null?0:now-i.pausedAt)))
    return {tool,queue,maxQueue,average,paused,setupCount:setups.length,setupTime:sum(setups.map(duration)),
      busy:sum(spans.filter(i=>!i.setup).map(duration)),current:spans.find(i=>i.end==null)}
  }).sort((a,b)=>b.queue.length-a.queue.length||b.busy-a.busy)
  const work=window*tools.length,setupTime=sum(tools.map(t=>t.setupTime))
  const kpi={completed:done.length,completedWafers:sum(done.map(l=>l.definition.wafers.length)),makespan:finish,
    cycle:avg(done.map(l=>l.finishedAt!.microseconds-l.releasedAt!.microseconds)),
    queue:avg(m.visits.flatMap(v=>v.startedAt?[v.startedAt.microseconds-v.readySince.microseconds]:[])),
    setups:sum(tools.map(t=>t.setupCount)),setupTime,violations:windows.filter(q=>q.status==="Violated").length,
    utilization:work?100*sum(tools.map(t=>t.busy))/work:null,setupRatio:work?100*setupTime/work:null,
    throughput:window?1000*done.length/window:null,wip:active.length,waferWip:sum(active.map(l=>l.waferCount)),
    held:rows.filter(r=>r.status==="Held").length,released:rows.filter(r=>r.released).length,total:rows.length}
  return {rows,tools,kpi,windows,policy,window,intervals,decisions:m.decisions,waits:m.waits,aging:m.scheduling.agingUs}
}
export type Schedule=NonNullable<ReturnType<typeof schedule>>
