export type ObjectKind =
  | "equipment" | "loadPort" | "chamber" | "robot"
  | "oht" | "track" | "zone" | "stocker" | "buffer"
  | "carrier" | "lot" | "wafer" | "transport" | "route" | "product"

export type PropertyValue = string | number | boolean | null

export interface StudioLocation {
  kind: string
  owner: string
  slot: number
  position?: string
}

export interface StudioObject {
  id: string
  domainId: string
  name: string
  kind: ObjectKind
  group?: string
  parentId?: string
  nodeId?: string
  segmentId?: string
  status?: string
  location?: StudioLocation
  source: string
  fields: Record<string, PropertyValue>
}

export interface StudioNode {
  id: string
  capacity: number
  zone?: string
}

export interface StudioTrack {
  id: string
  from: string
  to: string
  zone?: string
  durationMicroseconds: number
  capacity: number
}

export interface StudioZone {
  id: string
  capacity: number
}

export interface StudioEndpoint {
  kind: string
  owner: string
  slot: number
  nodeId: string
  equipmentId?: string
}

export interface StudioTopology {
  nodes: StudioNode[]
  segments: StudioTrack[]
  zones: StudioZone[]
  endpoints: StudioEndpoint[]
}

export interface StudioEvent {
  id: string
  sequence: number
  factIndex: number
  timeMicroseconds: number
  type: string
  module: string
  objectIds: string[]
  source: string
  detail?: string
}

export interface StudioInterval {
  id: string
  category: "lot" | "processing" | "transport" | "track"
  label: string
  startMicroseconds: number
  endMicroseconds: number
  objectIds: string[]
  source: string
  startSequence?: number
  endSequence?: number
}

export interface StudioVisit {
  id: string
  lotId: string
  operationId: string
  index: number
  equipmentId?: string
  portId?: string
  status: string
  routeRevision: number
  startMicroseconds?: number
  endMicroseconds?: number
  orderIds: string[]
  waferCount: number
}

export interface StudioDispatchCandidate {
  equipmentId?: string
  lotId: string
  visitId: string
  group: string
  portId?: string
  rejection?: string
}

export interface StudioDispatch {
  id: string
  timeMicroseconds: number
  policyVersion: string
  tieBreak: string
  selected: StudioDispatchCandidate
  candidates: StudioDispatchCandidate[]
}

export interface StudioTransport {
  id: string
  status: string
  carrierId: string
  vehicleId?: string
  executionId?: string
  priority: number
  source: StudioLocation
  destination: StudioLocation
  requestedAt: number
  finishedAt?: number
  trackIds: string[]
}

export interface StudioMetric {
  id: string
  label: string
  value: number | null
  unit: string
  source: string
  fromMicroseconds: number
  toMicroseconds: number
}

export interface StudioDataset {
  schemaVersion: 1
  scenario: {
    id: string
    name: string
    runId: string
    phase: "Archived"
    status: string
    timeMicroseconds: number
    lastLotCompletionMicroseconds: number
    commitSequence: number
    totalFacts: number
    curatedFacts: number
    source: string
    sha256: string
    stateHash: string
    checkpointHash: string
  }
  objects: StudioObject[]
  events: StudioEvent[]
  topology: StudioTopology
  timeline: StudioInterval[]
  visits: StudioVisit[]
  dispatch: StudioDispatch[]
  transports: StudioTransport[]
  metrics: StudioMetric[]
  verification: {
    passed: boolean
    checkedFactBatches: number
    observedProcessingCompletions: number
    observedSettlements: number
    violationCount: number
    source: string
  }
}
