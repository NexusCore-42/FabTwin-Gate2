import { createHash } from "node:crypto"
import { createReadStream } from "node:fs"
import { mkdir, open, readFile, writeFile } from "node:fs/promises"
import { dirname, resolve } from "node:path"
import { createInterface } from "node:readline"
import { Transform } from "node:stream"
import { pipeline } from "node:stream/promises"
import { fileURLToPath } from "node:url"
import { createInflateRaw, gzipSync } from "node:zlib"

const root = fileURLToPath(new URL("../../", import.meta.url))
const review = process.argv[2] === "--fault-run" ? process.argv[3] : null
const acceptance = Boolean(review) || process.argv.includes("--acceptance")
const run = review ?? (process.env.FABTWIN_ACCEPTANCE_DIR ?? "artifacts/gate3b-r/acceptance/six-lot") + "/run-1"
const evidence = acceptance ? run + "/raw" : "artifacts/gate3b"
const summarySource = `${evidence}/production-summary.json`
const journalSource = acceptance ? run + "/events.jsonl" : `${evidence}/integrated/events.jsonl.zip`
const waferSource = acceptance ? evidence + "/wafer-summary.json" : `${evidence}/integrated/wafer-summary.json`
const invariantsSource = `${evidence}/invariants-report.json`
const scenarioPath = "scenarios/acceptance/gate3b_reentrant_fab.yaml"
const domainId = value => typeof value === "string" ? value : value?.value
const time = value => value?.microseconds
const label = id => id.toUpperCase()
const evidenceAt = sequence => `${journalSource} · commit ${sequence}`
const readJson = async source =>
  JSON.parse((await readFile(resolve(root, source), "utf8")).replace(/^\uFEFF/, ""))

function requireCondition(condition, message) {
  if (!condition) throw new Error(message)
}

const caseEvents = new Set(["RecoveryCaseOpened", "RecoveryCaseChanged", "RecoveryCaseClosed"])
function compactFact(fact) {
  const body = fact.payload ?? {}
  const recovery = caseEvents.has(fact.type)
  const lot = fact.type === "LotProductionHeld" ? body.definition : undefined
  const wafers = body.waferIds ?? body.chamber?.work?.wafers ?? lot?.wafers
  const requestIds = [body.originalId, body.originalRequestId, body.queryId, body.request?.requestId]
    .map(domainId).filter(Boolean)
  const evidence = {
    caseId: recovery ? body.id : body.recoveryCaseId,
    status: recovery ? body.status : domainId(body.decision) ?? domainId(body.state),
    version: recovery ? body.version : undefined,
    equipment: domainId(body.equipmentId ?? body.equipment ?? body.request?.equipment),
    visit: body.visitId ?? body.currentVisitId,
    lot: domainId(body.lotId ?? lot?.id), carrier: domainId(body.carrierId ?? lot?.carrier),
    processJob: body.processJobId, controlJob: body.controlJobId,
    wafers: Array.isArray(wafers) ? wafers.map(domainId).filter(Boolean) : undefined,
    requestIds: requestIds.length ? [...new Set(requestIds)] : undefined,
    actions: recovery && body.allowedAction && body.status === "AwaitingDisposition" ? [body.allowedAction] : undefined,
    operator: body.decision?.operator, decisionReason: body.decision?.reason, evidenceVersion: body.evidenceVersion,
    purpose: body.purpose, attempt: body.monitor?.number, observedState: body.monitor?.lastState,
  }
  return {
    type: fact.type, module: fact.module, subject: fact.subject, correlationId: fact.correlationId,
    causationId: fact.causationId, reason: body.reason ?? (body.chamber?.faults?.length ? body.chamber.faults.join(", ") : undefined),
    evidence: Object.values(evidence).some(Boolean) ? evidence : undefined,
  }
}

// The checked-in archive has a single, ordinary deflate member. A bounded stream
// avoids expanding its 408 MB journal into a second file or a giant in-memory string.
async function openJournal() {
  const archive = resolve(root, journalSource)
  if (acceptance) return createReadStream(archive)
  const handle = await open(archive, "r")
  try {
    const header = Buffer.alloc(30)
    const { bytesRead } = await handle.read(header, 0, header.length, 0)
    requireCondition(bytesRead === header.length && header.readUInt32LE(0) === 0x04034b50 &&
      header.readUInt16LE(6) === 0 && header.readUInt16LE(8) === 8, "Unrecognized Gate 3B archive header.")
    const size = header.readUInt32LE(18)
    const nameLength = header.readUInt16LE(26)
    const extraLength = header.readUInt16LE(28)
    const name = Buffer.alloc(nameLength)
    await handle.read(name, 0, name.length, header.length)
    const start = header.length + nameLength + extraLength
    requireCondition(name.toString("utf8") === "events.jsonl" && size > 0 &&
      start + size <= (await handle.stat()).size, "The archive is missing its expected journal member.")
    return createReadStream(archive, { start, end: start + size - 1 })
  } finally {
    await handle.close()
  }
}

