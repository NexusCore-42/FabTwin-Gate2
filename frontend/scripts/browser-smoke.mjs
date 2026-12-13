import assert from 'node:assert/strict'
import { createHash } from 'node:crypto'
import { mkdir, readFile, writeFile } from 'node:fs/promises'
import { join, resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { parseArgs } from 'node:util'
import { fileURLToPath, pathToFileURL } from 'node:url'
import { withBrowser } from './studio-browser.mjs'
import { preview } from 'vite'

const { values } = parseArgs({
  options: {
    stage: { type: 'string', default: 'r8' },
    url: { type: 'string' },
    acceptance: { type: 'boolean' },
    interruption: { type: 'string' },
    output: {
      type: 'string',
      default: fileURLToPath(new URL('../../artifacts/gate3b-r/browser/', import.meta.url)),
    },
  },
})
const { stage } = values
assert.ok(['m1', 'm2', 'r8'].includes(stage), 'Use --stage m1, m2 or r8.')
const output = resolve(values.output)
const projection = values.interruption ? pathToFileURL(resolve(values.interruption) + '/')
  : new URL('../../artifacts/gate3b-r/projection/', import.meta.url)
const acceptancePlugin = {
  name: 'acceptance-projection',
  async configurePreviewServer(server) {
    const files = new Map()
    for (const name of ['gate3b-integrated.json', 'commit-index.gz'])
      files.set('/studio/' + name, await readFile(new URL(name, projection)))
    server.middlewares.use((req, res, next) => {
      if (!files.has(req.url)) return next()
      res.setHeader('Content-Type', req.url.endsWith('.gz') ? 'application/gzip' : 'application/json')
      res.end(files.get(req.url))
    })
  },
}
const service = values.url ? null : await preview({
  root: fileURLToPath(new URL('../', import.meta.url)),
  plugins: values.acceptance || values.interruption ? [acceptancePlugin] : [],
  preview: { host: '127.0.0.1', port: 4197, strictPort: true },
})
const url = new URL('#/workspace', values.url ?? service.resolvedUrls.local[0]).href
const viewports = [{ width: 1440, height: 900 }, { width: 1920, height: 1080 }, {width:2560,height:1440}]
const routes = ['workspace', 'simulation', 'design', 'amhs', 'process', 'rtd', 'verification', 'what-if', 'analysis', 'reports']
const camera = '[aria-label="Camera view"]'
const viewport = '[data-viewport]'
const checks = []

try {
await mkdir(output, { recursive: true })
for (const { width, height } of viewports) {
  const size = `${width}x${height}`
  await withBrowser(width, height, async page => {
    const workspace = { size, checks: [], screenshots: [] }
    checks.push(workspace)
    await step(workspace, 'Workspace opens with actual objects and no page overflow', async () => {
      await page.navigate(url)
      await page.waitFor(() => document.querySelectorAll('[data-object-id]').length > 0)
      assert.equal(await page.evaluate(() => innerWidth), width)
      assert.equal(await page.evaluate(() => innerHeight), height)
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth &&
        document.documentElement.scrollHeight <= innerHeight), 'The application should scroll inside its panels.')
      assert.match(await page.evaluate(() => document.body.innerText), /FabTwin\s+Digital Twin Studio/i)
      await page.waitFor(selector => !!document.querySelector(selector), viewport)
    })
    if (stage !== 'm1') {
      await step(workspace, 'WebGL viewport renders the committed data scene', async () => {
        await page.waitFor(() => Number(document.querySelector('[data-scene-status="ready"] canvas')?.dataset.drawCalls) > 0)
        workspace.scene = await page.evaluate(() => {
          const canvas = document.querySelector('[data-viewport] canvas')
          const context = canvas?.getContext('webgl2')
          const rendererInfo = context?.getExtension('WEBGL_debug_renderer_info')
          return { pixelWidth: canvas?.width, pixelHeight: canvas?.height, webgl2: !!context,
            renderer: rendererInfo && context.getParameter(rendererInfo.UNMASKED_RENDERER_WEBGL),
            drawCalls: Number(canvas.dataset.drawCalls), triangles: Number(canvas.dataset.triangles) }
        })
        assert.ok(workspace.scene.pixelWidth > 100 && workspace.scene.pixelHeight > 100 && workspace.scene.webgl2)
      })
    }
    workspace.performance = await page.evaluate(() => {
      const navigation = performance.getEntriesByType('navigation')[0]
      const resources = performance.getEntriesByType('resource')
      return {
        navigationLoadMilliseconds: navigation.loadEventEnd,
        workspaceReadyMilliseconds: performance.now(),
        resourceCount: resources.length,
        transferredBytes: resources.reduce((bytes, resource) => bytes + resource.transferSize, navigation.transferSize),
      }
    })
    await capture(page, workspace, `${stage}-workspace-${size}.png`)

    if (values.interruption) {
      await step(workspace, 'R1-18 · Chamber fault links to its recorded parent and wafer at commit 95', async () => {
        await page.click('.replay-scrubber button','Evidence monitor')
        await page.click('.pane-tabs button','Faults & recovery')
        await page.click('[data-incident="fact/95/0"]')
        await page.waitFor(() => document.querySelector('.incident-detail')?.innerText.includes('ChamberFaultRaised') &&
          document.querySelector('[data-linked="fact/92/0"]')?.innerText.includes('Recorded parent'))
        await capture(page, workspace, `incident-${size}.png`)
        await page.click('[data-incident-wafer="wafer-a"]')
        await page.waitFor(() => document.querySelector('[data-inspector-object="wafer-a"]') &&
          document.querySelector('canvas')?.dataset.focusAnchor === 'etch-a/ch-a' &&
          document.querySelector('[data-frame-time]')?.dataset.frameTime === '45' &&
          document.querySelector('.replay-scrubber label input')?.value === '95')
        await capture(page, workspace, `incident-wafer-${size}.png`)
      })
      workspace.console = [...page.consoleMessages]
      assert.deepEqual(workspace.console.filter(m => m.severity === 'error'), [])
      return
    }

    await step(workspace, 'Search and equipment selection update the inspector', async () => {
      const search = '[aria-label="Search objects"]'
      await page.click(search)
      await page.command('Input.insertText', { text: 'litho-01' })
      await selectObject(page, 'litho-01')
      assert.match(await page.evaluate(() => document.querySelector('[data-inspector-object]').innerText), /litho-01/i)
      await page.click(search)
      await chord(page, 'a', 'KeyA', 2)
      await chord(page, 'Backspace', 'Backspace')
      await page.waitFor(() => !document.querySelector('[aria-label="Search objects"]').value)
    })
    await step(workspace, 'OHT and Lot identities resolve to the same shared inspector', async () => {
      for (const id of ['oht-1', 'lot-a001']) {
        await selectObject(page, id)
        const text = await page.evaluate(() => document.querySelector('[data-inspector-object]').innerText.toLowerCase())
        assert.ok(text.includes(id), `The inspector should expose the actual domain ID ${id}.`)
        if (id === 'oht-1') assert.match(text, /transport history/)
        else assert.equal(await page.evaluate(() => document.querySelectorAll('.mini-route li').length), 12)
      }
      await selectObject(page, 'litho-01')
    })
    await step(workspace, 'Favorite filters the object tree and can be removed', async () => {
      await page.click('[aria-label="Add favorite"]')
      await page.click('[aria-label="Object views"] button', 'Favorites')
      assert.deepEqual(await page.evaluate(() => [...document.querySelectorAll('[data-object-id]')].map(node => node.dataset.objectId)), ['litho-01'])
      await page.click('[aria-label="Remove favorite"]')
      await page.waitFor(() => document.querySelectorAll('[data-object-id]').length === 0)
      await page.click('[aria-label="Object views"] button', 'Objects')
      await page.waitFor(() => !!document.querySelector('[data-object-id="litho-01"]'))
    })
    await step(workspace, 'Every module route works and selection persists', async () => {
      for (const route of [...routes.slice(1), routes[0]]) {
        await page.click(`a[href="#/${route}"]`)
        await page.waitFor(expected => location.hash === expected &&
          document.querySelector(`a[href="${expected}"]`)?.getAttribute('aria-current') === 'page', `#/${route}`)
      }
      await page.waitFor(() => !!document.querySelector('[data-inspector-object="litho-01"]'))
    })
    await step(workspace, 'Workspace layout, evidence and split modes are functional', async () => {
      const tab = '[aria-label="Workspace views"] button'
      await page.click(tab, 'Layout')
      await page.waitFor(() => !document.querySelector('[data-viewport]') &&
        document.querySelector('[aria-label="Workspace views"] [aria-pressed="true"]').textContent.trim() === 'Layout')
      await page.click(tab, 'Run Evidence')
      await page.waitFor(() => document.querySelector('[aria-label="Workspace views"] [aria-pressed="true"]').textContent.trim() === 'Run Evidence')
      await page.click(tab, 'Fab View')
      await page.click('[aria-label="Split workspace"]')
      await page.waitFor(() => !!document.querySelector('.viewport-split-side'))
      await page.click('[aria-label="Split workspace"]')
      await page.waitFor(() => !document.querySelector('.viewport-split-side'))
    })
    await step(workspace, 'Side panels collapse and the timeline handle resizes', async () => {
      for (const panel of ['object tree', 'inspector']) {
        await page.click(`[aria-label="Collapse ${panel}"]`)
        await page.click(`[aria-label="Expand ${panel}"]`)
      }
      const separator = '[aria-label="Resize timeline"]'
      const hit = await page.point(separator)
      const handle = { x: hit.x, y: hit.y - 2 }
      await drag(page, handle, { x: handle.x, y: handle.y - 36 })
      await page.waitFor(origin => document.querySelector('[aria-label="Resize timeline"]').getBoundingClientRect().y < origin - 12, handle.y)
    })
    await step(workspace, 'Timeline opens a real committed event', async () => {
      await page.click('[aria-label="Timeline views"] button', 'Event log')
      const id = await page.waitFor(() => document.querySelector('[data-event-id]')?.dataset.eventId)
      const selected = `[data-event-id=${JSON.stringify(id)}]`
      await page.click(selected)
      await page.waitFor(value => {
        const row = document.querySelector(value)
        return row?.classList.contains('is-selected') &&
          !!document.querySelector('[aria-label="Selected event evidence"]')
      }, selected)
    })
    await step(workspace, 'Archive playback, pause, speed and rewind are independent of live control', async () => {
      assert.ok(await page.evaluate(() => [...document.querySelectorAll('button')].some(b=>b.textContent==='Live run' && b.disabled && b.title)))
      await page.click('[aria-label="Rewind to start"]')
      await page.waitFor(() => document.querySelector('[data-frame-time]')?.dataset.frameTime === '0')
      await page.click('[aria-label="Play replay"]')
      await page.waitFor(() => Number(document.querySelector('[data-frame-time]')?.dataset.frameTime) > 5)
      await page.click('[aria-label="Pause replay"]')
      await page.waitFor(() => !!document.querySelector('[aria-label="Play replay"]'))
      const position = () => page.evaluate(() => Number(document.querySelector('[data-frame-time]').dataset.frameTime))
      const paused = await position()
      await delay(300)
      assert.equal(await position(), paused)
      await page.evaluate(() => {
        const control = document.querySelector('[aria-label="Replay speed"]')
        control.value = '4'
        control.dispatchEvent(new Event('change',{bubbles:true}))
      })
      await page.click('[aria-label="Play replay"]')
      await page.waitFor(start => Number(document.querySelector('[data-frame-time]').dataset.frameTime) > start + 100, paused)
      await page.click('[aria-label="Pause replay"]')
      await page.click('[aria-label="Last commit"]')
    })
    if (stage !== 'm1') {
      await step(workspace, 'Selecting a scene object updates the engineering inspector', async () => {
        await page.click('[aria-label="Select 3D object LITHO-01" i]')
        await page.waitFor(() => !!document.querySelector('[data-inspector-object="litho-01"]') &&
          !!document.querySelector('[data-scene-status="ready"][data-selected-object="litho-01"]'))
      })
      await step(workspace, 'Scene selection, camera, orbit, pan, zoom and layers respond', async () => {
        await selectObject(page, 'litho-01')
        await page.waitFor(() => !!document.querySelector('[data-scene-status="ready"][data-selected-object="litho-01"]'))
        await page.click('[aria-label="Focus selection"]')
        const modeChange = await page.evaluate(selector => {
          const control = document.querySelector(selector)
          if (!(control instanceof HTMLSelectElement)) return null
          control.focus()
          const index = [...control.options].findIndex(option => option.value === 'top')
          return { index, mode: control.value }
        }, camera)
        assert.ok(modeChange && modeChange.index >= 0, 'The camera offers a Top view.')
        await chord(page, 'Home', 'Home')
        for (let index = 0; index < modeChange.index; index++)
          await chord(page, 'ArrowDown', 'ArrowDown')
        await page.waitFor(() => !!document.querySelector('[data-scene-status="ready"][data-camera-mode="top"]'))
        const clip = await sceneClip(page)
        const beforeZoom = digest(await page.screenshot(undefined, clip))
        const position = await page.point('[data-viewport] canvas')
        await page.command('Input.dispatchMouseEvent', { type: 'mouseWheel', deltaX: 0, deltaY: -130, ...position })
        await actualSceneChange(page, clip, beforeZoom, 'wheel zoom')
        await page.click('[aria-label="Reset camera"]')
        await page.click('[aria-label="Orbit controls"]')
        const beforeOrbit = digest(await page.screenshot(undefined, clip))
        await drag(page, position, { x: position.x + 65, y: position.y + 40 })
        await actualSceneChange(page, clip, beforeOrbit, 'orbital camera drag')
        await page.click('[aria-label="Pan controls"]')
        const beforePan = digest(await page.screenshot(undefined, clip))
        await drag(page, position, { x: position.x - 45, y: position.y + 20 })
        await actualSceneChange(page, clip, beforePan, 'camera pan')
        await page.click('[aria-label="Layers"]')
        const original = await page.evaluate(() => document.querySelector('[data-visible-layers]').dataset.visibleLayers)
        const layer = 'label:has(input[type="checkbox"])'
        await page.click(layer, 'OHT vehicles')
        await page.waitFor(previous => document.querySelector('[data-visible-layers]').dataset.visibleLayers !== previous, original)
        await page.click(layer, 'OHT vehicles')
        await page.waitFor(previous => document.querySelector('[data-visible-layers]').dataset.visibleLayers === previous, original)
        await page.click('[aria-label="Layers"]')
        await page.click('[aria-label="Reset camera"]')
      })
      await step(workspace, 'Fullscreen expands the viewport and returns to the engineering layout', async () => {
        await page.click('[aria-label="Enter fullscreen"]')
        await page.waitFor(() => {
          const scene = document.querySelector('[data-scene-status="ready"][data-fullscreen="true"]')
          if (!scene) return false
          const bounds = scene.getBoundingClientRect()
          return bounds.width >= innerWidth - 2 && bounds.height >= innerHeight - 2
        })
        await page.click('[aria-label="Exit fullscreen"]')
        await page.waitFor(() => !!document.querySelector('[data-scene-status="ready"][data-fullscreen="false"]'))
      })
      await capture(page, workspace, `${stage}-litho-01-${size}.png`)
      await step(workspace, 'Wafer history, same-time commits, physical anchor and transaction evidence', async () => {
        await page.click('[aria-label="Reset camera"]')
        for (const id of ['foup-1','foup-1-w01']) {
          await page.click('[aria-label="Search objects"]')
          await chord(page,'a','KeyA',2)
          await page.command('Input.insertText', {text:id})
          await selectObject(page,id)
        }
        await page.click('.trace-history summary')
        const archive = await page.evaluate(async () => {
          const data = await (await fetch('/studio/gate3b-integrated.json')).json()
          const history = data.replay['foup-1-w01']
          const entry = history.find(key => key.status === 'ChamberSlot')
          const returned = history.find(key => key.sequence > entry.sequence && key.status === 'CarrierSlot')
          return { run: data.scenario.runId, entry: entry.sequence, returned: returned.sequence }
        })
        workspace.archive = archive
        await page.click('[data-transition="' + archive.entry + '"]')
        await page.waitFor(() => document.querySelector('canvas')?.dataset.focusAnchor === 'clean-01/ch-a')
        await page.click('[aria-label="Next commit"]')
        await page.waitFor(() => document.querySelector('[data-inspector-object]').innerText.includes('Processing · R-CLEAN-A') &&
          document.querySelector('[data-frame-time]').dataset.frameTime === '32')
        await capture(page, workspace, `${stage}-wafer-${size}.png`)
        await page.click('[aria-label="Previous commit"]')
        await page.waitFor(() => !document.querySelector('[data-inspector-object]').innerText.includes('Processing · R-CLEAN-A'))
        await page.click('.replay-scrubber button','Evidence monitor')
        await page.waitFor(() => document.querySelector('.commit-evidence').innerText.includes('material.wafer-transfer-completed'))
        await page.click('.pane-tabs button','Transactions')
        await page.waitFor(() => !!document.querySelector('.commit-evidence details'))
        await page.click('.pane-tabs button','Faults & recovery')
        await page.waitFor(() => document.querySelector('.commit-evidence h1')?.innerText.includes('Faults'))
        await page.click('.pane-tabs button','Back to view')
        await page.click('[data-transition="' + archive.returned + '"]')
        await page.waitFor(() => document.querySelector('canvas')?.dataset.focusAnchor === 'foup-1')
      })
    }
    workspace.console = [...page.consoleMessages]
    assert.deepEqual(workspace.console.filter(message => message.severity === 'error'), [], 'Browser logged errors.')
  })
}

