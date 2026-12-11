import { useState } from "react";
import { ArrowDownRight, Crosshair, ExternalLink, PanelRightClose, Star } from "lucide-react";
import type { StudioDataset, StudioEvent, StudioObject } from "../adapters/contracts";
import { ObjectIcon, Status } from "./Identity";
import { kindLabels, propertyLabel, propertyValue, timeLabel, words } from "./display";

interface InspectorProps {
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

export function Inspector({ data, object, event, selectedCount, favorite, onFavorite, onSelect, onEvent, onCollapse, onFocus }: InspectorProps) {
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
      <div className="identity-actions">
        {object.status ? <Status value={object.status} /> : <span className="status status--neutral"><i />Archived object</span>}
        <button type="button" className="quiet-button" aria-label="Focus selection" onClick={onFocus}
          disabled={object.kind === "route" || object.kind === "product"}
          title={object.kind === "route" || object.kind === "product" ? "This object has no spatial position." : "Locate in the Fab"}>
          <Crosshair size={14} />Focus selection
        </button>
      </div>
      <div className="inspector-scroll">
        {event && <section className="event-annotation" aria-label="Selected event evidence">
          <strong>{words(event.type)}</strong>
          <span>{timeLabel(event.timeMicroseconds)} · Commit {event.sequence}.{event.factIndex}</span>
          {event.detail && <span>{event.detail}</span>}
        </section>}
        {activity ? <section className="inspector-section">
          <h2>Related facts <span>{related.length}</span></h2>
          {related.length ? <div className="activity-list">
            {related.toReversed().map(item => <button type="button" key={item.id} onClick={() => onEvent(item)}>
              <strong>{words(item.type)}</strong><small>{timeLabel(item.timeMicroseconds)}</small>
            </button>)}
          </div> : <p className="empty-inline">This evidence extract contains no facts for the selected object.</p>}
        </section> : <>
          <section className="inspector-section">
            <h2>Object properties</h2>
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