function readJournalState() {
  return {
    topology: null, mes: null, commitments: 0, totalFacts: 0, lastHash: null,
    equipment: new Map(), chambers: new Map(), ports: new Map(), robots: new Map(), vehicles: new Map(),
    orderVersions: new Map(), orderStart: new Map(), orderEnd: new Map(), executions: new Map(),
    openTracks: new Map(), observedTracks: new Map(), traversals: [],
    visitsCompleted: new Map(), events: [], sampled: new Set(), replay: Object.create(null),
    commits: [], observations: Object.create(null), transactions: [], transitions: [], jobs: new Map(),
  }
}

function topologyOf(fleet) {
  return {
    nodes: fleet.nodes.map(node => ({ id: node.id, capacity: node.capacity, zone: node.zone ?? undefined })),
    segments: fleet.segments.map(segment => ({
      id: segment.id, from: segment.from, to: segment.to, zone: segment.zone ?? undefined,
      durationMicroseconds: time(segment.duration), capacity: segment.capacity,
    })),
    zones: fleet.zones.map(zone => ({ id: zone.id, capacity: zone.capacity })),
    endpoints: fleet.endpoints.map(endpoint => ({
      kind: endpoint.location.kind, owner: endpoint.location.owner, slot: endpoint.location.slot,
      nodeId: endpoint.node, equipmentId: domainId(endpoint.port?.equipment),
    })),
  }
}

function trackChanges(state, fact, vehicle) {
  const sequence = fact.id.commitSequence
  if (fact.type === "FleetSegmentEntered" && vehicle.permit) {
    const permit = vehicle.permit
    state.openTracks.set(vehicle.id, { permit, sequence })
    const prior = state.observedTracks.get(permit.orderId) ?? []
    prior.push(permit.segmentId)
    state.observedTracks.set(permit.orderId, prior)
  }
  if (fact.type === "FleetSegmentExited" && state.openTracks.has(vehicle.id)) {
    const { permit, sequence: startSequence } = state.openTracks.get(vehicle.id)
    state.openTracks.delete(vehicle.id)
    state.traversals.push({
      id: permit.id, category: "track", label: permit.loaded ? "Loaded travel" : "Empty travel",
      startMicroseconds: time(permit.enteredAt), endMicroseconds: time(fact.occurredAt),
      objectIds: [vehicle.id, permit.segmentId, permit.orderId], source: journalSource,
      startSequence, endSequence: sequence,
    })
  }
}

