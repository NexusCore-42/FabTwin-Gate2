import {useEffect,useState} from "react"
import {useText} from "./language"
import {request} from "./useSession"
import type {Work} from "./Operations"
import "./protocol.css"

type Message={index:number;utc:string;generation:number;direction:string;outcome:string;name:string|null
  systemBytes:number|null;device:number|null;w:boolean;body:string;hex:string|null;commit:number;time:number}
type Monitor={connection:string;port:number;generation:number;selected:boolean;communicating:boolean
  online:boolean;pending:number;variables:Record<number,string>;messages:Message[]}
type Fault={id:string;version:number;acknowledgedBy?:string;clearedAt?:unknown}

export function ProtocolPanel({frame,send,enabled,actor,inspect}:Work){
  const t=useText()
  const [monitor,setMonitor]=useState<Monitor>()
  const [error,setError]=useState("")
  const [port,setPort]=useState("5000")
  const [filter,setFilter]=useState("")
  const [index,pick]=useState<number>()
  const path="sessions/"+frame.id+"/protocol"
  useEffect(()=>{
    const abort=new AbortController()
    let timer=0
    async function poll(){
      try{setMonitor(await request<Monitor>(path,undefined,abort.signal))}
      catch(e){if(!abort.signal.aborted)setError(String(e))}
      if(!abort.signal.aborted)timer=window.setTimeout(poll,550)
    }
    void poll()
    return ()=>{abort.abort();clearTimeout(timer)}
  },[path])
  async function manage(op:string){
    setError("")
    try{setMonitor(await request<Monitor>(path+"/"+op,{port:Number(port)}))}
    catch(e){setError(String(e))}
  }
  if(!monitor)return <p>{error||"HSMS…"}</p>
  const {connection,messages,variables:v}=monitor
  const stopped=["Stopped","Faulted"].includes(connection)
  const shown=messages.filter(m=>[m.direction,m.name,m.body,m.outcome,m.systemBytes].join(" ").toLowerCase().includes(filter.toLowerCase())).reverse()
  const selected=messages.find(m=>m.index===index)??shown[0]
  const linked=selected&&selected.systemBytes!==null?messages.filter(m=>m.generation===selected.generation&&m.systemBytes===selected.systemBytes&&
    m.index!==selected.index&&m.direction!==selected.direction&&
    (m.name?.split("F")[0]===selected.name?.split("F")[0]||m.name?.split(".")[0]===selected.name?.split(".")[0])):[]
  const fault=(frame.state["equipment/etch-a"] as {faultHistory?:Fault[]}).faultHistory?.find(f=>!f.clearedAt)
  const action=fault?fault.acknowledgedBy?"clear-fault":"ack-fault":"equipment-fault"
  const label=t(!fault?"Device fault":fault.acknowledgedBy?"Clear alarm":"Confirm alarm")
  return <section className="hs-lab" data-connection={connection}>
    <div className="hs-bar">
      <strong>HSMS-SS · 127.0.0.1</strong>
      <input id="hs-port" aria-label="Port" disabled={!stopped} type="number" min="1024" max="65535"
        value={stopped?port:monitor.port} onChange={e=>setPort(e.target.value)}/>
      <button className="blue" data-hsms={stopped?"start":"stop"} onClick={()=>void manage(stopped?"start":"stop")}>{t(stopped?"Listen":"Stop endpoint")}</button>
      <button disabled={!monitor.selected} onClick={()=>void manage("disconnect")}>{t("Disconnect Host")}</button>
      <b>{connection}</b> · GEM {v[1002]} · {v[1003]} · T3 × {monitor.pending}
    </div>
    {error&&<p role="alert">{error}</p>}
    <div className="hs-bar">
      <strong>{v[1001]} / {v[1010]} · {v[1004]}</strong>
      <span>{v[1009]} {v[1005]} {v[1006]&&"v"+v[1006]}</span>
      {["local","remote"].map(mode=><button key={mode} disabled={!enabled} data-mode-control={mode}
        onClick={()=>void send("equipment-"+mode,{equipmentId:v[1001]})}>{t(mode==="local"?"Local control":"Remote control")}</button>)}
      <button className="amber" disabled={!enabled} data-fault={action} onClick={()=>{
        if(window.confirm(label+" · "+(fault?.id??v[1001])+"?"))void send(action,{equipmentId:v[1001],faultId:fault?.id,
          version:fault?.version,operator:actor,confirmed:true,reason:"Protocol Lab"})
      }}>{label}</button>
      <small>{t("Pause at each wafer start")}</small>
    </div>
    <div className="hs-columns">
      <article>
        <div className="hs-bar"><strong>{t("Message monitor")} · {shown.length}</strong>
          <input id="hs-filter" type="search" placeholder={t("Filter messages")} value={filter} onChange={e=>setFilter(e.target.value)}/>
        </div>
        <div className="hs-list">
          <div>UTC</div><div>µs</div><div>↔</div><div>HSMS / SECS</div><div>System</div><div>{t("Transaction")}</div>
          {shown.map(m=><button key={m.index} data-message={m.name} data-dir={m.direction} data-result={m.outcome}
            aria-pressed={m.index===selected?.index} onClick={()=>pick(m.index)}>
            <span>{m.utc.slice(11,23)}</span><span>{m.time}</span><b>{m.direction}</b>
            <span>{m.name??"—"} {m.w?"W":""}</span><span>{m.systemBytes}</span><span>{m.outcome}</span>
          </button>)}
        </div>
        {!messages.length&&<p>{t("Start the Host after listening.")}</p>}
      </article>
      <article>
        {selected&&<>
          <strong>{selected.direction} · {selected.name} · #{selected.index}</strong>
          <p>{selected.utc} · {selected.time} µs</p>
          <p>Session {selected.device} · System Bytes {selected.systemBytes} · W {Number(selected.w)}</p>
          {linked.map(m=><button key={m.index} onClick={()=>pick(m.index)}>{m.name} · {m.outcome} · {Math.abs(Date.parse(m.utc)-Date.parse(selected.utc))} ms</button>)}
          <pre>{selected.body}</pre>
          <button disabled={!selected.commit||selected.commit>frame.commitSequence} onClick={()=>inspect(selected.commit)}>{t("Related commit")} #{selected.commit}</button>
          <details><summary>{t("Raw bytes")}</summary><pre>{selected.hex}</pre></details>
        </>}
        <h4>SVID · {v[1001]}</h4>
        {Object.entries(v).map(([k,val])=><div key={k} className="hs-sv"><code>{k}</code> {val||"—"}</div>)}
      </article>
    </div>
  </section>
}
