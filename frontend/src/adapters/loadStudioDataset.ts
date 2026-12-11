import type { StudioDataset } from "./contracts"

const datasetFile = "studio/gate3b-integrated.json"

function requireData(condition: unknown, detail: string): asserts condition {
  if (!condition) throw new TypeError(`Invalid Studio archive: ${detail}`)
}

function hasRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === "object" && !Array.isArray(value)
}

function validTime(value: unknown): value is number {
  return Number.isSafeInteger(value) && Number(value) >= 0
}

function indexIds(values: { id: string }[], name: string): Set<string> {
  const ids = new Set<string>()
  for (const item of values) {
    requireData(hasRecord(item) && typeof item.id === "string" && item.id.length > 0 &&
      !ids.has(item.id), `invalid or repeated ${name} ID`)
    ids.add(item.id)
  }
  return ids
}

export function validateStudioDataset(input: unknown): StudioDataset {
  requireData(hasRecord(input) && input.schemaVersion === 1 &&
    hasRecord(input.scenario) && hasRecord(input.topology) && hasRecord(input.verification), "unsupported schema")
  const data = input as unknown as StudioDataset
  const run = data.scenario
  requireData(run.phase === "Archived" && typeof run.runId === "string" && typeof run.source === "string" &&
    validTime(run.timeMicroseconds) && validTime(run.lastLotCompletionMicroseconds) &&
    run.lastLotCompletionMicroseconds <= run.timeMicroseconds &&
    validTime(run.commitSequence) && validTime(run.totalFacts) && validTime(run.curatedFacts),
  "missing run provenance")
  requireData([run.sha256, run.stateHash, run.checkpointHash].every(hash => typeof hash === "string" && /^[a-f0-9]{64}$/.test(hash)),
    "invalid run fingerprint")
  for (const collection of [
    data.objects, data.events, data.timeline, data.visits, data.dispatch, data.transports, data.metrics,
    data.topology.nodes, data.topology.segments, data.topology.zones, data.topology.endpoints,
  ]) requireData(Array.isArray(collection), "missing archive collection")

  const objectIds = indexIds(data.objects, "object")
  const nodeIds = indexIds(data.topology.nodes, "topology node")
  const segmentIds = indexIds(data.topology.segments, "track segment")
  const zoneIds = indexIds(data.topology.zones, "control zone")
  for (const object of data.objects) {
    requireData(typeof object.domainId === "string" && typeof object.source === "string" && hasRecord(object.fields),
      "object lacks domain identity or evidence")
    requireData((!object.parentId || objectIds.has(object.parentId)) &&
      (!object.nodeId || nodeIds.has(object.nodeId)) && (!object.segmentId || segmentIds.has(object.segmentId)),
    "object location is missing from the archive")
  }
  for (const segment of data.topology.segments) {
    requireData(nodeIds.has(segment.from) && nodeIds.has(segment.to) &&
      (!segment.zone || zoneIds.has(segment.zone)) && objectIds.has(segment.id),
    "track topology cannot be resolved")
  }
  for (const endpoint of data.topology.endpoints) {
    requireData(hasRecord(endpoint) && nodeIds.has(endpoint.nodeId) &&
      (!endpoint.equipmentId || objectIds.has(endpoint.equipmentId)), "endpoint cannot be resolved")
  }

  requireData(data.events.length === run.curatedFacts && run.curatedFacts <= run.totalFacts,
    "fact counts do not match the archive")
  const eventIds = indexIds(data.events, "event")
  let previousSequence = 0
  let previousIndex = -1
  let previousTime = 0
  for (const event of data.events) {
    requireData(validTime(event.sequence) && event.sequence > 0 && event.sequence <= run.commitSequence &&
      validTime(event.factIndex) && validTime(event.timeMicroseconds) && event.timeMicroseconds <= run.timeMicroseconds &&
      eventIds.has(`fact/${event.sequence}/${event.factIndex}`) && event.id === `fact/${event.sequence}/${event.factIndex}`,
    "event lacks committed fact coordinates")
    requireData(event.timeMicroseconds >= previousTime &&
      (event.sequence > previousSequence || (event.sequence === previousSequence && event.factIndex > previousIndex)),
    "facts are out of committed order")
    requireData(Array.isArray(event.objectIds) && event.objectIds.every(id => objectIds.has(id)), "event object cannot be resolved")
    previousSequence = event.sequence
    previousIndex = event.factIndex
    previousTime = event.timeMicroseconds
  }
  for (const interval of data.timeline) {
    requireData(hasRecord(interval) && validTime(interval.startMicroseconds) && validTime(interval.endMicroseconds) &&
      interval.startMicroseconds <= interval.endMicroseconds && interval.endMicroseconds <= run.timeMicroseconds &&
      Array.isArray(interval.objectIds) && interval.objectIds.every(id => objectIds.has(id)), "timeline interval cannot be resolved")
  }
  return data
}

export async function loadStudioDataset(signal?: AbortSignal): Promise<StudioDataset> {
  const base = import.meta.env?.BASE_URL ?? "/"
  const response = await fetch(`${base}${datasetFile}`, { signal })
  if (!response.ok) throw new Error(`The Gate 3B archive could not be opened (HTTP ${response.status}).`)
  return validateStudioDataset(await response.json())
}