function trackEvidence(state, fact) {
  const body = fact.payload
  const sequence = fact.id.commitSequence
  const record = (id, values) => {
    const history = state.replay[id] ??= []
    const key = { at: time(fact.occurredAt), sequence, factIndex: fact.id.factIndex, ...values }
    if (history.at(-1)?.sequence === sequence) history[history.length - 1] = key
    else history.push(key)
  }
  if (fact.type === "FleetConfigured") {
    for (const vehicle of body.vehicles) record(vehicle.id, { status: "Idle", node: vehicle.initialNode, health: vehicle.initialHealth })
  }
  if (fact.module === "fleet" && body.vehicle) {
    const v = body.vehicle
    record(v.id, { status: v.motion, health: v.health, node: v.node, segment: v.segment,
      entered: time(v.permit?.enteredAt), due: time(v.permit?.due), execution: v.executionId })
  }
  if (fact.type === "material.seeded") {
    for (const c of body.carriers) record(domainId(c.id), { status: c.location.kind, location: c.location })
    for (const wafer of body.wafers) record(domainId(wafer.id), { status: wafer.location.kind, location: wafer.location, version: wafer.version })
  }
  if (fact.module === "material" && body.moves) {
    for (const move of body.moves) {
      const id = domainId(move.wafer)
      const prior = state.replay[id]?.at(-1)
      requireCondition(prior?.version === move.expectedVersion && JSON.stringify(prior.location) === JSON.stringify(move.from),
        "Wafer movement lacks a matching committed source for " + id)
      record(id, { status: move.to.kind, location: move.to, version: move.expectedVersion + 1 })
    }
  }
  const evidence = { sequence, factIndex: fact.id.factIndex, at: time(fact.occurredAt) }
  if (fact.module === "eap" && body.request) state.transactions.push({ ...evidence, ...body })
  if (fact.type === "HostReportReceived" && body.wafer) {
    const observations = state.observations[domainId(body.wafer.wafer)] ??= []
    if (!observations.length || body.wafer.version > observations.at(-1).version)
      observations.push({ ...evidence, version: body.wafer.version, location: body.wafer.location, status: body.wafer.location.kind })
  }
  if (fact.module === "equipment" && body.processJobs) {
    for (const job of [...body.processJobs, ...body.controlJobs]) {
      const previous = state.jobs.get(job.id)
      if (previous !== job.status) {
        state.transitions.push({ ...evidence, id: job.id, previous, status: job.status, equipment: fact.subject, reason: job.reason })
        state.jobs.set(job.id, job.status)
      }
    }
  }
  if (fact.type === "E84PortChanged") record(domainId(body.definition.id), {status: body.readiness, reservation: body.reservationId, recovery: body.recovery})
  if (body.robot?.definition && fact.module === "equipment") record(fact.subject + "/" + domainId(body.robot.definition.id), {status: body.robot.transfer ? "Transferring" : "Idle"})
  if (fact.type === "material.carrier-custody-transferred") record(domainId(body.carrier), { status: body.to.kind, location: body.to })
  if (fact.module === "mcs" && body.demand?.orderId) record(body.demand.orderId, { status: body.status })
  if (body.chamber?.definition && fact.module === "equipment") {
    record(fact.subject + "/" + domainId(body.chamber.definition.id), { status: body.chamber.processing, recipe: body.chamber.currentRecipe,
      health: body.chamber.fault, availability: body.chamber.availability, setup: body.chamber.setup })
  }
  if (fact.type === "FleetConfigured") {
    state.topology = topologyOf(body)
  } else if (fact.type === "EquipmentConfigured") {
    state.equipment.set(domainId(body.id), body)
  } else if (fact.type === "MesConfigured") {
    state.mes = body
  } else if (fact.module === "fleet") {
    if (body.vehicle) {
      state.vehicles.set(body.vehicle.id, { ...body.vehicle, sequence })
      trackChanges(state, fact, body.vehicle)
    }
    if (body.execution?.demand?.orderId) {
      state.executions.set(body.execution.demand.orderId, { ...body.execution, sequence })
    }
  } else if (fact.module === "equipment") {
    if (body.chamber?.definition) {
      state.chambers.set(`${fact.subject}/${domainId(body.chamber.definition.id)}`, { ...body.chamber, sequence })
    }
    if (body.robot?.definition) {
      state.robots.set(`${fact.subject}/${domainId(body.robot.definition.id)}`, { ...body.robot, sequence })
    }
    if (fact.type === "E84PortChanged") state.ports.set(domainId(body.definition.id), { ...body, sequence })
  } else if (fact.module === "mcs" && body.demand?.orderId) {
    const id = body.demand.orderId
    state.orderVersions.set(id, body)
    if (fact.type === "McsOrderRequested") state.orderStart.set(id, sequence)
    if (body.finishedAt) state.orderEnd.set(id, sequence)
  }
  if (fact.type === "OperationVisitCompleted") state.visitsCompleted.set(body.id, sequence)
}

function curateEvent(state, fact) {
  const body = fact.payload
  let objectIds
  let detail
  let sampleKey
  switch (fact.type) {
    case "LotReleased":
    case "LotCompleted":
      objectIds = [body.definition.id, domainId(body.definition.carrier)]
      detail = body.status
      break
    case "DispatchDecisionCommitted":
      objectIds = [body.selected?.lotId, domainId(body.selected?.equipment), domainId(body.selected?.port)]
      detail = body.policyVersion
      break
    case "OperationVisitCompleted":
      objectIds = [body.lotId, domainId(body.equipment), domainId(body.port), body.outboundOrderId]
      detail = body.operationId
      break
    case "ProcessingCompleted":
      sampleKey = `processing/${fact.correlationId}`
      objectIds = [fact.subject, ...body.completedWork.wafers.map(domainId)]
      detail = body.completedWork.recipeId
      break
    case "FleetSegmentEntered":
      sampleKey = `track/${body.vehicle.permit.segmentId}`
      objectIds = [body.vehicle.id, body.vehicle.permit.segmentId, body.vehicle.permit.orderId]
      detail = body.vehicle.permit.loaded ? "Loaded" : "Empty"
      break
    case "FleetTransportCompleted":
      sampleKey = `transport/${body.execution.vehicleId}/${body.execution.demand.destination.owner}`
      objectIds = [body.execution.vehicleId, body.execution.demand.orderId, domainId(body.execution.demand.carrier)]
      detail = body.execution.demand.destination.owner
      break
    default:
      return
  }
  if (sampleKey) {
    if (state.sampled.has(sampleKey)) return
    state.sampled.add(sampleKey)
  }
  const { commitSequence: sequence, factIndex } = fact.id
  state.events.push({
    id: `fact/${sequence}/${factIndex}`, sequence, factIndex,
    timeMicroseconds: time(fact.occurredAt), type: fact.type, module: fact.module,
    objectIds: [...new Set(objectIds.filter(Boolean))], source: evidenceAt(sequence), detail,
  })
}

