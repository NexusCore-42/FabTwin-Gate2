import { useEffect, useRef, useState } from "react";
import {
  Activity, Archive, ArrowUpRight, Box, Building2, ChartNoAxesColumn, ChevronDown, CircleAlert,
  Cpu, Database, Download, FileText, FlaskConical, GitBranch, Layers3, Map,
  PanelLeftOpen, PanelRightOpen, Play, RotateCcw, ShieldCheck, Square, TrainFront, Workflow,
} from "lucide-react";
import type { StudioDataset, StudioEvent, StudioObject } from "../adapters/contracts";
import { loadStudioDataset } from "../adapters/loadStudioDataset";
import { ObjectExplorer } from "../components/ObjectExplorer";
import { Inspector } from "../components/Inspector";
import { Timeline } from "../components/Timeline";
import { Status } from "../components/Identity";
import { formatNumber, timeLabel } from "../components/display";
import { clampTimelineHeight, parseRoute, selectObject, type Selection } from "./selection";
import { WorkspaceViewport } from "./WorkspaceViewport";

const routes = [
  { id: "workspace", label: "Workspace", Icon: Layers3 },
  { id: "simulation", label: "Simulation", Icon: Activity },
  { id: "design", label: "Design", Icon: Map },
  { id: "amhs", label: "AMHS / Logistics", Icon: TrainFront },
  { id: "process", label: "Process", Icon: Cpu },
  { id: "rtd", label: "RTD Dispatch", Icon: Workflow },
  { id: "verification", label: "Verification", Icon: ShieldCheck },
  { id: "what-if", label: "What-if", Icon: FlaskConical },
  { id: "analysis", label: "Analysis", Icon: ChartNoAxesColumn },
  { id: "reports", label: "Reports", Icon: FileText },
] as const;
type Route = (typeof routes)[number]["id"];
const routeIds = routes.map(route => route.id);
const noPlayback = "Playback requires a timestamped state or replay stream. The current archive view provides the final committed state.";

export function App() {
  const [data, setData] = useState<StudioDataset>();
  const [error, setError] = useState("");
  const [retry, setRetry] = useState(0);
  useEffect(() => {
    const abort = new AbortController();
    loadStudioDataset(abort.signal).then(value => {
      if (!abort.signal.aborted) setData(value);
    }).catch((reason: unknown) => {
      if (!abort.signal.aborted) setError(reason instanceof Error ? reason.message : "Data could not be loaded.");
    });
    return () => abort.abort();
  }, [retry]);

  if (data) return <Studio data={data} />;
  return <main className="boot-screen" role={error ? "alert" : "status"}>
    <Brand />
    {error ? <><h1>Archive unavailable</h1><p>{error}</p><button className="primary-button" type="button" onClick={() => { setError(""); setRetry(value => value + 1); }}>Retry</button></>
      : <p>Loading verified simulation evidence…</p>}
  </main>;
}

