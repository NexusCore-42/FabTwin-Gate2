import {
  ACESFilmicToneMapping, AmbientLight, Box3, Box3Helper, Color, CubicBezierCurve3, DirectionalLight, CylinderGeometry, MeshBasicMaterial,
  Fog, Group, HemisphereLight, Material, MOUSE, Mesh, MeshStandardMaterial, OrthographicCamera,
  PerspectiveCamera, Raycaster, Scene, SRGBColorSpace, Vector2, Vector3, WebGLRenderer, type Object3D,
} from 'three'
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js'
import type { StudioDataset, StudioObject } from '../adapters/contracts'
import { segmentProgress, type ReplayFrame } from '../app/replay'
import { equipmentPlacement, resolveSchematicId, sceneNodes, type CameraView, type SceneLayer } from './layout'
import { carrierModel, cleanroom, equipmentModel, loadPortModel, ModelKit, ohtModel, storageModel, storageShelf, type BoxPose } from './models'

const LEVEL = 4.44
const DEFAULT_POSITION = new Vector3(19.8, 22.6, 26.3)
const DEFAULT_TARGET = new Vector3(0, 1.35, -.5)
const LABEL_HEIGHT: Readonly<Record<string, number>> = { equipment: 2.84, stocker: 3.85, buffer: 1.85, oht: .9, carrier: .6, loadPort: 1.48, zone: .5, track: .65 }
const LABEL_KINDS = new Set(['equipment', 'oht', 'stocker', 'buffer'])

export interface FabController {
  showFrame: (frame: ReplayFrame) => void
  select: (id: string | undefined, reposition?: boolean) => void
  setLayer: (layer: SceneLayer, visible: boolean) => void
  setCamera: (view: CameraView) => void
  setNavigation: (mode: 'orbit' | 'pan') => void
  reset: () => void
  focus: () => void
  dispose: () => void
}

interface FabAnchor {
  model: Group
  object: StudioObject
  layer: SceneLayer
}