await writeFile(join(output, `${stage}-browser-verification.json`), JSON.stringify({ stage, url, viewports: checks }, null, 2) + '\n')
for (const entry of checks) console.log(`${stage} ${entry.size}: ${entry.checks.length} checks, ${entry.screenshots.length} screenshots, no console errors`)
} finally {
  await service?.close()
}

async function step(report, label, action) {
  try {
    await action()
    report.checks.push(label)
  } catch (error) {
    throw new Error(`${report.size} · ${label}: ${error.message}`, { cause: error })
  }
}

async function capture(page, report, name) {
  const image = await page.screenshot(join(output, name))
  assert.ok(image.length > 10_000, 'Capture should contain the rendered workspace.')
  report.screenshots.push({ file: name, bytes: image.length, sha256: digest(image) })
  console.log(`Captured ${name} (${image.length} bytes)`)
}

async function selectObject(page, id) {
  await page.click(`[data-object-id=${JSON.stringify(id)}]`)
  await page.waitFor(value => [...document.querySelectorAll('[data-inspector-object]')].some(node => node.dataset.inspectorObject === value), id)
}

async function chord(page, key, code, modifiers = 0) {
  const windowsVirtualKeyCode = { KeyA: 65, Backspace: 8, Home: 36, ArrowDown: 40 }[code]
  for (const type of ['keyDown', 'keyUp'])
    await page.command('Input.dispatchKeyEvent', { type, key, code, modifiers, windowsVirtualKeyCode })
}

