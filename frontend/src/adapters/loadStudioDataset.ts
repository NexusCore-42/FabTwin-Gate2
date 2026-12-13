import type { StudioDataset, CommitIndex } from "./contracts"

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
    validTime(run.timeMicroseconds) && ((run.lastLotCompletionMicroseconds === null && run.status !== "completed") ||
      (validTime(run.lastLotCompletionMicroseconds) && run.lastLotCompletionMicroseconds <= run.timeMicroseconds)) &&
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
  requireData(hasRecord(data.replay), "missing replay tracks")
  const kinds = new Map(data.objects.map(o => [o.id, o.kind]))
  for (const obj of data.objects) {
    if (["wafer", "oht", "carrier"].includes(obj.kind)) {
      requireData(data.replay[obj.id]?.[0]?.at === 0, "missing initial replay track " + obj.id)
    }
  }
  for (const [id, keys] of Object.entries(data.replay)) {
    requireData(objectIds.has(id) && Array.isArray(keys) && keys.length > 0, "unknown replay track")
    let lastTime = -1, lastSequence = 0
    for (const [ordinal, key] of keys.entries()) {
      requireData(hasRecord(key) && validTime(key.at) && key.at >= lastTime && key.at <= run.timeMicroseconds &&
        validTime(key.sequence) && key.sequence > lastSequence && key.sequence <= run.commitSequence &&
        typeof key.status === "string", "unordered or invalid replay observation")
      lastTime = key.at
      lastSequence = key.sequence
      if (kinds.get(id) === "oht") {
        requireData(Boolean(key.node) !== Boolean(key.segment) &&
          (key.node ? nodeIds.has(key.node) : segmentIds.has(key.segment!)), "unknown vehicle location")
      }
      if (kinds.get(id) === "wafer" || kinds.get(id) === "carrier") {
        const loc = key.location
        requireData(loc && loc.kind === key.status && validTime(loc.slot) && objectIds.has(loc.owner), "invalid location owner")
        if (kinds.get(id) === "wafer") {
          requireData(validTime(key.version) && (!ordinal || key.version === keys[ordinal - 1].version! + 1), "wafer version gap")
          requireData(loc.kind === "CarrierSlot" ? kinds.get(loc.owner) === "carrier" : kinds.get(loc.owner) === "equipment",
            "invalid wafer holder")
          if (loc.kind === "ChamberSlot" || loc.kind === "RobotEndEffector") {
            requireData(kinds.get(loc.owner + "/" + loc.position) === (loc.kind === "ChamberSlot" ? "chamber" : "robot"), "invalid tool position")
          }
        }
      }
    }
  }
  return data
}

async function sha256(bytes: Uint8Array<ArrayBuffer>) {
  const digest = await crypto.subtle.digest("SHA-256", bytes)
  return Array.from(new Uint8Array(digest), value => value.toString(16).padStart(2, "0")).join("")
}

export async function verifyCommitIndex(data: StudioDataset, bytes: Uint8Array<ArrayBuffer>): Promise<CommitIndex> {
  // Vite preview sends Content-Encoding, while static hosting can serve the raw gzip.
  if (bytes[0] === 0x1f && bytes[1] === 0x8b) {
    const stream = new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"))
    bytes = new Uint8Array(await new Response(stream).arrayBuffer())
  }
  requireData(await sha256(bytes) === data.indexHash, "commit index digest mismatch")
  const index = JSON.parse(new TextDecoder().decode(bytes)) as CommitIndex
  requireData(index.runId === data.scenario.runId && index.commits.length === data.scenario.commitSequence &&
    index.replayHash === await sha256(new TextEncoder().encode(JSON.stringify(data.replay))), "projection and journal disagree")
  let count = 0, time = 0
  for (const commit of index.commits) {
    requireData(validTime(commit.at) && commit.at >= time && commit.at <= data.scenario.timeMicroseconds, "invalid commit time")
    count += commit.facts.length
    time = commit.at
  }
  requireData(count === data.scenario.totalFacts, "missing committed facts")
  for (const track of Object.values(data.replay)) {
    for (const key of track) {
      const commit = index.commits[key.sequence - 1]
      requireData(commit?.at === key.at && commit.facts[key.factIndex], "unresolved replay evidence")
    }
  }
  return index
}

export async function loadStudioDataset(signal?: AbortSignal): Promise<StudioDataset> {
  const base = import.meta.env?.BASE_URL ?? "/"
  const response = await fetch(`${base}${datasetFile}`, { signal })
  if (!response.ok) throw new Error(`The Gate 3B archive could not be opened (HTTP ${response.status}).`)
  const data = validateStudioDataset(await response.json())
  const index = await fetch(base + "studio/commit-index.gz", { signal })
  if (!index.ok) throw new Error("The commit index is unavailable.")
  data.index = await verifyCommitIndex(data, new Uint8Array(await index.arrayBuffer()))
  return data
}
