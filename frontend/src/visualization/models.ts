import {
  BoxGeometry, CanvasTexture, CylinderGeometry, Group, InstancedMesh, Mesh, MeshStandardMaterial, Object3D,
  RepeatWrapping, SRGBColorSpace, type BufferGeometry,
} from 'three'
import { RoundedBoxGeometry } from 'three/examples/jsm/geometries/RoundedBoxGeometry.js'

export interface BoxPose {
  x: number
  y: number
  z: number
  width: number
  height: number
  depth: number
  angle: number
}

export class ModelKit {
  private readonly geometry = new Map<string, BufferGeometry>()
  readonly porcelain = this.paint('#eef3f6', .39, .15)
  readonly white = this.paint('#fbfcfd', .47, .06)
  readonly cool = this.paint('#d3dee8', .43, .22)
  readonly edge = this.paint('#9caebf', .39, .48)
  readonly steel = this.paint('#7291a9', .34, .5)
  readonly dark = this.paint('#374b5c', .54, .28)
  readonly glass = this.paint('#365b77', .32, .35)
  readonly glassTint = this.paint('#d5e5ee', .18, .04)
  readonly rail = this.paint('#aab8c7', .4, .48)
  readonly railCap = this.paint('#e7edf2', .38, .27)
  readonly yellow = this.paint('#d8af53', .56, .03)
  readonly marking = this.paint('#91a9ba', .72, .04)
  private readonly statusLights = new Map<string, MeshStandardMaterial>()
  private readonly tokens = getComputedStyle(document.documentElement)

  paint(color: string, roughness = .6, metalness = .05) {
    return new MeshStandardMaterial({ color, roughness, metalness })
  }

  box(parent: Group, w: number, h: number, d: number, mat: MeshStandardMaterial,
      x = 0, y = 0, z = 0, radius = 0) {
    const key = [w, h, d, radius].join('/')
    let geometry = this.geometry.get(key)
    if (!geometry) {
      geometry = radius ? new RoundedBoxGeometry(w, h, d, 2, radius) : new BoxGeometry(w, h, d)
      this.geometry.set(key, geometry)
    }
    const mesh = new Mesh(geometry, mat)
    mesh.position.set(x, y, z)
    mesh.castShadow = h > .28
    mesh.receiveShadow = true
    parent.add(mesh)
    return mesh
  }

  batchBoxes(parent: Group, poses: readonly BoxPose[], material: MeshStandardMaterial) {
    if (!poses.length) return
    const key = 'unitCube'
    let geometry = this.geometry.get(key)
    if (!geometry) {
      geometry = new BoxGeometry()
      this.geometry.set(key, geometry)
    }
    const mesh = new InstancedMesh(geometry, material, poses.length)
    const transform = new Object3D()
    poses.forEach((pose, index) => {
      transform.position.set(pose.x, pose.y, pose.z)
      transform.scale.set(pose.width, pose.height, pose.depth)
      transform.rotation.y = pose.angle
      transform.updateMatrix()
      mesh.setMatrixAt(index, transform.matrix)
    })
    mesh.computeBoundingBox()
    mesh.receiveShadow = true
    parent.add(mesh)
  }

  cylinder(parent: Group, radius: number, h: number, mat: MeshStandardMaterial, x = 0, y = 0, z = 0) {
    const key = 'cylinder/' + radius + '/' + h
    let geometry = this.geometry.get(key)
    if (!geometry) {
      geometry = new CylinderGeometry(radius, radius, h, 24)
      this.geometry.set(key, geometry)
    }
    const mesh = new Mesh(geometry, mat)
    mesh.position.set(x, y, z)
    mesh.castShadow = h > .28
    mesh.receiveShadow = true
    parent.add(mesh)
    return mesh
  }

  lamp(status?: string) {
    const code = status?.toLowerCase() ?? ''
    const token = /fault|down|fail/.test(code) ? '--color-critical' :
      /wait|hold|setup|recovery/.test(code) ? '--color-warning' :
        /run|mov|process|transit/.test(code) ? '--color-primary' :
          /idle|avail|ready|complete|healthy/.test(code) ? '--color-success' : '--color-neutral'
    const color = this.tokens.getPropertyValue(token).trim() || '#8fa5b5'
    let material = this.statusLights.get(color)
    if (!material) {
      material = new MeshStandardMaterial({ color, emissive: color, emissiveIntensity: .38, roughness: .38 })
      material.userData.statusLamp = true
      this.statusLights.set(color, material)
    }
    return material
  }