async function readJournal(verification) {
  const state = readJournalState()
  const hash = createHash("sha256")
  let journalBytes = 0
  await pipeline(await openJournal(), ...(acceptance ? [] : [createInflateRaw()]), new Transform({
    transform(chunk, encoding, callback) {
      hash.update(chunk)
      journalBytes += chunk.length
      callback(null, chunk)
    },
  }), async source => {
    for await (const line of createInterface({ input: source, crlfDelay: Infinity })) {
      const { hash: rowHash, payload } = JSON.parse(line)
      if (review) {
        const raw = line.slice(line.indexOf('"payload":') + '"payload":'.length, -1)
        requireCondition(createHash("sha256").update(raw).digest("hex") === rowHash, "Invalid journal payload hash.")
      }
      requireCondition(payload.previousHash === state.lastHash, "Journal hash link changed.")
      state.lastHash = rowHash
      if (payload.record === null) {
        requireCondition(state.commitments === 0 && payload.kind === "manifest" &&
          payload.manifest.modelVersion === "gate3b-production-v1" && payload.manifest.timeUnit === "us",
        "Unexpected archive manifest.")
        continue
      }
      const { commitSequence, facts } = payload.record
      const { trigger, now, outcome, reason } = payload.record
      state.commits.push({ at: time(now), phase: trigger?.key?.phase ?? trigger?.command?.phase,
        command: trigger?.command?.type, eventId: trigger?.eventId, parentCause: trigger?.command?.causationId,
        outcome, reason, facts: facts.map(compactFact) })
      requireCondition(commitSequence === ++state.commitments, "Journal commit sequence has a gap.")
      for (const [factIndex, fact] of facts.entries()) {
        requireCondition(fact.id.commitSequence === commitSequence && fact.id.factIndex === factIndex,
          "Journal fact coordinates do not match their atomic commit.")
        state.totalFacts++
        trackEvidence(state, fact)
        curateEvent(state, fact)
      }
    }
  })
  requireCondition(hash.digest("hex") === verification.jsonlSha256 && journalBytes === verification.journalBytes &&
    state.lastHash === verification.journalChainHash && state.commitments === verification.commits &&
    (acceptance || state.totalFacts === verification.facts), "Journal bytes do not match Gate 3B evidence.")
  requireCondition(state.topology && state.mes && state.openTracks.size === 0,
    "Expected the completed fleet and MES configuration in the journal.")
  return state
}

function object(kind, id, options = {}) {
  return { id, domainId: id, name: label(id), kind, source: journalSource, fields: {}, ...options }
}

