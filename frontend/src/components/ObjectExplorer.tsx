import { useMemo, useState } from "react";
import { Box, ChevronDown, ChevronRight, Factory, Layers3, PanelLeftClose, Search, SlidersHorizontal, Star, TrainFront, Workflow } from "lucide-react";
import type { ObjectKind, StudioObject } from "../adapters/contracts";
import { ObjectIcon } from "./Identity";
import { kindLabels, statusTone, words } from "./display";

const groups = [
  { id: "equipment", label: "Production equipment", Icon: Factory, kinds: ["equipment"] },
  { id: "amhs", label: "AMHS & logistics", Icon: TrainFront, kinds: ["oht", "zone", "track", "transport"] },
  { id: "storage", label: "Storage", Icon: Layers3, kinds: ["stocker", "buffer"] },
  { id: "materials", label: "Materials", Icon: Box, kinds: ["lot", "carrier", "wafer"] },
  { id: "mes", label: "MES configurations", Icon: Workflow, kinds: ["product", "route"] },
] as const;
const openInitially = new Set(["equipment", "amhs", "materials", "kind:oht", "kind:lot"]);

interface ExplorerProps {
  objects: StudioObject[];
  selectedIds: string[];
  favorites: ReadonlySet<string>;
  onSelect: (id: string, additive: boolean) => void;
  onCollapse: () => void;
}