function Studio({ data }: { data: StudioDataset }) {
  const initial = data.objects.find(object => object.id === "litho-01") ?? data.objects.find(object => object.kind === "equipment");
  const [selection, setSelection] = useState<Selection>({ ids: initial ? [initial.id] : [], current: initial?.id });
  const [route, setRoute] = useState<Route>(() => parseRoute(window.location.hash, routeIds, "workspace"));
  const [event, setEvent] = useState<StudioEvent>();
  const [favorites, setFavorites] = useState<Set<string>>(() => new Set());
  const [leftOpen, setLeftOpen] = useState(true);
  const [rightOpen, setRightOpen] = useState(true);
  const [centerView, setCenterView] = useState<"fab" | "layout" | "evidence">("fab");
  const [focusRequest, setFocusRequest] = useState(0);
  const [timelineHeight, setTimelineHeight] = useState(226);
  const [splitView, setSplitView] = useState(false);
  const active = data.objects.find(object => object.id === selection.current);
  const scenario = data.scenario;
  const center = useRef<HTMLElement>(null);
  const spatial = ["workspace", "amhs", "process"].includes(route);

  useEffect(() => {
    const update = () => setRoute(parseRoute(window.location.hash, routeIds, "workspace"));
    window.addEventListener("hashchange", update);
    return () => window.removeEventListener("hashchange", update);
  }, []);

  useEffect(() => {
    const resize = () => setTimelineHeight(value => clampTimelineHeight(value, window.innerHeight));
    window.addEventListener("resize", resize);
    return () => window.removeEventListener("resize", resize);
  }, []);

  function select(id: string, additive = false) {
    if (!data.objects.some(object => object.id === id)) return;
    setSelection(value => selectObject(value, id, additive));
    setEvent(current => current?.objectIds.includes(id) ? current : undefined);
  }

  function showEvent(item: StudioEvent) {
    const objectIds = item.objectIds.filter(id => data.objects.some(object => object.id === id));
    const selected = selection.current && objectIds.includes(selection.current) ? selection.current : objectIds[0];
    if (selected) setSelection(value => selectObject(value, selected));
    setEvent(item);
    setRightOpen(true);
  }

  function favorite() {
    if (!active) return;
    setFavorites(previous => {
      const next = new Set(previous);
      if (!next.delete(active.id)) next.add(active.id);
      return next;
    });
  }

  function focus() {
    if (!spatial) window.location.hash = "/workspace";
    setCenterView("fab");
    setFocusRequest(value => value + 1);
    center.current?.focus();
  }

  return <div className="studio-shell">
    <header className="global-header">
      <Brand />
      <div className="global-context">
        <span className="fab-context"><Building2 size={15} /> 300 mm Fab</span>
        <details className="scenario-context">
          <summary><Archive size={15} /><span>{scenario.name}</span><ChevronDown size={14} /></summary>
          <div className="scenario-popover"><strong>{scenario.name}</strong><dl>
            <div><dt>Run ID</dt><dd>{scenario.runId}</dd></div>
            <div><dt>Horizon</dt><dd>{timeLabel(scenario.timeMicroseconds)}</dd></div>
            <div><dt>Last lot completed</dt><dd>{timeLabel(scenario.lastLotCompletionMicroseconds)}</dd></div>
          </dl><code>{scenario.source}</code></div>
        </details>
        <span className="archived-badge"><span />Archived run</span>
      </div>
    </header>
    <div className="navigation-bar">
      <nav aria-label="Main navigation" className="main-nav">
        {routes.map(({ id, label, Icon }) => <a key={id} href={`#/${id}`} aria-current={route === id ? "page" : undefined}>
          <Icon size={16} strokeWidth={1.8} /><span>{label}</span>
        </a>)}
      </nav>
      <div className="playback-header" aria-label="Playback controls">
        <span id="playback-capability" className="sr-only">{noPlayback}</span>
        <span className="clock-readout" title="Final virtual time"><Activity size={14} />{timeLabel(scenario.timeMicroseconds)}</span>
        <button className="icon-button square" type="button" aria-label="Play" aria-describedby="playback-capability" title={noPlayback} disabled><Play size={15} /></button>
        <button className="icon-button square" type="button" aria-label="Stop" aria-describedby="playback-capability" title={noPlayback} disabled><Square size={14} /></button>
        <button className="icon-button square" type="button" aria-label="Restart" aria-describedby="playback-capability" title={noPlayback} disabled><RotateCcw size={14} /></button>
      </div>
    </div>
    <main className="studio-content">
      <div className={`workspace-grid ${leftOpen ? "" : "left-collapsed"} ${rightOpen ? "" : "right-collapsed"}`}>
        {leftOpen ? <ObjectExplorer objects={data.objects} selectedIds={selection.ids} favorites={favorites}
          onSelect={select} onCollapse={() => setLeftOpen(false)} /> : <div className="collapsed-pane">
            <button type="button" className="icon-button" aria-label="Expand object tree" title="Expand object tree" onClick={() => setLeftOpen(true)}><PanelLeftOpen size={17} /></button>
          </div>}
        <section className="pane center-pane" tabIndex={-1} ref={center} aria-label="Engineering workspace">
          {spatial ? <>
            <div className="pane-title center-title">
              <div className="pane-tabs" aria-label="Workspace views">
                <button type="button" className={centerView === "fab" ? "active" : ""} aria-pressed={centerView === "fab"} onClick={() => setCenterView("fab")}><Box size={15} />Fab View</button>
                <button type="button" className={centerView === "layout" ? "active" : ""} aria-pressed={centerView === "layout"} onClick={() => setCenterView("layout")}><Map size={15} />Layout</button>
                <button type="button" className={centerView === "evidence" ? "active" : ""} aria-pressed={centerView === "evidence"} onClick={() => setCenterView("evidence")}><Database size={14} />Run Evidence</button>
              </div>
              {centerView === "fab" && <button type="button" className="icon-button split-toggle" aria-label="Split workspace" aria-pressed={splitView}
                onClick={() => setSplitView(value => !value)} title="Toggle layout beside the viewport"><PanelRightOpen size={16} /></button>}
            </div>
            {centerView === "fab" ? <div className={`viewport-content ${splitView ? "is-split" : ""}`}>
              <WorkspaceViewport data={data} selectedId={selection.current} onSelect={select} focusRequest={focusRequest} />
              {splitView && <div className="viewport-split-side"><LayoutInventory data={data} compact /></div>}
            </div> : centerView === "layout" ? <LayoutInventory data={data} /> : <RunEvidence data={data} />}
          </> : <ModulePage route={route} data={data} selected={active} onSelect={select} />}
        </section>
        {rightOpen ? <Inspector data={data} object={active} event={event} selectedCount={selection.ids.length}
          favorite={Boolean(active && favorites.has(active.id))} onFavorite={favorite} onSelect={select} onEvent={showEvent}
          onFocus={focus} onCollapse={() => setRightOpen(false)} /> : <div className="collapsed-pane">
            <button type="button" className="icon-button" aria-label="Expand inspector" title="Expand inspector" onClick={() => setRightOpen(true)}><PanelRightOpen size={17} /></button>
          </div>}
      </div>
      <Timeline data={data} selectedId={selection.current} event={event} height={timelineHeight}
        onResize={setTimelineHeight} onSelect={select} onEvent={showEvent} />
    </main>
    <footer className="statusbar">
      <span className="archive-source"><i />Gate 3B verified archive</span>
      <span>Commit <b>{formatNumber(scenario.commitSequence)}</b></span>
      <span><b>{formatNumber(scenario.curatedFacts)}</b> of {formatNumber(scenario.totalFacts)} facts in event extract</span>
      <span className="statusbar-right"><ShieldCheck size={13} /> <b>{formatNumber(data.verification.checkedFactBatches)}</b> audited fact batches</span>
    </footer>
  </div>;
}

