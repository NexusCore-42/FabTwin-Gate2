import { readFileSync } from "node:fs"
import { gunzipSync } from "node:zlib"
import { test } from "node:test"
import assert from "node:assert/strict"
import { validateStudioDataset, verifyCommitIndex } from "../src/adapters/loadStudioDataset.ts"
import { clockTime, committedAt, replayFrame, segmentProgress } from "../src/app/replay.ts"

const read = file => readFileSync(new URL("../public/studio/" + file, import.meta.url))
const bytes = read("commit-index.gz")
const data = validateStudioDataset(JSON.parse(read("gate3b-integrated.json")))
data.index = await verifyCommitIndex(data, bytes)
const wafer = "foup-1-w01"

test("all wafers have conserved direct locations and independent host evidence", () => {
  const wafers = data.objects.filter(o => o.kind === "wafer")
  const occupancy = new Map()
  const byId = new Map()
  const transitions = wafers.flatMap(w => data.replay[w.id].map(k => ({...k, id:w.id})))
  transitions.sort((a,b) => a.sequence - b.sequence)
  for (const change of transitions) {
    const location = JSON.stringify(change.location)
    occupancy.delete(byId.get(change.id))
    assert.ok(!occupancy.has(location), "wafer location collision " + location)
    occupancy.set(location,change.id)
    byId.set(change.id,location)
  }
  assert.equal(occupancy.size,wafers.length)
  for (const obj of wafers) {
    assert.deepEqual(JSON.parse(byId.get(obj.id)),obj.location)
    assert.ok(data.index.observations[obj.id].every(key =>
      data.index.commits[key.sequence-1].facts[key.factIndex].type === "HostReportReceived"))
  }
})

test("audit counterexample follows robot, chamber, robot, FOUP and delayed host", () => {
  for (const [time,sequence,kind,owner] of [[30,135,"RobotEndEffector","clean-01"],[33,140,"ChamberSlot","clean-01"],
    [34,145,"RobotEndEffector","clean-01"],[36,149,"CarrierSlot","foup-1"]]) {
    const key = replayFrame(data,time).states.get(wafer)
    assert.equal(key.sequence,sequence)
    assert.equal(key.location.kind,kind)
    assert.equal(key.location.owner,owner)
    assert.equal(key.location.slot,1)
  }
  assert.equal(committedAt(data.index.observations[wafer],32).location.kind,"RobotEndEffector")
  assert.equal(replayFrame(data,32,139).states.get(wafer).location.kind,"RobotEndEffector")
  assert.equal(replayFrame(data,32,140).states.get(wafer).location.position,"ch-a")
  assert.equal(replayFrame(data,32,140).processing.has("clean-01"),false)
  assert.equal(replayFrame(data,32,141).processing.has("clean-01"),true)
  assert.throws(()=>replayFrame(data,32,0), /Unknown commit/)
})

test("absent, broken or altered tracks and missing facts fail validation", async () => {
  assert.throws(()=>validateStudioDataset({...data,replay:{}}), /missing initial/)
  const keys = structuredClone(data.replay[wafer])
  keys[0].location.owner = "missing"
  const changed = {...data,replay:{...data.replay,[wafer]:keys}}
  assert.throws(()=>validateStudioDataset(changed), /owner/)
  keys[0].location.owner = "foup-2"
  await assert.rejects(verifyCommitIndex(changed,bytes), /projection/)
  const altered = JSON.parse(gunzipSync(bytes))
  altered.commits[139].facts.shift()
  await assert.rejects(verifyCommitIndex(data,Buffer.from(JSON.stringify(altered))), /digest/)
})

test("the archival clock and geometry leave evidence unchanged across speed changes and reverse seeks", () => {
  const before = JSON.stringify(data.replay)
  assert.equal(clockTime(20,1000,4,16000),420)
  assert.equal(clockTime(15999,1000,4,16000),16000)
  const key = replayFrame(data,8).states.get("oht-1")
  assert.equal(segmentProgress(key,8),1/3)
  const first = replayFrame(data,33)
  replayFrame(data,data.scenario.timeMicroseconds)
  replayFrame(data,0)
  assert.deepEqual(replayFrame(data,33),first)
  assert.equal(JSON.stringify(data.replay),before)
})
