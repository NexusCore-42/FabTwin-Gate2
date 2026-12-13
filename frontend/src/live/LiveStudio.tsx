import {lazy, Suspense, useEffect, useMemo, useState} from "react"
import {
  ArrowLeft, Archive, ArrowRight, Box, Check, ChevronRight, CirclePlus, Database, Factory,
  FlaskConical, Layers3, ListTree, Monitor, Pause, Play, RefreshCw, RotateCcw, Save,
  Search, Settings2, SkipForward, Square, StepForward, Unplug, X, Zap
} from "lucide-react"
import {project,type Frame,type Meta,type Scenario,type Projection} from "./project"
import {request,useSession} from "./useSession"
import {Inspector, MonitorPanel, Modal, type Sheet, type Work} from "./Operations"
import "./live.css"

const View = lazy(()=>import("../visualization/FabViewport"))
const logo = <a className="ls-brand" href="/live"><img src="/studio.svg" alt=""/> FabTwin <span>Digital Twin Studio</span></a>
const archived = <a className="ls-archive" href="/#/workspace"><Archive/> Archived run</a>
const names:Record<string,string>={lot:"Lots",equipment:"Equipment",loadPort:"Load ports",chamber:"Chambers",robot:"Robots",oht:"OHT fleet",carrier:"FOUPs",wafer:"Wafers",track:"Track segments",zone:"Zones",stocker:"Stockers",buffer:"Buffers",transport:"Orders"}