function Brand() {
  return <div className="brand"><img src={`${import.meta.env.BASE_URL}studio.svg`} alt="" />
    <span><strong>FabTwin</strong><small>Digital Twin Studio</small></span><i className="brand-rule" /><span className="brand-domain">Semiconductor engineering</span>
  </div>;
}

function LayoutInventory({ data, compact = false }: { data: StudioDataset; compact?: boolean }) {
  return <section className={`module-content ${compact ? "compact" : ""}`}>
    <h1>Fab topology</h1>
    <p>Schematic layout projected from the Gate 3B route graph.</p>
    <div className="layout-counts">
      <div><strong>{data.topology.nodes.length}</strong><span>Nodes</span></div>
      <div><strong>{data.topology.segments.length}</strong><span>Track segments</span></div>
      <div><strong>{data.topology.zones.length}</strong><span>Control zones</span></div>
    </div>
    <table className="engineering-table"><thead><tr><th>Segment</th><th>From → To</th>{!compact && <th>Capacity</th>}</tr></thead>
      <tbody>{data.topology.segments.map(segment => <tr key={segment.id}><td>{segment.id}</td><td>{segment.from} → {segment.to}</td>
        {!compact && <td>{segment.capacity}</td>}</tr>)}</tbody>
    </table>
  </section>;
}