export function bindFabScene(
  element: HTMLDivElement, data: Pick<StudioDataset, 'objects' | 'topology'>, labels: Map<string, HTMLButtonElement>, emitSelection: (id: string) => void,
): FabController {
  const renderer = new WebGLRenderer({ antialias: true, powerPreference: 'high-performance' })
  renderer.setPixelRatio(Math.min(window.devicePixelRatio, 1.8))
  renderer.outputColorSpace = SRGBColorSpace
  renderer.toneMapping = ACESFilmicToneMapping
  renderer.toneMappingExposure = 1.08
  renderer.shadowMap.enabled = true
  renderer.domElement.setAttribute('aria-label', 'Interactive Fab schematic')
  renderer.domElement.dataset.testid = 'fab-canvas'
  element.append(renderer.domElement)

  const scene = new Scene()
  scene.background = new Color('#e5ecf2')
  scene.fog = new Fog('#e7edf1', 42, 88)
  scene.add(new HemisphereLight('#eef8ff', '#a0aab4', 1.85))
  scene.add(new AmbientLight('#ffffff', .32))
  const sun = new DirectionalLight('#fff5eb', 2.15)
  sun.position.set(-12, 22, 13)
  sun.castShadow = true
  Object.assign(sun.shadow.camera, { left: -22, right: 22, top: 19, bottom: -19, near: .5, far: 70 })
  sun.shadow.camera.updateProjectionMatrix()
  sun.shadow.mapSize.set(2048, 2048)
  sun.shadow.normalBias = .024
  sun.shadow.bias = -.0015
  scene.add(sun)
  const fill = new DirectionalLight('#d7ebff', .66)
  fill.position.set(12, 6, -11)
  scene.add(fill)

  const layers: Record<SceneLayer, Group> = {
    structure: new Group(), equipment: new Group(), loadPorts: new Group(), tracks: new Group(),
    vehicles: new Group(), carriers: new Group(), zones: new Group(),
  }
  Object.values(layers).forEach(layer => scene.add(layer))
  const kit = new ModelKit()
  layers.structure.add(cleanroom(kit))
  const objects = new Map(data.objects.map(object => [object.id, object]))
  const anchors = new Map<string, FabAnchor>()

  function add(layer: SceneLayer, object: StudioObject | undefined, model: Group) {
    layers[layer].add(model)
    if (object) {
      model.name = object.id
      model.userData.objectId = object.id
      anchors.set(object.id, { model, object, layer })
    }
  }

  const nodes = sceneNodes(data.topology)
  const tracks = data.topology.segments
  const curves = new Map<string, CubicBezierCurve3>()
  const points = new Map([...nodes].map(([id, point]) => [id, new Vector3(point.x, LEVEL, point.z)]))
  const firstFrom = new Map(tracks.map(track => [track.from, track.to]))
  const lastTo = new Map(tracks.map(track => [track.to, track.from]))
  const tangentAt = (id: string, fallback: Vector3) => {
    const current = points.get(id)!
    const next = points.get(firstFrom.get(id) ?? '')
    const prior = points.get(lastTo.get(id) ?? '')
    const forward = next ? next.clone().sub(current).normalize() : fallback.clone()
    if (!prior) return forward
    return forward.add(current.clone().sub(prior).normalize()).normalize()
  }

  const zonePaint = kit.paint('#64a7d4', .57, .13)
  zonePaint.transparent = true
  zonePaint.opacity = .27
  zonePaint.depthWrite = false
  const zoneModels = new Map<string, { model: Group; spans: BoxPose[] }>()
  for (const track of tracks) {
    const from = points.get(track.from)
    const to = points.get(track.to)
    if (!from || !to) continue
    const bearing = to.clone().sub(from).normalize()
    const controlLength = from.distanceTo(to) * .31
    const curve = new CubicBezierCurve3(
      from, from.clone().addScaledVector(tangentAt(track.from, bearing), controlLength),
      to.clone().addScaledVector(tangentAt(track.to, bearing), -controlLength), to,
    )
    curves.set(track.id, curve)
    const rail = new Group()
    add('tracks', objects.get(track.id), rail)
    const beams: BoxPose[] = [], caps: BoxPose[] = [], ties: BoxPose[] = []
    const samples = curve.getPoints(Math.max(7, Math.ceil(from.distanceTo(to) * 3)))
    for (let i = 1; i < samples.length; i++) {
      const a = samples[i - 1], b = samples[i]
      const dx = b.x - a.x, dz = b.z - a.z
      const stepLength = Math.hypot(dx, dz)
      const angle = Math.atan2(dx, dz)
      const center = a.clone().add(b).multiplyScalar(.5)
      const offsetX = Math.cos(angle) * .28, offsetZ = -Math.sin(angle) * .28
      for (const direction of [-1, 1]) {
        const x = center.x + offsetX * direction, z = center.z + offsetZ * direction
        beams.push({ x, z, y: LEVEL, width: .122, height: .13, depth: stepLength + .018, angle })
        caps.push({ x, z, y: LEVEL + .078, width: .125, height: .045, depth: stepLength + .022, angle })
      }
      if (i % 3 === 0 || i === samples.length - 1) {
        ties.push({ x: center.x, z: center.z, y: LEVEL + .145, width: .68, height: .055, depth: .095, angle })
      }
      if (track.zone) {
        let zone = zoneModels.get(track.zone)
        if (!zone) {
          zone = { model: new Group(), spans: [] }
          zoneModels.set(track.zone, zone)
          add('zones', objects.get(track.zone), zone.model)
        }
        zone.spans.push({ x: center.x, z: center.z, y: LEVEL + .202, width: .81, height: .037, depth: stepLength + .03, angle })
      }
    }
    kit.batchBoxes(rail, beams, kit.rail)
    kit.batchBoxes(rail, caps, kit.railCap)
    kit.batchBoxes(rail, ties, kit.steel)
  }
  for (const item of zoneModels.values()) kit.batchBoxes(item.model, item.spans, zonePaint)

  let supportIndex = 0
  for (const point of points.values()) {
    supportIndex++
    if (supportIndex % 2 === 0 || point.z <= -6.8) {
      const x = point.x + .74, z = point.z - .49
      kit.box(layers.tracks, .143, LEVEL + .41, .143, kit.edge, x, (LEVEL + .41) / 2, z, .016)
      kit.box(layers.tracks, .31, .108, .31, kit.railCap, x, .055, z, .02)
      kit.box(layers.tracks, 1.48, .116, .13, kit.rail, point.x, LEVEL + .29, point.z - .49, .015)
    }
    const marker = kit.box(layers.tracks, .27, .17, .23, kit.cool, point.x, LEVEL + .26, point.z, .025)
    marker.castShadow = false
  }

  const equipment = data.objects.filter(object => object.kind === 'equipment')
  const loadPorts = data.objects.filter(object => object.kind === 'loadPort')
  for (const object of equipment) {
    const endpoint = data.topology.endpoints.find(item => item.equipmentId === object.domainId)
    const dock = nodes.get(object.nodeId ?? endpoint?.nodeId ?? '')
    if (!dock) continue
    const placement = equipmentPlacement(object, dock)
    const model = equipmentModel(kit, object.group, object.status)
    model.position.set(placement.center.x, 0, placement.center.z)
    model.rotation.y = placement.heading
    add('equipment', object, model)
    const components = data.objects.filter(item => item.parentId === object.id && ['robot', 'chamber'].includes(item.kind))
    for (const [i, component] of components.entries()) {
      const inset = new Group()
      const offset = new Vector3((i - (components.length - 1) / 2) * .78, 2.49, .18)
      inset.position.copy(model.localToWorld(offset))
      inset.rotation.copy(model.rotation)
      kit.box(inset, .61, .13, .56, component.kind === 'robot' ? kit.steel : kit.glass, 0, 0, 0, .04)
      add('equipment', component, inset)
    }
    const hosts = loadPorts.filter(port => port.parentId === object.id || port.domainId === endpoint?.owner)
    for (const [index, port] of hosts.entries()) {
      const portModel = loadPortModel(kit, port.status)
      const widthOffset = (index - (hosts.length - 1) / 2) * .98
      portModel.position.set(dock.x + Math.cos(placement.heading) * widthOffset, .009,
        dock.z - Math.sin(placement.heading) * widthOffset)
      portModel.rotation.y = placement.heading
      add('loadPorts', port, portModel)
    }
  }

  for (const object of data.objects.filter(item => item.kind === 'stocker' || item.kind === 'buffer')) {
    const endpoints = data.topology.endpoints.filter(item => item.owner === object.domainId)
    const dock = nodes.get(object.nodeId ?? endpoints[0]?.nodeId ?? '')
    if (!dock) continue
    const storage = storageModel(kit, Math.max(1, ...endpoints.map(item => item.slot)))
    storage.position.set(dock.x - .14, .01, dock.z + .45)
    storage.rotation.y = .72
    add('equipment', object, storage)
  }

  const vehicles = data.objects.filter(object => object.kind === 'oht')
  for (const vehicle of vehicles) {
    const spot = points.get(vehicle.nodeId ?? '')
    const segment = curves.get(vehicle.segmentId ?? '')
    if (!spot && !segment) continue
    const point = spot?.clone() ?? segment!.getPoint(.5)
    const sibling = vehicles.filter(other => other.nodeId && other.nodeId === vehicle.nodeId)
    const index = sibling.indexOf(vehicle)
    const direction = vehicle.nodeId ? tangentAt(vehicle.nodeId, new Vector3(0, 0, 1)) : segment!.getTangent(.5)
    point.addScaledVector(direction, (index - (sibling.length - 1) / 2) * 1.21)
    point.y = LEVEL - .72
    const model = ohtModel(kit, vehicle.status)
    model.position.copy(point)
    model.rotation.y = Math.atan2(direction.x, direction.z)
    add('vehicles', vehicle, model)
  }

  scene.updateMatrixWorld(true)
  for (const asset of data.objects.filter(object => object.kind === 'carrier')) {
    if (!asset.location) continue
    const owner = anchors.get(asset.location.owner)
    if (!owner) continue
    const model = carrierModel(kit)
    const local = asset.location.kind === 'Oht' ? new Vector3(0, -.92, 0) :
      asset.location.kind === 'LoadPort' ? new Vector3(0, 1.14, .015) :
        new Vector3(0, storageShelf(asset.location.slot) + .05, .71)
    model.position.copy(owner.model.localToWorld(local))
    model.rotation.y = owner.model.rotation.y
    add('carriers', asset, model)
  }

  const indicators = new Map<string, Mesh[]>()
  for (const [id,anchor] of anchors) {
    const lamps:Mesh[] = []
    anchor.model.traverse(child => {
      if (child instanceof Mesh && child.material.userData?.statusLamp) lamps.push(child)
    })
    if(lamps.length) indicators.set(id,lamps)
  }
  const occupiedRail = kit.paint('#2798ed', .27, .25)
  const perspective = new PerspectiveCamera(37, 1, .1, 150)
  const orthographic = new OrthographicCamera(-22, 22, 13, -13, .1, 150)
  let camera: PerspectiveCamera | OrthographicCamera = orthographic
  let cameraView: CameraView = 'isometric'
  let actualSelection: string | undefined
  let selectionId: string | undefined
  let currentFrame: ReplayFrame | undefined
  let width = 1, height = 1
  let renderNeeded = true
  let frame = 0
  let pointerDown: Vector2 | undefined
  const raycaster = new Raycaster()
  const controls = new OrbitControls<PerspectiveCamera | OrthographicCamera>(camera, renderer.domElement)
  controls.enableDamping = true
  controls.dampingFactor = .12
  controls.minDistance = 7
  controls.maxDistance = 100
  controls.minZoom = .53
  controls.maxZoom = 3.8
  controls.maxPolarAngle = Math.PI * .485
  controls.screenSpacePanning = true
  controls.target.copy(DEFAULT_TARGET)
  controls.addEventListener('change', () => { renderNeeded = true })

  const selectedBox = new Box3Helper(new Box3(), new Color('#2478e5'))
  selectedBox.visible = false
  const highlighterMaterial = selectedBox.material as Material
  highlighterMaterial.depthTest = false
  highlighterMaterial.transparent = true
  highlighterMaterial.opacity = .7
  selectedBox.renderOrder = 40
  scene.add(selectedBox)
  const waferIndicator = new Mesh(new CylinderGeometry(.22, .22, .027, 40), new MeshBasicMaterial({color:'#246ae0', depthTest:false}))
  waferIndicator.visible = false
  waferIndicator.renderOrder = 41
  scene.add(waferIndicator)

  // Tracks are authored in world position, so use their center rather than their group's origin.
  function labelPoint(anchor: FabAnchor): Vector3 {
    if (anchor.object.kind === 'track' || anchor.object.kind === 'zone') {
      return new Box3().setFromObject(anchor.model).getCenter(new Vector3()).add(new Vector3(0, .58, 0))
    }
    return anchor.model.position.clone().add(new Vector3(0, LABEL_HEIGHT[anchor.object.kind] ?? 1, 0))
  }

  function updateLabels() {
    const preferred = [...labels.entries()].sort(([a], [b]) => Number(b === actualSelection) - Number(a === actualSelection))
    const seen: { left: number; right: number; top: number; bottom: number }[] = []
    for (const [id, label] of preferred) {
      const anchor = anchors.get(id)
      if (!anchor || !anchor.model.visible || !layers[anchor.layer].visible || (!LABEL_KINDS.has(anchor.object.kind) && id !== actualSelection)) {
        label.hidden = true
        continue
      }
      const point = labelPoint(anchor).project(camera)
      const x = (point.x + 1) * width / 2
      const y = (-point.y + 1) * height / 2
      const half = id === actualSelection ? 60 : Math.max(25, anchor.object.name.length * 3.95)
      const rect = { left: x - half, right: x + half, top: y - 29, bottom: y + 2 }
      if (point.z < -1 || point.z > 1 || x < 21 || x > width - 21 || y < 29 || y > height - 14 ||
          seen.some(other => rect.left < other.right && rect.right > other.left && rect.top < other.bottom && rect.bottom > other.top)) {
        label.hidden = true
        continue
      }
      label.hidden = false
      label.style.left = x + 'px'
      label.style.top = y + 'px'
      label.classList.toggle('is-selected', id === actualSelection)
      seen.push(rect)
    }
  }

  function projection() {
    const aspect = width / Math.max(1, height)
    perspective.aspect = aspect
    perspective.updateProjectionMatrix()
    const extent = Math.max(11.85, 18.5 / aspect)
    orthographic.left = -extent * aspect
    orthographic.right = extent * aspect
    orthographic.bottom = -extent
    orthographic.top = extent
    orthographic.updateProjectionMatrix()
  }

  function cameraPosition(nextView: CameraView) {
    cameraView = nextView
    camera = nextView === 'perspective' ? perspective : orthographic
    controls.object = camera
    camera.zoom = 1
    const position = nextView === 'top' ? new Vector3(0.001, 36, .006) :
      nextView === 'front' ? new Vector3(0, 3.6, 34) : DEFAULT_POSITION
    camera.position.copy(position)
    controls.target.copy(DEFAULT_TARGET)
    camera.updateProjectionMatrix()
    controls.update()
    renderNeeded = true
  }

  function resize() {
    width = Math.max(1, element.clientWidth)
    height = Math.max(1, element.clientHeight)
    projection()
    renderer.setSize(width, height, false)
    renderNeeded = true
  }

  function resolve(id: string | undefined): string | undefined {
    if (id && objects.get(id)?.kind === "wafer") {
      const location = currentFrame?.states.get(id)?.location
      if (!location) return undefined
      id = location.position ? location.owner + "/" + location.position : location.owner
      if (!anchors.get(id)?.model.visible) return undefined
    }
    const visited = new Set<string>()
    while (id && !visited.has(id)) {
      if (anchors.has(id)) return id
      visited.add(id)
      id = resolveSchematicId(objects.get(id), objects)
    }
    return undefined
  }

  function selectedAnchor() {
    return actualSelection ? anchors.get(actualSelection) : undefined
  }

  function repaintSelection() {
    const anchor = selectedAnchor()
    selectedBox.visible = Boolean(anchor && anchor.model.visible && layers[anchor.layer].visible)
    waferIndicator.visible = false
    if (anchor) {
      selectedBox.box.setFromObject(anchor.model).expandByScalar(.035)
      if (selectionId && objects.get(selectionId)?.kind === "wafer" && selectedBox.visible) {
        const loc = currentFrame?.states.get(selectionId)?.location
        if (loc) {
          waferIndicator.visible = true
          selectedBox.box.getCenter(waferIndicator.position)
          waferIndicator.position.y = loc.kind === "CarrierSlot" ?
            selectedBox.box.min.y + loc.slot * .018 : selectedBox.box.max.y + .02
          waferIndicator.rotation.copy(anchor.model.rotation)
        }
      }
    }
    renderNeeded = true
  }

  function moveFocus(strength: number, zoom?: number) {
    const anchor = selectedAnchor()
    if (!anchor) return
    const center = new Box3().setFromObject(anchor.model).getCenter(new Vector3())
    const target = DEFAULT_TARGET.clone().lerp(center, strength)
    const offset = camera.position.clone().sub(controls.target)
    camera.position.copy(target).add(offset)
    controls.target.copy(target)
    if (zoom !== undefined) {
      camera.zoom = zoom
      camera.updateProjectionMatrix()
    }
    controls.update()
    renderNeeded = true
  }

  const down = (event: PointerEvent) => {
    if (event.button === 0) pointerDown = new Vector2(event.clientX, event.clientY)
  }
  const up = (event: PointerEvent) => {
    const origin = pointerDown
    pointerDown = undefined
    if (!origin || origin.distanceTo(new Vector2(event.clientX, event.clientY)) > 4) return
    const rect = renderer.domElement.getBoundingClientRect()
    const mouse = new Vector2((event.clientX - rect.left) / rect.width * 2 - 1, -(event.clientY - rect.top) / rect.height * 2 + 1)
    raycaster.setFromCamera(mouse, camera)
    const pickable = [...anchors.values()].filter(anchor => anchor.model.visible && layers[anchor.layer].visible).map(anchor => anchor.model)
    const match = raycaster.intersectObjects(pickable, true).find(hit => {
      // Control zones are overlays on the same physical line, so the actual rail remains the pick target.
      let part: Object3D | null = hit.object
      while (part && !part.userData.objectId) part = part.parent
      return part && objects.get(part.userData.objectId)?.kind !== 'zone'
    })
    let hit: Object3D | null | undefined = match?.object
    while (hit && !hit.userData.objectId) hit = hit.parent
    if (hit) emitSelection(hit.userData.objectId)
  }

  renderer.domElement.addEventListener('pointerdown', down)
  renderer.domElement.addEventListener('pointerup', up)
  const observer = new ResizeObserver(resize)
  observer.observe(element)
  cameraPosition('isometric')
  resize()

  function draw() {
    controls.update()
    if (renderNeeded) {
      renderNeeded = false
      renderer.render(scene, camera)
      renderer.domElement.dataset.drawCalls = String(renderer.info.render.calls)
      renderer.domElement.dataset.triangles = String(renderer.info.render.triangles)
      updateLabels()
    }
    frame = window.requestAnimationFrame(draw)
  }
  draw()

  return {
    showFrame(frame) {
      currentFrame = frame
      for (const vehicle of vehicles) {
        const model = anchors.get(vehicle.id)?.model
        if (!model) continue
        const key = frame.states.get(vehicle.id)
        const curve = curves.get(key?.segment ?? '')
        const node = points.get(key?.node ?? '')
        model.visible = !!(key && (curve || node))
        if (!key || !model.visible) continue
        const fraction = segmentProgress(key, key.health === "Faulted" ? key.at : frame.time)
        const direction = curve ? curve.getTangentAt(fraction) : tangentAt(key.node!, new Vector3(0, 0, 1))
        model.position.copy(curve ? curve.getPointAt(fraction) : node!)
        if (!curve) {
          const parked = vehicles.filter(v => frame.states.get(v.id)?.node === key.node)
          model.position.addScaledVector(direction, (parked.indexOf(vehicle) - (parked.length - 1) / 2) * 1.21)
        }
        model.position.y = LEVEL - .72
        model.rotation.y = Math.atan2(direction.x, direction.z)
      }
      for (const [id, anchor] of anchors) {
        const status = frame.states.get(id)?.status
        for(const lamp of indicators.get(id)??[]) lamp.material=kit.lamp(status)
        if(anchor.object.kind==='track'){
          anchor.model.traverse(child=>{
            if(child instanceof Mesh && (child.material===kit.railCap || child.material===occupiedRail))
              child.material=frame.occupied.has(id)?occupiedRail:kit.railCap
          })
        }
        if (anchor.object.kind === 'carrier') {
          const loc = frame.states.get(id)?.location
          const owner = loc && anchors.get(loc.owner)
          anchor.model.visible = !!owner?.model.visible
          if (loc && owner) {
            const offset = loc.kind === 'Oht' ? new Vector3(0, -.92, 0) : loc.kind === 'LoadPort'
              ? new Vector3(0, 1.14, .015) : new Vector3(0, storageShelf(loc.slot) + .05, .71)
            anchor.model.position.copy(owner.model.localToWorld(offset))
            anchor.model.rotation.y = owner.model.rotation.y
          }
        }
        const label = labels.get(id)
        if (label) {
          const active = frame.processing.has(id) || frame.occupied.has(id)
          label.classList.toggle('replay-active', active)
          label.classList.toggle('is-faulted', !!status && ['Fault','Faulted','Down','RecoveryRequired'].includes(status))
          label.dataset.state = status??""
          label.title = [anchor.object.name, frame.states.get(id)?.status, active && 'Active'].filter(Boolean).join(' · ')
        }
      }
      actualSelection = resolve(selectionId)
      renderer.domElement.dataset.focusAnchor = actualSelection ?? ""
      repaintSelection()
    },
    select(id, reposition) {
      selectionId = id
      actualSelection = resolve(id)
      renderer.domElement.dataset.focusAnchor = actualSelection ?? ""
      repaintSelection()
      if (reposition && anchorCanFocus(selectedAnchor())) moveFocus(.53)
    },
    setLayer(layer, visible) {
      layers[layer].visible = visible
      repaintSelection()
    },
    setCamera: cameraPosition,
    setNavigation(mode) {
      controls.mouseButtons.LEFT = mode === 'pan' ? MOUSE.PAN : MOUSE.ROTATE
      renderer.domElement.style.cursor = mode === 'pan' ? 'grab' : ''
    },
    reset() { cameraPosition(cameraView) },
    focus() { moveFocus(1, 1.6) },
    dispose() {
      window.cancelAnimationFrame(frame)
      observer.disconnect()
      controls.dispose()
      renderer.domElement.removeEventListener('pointerdown', down)
      renderer.domElement.removeEventListener('pointerup', up)
      const materials = new Set<Material>(), geometries = new Set<Mesh['geometry']>()
      scene.traverse(child => {
        const element = child as Mesh
        if (element.geometry) geometries.add(element.geometry)
        if (element.material) {
          (Array.isArray(element.material) ? element.material : [element.material]).forEach(material => materials.add(material))
        }
      })
      geometries.forEach(geometry => geometry.dispose())
      kit.disposeLamps()
      occupiedRail.dispose()
      materials.forEach(material => {
        if (material instanceof MeshStandardMaterial) material.map?.dispose()
        material.dispose()
      })
      sun.shadow.map?.dispose()
      renderer.dispose()
      renderer.forceContextLoss()
      renderer.domElement.remove()
    },
  }
}

function anchorCanFocus(anchor: FabAnchor | undefined): boolean {
  return Boolean(anchor && anchor.object.kind !== 'zone')
}