function fleetObjects(state, summary) {
  const { segments, zones, endpoints } = state.topology
  const logistics = summary.metrics.logistics
  const segmentsStats = new Map(logistics.trafficAndTransport.trackSegments.map(entry => [entry.id, entry]))
  const vehicleStats = new Map(logistics.trafficAndTransport.oht.map(entry => [entry.id, entry]))
  const waiting = new Map(logistics.ohtWaitingMicroseconds.map(entry => [entry.id, entry.microseconds]))
  const tracks = segments.map(segment => object("track", segment.id, {
    parentId: segment.zone, group: segment.zone,
    status: [...state.vehicles.values()].some(vehicle => vehicle.segment === segment.id) ? "Occupied" : "Clear",
    fields: {
      "From node": segment.from, "To node": segment.to, "Control zone": segment.zone ?? null,
      Capacity: segment.capacity, "Travel duration (µs)": segment.durationMicroseconds,
      "Occupied vehicle time (µs)": segmentsStats.get(segment.id)?.occupiedVehicleMicroseconds ?? null,
    },
  }))
  const controlZones = zones.map(zone => object("zone", zone.id, {
    name: zone.id === "shared" ? "Shared control zone" : label(zone.id),
    fields: { Capacity: zone.capacity, "Track segments": segments.filter(segment => segment.zone === zone.id).length },
  }))
  const vehicles = [...state.vehicles.values()].map(vehicle => object("oht", vehicle.id, {
    status: vehicle.motion, nodeId: vehicle.node ?? undefined, segmentId: vehicle.segment ?? undefined,
    source: evidenceAt(vehicle.sequence),
    fields: {
      "Track node": vehicle.node, "Current segment": vehicle.segment, Health: vehicle.health,
      "Current execution": vehicle.executionId, Version: vehicle.version,
      "Transport wait (µs)": waiting.get(vehicle.id) ?? null,
      "Loaded travel (µs)": vehicleStats.get(vehicle.id)?.loadedMoveMicroseconds ?? null,
      "Empty travel (µs)": vehicleStats.get(vehicle.id)?.emptyMoveMicroseconds ?? null,
    },
  }))
  const storage = new Map()
  for (const endpoint of endpoints) {
    if (endpoint.kind !== "StockerSlot" && endpoint.kind !== "BufferSlot") continue
    const group = storage.get(endpoint.owner) ?? []
    group.push(endpoint)
    storage.set(endpoint.owner, group)
  }
  const stores = [...storage].map(([id, slots]) => {
    const occupied = summary.custody.filter(carrier => carrier.location.owner === id &&
      carrier.location.kind === slots[0].kind).length
    const kind = slots[0].kind === "StockerSlot" ? "stocker" : "buffer"
    return object(kind, id, {
      name: kind === "stocker" ? "Stocker" : "Buffer", nodeId: slots[0].nodeId,
      status: occupied === slots.length ? "Full" : "Available",
      fields: { Capacity: slots.length, "Occupied slots": occupied, "Remaining slots": slots.length - occupied },
    })
  })
  return [...vehicles, ...tracks, ...controlZones, ...stores]
}

function equipmentObjects(state, summary) {
  const { tools } = state.mes
  const endpoints = new Map(state.topology.endpoints.filter(endpoint => endpoint.kind === "LoadPort")
    .map(endpoint => [endpoint.owner, endpoint]))
  const stats = new Map(summary.metrics.equipment.map(entry => [domainId(entry.id), entry]))
  return [...state.equipment].flatMap(([id, definition]) => {
    const group = tools.find(tool => domainId(tool.equipment) === id)?.group
    const nodeId = definition.loadPorts.map(port => endpoints.get(domainId(port.id))?.nodeId).find(Boolean)
    const chambers = definition.chambers.map(chamber => {
      const raw = domainId(chamber.id)
      const key = `${id}/${raw}`
      const observed = state.chambers.get(key)
      return object("chamber", key, {
        domainId: raw, name: label(raw), parentId: id, nodeId, group, status: observed?.processing,
        source: observed ? evidenceAt(observed.sequence) : journalSource,
        fields: {
          Equipment: id, Capacity: chamber.capacity, "Current recipe": observed?.currentRecipe ?? null,
          Availability: observed?.availability ?? null, Fault: observed?.fault ?? null,
        },
      })
    })
    const ports = definition.loadPorts.map(port => {
      const idPort = domainId(port.id)
      const observed = state.ports.get(idPort)
      return object("loadPort", idPort, {
        parentId: id, nodeId: endpoints.get(idPort)?.nodeId, group, status: observed?.readiness,
        source: observed ? evidenceAt(observed.sequence) : journalSource,
        fields: {
          Equipment: id, "Access mode": observed?.accessMode ?? port.accessMode,
          "Handoff carrier": domainId(observed?.handoffCarrier) ?? null,
          Recovery: observed?.recovery ?? null, Reservation: observed?.reservationId ?? null,
        },
      })
    })
    const robots = definition.robots.map(robot => {
      const raw = domainId(robot.id)
      const key = `${id}/${raw}`
      const observed = state.robots.get(key)
      return object("robot", key, {
        domainId: raw, name: label(raw), parentId: id, nodeId, group,
        status: observed ? (observed.transfer ? "Transferring" : "Idle") : undefined,
        source: observed ? evidenceAt(observed.sequence) : journalSource,
        fields: { Equipment: id, "End effectors": robot.endEffectors, "Transfer duration (µs)": time(robot.transferDuration) },
      })
    })
    const status = chambers.length && chambers.every(chamber => chamber.status === "Idle") ? "Idle" : undefined
    return [
      object("equipment", id, {
        nodeId, group, status,
        fields: {
          "Equipment group": group ?? null, "Recipe IDs": definition.recipeIds.join(", "),
          "Load ports": ports.length, Chambers: chambers.length, Robots: robots.length,
          "Processing time (µs)": stats.get(id)?.processingMicroseconds ?? null,
          "Setup time (µs)": stats.get(id)?.setupMicroseconds ?? null,
          "Utilization (%)": stats.has(id) ? stats.get(id).utilization * 100 : null,
        },
      }),
      ...ports, ...chambers, ...robots,
    ]
  })
}