async function drag(page, from, to) {
  await page.command('Input.dispatchMouseEvent', { type: 'mouseMoved', pointerType: 'mouse', ...from })
  await page.command('Input.dispatchMouseEvent', { type: 'mousePressed', pointerType: 'mouse', button: 'left', buttons: 1, clickCount: 1, ...from })
  for (let fraction = 0.2; fraction <= 1; fraction += 0.2) {
    await page.command('Input.dispatchMouseEvent', {
      type: 'mouseMoved', pointerType: 'mouse', button: 'left', buttons: 1,
      x: from.x + (to.x - from.x) * fraction, y: from.y + (to.y - from.y) * fraction,
    })
  }
  await page.command('Input.dispatchMouseEvent', { type: 'mouseReleased', pointerType: 'mouse', button: 'left', buttons: 0, clickCount: 1, ...to })
}

async function sceneClip(page) {
  return page.evaluate(() => {
    const { left, top, width, height } = document.querySelector('[data-viewport] canvas').getBoundingClientRect()
    return { x: Math.ceil(left + width * 0.15), y: Math.ceil(top + height * 0.15), width: Math.floor(width * 0.64), height: Math.floor(height * 0.64) }
  })
}

async function actualSceneChange(page, clip, previous, operation) {
  await delay(250)
  assert.notEqual(digest(await page.screenshot(undefined, clip)), previous, `The rendered scene should change after ${operation}.`)
}

function digest(buffer) { return createHash('sha256').update(buffer).digest('hex') }