  disposeLamps() {
    for (const material of this.statusLights.values()) material.dispose()
  }

  floorTexture() {
    const canvas = document.createElement('canvas')
    canvas.width = 256
    canvas.height = 256
    const context = canvas.getContext('2d')!
    const tileColors = ['#e2e8ec', '#e0e7eb', '#e5ebee', '#e3e9ed']
    for (let row = 0; row < 4; row++) {
      for (let col = 0; col < 4; col++) {
        context.fillStyle = '#c8d2da'
        context.fillRect(col * 64, row * 64, 64, 64)
        context.fillStyle = tileColors[(col + 3 * row) % tileColors.length]
        context.fillRect(col * 64, row * 64, 63.2, 63.2)
      }
    }
    const texture = new CanvasTexture(canvas)
    texture.wrapS = RepeatWrapping
    texture.wrapT = RepeatWrapping
    texture.repeat.set(7, 5)
    texture.colorSpace = SRGBColorSpace
    texture.anisotropy = 8
    return texture
  }
}

export function cleanroom(kit: ModelKit): Group {
  const room = new Group()
  const tile = kit.paint('#f5f8fa', .76, .06)
  tile.map = kit.floorTexture()
  const floor = kit.box(room, 32, .22, 23, tile, 0, -.115, -.7)
  floor.castShadow = false

  const guard = kit.paint('#d5e4ea', .24, .08)
  guard.transparent = true
  guard.opacity = .53
  guard.depthWrite = false
  const post = kit.paint('#9fb1be', .4, .48)
  const wallHeight = 5.05
  const farZ = -11.82
  const leftX = -15.58
  const wallWidth = 31.1
  const wallLength = 21.2
  for (const y of [.23, 2.62, wallHeight]) {
    kit.box(room, wallWidth, y === .23 ? .46 : .13, .24, y === .23 ? kit.cool : post, 0, y, farZ)
    kit.box(room, .24, y === .23 ? .46 : .13, wallLength, y === .23 ? kit.cool : post, leftX, y, -1.2)
  }

  const farBays = 12
  for (let bay = 0; bay < farBays; bay++) {
    const x = -wallWidth / 2 + (bay + .5) * wallWidth / farBays
    const pane = kit.box(room, wallWidth / farBays - .08, 4.52, .045, guard, x, 2.76, farZ)
    pane.castShadow = false
    kit.box(room, .105, wallHeight, .21, post, x - wallWidth / farBays / 2, wallHeight / 2, farZ)
    if (bay % 3 === 1) {
      kit.box(room, wallWidth / farBays * .7, .048, .2, kit.white, x, 4.62, farZ + .1)
    }
  }
  for (let bay = 0; bay < 8; bay++) {
    const z = -wallLength / 2 - 1.2 + (bay + .5) * wallLength / 8
    const pane = kit.box(room, .045, 4.52, wallLength / 8 - .08, guard, leftX, 2.76, z)
    pane.castShadow = false
    kit.box(room, .21, wallHeight, .105, post, leftX, wallHeight / 2, z - wallLength / 16)
  }

  kit.box(room, .075, .017, 18.7, kit.marking, 13.85, .016, -.6)
  kit.box(room, 25, .017, .075, kit.marking, .3, .016, 9.25)
  kit.box(room, .052, .016, 18.7, kit.yellow, 13.54, .017, -.6)
  kit.box(room, 25, .016, .052, kit.yellow, .3, .017, 8.96)
  kit.box(room, 23, .016, .035, kit.marking, .8, .017, -.06)
  return room
}

