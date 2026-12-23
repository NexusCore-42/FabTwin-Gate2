import {useEffect, useRef, useState} from "react"
import {canSend,mergeFrame,type Frame,type Meta,type Send} from "./project"

export async function request<T>(path:string, payload?:unknown, signal?:AbortSignal):Promise<T> {
  const response = await fetch("/api/"+path, {
    cache:"no-store", signal,
    ...(payload === undefined ? {} : {method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify(payload)})
  })
  const body = await response.json().catch(()=>null)
  if (!response.ok || !body) throw new Error(body?.error ?? "Local server returned "+response.status)
  return body
}

export function useSession(id:string) {
  const [live,setLive] = useState<Frame>()
  const [historic,setHistoric] = useState<Frame>()
  const storageKey="fab.history."+id
  const [cursor,setCursor] = useState<number|undefined>(()=>{
    const value=Number(sessionStorage.getItem(storageKey))
    return Number.isSafeInteger(value)&&value>0?value:undefined
  })
  useEffect(()=>{
    if(cursor===undefined)sessionStorage.removeItem(storageKey)
    else sessionStorage.setItem(storageKey,String(cursor))
  },[cursor,storageKey])
  const [connection,setConnection] = useState("Resynchronizing")
  const [notice,setNotice] = useState("")
  const [busy,setBusy] = useState(false)
  const locked = useRef(false)
  const latest = useRef<Frame | undefined>(undefined)
  const path = "sessions/"+encodeURIComponent(id)
  const refresh = useRef(()=>{})
  function receive(data:Frame) {
    if(data.id!==id) return
    latest.current = mergeFrame(latest.current,data)
    setLive(latest.current)
  }
  useEffect(()=>{
    const abort = new AbortController()
    const source = new EventSource("/api/"+path+"/stream")
    let needed = -1, fetching = false, force = true, timer = 0, online = false
    async function sync() {
      if(fetching || abort.signal.aborted) return
      fetching = true
      const base = force ? undefined : latest.current
      force = false
      try {
        const data = await request<Frame>(path+(base?"?since="+base.revision:""),undefined,abort.signal)
        if(abort.signal.aborted) return
        if(data.delta && (!base || base !== latest.current || data.runId !== base.runId || data.id !== id)) {
          force = true
          window.clearTimeout(timer)
          timer = window.setTimeout(sync,0)
          return
        }
        receive(data)
        if(online&&!force) setConnection("Connected")
      } catch(err) {
        if(abort.signal.aborted) return
        force = true
        setConnection("Disconnected")
        setNotice(String(err))
        window.clearTimeout(timer)
        timer = window.setTimeout(sync,2500)
        return
      } finally { fetching = false }
      if(force || (latest.current?.revision ?? -1)<needed) {
        window.clearTimeout(timer)
        timer = window.setTimeout(sync,75)
      }
    }
    refresh.current = () => {force=true; void sync()}
    source.onopen = () => {online=true;setConnection("Resynchronizing");refresh.current()}
    source.onerror = () => {online=false;force=true;setConnection("Disconnected")}
    source.onmessage = e => {
      const meta = JSON.parse(e.data) as Meta
      if(meta.id!==id || meta.revision <= (latest.current?.revision ?? -1)) return
      needed = Math.max(needed,meta.revision)
      if((latest.current?.revision ?? 0)+1<meta.revision && latest.current && "previousVersion" in meta &&
        meta.previousVersion!==latest.current.revision){force=true;setConnection("Resynchronizing")}
      void sync()
    }
    void sync()
    return ()=>{abort.abort();source.close();window.clearTimeout(timer)}
  },[path,id])

  useEffect(()=>{
    if(cursor===undefined) {setHistoric(undefined);return}
    const token = new AbortController()
    request<Frame>(path+"/history/"+cursor,undefined,token.signal).then(data=>{
      if(token.signal.aborted) return
      if(data.id!==id || data.commitSequence!==cursor) throw new Error("Historical coordinate mismatch")
      setHistoric(data)
    }).catch(error=>{if(!token.signal.aborted)setNotice(String(error))})
    return ()=>token.abort()
  },[path,id,cursor])
  const writable = !!live && canSend(live,connection==="Connected",cursor!==undefined) && !busy
  const send:Send = async(action,payload={})=>{
    if(!writable || locked.current || !live || (live.status==="Saved" && action!=="restore")) return false
    locked.current=true;setBusy(true);setNotice("")
    try{
      const commandId = crypto.randomUUID()
      const response = await request<Frame>(path+"/"+action,{
        commandId,runId:live.runId, expectedVersion:live.revision,payload
      })
      if(response.id!==id && (action==="restore" || action==="restart")) {
        location.hash=response.id
        return true
      }
      receive(response)
      setNotice(action+" · "+response.status+" · #"+response.commitSequence+" · "+commandId.slice(0,8))
      return true
    } catch(e) {
      setNotice(String(e));refresh.current()
      return false
    } finally {locked.current=false;setBusy(false)}
  }
  return {live,frame:cursor===undefined?live:historic??live,loading:cursor!==undefined && historic?.commitSequence!==cursor,
    writable,send,busy,notice,setNotice,connection,cursor,setCursor}
}
