import { spawn } from 'node:child_process'
import { existsSync } from 'node:fs'
import { mkdtemp, readFile, realpath, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { basename, dirname, join } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'

const standardBrowsers = [
  'C:/Program Files/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
  '/usr/bin/google-chrome',
  '/usr/bin/chromium',
]
const profilePrefix = 'fabtwin-studio-browser-'

export async function withBrowser(width, height, run) {
  const executable = process.env.FABTWIN_CHROME_PATH ?? standardBrowsers.find(existsSync)
  if (!executable) throw new Error('Set FABTWIN_CHROME_PATH to an installed Chrome or Chromium executable.')
  const profile = await mkdtemp(join(tmpdir(), profilePrefix))
  const browser = spawn(executable, [
    '--headless=new', '--disable-background-networking', '--no-first-run', '--no-default-browser-check',
    '--remote-debugging-address=127.0.0.1', '--remote-debugging-port=0',
    '--use-angle=swiftshader', '--enable-unsafe-swiftshader', `--user-data-dir=${profile}`,
    'about:blank',
  ], { stdio: 'ignore', windowsHide: true })
  const browserClosed = new Promise(resolve => browser.once('close', resolve))
  let launchError
  browser.once('error', error => { launchError = error })
  let page
  try {
    const port = await eventually(async () => {
      if (launchError) return { error: launchError }
      if (browser.exitCode !== null) return { error: new Error(`Chrome exited with code ${browser.exitCode}`) }
      try {
        const port = Number((await readFile(join(profile, 'DevToolsActivePort'), 'utf8')).split('\n')[0])
        return port > 0 ? { port } : null
      } catch {
        return null
      }
    }, 'Chrome DevTools port', 20_000)
    if (port.error) throw port.error
    const targets = await (await fetch(`http://127.0.0.1:${port.port}/json/list`)).json()
    const target = targets.find(item => item.type === 'page')
    if (!target) throw new Error('Chrome did not expose a page target.')
    page = new ChromePage(target.webSocketDebuggerUrl)
    await page.open(width, height)
    return await run(page)
  } finally {
    if (page) await page.close()
    if (browser.exitCode === null && !browser.killed) browser.kill()
    await Promise.race([browserClosed, delay(2_000, undefined, { ref: false })])
    const absoluteProfile = await realpath(profile)
    if (dirname(absoluteProfile) === await realpath(tmpdir()) && basename(absoluteProfile).startsWith(profilePrefix))
      await rm(absoluteProfile, { recursive: true, force: true, maxRetries: 4, retryDelay: 200 }).catch(() => {})
  }
}

class ChromePage {
  #socket
  #requests = new Map()
  #nextId = 1
  #messages = []

  constructor(url) {
    this.#socket = new WebSocket(url)
    this.#socket.addEventListener('message', ({ data }) => {
      const message = JSON.parse(data)
      if (message.id) {
        const request = this.#requests.get(message.id)
        if (!request) return
        this.#requests.delete(message.id)
        if (message.error) request.reject(new Error(message.error.message))
        else request.resolve(message.result)
        return
      }
      if (message.method === 'Runtime.exceptionThrown')
        this.#messages.push({ severity: 'error', text: message.params.exceptionDetails.exception?.description ?? message.params.exceptionDetails.text })
      if (message.method === 'Runtime.consoleAPICalled' && ['error', 'warning'].includes(message.params.type))
        this.#messages.push({ severity: message.params.type, text: message.params.args.map(arg => arg.value ?? arg.description).join(' ') })
      if (message.method === 'Log.entryAdded' && ['error', 'warning'].includes(message.params.entry.level))
        this.#messages.push({ severity: message.params.entry.level, text: message.params.entry.text })
    })
    this.#socket.addEventListener('close', () => {
      for (const request of this.#requests.values()) request.reject(new Error('Chrome DevTools connection closed.'))
      this.#requests.clear()
    })
  }

  async open(width, height) {
    if (this.#socket.readyState !== WebSocket.OPEN)
      await new Promise((resolve, reject) => {
        this.#socket.addEventListener('open', resolve, { once: true })
        this.#socket.addEventListener('error', () => reject(new Error('Could not connect to Chrome DevTools.')), { once: true })
      })
    await Promise.all(['Page.enable', 'Runtime.enable', 'Log.enable'].map(method => this.command(method)))
    await this.command('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false })
    await this.command('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-reduced-motion', value: 'reduce' }] })
  }

  get consoleMessages() { return this.#messages }

  async command(method, params = {}) {
    const id = this.#nextId++
    return new Promise((resolve, reject) => {
      const timeout = setTimeout(() => {
        this.#requests.delete(id)
        reject(new Error(`Chrome timed out in ${method}.`))
      }, 10_000)
      this.#requests.set(id, {
        resolve: result => { clearTimeout(timeout); resolve(result) },
        reject: error => { clearTimeout(timeout); reject(error) },
      })
      this.#socket.send(JSON.stringify({ id, method, params }))
    })
  }

  async evaluate(fn, ...args) {
    const expression = `(${fn.toString()})(...${JSON.stringify(args)})`
    const { result, exceptionDetails } = await this.command('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true })
    if (exceptionDetails) throw new Error(exceptionDetails.exception?.description ?? exceptionDetails.text)
    return result.value
  }

  async navigate(url) {
    const { errorText } = await this.command('Page.navigate', { url })
    if (errorText) throw new Error(errorText)
    await this.waitFor(address => location.href === address && document.readyState === 'complete', url)
    await this.evaluate(() => document.fonts.ready.then(() => true))
  }

  waitFor(fn, ...args) {
    return eventually(() => this.evaluate(fn, ...args).catch(() => false), 'browser UI condition')
  }

  async point(selector, accessibleName) {
    return this.waitFor((value, name) => {
      const element = [...document.querySelectorAll(value)].find(candidate => name == null ||
        (candidate.getAttribute('aria-label') ?? candidate.textContent.trim()) === name)
      if (!element) return null
      element.scrollIntoView({ block: 'nearest', inline: 'nearest' })
      const { width, height, left, top } = element.getBoundingClientRect()
      if (width <= 0 || height <= 0) return null
      for (const [horizontal, vertical] of [[0.5, 0.5], [0.4, 0.45], [0.6, 0.45], [0.4, 0.6], [0.6, 0.6]]) {
        const x = left + width * horizontal
        const y = top + height * vertical
        if (element.contains(document.elementFromPoint(x, y))) return { x, y }
      }
      return null
    }, selector, accessibleName)
  }

  async click(selector, accessibleName) {
    const point = await this.point(selector, accessibleName)
    await this.command('Input.dispatchMouseEvent', { type: 'mousePressed', button: 'left', clickCount: 1, ...point })
    await this.command('Input.dispatchMouseEvent', { type: 'mouseReleased', button: 'left', clickCount: 1, ...point })
  }

  async screenshot(path, clip) {
    const { data } = await this.command('Page.captureScreenshot', {
      format: 'png', fromSurface: true, ...(clip && { clip: { ...clip, scale: 1 } }),
    })
    const image = Buffer.from(data, 'base64')
    if (path) await writeFile(path, image)
    return image
  }

  async close() {
    if (this.#socket.readyState === WebSocket.OPEN) {
      await this.command('Browser.close').catch(() => {})
      this.#socket.close()
    }
  }
}

async function eventually(check, subject, deadline = 10_000) {
  const end = Date.now() + deadline
  while (Date.now() < end) {
    const result = await check()
    if (result) return result
    await delay(100)
  }
  throw new Error(`Timed out waiting for ${subject}.`)
}