export function equipmentModel(kit: ModelKit, group: string | undefined, status?: string): Group {
  const model = new Group()
  const family = group?.toUpperCase() ?? ''
  const colors: Record<string, string> = {
    CLEAN: '#92bdbf', FURNACE: '#a6a9ca', LITHO: '#7c9ec3', ETCH: '#8bb2b8',
    PVD: '#b1a3c0', CMP: '#a3b49e', METROLOGY: '#9cacc2',
  }
  const accent = kit.paint(colors[family] ?? '#9facb9', .45, .2)
  const tall = family === 'LITHO' || family === 'FURNACE' || family === 'METROLOGY'
  const h = family === 'LITHO' ? 2.4 : tall ? 2.15 : 1.84
  const w = family === 'LITHO' || family === 'ETCH' ? 3.15 : 2.76
  const d = family === 'FURNACE' ? 2.16 : 2.34
  const face = d / 2
  kit.box(model, w + .15, .13, d + .12, kit.dark, 0, .09, 0, .025)
  kit.box(model, w, h, d, kit.porcelain, 0, h / 2 + .14, 0, .07)
  kit.box(model, w - .12, .08, d - .12, kit.white, 0, h + .17, 0, .015)
  kit.box(model, w - .1, .075, .038, accent, 0, h - .03, face + .011, .008)
  kit.box(model, w - .15, .09, .045, kit.edge, 0, .23, face + .015)
  kit.box(model, .035, .061, d - .18, accent, w / 2 + .01, h - .03, 0, .006)

  const panelCount = family === 'FURNACE' ? 3 : 2
  for (let panel = 0; panel < panelCount; panel++) {
    const x = (panel + .5) * (w - .15) / panelCount - (w - .15) / 2
    kit.box(model, w / panelCount - .12, h - .5, .043, panel ? kit.porcelain : kit.white, x, h / 2 + .13, face + .026, .015)
    kit.box(model, .05, .21, .09, kit.steel, x + w / panelCount * .32, .83, face + .083, .017)
  }
  for (let vent = 0; vent < 5; vent++) {
    kit.box(model, .35, .016, .035, kit.edge, w / 2 - .4, .36 + vent * .043, face + .052)
    kit.box(model, .016, .017, .56, kit.edge, w / 2 + .021, .38 + vent * .043, -.45)
  }
  kit.box(model, .39, .39, .12, kit.dark, w / 2 - .39, 1.41, face + .077, .033)
  kit.box(model, .31, .25, .029, kit.glassTint, w / 2 - .39, 1.435, face + .152, .016)
  kit.box(model, .11, .041, .025, kit.lamp(status), w / 2 - .39, 1.29, face + .146, .01)

  if (family === 'FURNACE') {
    for (const x of [-.82, -.1]) {
      kit.box(model, .46, .88, .06, kit.dark, x, 1.23, face + .063, .06)
      kit.box(model, .32, .74, .052, kit.glassTint, x, 1.23, face + .092, .03)
      kit.cylinder(model, .26, .18, kit.edge, x, h + .26, -.45)
    }
  } else {
    const apertureWidth = family === 'LITHO' ? 1.35 : 1.05
    const apertureHeight = family === 'LITHO' ? .61 : .46
    kit.box(model, apertureWidth, apertureHeight, .12, kit.dark, -.54, 1.29, face + .087, .04)
    kit.box(model, apertureWidth - .16, apertureHeight - .12, .049, kit.glass, -.54, 1.29, face + .155, .025)
    kit.box(model, apertureWidth - .24, .036, .014, accent, -.54, 1.29 - apertureHeight / 2 + .11, face + .185, .005)
  }
  switch (family) {
    case 'LITHO':
      kit.box(model, .74, h - .32, 1.74, kit.white, w / 2 + .34, (h - .32) / 2 + .14, -.17, .065)
      kit.box(model, .025, .59, 1.17, accent, w / 2 + .721, .98, -.17, .013)
      break
    case 'ETCH':
    case 'PVD':
      for (const x of [-.87, .83]) {
        kit.cylinder(model, .56, .25, kit.cool, x, h + .26, -.49)
        kit.cylinder(model, .48, .055, kit.white, x, h + .405, -.49)
      }
      break
    case 'CMP':
      kit.cylinder(model, .62, .16, kit.edge, -.3, h + .26, -.3)
      kit.cylinder(model, .57, .068, kit.white, -.3, h + .37, -.3)
      break
    case 'METROLOGY':
      kit.box(model, 1.32, .26, 1.3, kit.cool, -.4, h + .31, -.21, .05)
      kit.box(model, .67, .52, .09, kit.glassTint, -.5, .73, face + .089, .024)
      break
    default:
      kit.box(model, w * .46, .11, d * .69, kit.cool, -.27, h + .245, -.04, .022)
  }

  kit.cylinder(model, .058, .4, kit.dark, w / 2 - .33, h + .34, -.58)
  kit.cylinder(model, .075, .16, kit.lamp(status), w / 2 - .33, h + .57, -.58)
  kit.cylinder(model, .078, .046, kit.white, w / 2 - .33, h + .66, -.58)
  const outline = new Group()
  for (const x of [-1, 1]) for (const z of [-1, 1]) {
    kit.box(outline, .45, .015, .035, kit.yellow, x * (w / 2 + .39) - x * .22, .021, z * (d / 2 + .32))
    kit.box(outline, .035, .015, .43, kit.yellow, x * (w / 2 + .39), .021, z * (d / 2 + .32) - z * .21)
  }
  model.add(outline)
  return model
}

