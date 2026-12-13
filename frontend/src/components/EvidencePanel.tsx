import { useMemo, useState } from "react"
import type { StudioDataset } from "../adapters/contracts"
import type { ReplayFrame } from "../app/replay"
import { timeLabel } from "./display"
import { IncidentCenter } from "./IncidentCenter"

interface Props {
  data: StudioDataset
  frame: ReplayFrame
  jump: (sequence: number) => void
}

export function ReplayControls({ data, frame, jump, seek, monitor, toggle }: Props & {
  seek: (time: number) => void; monitor: boolean; toggle: () => void
}) {
  const end = data.scenario.commitSequence
  const current = frame.sequence
  function nextEvent(step: number) {
    for (let i = current + step; i >= 1 && i <= end; i += step) {
      if (data.index?.commits[i - 1].facts.length) { jump(i); return }
    }
  }
  return <div className="replay-scrubber">
    <button type="button" onClick={() => jump(1)} aria-label="First commit">|‹</button>
    <button type="button" onClick={() => jump(current - 1)} aria-label="Previous commit" disabled={current <= 1}>‹</button>
    <label>Commit <input type="number" key={current} defaultValue={current} min={1} max={end}
      onKeyDown={e => { if (e.key === "Enter") jump(e.currentTarget.valueAsNumber) }} title="Enter to jump"/></label>
    <button type="button" onClick={() => jump(current + 1)} aria-label="Next commit" disabled={current >= end}>›</button>
    <button type="button" onClick={() => jump(end)} aria-label="Last commit">›|</button>
    <button type="button" onClick={() => nextEvent(-1)}>Previous event</button>
    <button type="button" onClick={() => nextEvent(1)}>Next event</button>
    <input aria-label="Replay position" type="range" min="0" max={data.scenario.timeMicroseconds} value={frame.time} onChange={e => seek(Number(e.target.value))}/>
    <label><input aria-label="Jump to time" type="number" min={0} max={data.scenario.timeMicroseconds} key={frame.time}
      defaultValue={frame.time} onKeyDown={e => { if (e.key === "Enter" && e.currentTarget.validity.valid && e.currentTarget.value) seek(e.currentTarget.valueAsNumber) }}/> µs</label>
    <button type="button" aria-pressed={monitor} onClick={toggle}>Evidence monitor</button>
    <button type="button" disabled title="Read-only archive. Live commands require a connected backend session.">Live run</button>
  </div>
}

const modes = ["Commit", "Job transitions", "Transactions", "Faults & recovery"] as const

export function EvidencePanel({data, frame, jump, close, locate}: Props & {
  close: () => void; locate: (sequence:number, id:string) => void
}) {
  const [mode, setMode] = useState<typeof modes[number]>("Commit")
  const [filter, setFilter] = useState("")
  const index = data.index!
  const current = index.commits[frame.sequence - 1]
  const transactions = useMemo(() => {
    const requests = new Map<string, number>()
    return index.transactions.map(t => {
      const id = t.request.requestId
      if (t.state === "Pending") requests.set(id, t.at)
      const start = requests.get(id)
      return {...t, requestTime:start, roundTripUs:start !== undefined && t.response ? t.at - start : undefined}
    })
  }, [index])
  const entries = mode === "Job transitions" ? index.transitions : transactions
  const rows = useMemo(() => !filter ? entries : entries.filter(t => JSON.stringify(t).toLowerCase().includes(filter.toLowerCase())), [filter, entries])
  return <>
    <div className="pane-title"><div className="pane-tabs">
      {modes.map(m => <button type="button" className={mode === m ? "active" : ""} key={m} onClick={() => {setFilter("");setMode(m)}}>{m}</button>)}
      <button type="button" onClick={close}>Back to view</button>
    </div></div>
    <section className="module-content commit-evidence">
      {mode === "Faults & recovery" ? <IncidentCenter data={data} index={index} cursor={frame.sequence} locate={locate}
        transaction={id => { setFilter(id); setMode("Transactions") }}
        show={sequence => { jump(sequence); setMode("Commit") }}/> : mode === "Commit" ? <>
        <h1>Commit {frame.sequence} · {timeLabel(frame.time)}</h1>
        <p>{current.phase} · {current.command ?? "Journal entry"} · {current.outcome} {current.reason}</p>
        {current.facts.map((fact, i) => <article key={i}>
          <strong>{frame.sequence}.{i} · {fact.type}</strong>
          <p>{fact.module} · {fact.subject} {fact.reason}</p>
          <div>Correlation {fact.correlationId}</div><div>Cause {fact.causationId}</div>
        </article>)}
        {!current.facts.length && <p>No domain Facts in this commit.</p>}
      </> : <>
        <h1>{mode === "Transactions" ? "Simulated Equipment Communication" : mode} · full archive</h1>
        <input aria-label="Filter evidence" placeholder="Filter by ID, service or state" value={filter} onChange={e => setFilter(e.target.value)}/>
        <p>{rows.length} matching records</p>
        {rows.map((row, i) => <details key={row.sequence + "-" + i}>
          <summary>{row.sequence} · {timeLabel(row.at)} · {"request" in row ? row.request.service + " · " + row.state :
            row.id + " · " + (row.previous ?? "Created") + " → " + row.status}</summary>
          <button type="button" onClick={() => { jump(row.sequence); setMode("Commit") }}>Jump to evidence</button>
          <pre>{JSON.stringify(row, null, 2)}</pre>
        </details>)}
      </>}
    </section>
  </>
}
