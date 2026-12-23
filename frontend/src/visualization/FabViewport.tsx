import {useText} from "../live/language"
import { useEffect, useRef, useState } from 'react'
import { Box, ChevronDown, Focus, Hand, Layers3, Maximize2, Minimize2, Rotate3D, RotateCcw } from 'lucide-react'
import type { StudioDataset } from '../adapters/contracts'
import { bindFabScene, type FabController } from './scene'
import type { CameraView, SceneLayer } from './layout'
import './viewport.css'

const layerNames: Record<SceneLayer, string> = {
  structure: 'Fab structure', equipment: 'Equipment', loadPorts: 'Load ports', tracks: 'Track network',
  vehicles: 'OHT vehicles', carriers: 'FOUP carriers', zones: 'Control zones',
}

const visibleByDefault: Record<SceneLayer, boolean> = {
  structure: true, equipment: true, loadPorts: true, tracks: true, vehicles: true, carriers: true, zones: true,
}

const cameraNames: Record<CameraView, string> = {
  isometric: 'Isometric', perspective: 'Perspective', top: 'Top', front: 'Front',
}

const labelKinds = new Set(['equipment', 'oht', 'stocker', 'buffer', 'track', 'zone', 'carrier', 'loadPort', 'chamber', 'robot'])

interface FabViewportProps {
  frame: import('../app/replay').ReplayFrame
  follow?: boolean
  data: Pick<StudioDataset, 'objects' | 'topology'>
  selectedId?: string
  onSelect: (id: string) => void
  focusRequest?: number
}