function materialObjects(state, summary, wafers, visits) {
  const endpoints = state.topology.endpoints
  const matching = location => endpoints.find(item => item.owner === location.owner &&
    item.slot === location.slot && item.kind === location.kind)
  const carrierLot = new Map(summary.lots.map(lot => [domainId(lot.definition.carrier), lot]))
  const carrierNodes = new Map(summary.custody.map(carrier =>
    [domainId(carrier.id), matching(carrier.location)?.nodeId]))
  const carriers = summary.custody.map(carrier => {
    const id = domainId(carrier.id)
    return object("carrier", id, {
      location: carrier.location, parentId: carrier.location.owner, nodeId: carrierNodes.get(id),
      status: carrier.location.kind, source: summarySource,
      fields: {
        "Location type": carrier.location.kind, "Location owner": carrier.location.owner,
        Slot: carrier.location.slot, Lot: carrierLot.get(id)?.definition.id ?? null, Version: carrier.version,
      },
    })
  })
  const lots = summary.lots.map(lot => {
    const id = lot.definition.id
    const carrierId = domainId(lot.definition.carrier)
    return object("lot", id, {
      nodeId: carrierNodes.get(carrierId), group: lot.definition.product, parentId: carrierId,
      status: lot.status, source: summarySource,
      fields: {
        Product: lot.definition.product, Carrier: carrierId, Route: lot.definition.routeId,
        "Route revision": lot.definition.routeRevision, Priority: lot.definition.priority,
        "Wafer count": lot.definition.wafers.length, "Released (µs)": time(lot.releasedAt) ?? null,
        "Completed (µs)": time(lot.finishedAt) ?? null,
        "Completed visits": visits.filter(visit => visit.lotId === id && visit.status === "Completed").length,
      },
    })
  })
  const waferObjects = wafers.map(wafer => object("wafer", domainId(wafer.id), {
    group: wafer.lotId, parentId: wafer.lotId,
    nodeId: carrierNodes.get(wafer.location.owner), location: wafer.location,
    status: wafer.location.kind, source: waferSource,
    fields: {
      Lot: wafer.lotId, "Location type": wafer.location.kind, Owner: wafer.location.owner,
      Slot: wafer.location.slot, "Processing runs": wafer.processing.length, Version: wafer.version,
    },
  }))
  const routes = state.mes.routes.map(route => object("route", route.id, {
    fields: { Revision: route.revision, Products: route.products.join(", "), Steps: route.operations.length },
  }))
  const products = [...new Set(state.mes.routes.flatMap(route => route.products))].map(product => object("product", product, {
    fields: { Routes: state.mes.routes.filter(route => route.products.includes(product)).map(route => route.id).join(", ") },
  }))
  return [...carriers, ...lots, ...waferObjects, ...routes, ...products]
}

function projectVisits(summary) {
  return summary.visits.map(visit => ({
    id: visit.id, lotId: visit.lotId, operationId: visit.operationId, index: visit.index,
    equipmentId: domainId(visit.equipment), portId: domainId(visit.port), status: visit.status,
    routeRevision: visit.routeRevision, startMicroseconds: time(visit.startedAt), endMicroseconds: time(visit.finishedAt),
    orderIds: visit.transportHistory.map(order => order.orderId), waferCount: visit.completion?.processedWafers.length ?? 0,
  }))
}

function projectDispatch(summary) {
  const candidate = value => ({
    lotId: value.lotId, visitId: value.visitId, group: value.group,
    equipmentId: domainId(value.equipment), portId: domainId(value.port), rejection: value.rejection ?? undefined,
  })
  return summary.dispatchDecisions.map(item => ({
    id: item.id, timeMicroseconds: time(item.at), policyVersion: item.policyVersion, tieBreak: item.tieBreak,
    selected: candidate(item.selected), candidates: item.candidates.map(candidate),
  }))
}

