import type { StudioDataset, StudioObject } from '../adapters/contracts'

export type PlanPoint = Readonly<{ x: number; z: number }>
export type SceneLayer = 'structure' | 'equipment' | 'loadPorts' | 'tracks' | 'vehicles' | 'carriers' | 'zones'
export type CameraView = 'isometric' | 'perspective' | 'top' | 'front'

/** Display coordinates for the audited Gate 3B loop; the configuration contains no surveyed coordinates. */
const reference: Readonly<Record<string, PlanPoint>> = {
  'stock-node': { x: -10.3, z: 7.2 },
  'buffer-node': { x: -11.8, z: 0.8 },
  'clean-01-node': { x: -10.8, z: -7.5 },
  'fur-01-node': { x: -5.9, z: -8.1 },
  'litho-01-node': { x: 0.1, z: -8.1 },
  'litho-02-node': { x: 6.3, z: -8.1 },
  'etch-01-node': { x: 11.5, z: -5.3 },
  'etch-02-node': { x: 10.0, z: 2.0 },
  'pvd-01-node': { x: 4.5, z: 3.4 },
  'cmp-01-node': { x: -0.9, z: 3.4 },
  'metro-01-node': { x: -5.9, z: 3.6 },
}

export interface ToolPlacement {
  readonly dock: PlanPoint
  readonly center: PlanPoint
  readonly heading: number
}

export function sceneNodes(topology: StudioDataset['topology']): Map<string, PlanPoint> {
  const knownLoop = topology.nodes.every(node => node.id in reference)
  const order:string[]=[]
  let next=topology.endpoints.find(p=>p.kind==="StockerSlot")?.nodeId??topology.nodes[0]?.id
  while(next && !order.includes(next)){
    order.push(next)
    next=topology.segments.find(s=>s.from===next)?.to??""
  }
  const ring=order.length===topology.nodes.length&&topology.segments.length===order.length
  return new Map(topology.nodes.map((node, index) => {
    const angle = ((ring?order.indexOf(node.id):index) / topology.nodes.length) * Math.PI * 2 + Math.PI / 2
    return [node.id, knownLoop ? reference[node.id] : { x: Math.cos(angle) * 8.3, z: Math.sin(angle) * 6.6 }]
  }))
}

export function equipmentPlacement(object: StudioObject, dock: PlanPoint): ToolPlacement {
  const northRow = dock.z <= -6
  const forward = northRow ? { x: 0, z: 1 } :
    dock.x >= 9 && dock.z < 0 ? { x: 1, z: 0 } :
      dock.x <= -9 && object.nodeId ? { x: -1, z: 0 } : { x: 0, z: 1 }
  return {
    dock,
    center: { x: dock.x - forward.x * 1.95, z: dock.z - forward.z * 1.95 },
    heading: Math.atan2(forward.x, forward.z),
  }
}

export function resolveSchematicId(object: StudioObject | undefined, objects: ReadonlyMap<string, StudioObject>): string | undefined {
  if (!object) return undefined
  if (object.kind === 'wafer') {
    return object.location?.kind === 'CarrierSlot' ? object.location.owner : object.parentId
  }
  if (object.kind === 'lot') {
    const carrier = object.fields['Carrier'] ?? object.fields['Carrier ID']
    if (typeof carrier === 'string' && objects.has(carrier)) return carrier
  }
  return object.parentId
}
