import assert from 'node:assert/strict'
import {withBrowser} from './studio-browser.mjs'

const base = 'http://127.0.0.1:' + Number(process.argv[2] || 7319)
await withBrowser(1280, 900, async page => {
  const choose = async code => {
    await page.click('.ls-settings')
    await page.click('#ls-language button[lang="' + code + '"]')
    await page.waitFor(value => document.documentElement.lang === value &&
      !document.querySelector('#ls-language:popover-open'), code)
  }
  await page.navigate(base + '/live')
  await page.waitFor(() => document.querySelector('#scenario')?.value === 'single')
  await page.evaluate(() => {
    const select = document.querySelector('#scenario')
    select.value = 'manual'
    select.dispatchEvent(new Event('change', {bubbles:true}))
  })
  await choose('zh-CN')
  assert.equal(await page.evaluate(() => document.querySelector('#scenario option:checked').text), '我的第一个晶圆批次')
  await choose('ja')
  assert.equal(await page.evaluate(() => document.querySelector('#scenario option:checked').text), '初めてのウェーハロット')
  await page.navigate(base + '/live?reload=1')
  await page.waitFor(() => document.querySelector('h1')?.textContent === 'リアルタイムシミュレーション')
  await choose('en')
  assert.equal(await page.evaluate(() => document.querySelector('h1').textContent), 'Live simulation')

  // Inspect an existing session without sending any simulation commands.
  const sessions = await (await fetch(base + '/api/sessions')).json()
  const run = sessions.find(s => s.status === 'Ready') ?? sessions.find(s => s.status === 'Archived')
  if (run) {
    await page.navigate(base + '/live#' + run.id)
    await page.waitFor(() => document.querySelector('.ls-tree') && document.querySelector('canvas'))
    const state = () => page.evaluate(() => [location.hash,document.querySelector('main').dataset.commit])
    const before = await state()
    await page.evaluate(() => { window.initialCanvas = document.querySelector('canvas') })
    await choose('zh-CN')
    assert.equal(await page.evaluate(() => document.querySelector('[data-panel=production]').textContent), '生产')
    await choose('ja')
    assert.equal(await page.evaluate(() => document.querySelector('[data-panel=production]').textContent), '生産')
    assert.deepEqual(await state(), before)
    assert.ok(await page.evaluate(() => window.initialCanvas === document.querySelector('canvas')))
    console.log('Session and viewport preserved')
  }
  console.log('Language switching and persistence passed')
})
