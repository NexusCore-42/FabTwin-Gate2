import { useState } from "react";
import { ArrowDownRight, Crosshair, ExternalLink, PanelRightClose, Star } from "lucide-react";
import type { StudioDataset, StudioEvent, StudioObject } from "../adapters/contracts";
import { ObjectIcon, Status } from "./Identity";
import { kindLabels, propertyLabel, propertyValue, timeLabel, words } from "./display";
import { committedAt } from "../app/replay";
import type { StudioLocation } from "../adapters/contracts";

function locationName(location?: StudioLocation) {
  return location ? [location.kind, location.owner, location.position, "slot " + location.slot].filter(Boolean).join(" · ") : "Unknown";
}

interface InspectorProps {
  jump: (sequence: number) => void;
  frame: import("../app/replay").ReplayFrame;
  data: StudioDataset;
  object?: StudioObject;
  event?: StudioEvent;
  selectedCount: number;
  favorite: boolean;
  onFavorite: () => void;
  onSelect: (id: string) => void;
  onEvent: (event: StudioEvent) => void;
  onCollapse: () => void;
  onFocus: () => void;
}

export function Inspector({ data, object, frame, event, selectedCount, favorite, onFavorite, onSelect, onEvent, onCollapse, onFocus, jump }: InspectorProps) {
  const key = object && frame.states.get(object.id);
  const resource = object && (object.kind === "track" || object.kind === "zone");
  const [activity, setActivity] = useState(false);
  const [showEvidence, setShowEvidence] = useState(false);
  const related = object ? data.events.filter(item => item.objectIds.includes(object.id)) : [];
  const components = object ? data.objects.filter(item => item.parentId === object.id &&
    (item.kind === "loadPort" || item.kind === "chamber" || item.kind === "robot")) : [];
  const visits = object?.kind === "lot" ? data.visits.filter(visit => visit.lotId === object.domainId) : [];
  const transports = object?.kind === "oht" ? data.transports.filter(transport => transport.vehicleId === object.domainId) : [];
  const displayedFields = object ? Object.entries(object.fields).filter(([key, value]) =>
    value !== null && !(key === "equipmentGroup" && value === object.group)) : [];
  const source = event?.source ?? object?.source;
  const history = object && data.replay[object.id];
  const host = object && committedAt(data.index?.observations[object.id] ?? [], frame.time, frame.sequence);
  const runs = object && data.timeline.filter(t => t.category === "processing" && t.objectIds.includes(object.id)) || [];
  const activeRun = runs.find(t => t.startSequence! <= frame.sequence && t.endSequence! > frame.sequence);
  const holder = key?.location?.kind === "CarrierSlot" ? frame.states.get(key.location.owner) : undefined;

  return <aside className="pane inspector" aria-label="Object inspector" data-inspector-object={object?.id}>
    <div className="pane-title">
      <div className="pane-tabs" aria-label="Inspector views">
        <button className={!activity ? "active" : ""} type="button" aria-pressed={!activity} onClick={() => setActivity(false)}>Inspector</button>
        <button className={activity ? "active" : ""} type="button" aria-pressed={activity} onClick={() => setActivity(true)}>Activity</button>
      </div>
      <button type="button" className="icon-button" onClick={onCollapse} aria-label="Collapse inspector" title="Collapse inspector"><PanelRightClose size={16} /></button>
    </div>
    {!object ? <p className="empty-inline inspector-empty">Select a domain object to inspect its archived state.</p> : <>
      <div className="inspector-identity">
        <div className="inspector-object-icon"><ObjectIcon kind={object.kind} size={23} /></div>
        <div className="inspector-name"><span>{kindLabels[object.kind]}</span><h1>{object.name}</h1></div>
        <button type="button" className={`icon-button favorite-button ${favorite ? "is-favorite" : ""}`}
          aria-label={favorite ? "Remove favorite" : "Add favorite"} aria-pressed={favorite} onClick={onFavorite} title={favorite ? "Remove favorite" : "Add favorite"}>
          <Star size={17} fill={favorite ? "currentColor" : "none"} />
        </button>
      </div>
      <div className="replay-inspector" aria-label="Replay observation"><strong>Replay · {timeLabel(frame.time)}</strong>
        <span>{key?.location ? locationName(key.location) : key ? [key.status, key.node ?? key.segment, key.health].filter(Boolean).join(" · ") :
          resource ? frame.occupied.get(object.id)?.join(", ") || "Clear" :
          object.kind === "equipment" ? frame.processing.has(object.id) ? "Processing" : "No active processing" :
          object.kind === "transport" ? "Not yet requested" : "See archived properties below"}</span>
        {key && <small>Observation {key.sequence}.{key.factIndex}</small>}
      </div>
      <div className="identity-actions">
        <span>Archive end</span>
        {object.status ? <Status value={object.status} /> : <span className="status status--neutral"><i />Archived object</span>}
        <button type="button" className="quiet-button" aria-label="Focus selection" onClick={onFocus}
          disabled={object.kind === "route" || object.kind === "product"}
          title={object.kind === "route" || object.kind === "product" ? "This object has no spatial position." : "Locate in the Fab"}>
          <Crosshair size={14} />Focus selection
        </button>
      </div>
      <div className="inspector-scroll">
        {object.kind === "wafer" && <section className="inspector-section">
          <h2>Wafer trace · commit {frame.sequence}</h2>
          <dl className="inspector-properties">
            <div><dt>Lot</dt><dd>{object.group}</dd></div>
            <div><dt>Original slot</dt><dd>{locationName(history?.[0].location)}</dd></div>
            <div><dt>Host observation</dt><dd>{locationName(host?.location)} {host && "v" + host.version}</dd></div>
            <div><dt>Physical version</dt><dd>{key?.version ?? "Unknown"}</dd></div>
            {holder && <div><dt>Carrier custody</dt><dd>{locationName(holder.location)}</dd></div>}
            <div><dt>Completed runs</dt><dd>{runs.filter(t => t.endSequence! <= frame.sequence).length}</dd></div>
          </dl>
        </section>}
        {activeRun && <section className="inspector-section"><h2>Processing · {activeRun.label}</h2>
          <p>{activeRun.objectIds.join(" · ")}</p><p>{activeRun.processJob} · {activeRun.controlJob}</p></section>}
        {object.kind === "equipment" && <section className="inspector-section"><h2>Controller observations</h2>
          {components.map(component => {
            const state = frame.states.get(component.id);
            return <p key={component.id}>{[component.name, state?.status ?? "Unknown", state?.health, state?.availability,
              state?.setup, state?.recipe, state?.reservation, state?.recovery].filter(Boolean).join(" · ")}</p>;
          })}
          {data.objects.filter(item => frame.states.get(item.id)?.location?.owner === object.id || components.some(c => c.id === frame.states.get(item.id)?.location?.owner))
            .map(item => <button key={item.id} onClick={() => onSelect(item.id)}>{item.name}</button>)}
        </section>}
        {event && <section className="event-annotation" aria-label="Selected event evidence">
          <strong>{words(event.type)}</strong>
          <span>{timeLabel(event.timeMicroseconds)} · Commit {event.sequence}.{event.factIndex}</span>
          {event.detail && <span>{event.detail}</span>}
        </section>}
        {history && <details className="inspector-section trace-history">
          <summary>State transitions · {history.length}</summary>
          <div className="activity-list">{history.map((row, i) => {
            const commit = data.index!.commits[row.sequence - 1];
            const fact = commit.facts[row.factIndex];
            return <button type="button" key={row.sequence} data-transition={row.sequence} aria-current={key === row ? "step" : undefined} onClick={() => jump(row.sequence)}>
              <strong>{row.sequence}.{row.factIndex} · {timeLabel(row.at)} · {history[i-1]?.status ?? "Initial"} → {row.status}</strong>
              {row.location && <small>{locationName(row.location)}</small>}
              <small>{fact.module} · {commit.command} · {fact.type} · {fact.correlationId} · {fact.causationId}</small>
            </button>;
          })}</div>
        </details>}
        {object.kind === "wafer" && <details className="inspector-section"><summary>Processing history · {runs.length}</summary>
          <div className="activity-list">{runs.map(t => <button type="button" key={t.id} onClick={() => jump(t.startSequence!)}>
            <strong>{t.label} · {t.objectIds[1]}</strong><small>{t.visit} · {t.processJob} · {t.controlJob} · {t.id}</small>
          </button>)}</div></details>}
        {object.kind === "wafer" && history?.[0].location && <details className="inspector-section"><summary>Carrier transport history</summary>
          <div className="activity-list">{data.timeline.filter(t => t.category === "transport" &&
            t.objectIds.includes(history[0].location!.owner) && t.startSequence).map(t =>
            <button key={t.id} onClick={() => jump(t.startSequence!)}><strong>{t.label}</strong><small>{t.id} · {timeLabel(t.startMicroseconds)}</small></button>)}</div>
        </details>}
        {activity ? <section className="inspector-section">
          <h2>Related facts <span>{related.length}</span></h2>
          {related.length ? <div className="activity-list">
            {related.toReversed().map(item => <button type="button" key={item.id} onClick={() => onEvent(item)}>
              <strong>{words(item.type)}</strong><small>{timeLabel(item.timeMicroseconds)}</small>
            </button>)}
          </div> : <p className="empty-inline">This evidence extract contains no facts for the selected object.</p>}
        </section> : <>
          <section className="inspector-section">
            <h2>Archive end properties</h2>
            <dl className="inspector-properties">
              <div><dt>Domain ID</dt><dd className="mono">{object.domainId}</dd></div>
              {object.group && <div><dt>Group</dt><dd>{object.group}</dd></div>}
              {object.nodeId && <div><dt>Track node</dt><dd className="mono">{object.nodeId}</dd></div>}
              {object.segmentId && <div><dt>Current segment</dt><dd className="mono">{object.segmentId}</dd></div>}
              {object.location && <div><dt>Location</dt><dd>{object.location.owner} · {object.location.slot}</dd></div>}
              {displayedFields.map(([key, value]) => <div key={key}><dt>{propertyLabel(key)}</dt><dd>{propertyValue(value)}</dd></div>)}
            </dl>
          </section>
          {components.length > 0 && <section className="inspector-section">
            <h2>Components <span>{components.length}</span></h2>
            <div className="relationship-list">
              {components.map(item => <button type="button" key={item.id} onClick={() => onSelect(item.id)}>
                <ObjectIcon kind={item.kind} /><span>{item.name}</span><ArrowDownRight size={14} />
              </button>)}
            </div>
          </section>}
          {visits.length > 0 && <section className="inspector-section">
            <h2>Route history <span>{visits.length}</span></h2>
            <ol className="mini-route">{visits.map(visit => <li key={visit.id}>
              <span className="route-index">{visit.index + 1}</span>
              <div><strong>{words(visit.operationId)}</strong><small>{visit.equipmentId ?? "N/A"} · {timeLabel(visit.endMicroseconds)}</small></div>
            </li>)}</ol>
          </section>}
          {transports.length > 0 && <section className="inspector-section">
            <h2>Transport history <span>{transports.length}</span></h2>
            <div className="activity-list">{transports.toReversed().slice(0, 8).map(order => <button type="button" key={order.id} onClick={() => onSelect(order.id)}>
              <strong>{order.source.owner} → {order.destination.owner}</strong><small>{timeLabel(order.finishedAt)}</small>
            </button>)}</div>
          </section>}
        </>}
      </div>
      <div className="inspector-evidence">
        <button className="quiet-button" type="button" aria-expanded={showEvidence} onClick={() => setShowEvidence(value => !value)}><ExternalLink size={13} />Evidence source</button>
        {selectedCount > 1 && <small>{selectedCount} in selection</small>}
        {showEvidence && <code>{source}</code>}
      </div>
    </>}
  </aside>;
}