function projectTransports(state, summary) {
  return summary.orders.map(finalOrder => {
    const id = finalOrder.orderId
    const order = state.orderVersions.get(id)
    const execution = state.executions.get(id)
    requireCondition(order?.status === finalOrder.status && execution?.id === finalOrder.executionId,
      `Journal and order report disagree on ${id}.`)
    return {
      id, status: order.status, carrierId: domainId(order.demand.carrier), vehicleId: execution.vehicleId,
      executionId: execution.id, priority: order.demand.priority, source: order.demand.source,
      destination: finalOrder.destination, requestedAt: time(order.requestedAt), finishedAt: time(order.finishedAt),
      trackIds: state.observedTracks.get(id) ?? [],
    }
  })
}

function projectTimeline(state, visits, transports, wafers) {
  const lotVisits = visits.filter(item => item.startMicroseconds !== undefined && item.endMicroseconds !== undefined)
    .map(item => ({
      id: item.id, category: "lot", label: item.operationId,
      startMicroseconds: item.startMicroseconds, endMicroseconds: item.endMicroseconds,
      objectIds: [item.lotId, item.equipmentId].filter(Boolean), source: summarySource,
      endSequence: state.visitsCompleted.get(item.id),
    }))
  const transportIntervals = transports.filter(order => order.finishedAt !== undefined).map(order => ({
    id: order.id, category: "transport", label: `${order.source.owner} → ${order.destination.owner}`,
    startMicroseconds: order.requestedAt, endMicroseconds: order.finishedAt,
    objectIds: [order.vehicleId, order.carrierId, order.id].filter(Boolean), source: journalSource,
    startSequence: state.orderStart.get(order.id), endSequence: state.orderEnd.get(order.id),
  }))
  const processing = wafers.flatMap(wafer => wafer.processing.map(run => ({
    id: run.id, category: "processing", label: run.recipe,
    startMicroseconds: time(run.startedAt), endMicroseconds: time(run.completedAt),
    objectIds: [domainId(run.equipment), `${domainId(run.equipment)}/${domainId(run.chamber)}`, domainId(wafer.id), wafer.lotId],
    source: waferSource, startSequence: run.startedCommit, endSequence: run.completedCommit,
    visit: run.visitId, processJob: run.processJobId, controlJob: run.controlJobId,
  })))
  return [...lotVisits, ...transportIntervals, ...processing, ...state.traversals].sort((a, b) =>
    a.startMicroseconds - b.startMicroseconds || (a.startSequence ?? 0) - (b.startSequence ?? 0))
}

function projectMetrics(state, summary) {
  const { production, equipment, logistics, rtd, statisticalWindow } = summary.metrics
  const totals = logistics.trafficAndTransport
  const values = [
    ["completed-lots", "Lots completed", production.completedLotCount, "lots"],
    ["completed-wafers", "Wafers completed", production.completedWaferCount, "wafers"],
    ["wip", "Work in progress", production.wip, "lots"],
    ["equipment-count", "Process tools", state.equipment.size, "tools", journalSource],
    ["oht-count", "OHT vehicles", state.vehicles.size, "vehicles", journalSource],
    ["transport-orders", "Transports completed", totals.completedOrders, "orders"],
    ["lot-cycle", "Mean lot cycle", production.averageLotCycleMicroseconds, "µs"],
    ["transport-cycle", "Mean transport cycle", totals.averageCompletedTransportMicroseconds, "µs"],
    ["traffic-blocked", "Traffic blocked time", totals.totalTrafficBlockedMicroseconds, "µs"],
    ["dispatch-count", "RTD decisions", rtd.dispatchCount, "decisions"],
    ["fifo-wait", "Mean FIFO queue", rtd.averageFifoQueueMicroseconds, "µs"],
    ["throughput", "Virtual throughput", production.waferThroughputPerVirtualHour, "wafers/virtual hour"],
    ["equipment-utilization", "Mean equipment utilization",
      equipment.reduce((sum, tool) => sum + tool.utilization, 0) * 100 / equipment.length, "%"],
    ["oht-utilization", "Mean OHT movement",
      totals.oht.reduce((sum, vehicle) => sum + vehicle.movingUtilization, 0) * 100 / totals.oht.length, "%"],
  ]
  return values.map(([id, label, value, unit, source]) => ({
    id, label, value: Number.isFinite(value) ? value : null, unit, source: source ?? summarySource,
    fromMicroseconds: statisticalWindow.fromMicroseconds, toMicroseconds: statisticalWindow.toMicroseconds,
  }))
}

