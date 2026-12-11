import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { equipmentPlacement, resolveSchematicId, sceneNodes } from '../src/visualization/layout.ts'

const Run = JSON.parse(readFileSync(new URL('../public/studio/gate3b-integrated.json', import.meta.url), 'utf8'))

test('schematic coordinates cover the actual rail endpoints and preserve the nine equipment dock bindings', () => {
  const points = sceneNodes(Run.topology)
  assert.equal(points.size, Run.topology.nodes.length)
  assert.deepEqual([...points.keys()], Run.topology.nodes.map(node => node.id))

  for (const segment of Run.topology.segments) {
    assert(points.has(segment.from) && points.has(segment.to))
    assert.notDeepEqual(points.get(segment.from), points.get(segment.to))
  }

  const equipment = Run.objects.filter(object => object.kind === 'equipment')
  assert.equal(equipment.length, 9)
  for (const tool of equipment) {
    const port = Run.topology.endpoints.find(endpoint => endpoint.equipmentId === tool.domainId)
    const dock = points.get(port.nodeId)
    assert.equal(tool.nodeId, port.nodeId)
    const placement = equipmentPlacement(tool, dock)
    assert.deepEqual(placement.dock, dock)
    assert(Math.abs(Math.hypot(placement.dock.x - placement.center.x, placement.dock.z - placement.center.z) - 1.95) < .00001)
  }
})

test('archived Lot and Wafer focus resolve a physical holder while route objects have no spatial anchor', () => {
  const objects = new Map(Run.objects.map(object => [object.id, object]))
  const lot = Run.objects.find(object => object.kind === 'lot')
  const wafer = Run.objects.find(object => object.kind === 'wafer')
  const route = Run.objects.find(object => object.kind === 'route')
  assert.equal(objects.get(resolveSchematicId(lot, objects)).kind, 'carrier')
  assert.equal(objects.get(resolveSchematicId(wafer, objects)).kind, 'carrier')
  assert.equal(resolveSchematicId(route, objects), undefined)
})
