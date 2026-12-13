import { useMemo, useState } from "react";
import { ChevronsUpDown, Clock3, Filter, List, Minus, Plus, Workflow } from "lucide-react";
import type { StudioDataset, StudioEvent, StudioInterval } from "../adapters/contracts";
import { clampTimelineHeight } from "../app/selection";
import { formatNumber, timeLabel, words } from "./display";

const tabs = [{ id: "lot", label: "Lot timeline" }, { id: "transport", label: "OHT timeline" },
  { id: "processing", label: "Equipment" }, { id: "events", label: "Event log" }] as const;
type TimelineTab = (typeof tabs)[number]["id"];
type TimelineCategory = Exclude<TimelineTab, "events">;

interface TimelineProps {
  time: number;
  onSeek: (time: number) => void;
  data: StudioDataset;
  selectedId?: string;
  event?: StudioEvent;
  height: number;
  onResize: (value: number) => void;
  onSelect: (id: string) => void;
  onEvent: (event: StudioEvent) => void;
}

export function Timeline({ data, selectedId, event, height, onResize, onSelect, onEvent, time, onSeek }: TimelineProps) {
  const [tab, setTab] = useState<TimelineTab>("lot");
  const [wholeRun, setWholeRun] = useState(false);
  const [zoom, setZoom] = useState(1);
  const [onlyRelated, setOnlyRelated] = useState(false);
  const visibleEnd = wholeRun ? data.scenario.timeMicroseconds : data.scenario.lastLotCompletionMicroseconds ?? data.scenario.timeMicroseconds;
  const axisEnd = Math.max(500, Math.ceil(visibleEnd / 500) * 500);
  const focusTime = time;
  const list = onlyRelated && selectedId ? data.events.filter(item => item.objectIds.includes(selectedId)) : data.events;

  function resize(event: React.PointerEvent<HTMLDivElement>) {
    if (event.button !== 0) return;
    event.preventDefault();
    const grip = event.currentTarget;
    const origin = event.clientY;
    grip.setPointerCapture(event.pointerId);
    const pointer = (move: PointerEvent) => onResize(clampTimelineHeight(height + origin - move.clientY, window.innerHeight));
    grip.addEventListener("pointermove", pointer);
    grip.addEventListener("lostpointercapture", () => grip.removeEventListener("pointermove", pointer), { once: true });
  }

  return <section className="timeline-pane" aria-label="Simulation timeline" style={{ height }}>
    <div className="timeline-resize" role="separator" aria-orientation="horizontal" aria-label="Resize timeline" tabIndex={0}
      onPointerDown={resize} onKeyDown={event => {
        if (event.key === "ArrowUp" || event.key === "ArrowDown") {
          event.preventDefault();
          onResize(clampTimelineHeight(height + (event.key === "ArrowUp" ? 16 : -16), window.innerHeight));
        }
      }}><ChevronsUpDown size={13} /></div>
    <div className="timeline-main">
      <div className="timeline-header">
        <div className="pane-tabs timeline-tabs" aria-label="Timeline views">
          {tabs.map(item => <button type="button" key={item.id} className={tab === item.id ? "active" : ""}
            aria-pressed={tab === item.id} onClick={() => setTab(item.id)}>{item.id === "events" ? <List size={14} /> : item.id === "lot" ? <Workflow size={14} /> : null}{item.label}</button>)}
        </div>
        <div className="timeline-actions">
          {tab === "events" ? <button type="button" className="quiet-button" aria-pressed={onlyRelated} onClick={() => setOnlyRelated(value => !value)} disabled={!selectedId} title={!selectedId ? "Select an object first" : "Filter to the selected object"}><Filter size={13} />Selected object</button> : <>
            <label className="timeline-range"><Clock3 size={14} /><select aria-label="Timeline range" value={wholeRun ? "full" : "production"} onChange={event => setWholeRun(event.target.value === "full")}>
              <option value="production">Production window</option><option value="full">Full run</option>
            </select></label>
            <button className="icon-button" type="button" aria-label="Zoom timeline out" onClick={() => setZoom(value => Math.max(1, value / 1.5))} disabled={zoom <= 1}><Minus size={15} /></button>
            <button className="icon-button" type="button" aria-label="Zoom timeline in" onClick={() => setZoom(value => Math.min(5, value * 1.5))} disabled={zoom >= 5}><Plus size={15} /></button>
          </>}
        </div>
      </div>
      {tab === "events" ? <div className="event-scroll">
        <table className="event-table"><thead><tr><th>Time</th><th>Committed fact</th><th>Module</th><th>Commit</th></tr></thead>
          <tbody>{list.map(item => <tr key={item.id} data-event-id={item.id} className={event?.id === item.id ? "is-selected" : ""} onClick={() => onEvent(item)}>
            <td>{timeLabel(item.timeMicroseconds)}</td><td><button type="button" onClick={event => { event.stopPropagation(); onEvent(item); }}>{words(item.type)}</button></td>
            <td>{words(item.module)}</td><td className="mono">{item.sequence}.{item.factIndex}</td>
          </tr>)}</tbody></table>
        {list.length === 0 && <p className="empty-inline">No related facts in this evidence extract.</p>}
      </div> : <TimelineChart data={data} category={tab} axisEnd={axisEnd} zoom={zoom} focusTime={focusTime}
        selectedId={selectedId} onSelect={onSelect} onMark={onSeek} />}
    </div>
    <RunMetrics data={data} />
  </section>;
}

