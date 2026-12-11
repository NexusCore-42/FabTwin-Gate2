import { readFileSync } from "node:fs"
import { test } from "node:test"
import assert from "node:assert/strict"
import { validateStudioDataset } from "../src/adapters/loadStudioDataset.ts"

const parse = url => JSON.parse(readFileSync(new URL(url, import.meta.url), "utf8").replace(/^\uFEFF/, ""))
const archive = parse("../public/studio/gate3b-integrated.json")
const evidence = parse("../../artifacts/gate3b/scenario-verification.json").find(row =>
  row.scenario === "scenarios/acceptance/gate3b_reentrant_fab.yaml")

test("archived view maps checked-in run provenance and terminal custody", () => {
  const data = validateStudioDataset(archive)
  assert.equal(data.scenario.phase, "Archived")
  assert.equal(data.scenario.sha256, evidence.jsonlSha256)
  assert.equal(data.scenario.stateHash, evidence.stateHash)
  assert.equal(data.scenario.checkpointHash, evidence.checkpointHash)
  assert.equal(data.scenario.timeMicroseconds, evidence.nowMicroseconds)
  assert.equal(data.scenario.lastLotCompletionMicroseconds, 4668)
  assert.equal(data.scenario.totalFacts, evidence.facts)
  assert.equal(data.verification.checkedFactBatches, evidence.checkedFactBatches)

  const objects = data.objects.filter(item => item.kind === "carrier")
  assert.equal(objects.length, 6)
  assert.equal(objects.find(object => object.domainId === "foup-6").location.kind, "BufferSlot")
  assert.ok(objects.every(object => object.nodeId && object.source.endsWith("production-summary.json")))
})

test("actual topology, decision IDs, vehicle states and timeline origins resolve", () => {
  const data = validateStudioDataset(archive)
  assert.equal(data.topology.nodes.length, 11)
  assert.equal(data.topology.segments.length, 11)
  assert.equal(data.topology.zones.length, 1)
  const objects = new Map(data.objects.map(object => [object.id, object]))
  assert.equal(data.topology.segments.filter(track => objects.get(track.id)?.kind === "track").length, 11)
  const vehicles = data.objects.filter(item => item.kind === "oht")
  assert.equal(vehicles.length, 3)
  assert.ok(vehicles.every(vehicle => vehicle.status === "Idle" && vehicle.nodeId && vehicle.source.includes("commit")))
  assert.ok(data.transports.every(order => objects.has(order.vehicleId) &&
    order.trackIds.every(trackId => objects.get(trackId)?.kind === "track")))

  assert.equal(data.visits.length, evidence.completedVisits)
  assert.equal(data.timeline.filter(item => item.category === "processing").length, evidence.processingCompletions)
  assert.equal(data.timeline.filter(item => item.category === "transport").length, evidence.transportOrders)
  assert.ok(data.timeline.filter(item => item.category === "processing").every(
    item => item.startSequence < item.endSequence && item.startMicroseconds < item.endMicroseconds))
  const [first] = data.dispatch
  assert.equal(first.policyVersion, "fifo-v1")
  assert.equal(first.selected.lotId, "lot-a001")
  assert.equal(first.selected.equipmentId, "clean-01")
  assert.ok(data.events.some(fact => fact.type === "DispatchDecisionCommitted" &&
    fact.timeMicroseconds === first.timeMicroseconds && fact.objectIds.includes(first.selected.equipmentId)))
})

test("reader rejects invalid snapshot identity, broken links and reordered Fact coordinates", () => {
  assert.throws(() => validateStudioDataset({ ...archive, schemaVersion: 2 }), /unsupported schema/)
  const duplicate = structuredClone(archive)
  duplicate.objects[1].id = duplicate.objects[0].id
  assert.throws(() => validateStudioDataset(duplicate), /repeated object ID/)
  const badTrack = structuredClone(archive)
  badTrack.topology.segments[0].to = "missing-node"
  assert.throws(() => validateStudioDataset(badTrack), /topology cannot be resolved/)
  const reordered = structuredClone(archive)
  reordered.events.reverse()
  assert.throws(() => validateStudioDataset(reordered), /out of committed order/)
})

test("curated events keep original coordinates and never become synthetic reordering", () => {
  const data = validateStudioDataset(archive)
  assert.equal(data.events.length, data.scenario.curatedFacts)
  assert.ok(data.events.length < data.scenario.totalFacts)
  assert.ok(data.events.every(fact => fact.id === `fact/${fact.sequence}/${fact.factIndex}` &&
    fact.source.endsWith(`commit ${fact.sequence}`)))
  assert.ok(data.events.some(fact => fact.type === "FleetSegmentEntered" && fact.objectIds.includes("oht-1")))
  assert.ok(data.events.some(fact => fact.type === "LotCompleted" && fact.timeMicroseconds === 4668))
})