export default function FabViewport({ data, selectedId, onSelect, focusRequest, frame, follow }: FabViewportProps) {
  const t=useText()
  const viewportRef = useRef<HTMLDivElement>(null)
  const sceneRef = useRef<HTMLDivElement>(null)
  const controllerRef = useRef<FabController | null>(null)
  const labels = useRef(new Map<string, HTMLButtonElement>())
  const selectionListener = useRef(onSelect)
  const initialSelection = useRef(selectedId)
  const previousSelection = useRef(selectedId)
  const previousFocus = useRef(focusRequest)
  const [layers, setLayers] = useState(visibleByDefault)
  const [cameraMode, setCameraMode] = useState<CameraView>('isometric')
  const [mode, setMode] = useState<'orbit' | 'pan'>('orbit')
  const [layerMenuOpen, setLayerMenuOpen] = useState(false)
  const [expanded, setExpanded] = useState(false)
  const [nativeFullscreen, setNativeFullscreen] = useState(false)
  const [status, setStatus] = useState<'loading' | 'ready' | 'unavailable'>('loading')
  selectionListener.current = onSelect
  initialSelection.current = selectedId
  const full = nativeFullscreen || expanded
  const selectedObject = data.objects.find(object => object.id === selectedId)
  const canFocus = Boolean(selectedObject &&
    (labelKinds.has(selectedObject.kind) || ['lot', 'wafer', 'chamber', 'robot'].includes(selectedObject.kind)))

  useEffect(() => {
    const container = sceneRef.current
    if (!container) return
    let controller: FabController | undefined
    const startup = window.requestAnimationFrame(() => {
      try {
        controller = bindFabScene(container, data, labels.current, id => selectionListener.current(id))
        controllerRef.current = controller
        controller.select(initialSelection.current)
        setStatus('ready')
      } catch {
        setStatus('unavailable')
      }
    })
    return () => {
      window.cancelAnimationFrame(startup)
      controller?.dispose()
      controllerRef.current = null
    }
  }, [data])

  useEffect(() => {
    const changed = previousSelection.current !== selectedId
    previousSelection.current = selectedId
    controllerRef.current?.select(selectedId, changed)
  }, [selectedId, status])

  useEffect(() => {
    for (const layer of Object.keys(layers) as SceneLayer[]) {
      controllerRef.current?.setLayer(layer, layers[layer])
    }
  }, [layers, status])

  useEffect(() => { controllerRef.current?.setCamera(cameraMode) }, [cameraMode, status])
  useEffect(() => {
    controllerRef.current?.showFrame(frame)
    if (follow || focusRequest !== previousFocus.current) {
      previousFocus.current = focusRequest
      controllerRef.current?.focus()
    }
  }, [frame, status, follow, selectedId, focusRequest])
  useEffect(() => { controllerRef.current?.setNavigation(mode) }, [mode, status])

  useEffect(() => {
    function syncFullscreen() {
      const active = document.fullscreenElement === viewportRef.current
      setNativeFullscreen(active)
      if (!active) setExpanded(false)
    }
    function escape(event: KeyboardEvent) {
      if (event.key === 'Escape') {
        setExpanded(false)
        setLayerMenuOpen(false)
      }
    }
    document.addEventListener('fullscreenchange', syncFullscreen)
    document.addEventListener('keydown', escape)
    return () => {
      document.removeEventListener('fullscreenchange', syncFullscreen)
      document.removeEventListener('keydown', escape)
    }
  }, [])

  async function toggleFullscreen() {
    if (nativeFullscreen) {
      await document.exitFullscreen()
      setExpanded(false)
    } else if (expanded) {
      setExpanded(false)
    } else {
      setExpanded(true)
      try { await viewportRef.current?.requestFullscreen?.() } catch { /* The expanded workspace remains usable. */ }
    }
  }

  function isolate(layer: SceneLayer) {
    const selection = Object.fromEntries(Object.keys(layerNames).map(key => [key, layer === key]))
    setLayers(selection as Record<SceneLayer, boolean>)
  }

  return (
    <div ref={viewportRef} className={expanded ? 'fab-viewport fab-viewport--expanded' : 'fab-viewport'}
      data-viewport="" data-frame-time={frame.time} data-camera-mode={cameraMode} data-selected-object={selectedId ?? ''}
      data-visible-layers={(Object.keys(layers) as SceneLayer[]).filter(layer => layers[layer]).join(' ')}
      data-scene-status={status} data-fullscreen={full}
    >
      <div className="fab-scene-toolbar" aria-label={t("3D viewport controls")}>
        <div className="fab-viewport-tools">
          <button type="button" aria-label={t("Orbit controls")} title={t("Orbit controls")} aria-pressed={mode === 'orbit'}
            onClick={() => setMode('orbit')} disabled={status !== 'ready'}><Rotate3D size={16}/></button>
          <button type="button" aria-label={t("Pan controls")} title={t("Pan controls")} aria-pressed={mode === 'pan'}
            onClick={() => setMode('pan')} disabled={status !== 'ready'}><Hand size={15}/></button>
          <button type="button" aria-label={t("Focus selection")} title={t(canFocus ? 'Focus selection' : 'The selected object has no spatial anchor')}
            onClick={() => controllerRef.current?.focus()} disabled={status !== 'ready' || !canFocus}><Focus size={16}/></button>
          <button type="button" aria-label={t("Reset camera")} title={t("Reset camera")}
            onClick={() => controllerRef.current?.reset()} disabled={status !== 'ready'}><RotateCcw size={15}/></button>
        </div>
        <span className="fab-toolbar-divider" />
        <div className="fab-layer-control">
          <button type="button" aria-label={t("Layers")} className="fab-layer-trigger"
            disabled={status !== 'ready'} aria-expanded={layerMenuOpen} aria-controls="fab-layer-menu" onClick={() => setLayerMenuOpen(value => !value)}>
            <Layers3 size={15}/> <span>{t("Layers")}</span> <ChevronDown size={13}/>
          </button>
          {layerMenuOpen &&
            <div className="fab-layer-menu" id="fab-layer-menu" aria-label={t("Scene layers")}>
              <button type="button" className="fab-layer-reset" onClick={() => setLayers(visibleByDefault)}>{t("Show all layers")}</button>
              {(Object.keys(layerNames) as SceneLayer[]).map(layer => (
                <div className="fab-layer-row" key={layer}>
                  <label>
                    <input type="checkbox" checked={layers[layer]}
                      onChange={event => setLayers({ ...layers, [layer]: event.target.checked })}/>
                    {t(layerNames[layer])}
                  </label>
                  <button type="button" aria-label={t('Only') + ' ' + t(layerNames[layer])} title={t('Only') + ' ' + t(layerNames[layer])}
                    onClick={() => isolate(layer)}>{t("Only")}</button>
                </div>
              ))}
            </div>}
        </div>
        <div className="fab-camera-control">
          <Box size={15}/>
          <select aria-label={t("Camera view")} title={t("Camera view")} value={cameraMode}
            onChange={event => setCameraMode(event.target.value as CameraView)} disabled={status !== 'ready'}>
            {(Object.keys(cameraNames) as CameraView[]).map(camera => <option value={camera} key={camera}>{t(cameraNames[camera])}</option>)}
          </select>
        </div>
        <button type="button" className="fab-fullscreen" aria-label={t(full ? 'Exit fullscreen' : 'Enter fullscreen')}
          title={t(full ? 'Exit fullscreen' : 'Enter fullscreen')} onClick={() => void toggleFullscreen()}>
          {full ? <Minimize2 size={16}/> : <Maximize2 size={16}/>}
        </button>
      </div>
      <div className="fab-scene-stage">
        <div ref={sceneRef} className="fab-canvas-slot"/>
        <div className="fab-scene-tags">
          <span className="fab-schematic-tag"><Box size={13}/> {t("Schematic layout")}</span>
        </div>
        <div className="fab-projected-labels" aria-label={t("Selectable scene objects")}>
          {data.objects.filter(object => labelKinds.has(object.kind)).map(object => (
            <button key={object.id} type="button" hidden
              className={'fab-scene-label fab-scene-label--' + object.kind}
              aria-label={t('Select 3D object') + ' ' + object.name.toUpperCase()}
              title={object.name + (object.status ? ' · ' + t(object.status) : '')}
              ref={label => { if (label) labels.current.set(object.id, label); else labels.current.delete(object.id) }}
              onClick={() => onSelect(object.id)}
            >
              {object.kind === 'oht' && <span className="fab-scene-label-dot"/>}
              {object.name}
            </button>
          ))}
        </div>
        {status !== 'ready' && <div className="fab-scene-message" role="status">
          <Box size={21}/>
          {status === 'loading' ? 'Loading schematic…' : '3D unavailable in this browser. Use the object tree and inspector to explore the run.'}
        </div>}
      </div>
    </div>
  )
}