export function ObjectExplorer({ objects, selectedIds, favorites, onSelect, onCollapse }: ExplorerProps) {
  const [query, setQuery] = useState("");
  const [filterOpen, setFilterOpen] = useState(false);
  const [type, setType] = useState<ObjectKind | "">("");
  const [status, setStatus] = useState("");
  const [favoriteMode, setFavoriteMode] = useState(false);
  const [expanded, setExpanded] = useState(openInitially);
  const statuses = useMemo(() => [...new Set(objects.flatMap(object => object.status ?? []))].sort(), [objects]);
  const kinds = useMemo(() => [...new Set(objects.map(object => object.kind))], [objects]);
  const children = useMemo(() => {
    const lookup = new Map<string, StudioObject[]>();
    for (const object of objects) {
      if (object.parentId) lookup.set(object.parentId, [...(lookup.get(object.parentId) ?? []), object]);
    }
    return lookup;
  }, [objects]);
  const searching = Boolean(query.trim() || type || status);
  const value = query.trim().toLowerCase();
  const filtered = objects.filter(object => (!favoriteMode || favorites.has(object.id)) &&
    (!type || object.kind === type) && (!status || object.status === status) &&
    (!value || [object.name, object.domainId, object.group, kindLabels[object.kind]].some(s => s?.toLowerCase().includes(value))));

  function toggle(key: string) {
    setExpanded(previous => {
      const next = new Set(previous);
      if (!next.delete(key)) next.add(key);
      return next;
    });
  }

  function row(object: StudioObject, showChildren = false) {
    const descendants = showChildren ? (children.get(object.id) ?? []).filter(child =>
      child.kind === "loadPort" || child.kind === "chamber" || child.kind === "robot") : [];
    const open = expanded.has(object.id);
    return <div key={object.id} className="tree-item">
      <div className={`tree-line ${selectedIds.includes(object.id) ? "is-selected" : ""}`}>
        {descendants.length > 0 && <button className="icon-button tree-chevron" type="button"
          aria-expanded={open} aria-label={`Toggle components of ${object.name}`} onClick={() => toggle(object.id)}>
          {open ? <ChevronDown size={12} /> : <ChevronRight size={12} />}
        </button>}
        <button type="button" data-object-id={object.id} title={object.domainId} aria-pressed={selectedIds.includes(object.id)}
          className="tree-object" onClick={event => onSelect(object.id, event.ctrlKey || event.metaKey || event.shiftKey)}>
          <ObjectIcon kind={object.kind} />
          <span>{object.name}</span>
          {favorites.has(object.id) && <Star size={11} fill="currentColor" className="tree-star" />}
          {object.status && <i className={`tree-dot tone-${statusTone(object.status)}`} role="img" aria-label={words(object.status)} title={words(object.status)} />}
        </button>
      </div>
      {open && descendants.length > 0 && <div className="tree-indent">{descendants.map(child => row(child))}</div>}
    </div>;
  }

  return <aside className="pane explorer" aria-label="Fab objects">
    <div className="pane-title">
      <div className="pane-tabs" aria-label="Object views">
        <button type="button" className={!favoriteMode ? "active" : ""} aria-pressed={!favoriteMode} onClick={() => setFavoriteMode(false)}>Objects</button>
        <button type="button" className={favoriteMode ? "active" : ""} aria-pressed={favoriteMode} onClick={() => setFavoriteMode(true)}>Favorites</button>
      </div>
      <button type="button" className="icon-button" aria-label="Collapse object tree" title="Collapse object tree" onClick={onCollapse}><PanelLeftClose size={16} /></button>
    </div>
    <div className="search-area">
      <label className="search-field"><Search size={15} /><input value={query} onChange={event => setQuery(event.target.value)} aria-label="Search objects" placeholder="Search objects…" /></label>
      <button type="button" className="icon-button square" aria-label="Filter objects" aria-expanded={filterOpen} title="Filter objects" onClick={() => setFilterOpen(open => !open)}>
        <SlidersHorizontal size={15} />
      </button>
    </div>
    {filterOpen && <div className="tree-filters">
      <label>Object type<select aria-label="Object type" value={type} onChange={event => setType(event.target.value as ObjectKind | "")}>
        <option value="">All types</option>{kinds.map(kind => <option key={kind} value={kind}>{kindLabels[kind]}</option>)}
      </select></label>
      <label>Status<select aria-label="Object status" value={status} onChange={event => setStatus(event.target.value)}>
        <option value="">All states</option>{statuses.map(item => <option key={item} value={item}>{words(item)}</option>)}
      </select></label>
    </div>}
    <div className="tree-scroll">
      {!searching && !favoriteMode && <div className="tree-root">
        <span className="tree-root-icon"><Factory size={17} strokeWidth={1.7} /></span>
        <div><strong>Gate 3B Fab</strong><span>300 mm · archived scenario</span></div>
      </div>}
      {searching || favoriteMode ? <div className="tree-results">
        <div className="tree-result-count">{filtered.length} {filtered.length === 1 ? "object" : "objects"}</div>
        {filtered.length > 0 ? filtered.map(object => row(object, true)) : <p className="empty-inline">{favoriteMode && !searching ? "Star an object in the inspector." : "No objects match these filters."}</p>}
      </div> : groups.map(({ id, label, Icon, kinds: groupKinds }) => {
        const allowed = new Set<ObjectKind>(groupKinds);
        const matching = filtered.filter(object => allowed.has(object.kind));
        const open = expanded.has(id);
        return <section key={id} className="tree-group">
          <button type="button" className="tree-group-toggle" aria-expanded={open} onClick={() => toggle(id)}>
            {open ? <ChevronDown size={13} /> : <ChevronRight size={13} />}<Icon size={15} />
            <span>{label}</span><small>{matching.length}</small>
          </button>
          {open && (groupKinds.length === 1
            ? <div className="tree-indent">{matching.map(object => row(object, true))}</div>
            : groupKinds.map(kind => {
              const list = matching.filter(object => object.kind === kind);
              if (!list.length) return null;
              const kindOpen = expanded.has(`kind:${kind}`);
              return <div className="tree-indent" key={kind}>
                <button className="tree-subgroup" type="button" aria-expanded={kindOpen} onClick={() => toggle(`kind:${kind}`)}>
                  {kindOpen ? <ChevronDown size={12} /> : <ChevronRight size={12} />}
                  <span>{kindLabels[kind]}</span><small>{list.length}</small>
                </button>
                {kindOpen && <div className="tree-indent">{list.map(object => row(object))}</div>}
              </div>;
            }))}
        </section>;
      })}
    </div>
    <div className="pane-footer"><span>{objects.length} domain objects</span><span>{selectedIds.length} selected</span></div>
  </aside>;
}
