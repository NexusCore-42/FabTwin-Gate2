import { useMemo, useState } from "react"
import type { CommitIndex, StudioDataset } from "../adapters/contracts"
import { caseSummary, engineeringEvents, evidenceTrace, incidents } from "../adapters/engineeringEvents"
import { timeLabel } from "./display"

interface Props {
  data: StudioDataset
  index: CommitIndex
  cursor: number
  locate: (sequence: number, id: string) => void
  transaction: (requestId: string) => void
  show: (sequence: number) => void
}

export function IncidentCenter({data, index, cursor, locate, transaction, show}: Props) {
  const [filter, setFilter] = useState("")
  const [id, setId] = useState("")
  const events = useMemo(() => engineeringEvents(index), [index])
  const history = useMemo(() => incidents(events), [events])
  const counts = caseSummary(history, cursor)
  const rows = history.filter(e => !filter || JSON.stringify(e).toLowerCase().includes(filter.toLowerCase()))
  const current = rows.find(e => e.eventId === id) ?? rows[0]
  const trace = useMemo(() => current ? evidenceTrace(events, current) : [], [events, current])
  const detail = current?.evidence
  const visit = data.visits.find(v => v.id === (detail?.visit ?? current?.correlationId))
  const lot = detail?.lot ?? visit?.lotId
  const equipment = detail?.equipment ?? visit?.equipmentId
  const wafers = data.objects.filter(o => o.kind === "wafer" &&
    (detail?.wafers?.length ? detail.wafers.includes(o.id) : lot && o.parentId === lot))
  const requests = new Set([...(detail?.requestIds ?? []), ...trace.flatMap(t => t.event.evidence?.requestIds ?? [])])
  const tx = index.transactions.filter(t => t.sequence <= current?.commitSequence && requests.has(t.request.requestId))
  return <>
    <h1>Faults & recovery</h1>
    <div className="incident-counts">
      <span>Cases at commit {cursor}</span>
      {Object.entries(counts).map(([label, count]) => <span key={label}>{label} <b>{count}</b></span>)}
    </div>
    <div className="incident-grid">
      <div>
        <input aria-label="Filter incidents" placeholder="Event, equipment, lot or case" value={filter}
          onChange={e => setFilter(e.target.value)}/>
        <p>{rows.length} events · full archive</p>
        {rows.map(e => <button type="button" key={e.eventId} data-incident={e.eventId} data-level={e.severity}
          aria-pressed={current === e} onClick={() => setId(e.eventId)}>
          <strong>{e.eventType}</strong>
          <span>{e.category} · {e.severity} · {timeLabel(e.virtualTime)}</span>
        </button>)}
      </div>
      {current && <div className="incident-detail">
        <strong>{current.eventType}</strong>
        <p>{current.eventId} · {timeLabel(current.virtualTime)} · {detail?.status ?? current.severity}</p>
        {current.reason && <p>{current.reason}</p>}
        {current.recoveryCaseId && <p>Case {current.recoveryCaseId} · v{detail?.version} {detail?.operator} {detail?.decisionReason}</p>}
        {detail?.purpose && <p>{detail.purpose} {detail.attempt && "· Attempt " + detail.attempt} {detail.observedState}</p>}
        {detail?.evidenceVersion !== undefined && detail.evidenceVersion !== null && <p>Evidence version {detail.evidenceVersion}</p>}
        {detail?.actions?.length ? <p>Allowed actions (read only) · {detail.actions.join(", ")}</p> : null}
        <p>{current.objectIds.join(" · ")}</p>
        <div className="incident-actions">
          <button type="button" onClick={() => show(current.commitSequence)}>View evidence</button>
          {equipment && data.objects.some(o => o.id === equipment && o.kind === "equipment") &&
            <button type="button" onClick={() => locate(current.commitSequence, equipment)}>Locate {equipment}</button>}
          {wafers.map(w => <button key={w.id} type="button" data-incident-wafer={w.id}
            onClick={() => locate(current.commitSequence, w.id)}>{detail?.wafers?.length ? "Wafer history" : "Lot wafer"} · {w.id}</button>)}
        </div>
        {tx.length > 0 && <details key={current.eventId}>
          <summary>View transactions ({new Set(tx.map(t => t.request.requestId)).size})</summary>
          {[...new Set(tx.map(t => t.request.requestId))].map(request =>
            <button key={request} type="button" onClick={() => transaction(request)}>{request}</button>)}
        </details>}
        <h3>Prior evidence</h3>
        {current.correlationId && <p>Correlation · {current.correlationId}</p>}
        {(current.parentCause || current.causationId) && <p>Cause · {current.parentCause ?? current.causationId}</p>}
        {current.eventType === "HostRequestTimedOut" && <p>Timeout recorded. Message loss is unconfirmed.</p>}
        {!trace.length && <p>No linked earlier evidence recorded.</p>}
        {trace.map(({event, link}) => <button type="button" key={event.eventId} data-linked={event.eventId}
          onClick={() => show(event.commitSequence)}>
          <strong>{event.commitSequence}.{event.factIndex ?? "command"} · {event.eventType}</strong>
          <span>{link} · {timeLabel(event.virtualTime)}</span>
        </button>)}
      </div>}
    </div>
  </>
}