interface ChartProps {
  data: StudioDataset;
  category: TimelineCategory;
  axisEnd: number;
  zoom: number;
  focusTime?: number;
  selectedId?: string;
  onSelect: (id: string) => void;
  onMark: (time: number) => void;
}

function TimelineChart({ data, category, axisEnd, zoom, focusTime, selectedId, onSelect, onMark }: ChartProps) {
  const group = category === "lot" ? "lot" : category === "transport" ? "oht" : "equipment";
  const rows = useMemo(() => data.objects.filter(object => object.kind === group).map(object => ({
    object, items: data.timeline.filter(interval => interval.category === category && interval.objectIds.includes(object.id)),
  })), [data, group, category]);
  const ticks = Array.from({ length: 6 }, (_, index) => axisEnd * index / 5);

  function mark(id: string, interval: StudioInterval) {
    onSelect(id);
    onMark(interval.startMicroseconds);
  }

  return <div className="gantt-scroll">
    <div className="gantt" style={{ minWidth: `${zoom * 100}%` }}>
      <div className="gantt-axis"><span>Virtual time (µs)</span><div>{ticks.map(tick => <small key={tick}>{formatNumber(tick)}</small>)}</div></div>
      {rows.map(({ object, items }) => <div className={`gantt-row ${selectedId === object.id ? "is-selected" : ""}`} key={object.id}>
        <button type="button" className="gantt-object" onClick={() => onSelect(object.id)} title={object.domainId}>{object.name}</button>
        <div className="gantt-track">
          {items.filter(item => item.startMicroseconds < axisEnd).map((item, index) => <button type="button" key={item.id}
            className={`gantt-block gantt-block--${item.category} ${index % 2 ? "alternate" : ""}`}
            style={{ left: `${item.startMicroseconds / axisEnd * 100}%`,
              width: `${Math.max(0.25, (Math.min(axisEnd, item.endMicroseconds) - item.startMicroseconds) / axisEnd * 100)}%` }}
            onClick={() => mark(object.id, item)} title={`${item.label} · ${timeLabel(item.startMicroseconds)} – ${timeLabel(item.endMicroseconds)}`}
            aria-label={`${object.name}, ${item.label} at ${timeLabel(item.startMicroseconds)}`}>
            {category === "lot" && <span>{words(item.label)}</span>}
          </button>)}
          {focusTime !== undefined && focusTime <= axisEnd && <i className="gantt-marker" style={{ left: `${focusTime / axisEnd * 100}%` }} title={timeLabel(focusTime)} />}
        </div>
      </div>)}
    </div>
  </div>;
}

function RunMetrics({ data }: { data: StudioDataset }) {
  const options = ["completed-lots", "completed-wafers", "transport-orders", "lot-cycle"];
  const metrics = options.flatMap(id => data.metrics.find(item => item.id === id) ?? []);
  return <aside className="run-metrics" aria-label="Run metrics">
    <header><h2>Run metrics</h2><span>0–{formatNumber(data.scenario.timeMicroseconds)} µs</span></header>
    <div className="metric-grid">{(metrics.length ? metrics : data.metrics.slice(0, 4)).map(metric =>
      <div className="metric" key={metric.id} title={`${metric.source} · ${timeLabel(metric.fromMicroseconds)}–${timeLabel(metric.toMicroseconds)}`}>
        <span>{metric.label}</span><strong>{metric.value === null ? "N/A" : formatNumber(metric.value)} <small>{metric.unit}</small></strong>
      </div>)}</div>
  </aside>;
}