export default function LiveStudio(){
  const [id,setId]=useState(location.hash.slice(1))
  useEffect(()=>{
    const changed=()=>setId(location.hash.slice(1))
    window.addEventListener("hashchange",changed)
    return ()=>window.removeEventListener("hashchange",changed)
  },[])
  return id ? <Workspace id={id} key={id}/> : <Lobby/>
}
function Lobby(){
  const [scenarios,setScenarios]=useState<Scenario[]>([])
  const [runs,setRuns]=useState<Meta[]>([])
  const [selected,setSelected]=useState("")
  const [error,setError]=useState("")
  const [busy,setBusy]=useState(false)
  const [reload,setReload]=useState(0)
  useEffect(()=>{
    const token=new AbortController()
    Promise.all([request<Scenario[]>("scenarios",undefined,token.signal),request<Meta[]>("sessions",undefined,token.signal)]).then(([s,r])=>{
      if(token.signal.aborted) return
      setError("");setScenarios(s);setSelected(s[0]?.id??"");setRuns(r)
    }).catch(e=>{if(!token.signal.aborted)setError(String(e))})
    return ()=>token.abort()
  },[reload])
  async function create(){
    if(!selected||busy) return
    setBusy(true)
    try{const frame=await request<Frame>("sessions",{scenarioId:selected});location.hash=frame.id}
    catch(e){setError(String(e))}finally{setBusy(false)}
  }
  const choice=scenarios.find(s=>s.id===selected)
  return <main className="ls lobby">
    <header>{logo}<span className="ls-grow"/>{archived}</header>
    <section>
      <div className="ls-launch">
        <div>
          <div className="ls-eyebrow"><Factory/> 300 mm · Virtual Fab</div>
          <h1>Live simulation</h1>
          <p>Start a local experiment or return to a running fab.</p>
          <label htmlFor="scenario">Scenario</label>
          <div className="ls-row">
            <select id="scenario" value={selected} onChange={e=>setSelected(e.target.value)}>
              {scenarios.map(s=><option value={s.id} key={s.id}>{s.name}</option>)}
            </select>
            <button className="blue" disabled={busy||!selected} data-action="create-session" onClick={()=>void create()}>
              {busy?"Initializing…":"Create session"} <ArrowRight/></button>
          </div>
          <small>{choice?.description}</small>
        </div>
        <svg className="ls-wafer" aria-hidden="true" viewBox="0 0 400 300">
          <defs>
            <linearGradient id="silicon" x1="0" y1="0" x2="1" y2="1">
              <stop stopColor="#82e8ff"/><stop offset=".33" stopColor="#408bee"/><stop offset=".65" stopColor="#154cb2"/><stop offset="1" stopColor="#8de2ff"/>
            </linearGradient>
            <pattern width="19" height="19" id="die" patternUnits="userSpaceOnUse">
              <rect x="1" y="1" width="17" height="17" stroke="white" strokeOpacity=".45" strokeWidth=".6" fill="none"/>
              <path d="M3 4h6v5H3zM12 4v11m2-11v11" fill="none" stroke="white" strokeOpacity=".26"/>
            </pattern>
          </defs>
          <g transform="translate(195 131) rotate(-22) scale(1 .65)">
            {[92,62,32].map(y=><circle key={y} cy={y} r="139" fill="#3889ff" fillOpacity=".09" stroke="#61a1ff"/>)}
            <circle cy="6" r="139" fill="#164fa6"/>
            <circle r="139" fill="url(#silicon)" stroke="white" strokeWidth="2"/>
            <circle r="137" fill="url(#die)"/>
            <circle r="162" fill="none" stroke="#649df0" strokeDasharray="2 5"/>
            <path d="M-180 0h32M148 0h32M0 -180v32M0 148v32" stroke="#3785ed"/>
          </g>
        </svg>
      </div>
      {error&&<p role="alert">{error} · Check the local simulation server.</p>}
      <div className="ls-row"><h2>Sessions <em>{runs.length}</em></h2><span className="ls-grow"/>
        <button onClick={()=>setReload(r=>r+1)}><RefreshCw/> Refresh</button></div>
      <section className="ls-runs">
        {!runs.length&&<div className="ls-empty"><Database/> Local sessions and saved runs will appear here.</div>}
        {runs.map(r=><a key={r.id} href={"#"+r.id}><Box/>
          <span><strong>{scenarios.find(s=>s.id===r.scenarioId)?.name??r.scenarioId}</strong><small>{r.id}</small></span>
          <span>{r.status}</span><span>{r.business}</span><code>{r.virtualTime} µs</code><code>#{r.commitSequence}</code><ChevronRight/></a>)}
      </section>
    </section>
  </main>
}

function Scene({model,selection,select,follow,rate}:{model:Projection;selection?:string;select:(id:string)=>void;follow:boolean;rate:number}){
  // This component is keyed by structural identity. State changes update ReplayFrame, never rebuild WebGL per tick.
  const [data]=useState(()=>({objects:model.objects,topology:model.topology}))
  const [motion,setMotion]=useState<{source:Projection;time:number}>()
  useEffect(()=>{
    if(!rate)return
    const starts=performance.now()
    const deadline=Math.max(model.replay.time,...model.vehicles.map(v=>v.health==="Available"?v.permit?.due.microseconds??0:0))
    if(deadline<=model.replay.time)return
    let handle=0
    function update(now:number){
      const time=Math.min(deadline,model.replay.time+(now-starts)*rate/1000)
      setMotion({source:model,time})
      if(time<deadline)handle=requestAnimationFrame(update)
    }
    handle=requestAnimationFrame(update)
    return ()=>cancelAnimationFrame(handle)
  },[model,rate])
  const replay=rate&&motion?.source===model ? {...model.replay,time:motion.time}:model.replay
  return <Suspense fallback={<div className="ls-empty">Loading 3D…</div>}><View data={data} selectedId={selection}
    onSelect={select} frame={replay} follow={follow}/></Suspense>
}
function Workspace({id}:{id:string}){
  const session=useSession(id)
  const {live,frame,connection,notice,setNotice,cursor,setCursor,send,writable,loading}=session
  const [panel,setPanel]=useState("events")
  const [show,setShow]=useState(false)
  const [follow,setFollow]=useState(false)
  const [selected,setSelected]=useState<string>()
  const [search,setSearch]=useState("")
  const [sheet,setSheet]=useState<Sheet>()
  const [play,setPlay]=useState(false)
  const [until,setUntil]=useState("")
  const [actor,setActor]=useState("operator")
  const model=useMemo(()=>frame?project(frame):undefined,[frame])
  useEffect(()=>{
    if(!live||!play||loading||cursor===undefined)return
    if(cursor>=live.commitSequence){setPlay(false);return}
    const tk=setTimeout(()=>setCursor(cursor+1),180)
    return ()=>clearTimeout(tk)
  },[cursor,play,loading,live,setCursor])
  if(!live||!frame||!model) return <main className="ls boot-screen"><Unplug/>{notice||connection}<a href="/live">Sessions</a></main>
  const history=cursor!==undefined
  const archivedRun=live.status==="Archived"
  const mode=connection!=="Connected"?connection:loading?"Resynchronizing":history?"Historical inspection":archivedRun?"Archived":live.status==="Running"?"Live":live.status
  const running=live.status==="Running"
  const controlled=writable&&!["Faulted","Completed","Stopped","Saved"].includes(live.status)
  const select=(key:string)=>{setSelected(key);setFollow(false)}
  const inspect=(sequence:number|undefined)=>{setSheet(undefined);setPlay(false);setNotice("");setCursor(sequence)}
  const activeLot=model.lots.find(l=>l.status==="InProduction")??model.lots[0]
  const auto=activeLot?.definition.carrier.value??model.vehicles[0]?.id
  const selection=(show&&!selected?auto:selected)??model.lots[0]?.definition.id??model.equipment[0]?.definition.id.value
  const work:Work={frame,model,selection,select,inspect,send,enabled:controlled,open:setSheet,actor,setPanel,follow,setFollow}
  const groups=Object.entries(names).map(([kind,name])=>({kind,name,
    items:model.objects.filter(o=>o.kind===kind&&o.id.toLowerCase().includes(search.toLowerCase()))})).filter(g=>g.items.length>0)
  const sceneKey=model.objects.filter(o=>o.kind!=="transport").map(o=>o.id).join("|")
  const latestLot=activeLot&&model.visits.find(v=>v.id===activeLot.currentVisitId)
  const button=(action:string,title:string,icon:React.ReactNode,disabled=false)=>
    <button data-action={action} title={title} disabled={disabled||!writable} onClick={()=>void send(action)}>{icon}{title}</button>
  const replayControls=history||archivedRun
  const shown=cursor??live.commitSequence
  return <main className={"ls ls-work"+(show?" showcase":"")} data-status={live.status} data-business={frame.business}
    data-mode={mode} data-commit={frame.commitSequence} data-time={frame.virtualTime}>
    <header>{logo}<a href="/live"><ArrowLeft/> Sessions</a><span className="ls-session" title={id}>{live.scenarioId} · {id.slice(0,8)}</span>
      <span className="ls-grow"/><strong className="ls-state" data-tone={mode}><i/>{mode}</strong>
      <button data-action="showcase" aria-pressed={show} onClick={()=>{setSelected(undefined);setShow(!show)}}><Monitor/>{show?"Engineering":"Showcase"}</button>
      {archived}
    </header>
    <nav>
      {!replayControls?<><button className="blue" data-action={live.status==="Paused"?"resume":"start"} disabled={!controlled||running}
        onClick={()=>void send(live.status==="Paused"?"resume":"start")}><Play/>{live.status==="Paused"?"Resume":"Run"}</button>
        {button("pause","Pause",<Pause/>,!running)}
        {button("step","Step",<StepForward/>,running||!controlled)}
        {button("step-commit","Commit",<SkipForward/>,running||!controlled)}
        <select id="speed" aria-label="Speed" disabled={!controlled} value={live.accelerated?"max":live.realTime?"real":live.speed}
          onChange={e=>{const v=e.target.value;void send("speed",{speed:Number(v)||1,accelerated:v==="max",realTime:v==="real"})}}>
          {[...new Set([.25,.5,1,2,5,10,50,100,live.speed])].map(n=><option key={n} value={n}>{n}×</option>)}
          <option value="max">Max</option><option value="real">Real time</option>
        </select>
        <button data-action="session" disabled={live.status==="Saved"} onClick={()=>setSheet("session")}><Settings2/> Controls</button>
      </>:<>
        <button onClick={()=>{if(shown>=live.commitSequence)setCursor(1);setPlay(!play)}} disabled={!live.commitSequence}>{play?<Pause/>:<Play/>} Commit replay</button>
        <button disabled={shown<=1||loading} onClick={()=>inspect(shown-1)}>Previous</button>
        <button disabled={shown>=live.commitSequence||loading} onClick={()=>inspect(shown+1)}>Next</button>
        <input type="range" aria-label="Commit" min="1" max={Math.max(1,live.commitSequence)} value={shown} onChange={e=>inspect(Number(e.target.value))}/>
        {history&&<button className="blue" data-action="return-live" onClick={()=>inspect(undefined)}>{archivedRun?"Archive end":"Return to live"}</button>}
      </>}
      <span className="ls-grow"/><code>{frame.virtualTime.toLocaleString("en-US")} µs</code>
      <button title="Inspect committed state" disabled={!frame.commitSequence} onClick={()=>inspect(frame.commitSequence)}>#{frame.commitSequence}</button>
      <span className="ls-grow"/>
      {!replayControls&&<>
        {button("checkpoint","Save",<Save/>,running||!controlled)}
        {button("restore","Restore",<RotateCcw/>,running||!live.checkpoint)}
        {button("archive","Archive",<Archive/>,!["Completed","Stopped"].includes(live.status))}
        <button data-action="create-lot" className="blue" disabled={!controlled} onClick={()=>setSheet("lot")}><CirclePlus/> Create Lot</button>
        <button data-action="inject" className="amber" disabled={!controlled} onClick={()=>setSheet("fault")}><FlaskConical/> Inject fault</button>
      </>}
    </nav>
    {(notice||frame.error)&&!sheet&&<div className="ls-notice" role="status">{notice||frame.error}<button onClick={()=>setNotice("")}><X/></button></div>}
    <div className="ls-grid">
      {!show&&<aside className="ls-tree">
        <h2><ListTree/> Object tree <em>{model.objects.length}</em></h2>
        <label><Search/><input aria-label="Find object" value={search} placeholder="Find object" onChange={e=>setSearch(e.target.value)}/></label>
        <div className="ls-scroll">{groups.map(g=><details key={g.kind} open={!!search||!["track","zone","transport","wafer","robot","chamber"].includes(g.kind)||g.items.some(o=>o.id===selection)}>
          <summary>{g.name}<em>{g.items.length}</em></summary>
          {g.items.map(o=><button key={o.id} data-object={o.id} title={o.id+" · "+o.status} aria-pressed={selection===o.id}
            onClick={()=>select(o.id)}><i className="ls-dot" data-state={o.status}/><span>{o.id}</span>{g.items.length<12&&<small>{o.status}</small>}</button>)}
        </details>)}</div>
      </aside>}
      <section className="ls-view">
        <h2><Layers3/> Fab 3D <span>· {frame.business}</span><span className="ls-grow"/>
          <button aria-pressed={follow} onClick={()=>setFollow(!follow)}>Follow selection</button></h2>
        <Scene key={sceneKey} model={model} selection={selection} follow={show||follow} select={select}
          rate={running&&connection==="Connected"&&!history&&!live.accelerated?live.unitsPerSecond*live.speed:0}/>
        {show&&<div className="ls-float"><strong>{activeLot?.definition.id??"Fab overview"}</strong>
          <span>{latestLot?.operationId} · {latestLot?.status??activeLot?.status}</span><span>{latestLot?.equipment?.value}</span></div>}
        {loading&&<div className="ls-loading">Retrieving commit #{cursor}…</div>}
      </section>
      {!show&&<><aside className="ls-details"><Inspector {...work}/></aside>
      <MonitorPanel {...work} panel={panel}/></>}
    </div>
    <footer><span><Zap/> {connection}</span>
      <span>WIP <b>{model.lots.filter(l=>["WaitingDispatch","InProduction","Released","Held"].includes(l.status)).length}</b></span>
      <span>Lots complete <b>{model.lots.filter(l=>l.status==="Completed").length} / {model.lots.length}</b></span>
      <span>Tools processing <b>{model.replay.processing.size} / {model.equipment.length}</b></span>
      <span>OHT active <b>{model.vehicles.filter(v=>v.executionId).length} / {model.vehicles.length}</b></span>
      <span>Wafer count <b>{model.wafers.length}</b></span>
      <span>Open cases <b>{model.cases.filter(c=>c.status!=="Closed").length}</b></span>
      <span className="ls-grow"/><span>Version {frame.stateVersion}</span>
      {!history&&<span>{live.accelerated?"Max":live.realTime?"1× = 1 s/s":"1× = "+live.unitsPerSecond+" µs/s"} · Actual {live.actualSpeed?.toFixed(2)??"—"}×</span>}
    </footer>
    {sheet&&<Modal {...work} kind={sheet} close={()=>setSheet(undefined)} notice={notice} setActor={setActor}>
      <label>Run until (µs)<input type="number" value={until} min={live.virtualTime} max={live.horizon} onChange={e=>setUntil(e.target.value)}/></label>
      <div className="ls-row"><button disabled={!until||running||!controlled} onClick={async()=>{if(await send("run-until",{until:Number(until)}))setSheet(undefined)}}>Run until</button>
        {button("stop","Stop",<Square/>,!controlled)}{button("restart","Restart",<RefreshCw/>,running)}</div>
      <p>{live.pendingCount} pending · Horizon {live.horizon} µs</p><code>{id}</code>
    </Modal>}
  </main>
}