const [summary, verifications, wafers, invariants] = await Promise.all([
  readJson(summarySource), review ? null : readJson(acceptance ? run + "/result.json" : `${evidence}/scenario-verification.json`), readJson(waferSource), readJson(invariantsSource),
])
async function replayEvidence() {
  const hash = createHash("sha256")
  let journalBytes = 0
  for await (const chunk of await openJournal()) {
    hash.update(chunk)
    journalBytes += chunk.length
  }
  return { journalBytes, jsonlSha256: hash.digest("hex"), journalChainHash: summary.journalHash,
    stateHash: summary.stateHash, checkpointHash: summary.checkpointHash, commits: summary.commitSequence,
    invariantsPassed: invariants.passed }
}
const verification = review ? await replayEvidence() : acceptance ? {
  ...verifications, jsonlSha256: verifications.journalSha256.toLowerCase(), journalChainHash: verifications.journalHash,
  invariantsPassed: verifications.auditPassed,
} : verifications.find(entry => entry.scenario === scenarioPath)
if (acceptance && !review) {
  for (const file of [summarySource, waferSource, invariantsSource]) {
    const digest = createHash("sha256").update(await readFile(resolve(root, file))).digest("hex")
    requireCondition(digest === verification.reportHashes[file.split("/").at(-1)].toLowerCase(), "Acceptance report changed")
  }
}
requireCondition(verification?.invariantsPassed && summary.invariantsPassed && invariants.passed &&
  summary.stateHash === verification.stateHash && summary.checkpointHash === verification.checkpointHash &&
  summary.journalHash === verification.journalChainHash && summary.commitSequence === verification.commits &&
  wafers.length === summary.waferCount && (acceptance ||
    (summary.nowMicroseconds === verification.nowMicroseconds && invariants.checkedFactBatches === verification.checkedFactBatches)),
"Acceptance artifacts do not describe the same verified Gate 3B run.")
const state = await readJournal(verification)
const visits = projectVisits(summary)
const transports = projectTransports(state, summary)
const transportObjects = transports.map(order => object("transport", order.id, {
  name: order.id, status: order.status, group: order.vehicleId,
  source: evidenceAt(state.orderEnd.get(order.id)),
  fields: {
    Carrier: order.carrierId, OHT: order.vehicleId, Execution: order.executionId,
    From: order.source.owner, To: order.destination.owner, Priority: order.priority,
    "Requested (µs)": order.requestedAt, "Finished (µs)": order.finishedAt ?? null,
    "Observed rail passes": order.trackIds.length,
  },
}))
const dataset = {
  schemaVersion: 1,
  scenario: {
    id: review ? "production_replay" : "gate3b_reentrant_fab", name: review ? "Production replay" : "Integrated re-entrant fab",
    runId: verification.journalChainHash, phase: "Archived", status: summary.status,
    timeMicroseconds: summary.nowMicroseconds, lastLotCompletionMicroseconds: summary.metrics.production.lastLotCompletionMicroseconds ?? null,
    commitSequence: verification.commits, totalFacts: state.totalFacts, curatedFacts: state.events.length,
    source: journalSource, sha256: verification.jsonlSha256,
    stateHash: verification.stateHash, checkpointHash: verification.checkpointHash,
  },
  objects: [
    ...equipmentObjects(state, summary), ...fleetObjects(state, summary),
    ...materialObjects(state, summary, wafers, visits), ...transportObjects,
  ],
  topology: state.topology, events: state.events, timeline: projectTimeline(state, visits, transports, wafers),
  replay: state.replay, visits, dispatch: projectDispatch(summary), transports, metrics: projectMetrics(state, summary),
  verification: {
    passed: invariants.passed, checkedFactBatches: invariants.checkedFactBatches,
    observedProcessingCompletions: invariants.observedProcessingCompletions,
    observedSettlements: invariants.observedSettlements, violationCount: invariants.violations.length,
    source: invariantsSource,
  },
}
const output = review ? resolve(root, review, "projection/gate3b-integrated.json")
  : acceptance ? resolve(root, "artifacts/gate3b-r/projection/gate3b-integrated.json")
  : fileURLToPath(new URL("../public/studio/gate3b-integrated.json", import.meta.url))
await mkdir(dirname(output), { recursive: true })
const index = JSON.stringify({
  runId: dataset.scenario.runId, commits: state.commits, observations: state.observations,
  transactions: state.transactions, transitions: state.transitions,
  replayHash: createHash("sha256").update(JSON.stringify(dataset.replay)).digest("hex"),
})
dataset.indexHash = createHash("sha256").update(index).digest("hex")
await writeFile(resolve(dirname(output), "commit-index.gz"), gzipSync(index))
await writeFile(output, `${JSON.stringify(dataset)}\n`, "utf8")
console.log(`Projected ${dataset.objects.length} objects, ${dataset.events.length}/${state.totalFacts} facts, ${dataset.timeline.length} intervals.`)
