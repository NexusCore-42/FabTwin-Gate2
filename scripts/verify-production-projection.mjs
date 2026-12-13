import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { createReadStream } from 'node:fs'
import { readFile, writeFile, mkdir } from 'node:fs/promises'
import { createInterface } from 'node:readline'
import { gunzipSync } from 'node:zlib'
import { resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../artifacts/gate3b-r/', import.meta.url))
const folder = process.env.FABTWIN_ACCEPTANCE_DIR
  ? resolve(process.env.FABTWIN_ACCEPTANCE_DIR) : resolve(root, 'acceptance/six-lot')
const projection = resolve(root, 'projection')
const json = async path => JSON.parse(await readFile(path, 'utf8'))
const digest = bytes => createHash('sha256').update(bytes).digest('hex')
const data = await json(resolve(projection, 'gate3b-integrated.json'))
const bytes = gunzipSync(await readFile(resolve(projection, 'commit-index.gz')))
assert.equal(digest(bytes), data.indexHash)
const index = JSON.parse(bytes)
assert.equal(index.runId, data.scenario.runId)
assert.equal(index.replayHash, digest(JSON.stringify(data.replay)))

// Independently track custody from the raw file, without the Studio reducer.
const positions = new Map()
const seen = new Map()
const settlements = new Set()
let previous = null, commits = 0, facts = 0, movements = 0
const journal = resolve(folder, 'run-1/events.jsonl')
const stream = createReadStream(journal)
const hash = createHash('sha256')
stream.on('data', chunk => hash.update(chunk))
for await (const line of createInterface({ input: stream, crlfDelay: Infinity })) {
  const row = JSON.parse(line)
  const payloadStart = line.indexOf('"payload":') + '"payload":'.length
  assert.equal(digest(line.slice(payloadStart, -1)), row.hash)
  assert.equal(row.payload.previousHash, previous)
  previous = row.hash
  const record = row.payload.record
  if (!record) continue
  const projected = index.commits[commits++]
  assert.equal(record.commitSequence, commits)
  assert.equal(projected.at, record.now.microseconds)
  assert.equal(projected.facts.length, record.facts.length)
  const changed = new Set()
  for (const [i, fact] of record.facts.entries()) {
    facts++
    assert.equal(projected.facts[i].type, fact.type)
    assert.equal(projected.facts[i].subject, fact.subject)
    const body = fact.payload
    if (fact.type === 'OperationVisitCompleted') {
      assert.ok(!settlements.has(body.id), 'duplicate settlement')
      settlements.add(body.id)
    }
    if (fact.type === 'material.seeded') {
      for (const item of [...body.carriers, ...body.wafers]) {
        assert.ok(!positions.has(item.id.value))
        positions.set(item.id.value, item.location)
        changed.add(item.id.value)
      }
    }
    if (fact.module !== 'material') continue
    const changes = fact.type === 'material.carrier-custody-transferred' ? [body] : body.moves ?? []
    for (const move of changes) {
      const id = (move.wafer ?? move.carrier).value
      assert.deepEqual(positions.get(id), move.from)
      positions.set(id, move.to)
      changed.add(id)
      movements++
    }
  }
  if (!changed.size) continue
  const slots = new Set()
  for (const location of positions.values()) {
    const slot = JSON.stringify([location.kind, location.owner, location.position, location.slot])
    assert.ok(!slots.has(slot), 'duplicate custody at ' + commits)
    slots.add(slot)
  }
  for (const id of changed) {
    const cursor = seen.get(id) ?? 0
    const key = data.replay[id][cursor]
    assert.equal(key.sequence, commits)
    assert.deepEqual(key.location, positions.get(id))
    seen.set(id, cursor + 1)
  }
}
for (const [id, count] of seen) assert.equal(data.replay[id].length, count)
assert.equal(previous, index.runId)
assert.equal(hash.digest('hex'), data.scenario.sha256)
assert.equal(commits, index.commits.length)
assert.equal(facts, data.scenario.totalFacts)
assert.equal(settlements.size, data.visits.length)
const first = await json(resolve(folder, 'run-1/result.json'))
for (const stage of ['run-1', 'run-2', 'replay', 'resume']) {
  const dir = resolve(folder, stage)
  const result = await json(resolve(dir, 'result.json'))
  for (const key of ['stateHash', 'journalHash', 'checkpointHash', 'journalSha256', 'reportHashes'])
    assert.deepEqual(result[key], first[key])
  for (const [name, sha] of Object.entries(result.reportHashes))
    assert.equal(digest(await readFile(resolve(dir, 'raw', name))), sha.toLowerCase())
}
const result = { runId: previous, commits, facts, movements, trackedObjects: seen.size, settlements: settlements.size,
  identicalReportSets: true, materialProjectionMatches: true }
await mkdir(resolve(root, 'invariants'), { recursive: true })
await writeFile(resolve(root, 'invariants/projection-audit.json'), JSON.stringify(result, null, 2) + '\n')
console.log(result)