export function loadPortModel(kit: ModelKit, status?: string): Group {
  const port = new Group()
  kit.box(port, .91, .12, .83, kit.dark, 0, .11, -.06, .018)
  kit.box(port, .81, .9, .69, kit.porcelain, 0, .55, -.045, .042)
  kit.box(port, .61, .5, .055, kit.cool, 0, .6, .328, .015)
  kit.box(port, .91, .12, .83, kit.steel, 0, 1.035, 0, .021)
  kit.box(port, .64, .032, .62, kit.dark, 0, 1.11, .02, .019)
  kit.box(port, .17, .046, .028, kit.lamp(status), .29, .878, .329, .006)
  return port
}

export function storageModel(kit: ModelKit, slots: number): Group {
  const storage = new Group()
  const height = Math.max(1.24, .7 + .54 * slots)
  kit.box(storage, slots > 1 ? 1.92 : 1.64, .15, 1.42, kit.dark, 0, .1, 0, .045)
  kit.box(storage, 1.69, height, 1.13, kit.cool, 0, .17 + height / 2, -.09, .05)
  for (const x of [-.84, .84]) {
    kit.box(storage, .13, height + .1, 1.4, kit.white, x, .2 + height / 2, 0, .02)
    kit.box(storage, .035, height - .08, .026, kit.steel, x * .92, .2 + height / 2, .706)
  }
  for (let slot = 0; slot < slots; slot++) {
    const y = storageShelf(slot + 1)
    kit.box(storage, 1.55, .485, .046, kit.glass, 0, y + .21, .52, .014)
    kit.box(storage, 1.52, .065, 1.35, kit.edge, 0, y, .072, .012)
    kit.box(storage, .04, .15, .054, kit.steel, .738, y + .17, .67, .008)
  }
  kit.box(storage, 1.88, .125, 1.42, kit.white, 0, height + .28, 0, .027)
  return storage
}

export function storageShelf(slot: number) {
  return .38 + .54 * (slot - 1)
}

export function carrierModel(kit: ModelKit): Group {
  const foup = new Group()
  kit.box(foup, .64, .38, .54, kit.cool, 0, .205, 0, .053)
  kit.box(foup, .52, .285, .085, kit.glass, 0, .2, .29, .043)
  kit.box(foup, .435, .211, .027, kit.steel, 0, .207, .344, .021)
  kit.box(foup, .24, .06, .2, kit.dark, 0, .43, 0, .017)
  for (const x of [-.24, .24]) kit.box(foup, .036, .22, .054, kit.white, x, .2, .333, .009)
  return foup
}

export function ohtModel(kit: ModelKit, status?: string): Group {
  const vehicle = new Group()
  kit.box(vehicle, .8, .19, 1.0, kit.steel, 0, .63, 0, .044)
  kit.box(vehicle, .68, .28, .75, kit.dark, 0, .48, 0, .043)
  kit.box(vehicle, 1.09, .61, 1.26, kit.white, 0, .045, 0, .11)
  kit.box(vehicle, 1.023, .12, 1.17, kit.dark, 0, -.29, 0, .047)
  kit.box(vehicle, .68, .18, .07, kit.glass, 0, .083, .646, .034)
  kit.box(vehicle, .55, .05, .027, kit.lamp(status), 0, .097, .698, .016)
  for (const x of [-.56, .56]) {
    kit.box(vehicle, .027, .34, .77, kit.cool, x, .008, .03, .026)
    kit.box(vehicle, .045, .055, .36, kit.lamp(status), x, -.065, .1, .012)
  }
  for (const x of [-.34, .34]) {
    kit.box(vehicle, .12, .24, .64, kit.edge, x, -.42, 0, .026)
  }
  return vehicle
}