function RunEvidence({ data }: { data: StudioDataset }) {
  const info = data.scenario;
  return <section className="module-content">
    <h1>Run evidence</h1>
    <p>Archived outcome at {timeLabel(info.timeMicroseconds)}. Production completed at {timeLabel(info.lastLotCompletionMicroseconds)}.</p>
    <Status value={info.status} />
    <dl className="run-evidence-list">
      <div><dt>Run ID</dt><dd>{info.runId}</dd></div>
      <div><dt>Journal SHA-256</dt><dd>{info.sha256}</dd></div>
      <div><dt>StateHash</dt><dd>{info.stateHash}</dd></div>
      <div><dt>CheckpointHash</dt><dd>{info.checkpointHash}</dd></div>
      <div><dt>Source</dt><dd>{info.source}</dd></div>
    </dl>
  </section>;
}

function ModulePage({ route, data, selected, onSelect }: { route: Route; data: StudioDataset; selected?: StudioObject; onSelect: (id: string) => void }) {
  const info = routes.find(item => item.id === route)!;
  return <div className="module-page">
    <div className="pane-title"><span className="module-tab"><info.Icon size={15} />{info.label}</span></div>
    {route === "simulation" ? <><RunEvidence data={data} /><div className="capability-note"><CircleAlert size={16} />{noPlayback}</div></> :
      route === "design" ? <LayoutInventory data={data} /> :
      route === "verification" ? <section className="module-content">
        <h1>Verification evidence</h1>
        <Status value={data.verification.passed ? "Passed" : "Failed"} />
        <div className="layout-counts">
          <div><strong>{formatNumber(data.verification.checkedFactBatches)}</strong><span>Audited fact batches</span></div>
          <div><strong>{data.verification.violationCount}</strong><span>Violations</span></div>
          <div><strong>{data.verification.observedSettlements}</strong><span>Visit settlements</span></div>
        </div>
        <p>{data.verification.source}</p>
      </section> : route === "rtd" ? <section className="module-content">
        <h1>Committed dispatch decisions</h1><p>FIFO decisions recorded by the Gate 3B engine.</p>
        <table className="engineering-table"><thead><tr><th>Time</th><th>Lot</th><th>Equipment</th><th>Candidates</th></tr></thead>
          <tbody>{data.dispatch.filter(item => selected?.kind !== "lot" || item.selected.lotId === selected.domainId).map(item => <tr key={item.id}>
            <td>{timeLabel(item.timeMicroseconds)}</td><td><button type="button" onClick={() => onSelect(item.selected.lotId)}>{item.selected.lotId}</button></td>
            <td>{item.selected.equipmentId ?? "N/A"}</td><td>{item.candidates.length}</td>
          </tr>)}</tbody></table>
      </section> : route === "analysis" ? <section className="module-content">
        <h1>Archived metrics</h1><table className="engineering-table"><thead><tr><th>Metric</th><th>Value</th><th>Virtual window</th></tr></thead>
          <tbody>{data.metrics.map(item => <tr key={item.id} title={item.source}><td>{item.label}</td><td>{item.value === null ? "N/A" : formatNumber(item.value)} {item.unit}</td>
            <td>{timeLabel(item.fromMicroseconds)}–{timeLabel(item.toMicroseconds)}</td></tr>)}</tbody></table>
      </section> : route === "reports" ? <section className="module-content">
        <h1>Engineering archive</h1><p>{data.scenario.runId} · 0–{timeLabel(data.scenario.timeMicroseconds)}</p>
        <a download href={`${import.meta.env.BASE_URL}studio/gate3b-integrated.json`} className="primary-button"><Download size={15} /> Download snapshot JSON</a>
      </section> : <section className="module-content">
        <h1>What-if experiments</h1><div className="capability-note"><GitBranch size={16} />
          Scenario branching requires a run-control interface. The Gate 3B archive is available as a reference run.
        </div><a className="quiet-button" href="#/simulation">Inspect reference run <ArrowUpRight size={14} /></a>
      </section>}
  </div>;
}
