const { chromium, expect } = require('@playwright/test');
const { parseArgs } = require('node:util');
const { createHash } = require('node:crypto');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { loadFixture, startServer, bearer } = require('./run-navigation-benchmark');

async function main() {
  const { values: v } = parseArgs({ options: { fixture: { type: 'string', multiple: true }, server: { type: 'string' }, revision: { type: 'string' }, output: { type: 'string' }, cycles: { type: 'string', default: '10' }, 'timeout-ms': { type: 'string', default: '30000' } } });
  const cycles = Number(v.cycles), timeout = Number(v['timeout-ms']);
  if (!v.fixture?.length || !v.server || !v.output || !/^[a-f0-9]{40}$/.test(v.revision ?? '') || !Number.isSafeInteger(cycles) || cycles < 2 || !Number.isSafeInteger(timeout) || timeout < 1) throw Error('Provide --fixture (repeatable), --server, --revision SHA, --output, and optionally --cycles >= 2 and --timeout-ms');
  const hash = async f => createHash('sha256').update(await fs.readFile(f)).digest('hex');
  const dll = path.resolve(v.server);
  const result = { status: 'running', startedAt: new Date().toISOString(), environment: { revision: v.revision, serverSha256: await hash(dll), frontendSha256: await hash(path.join(path.dirname(dll), 'wwwroot/editor.js')), node: process.version, playwright: require('playwright/package.json').version, os: os.platform(), osRelease: os.release(), cpu: os.cpus()[0].model, viewport: { width: 1500, height: 1000 }, cycles, timeout }, series: [] };
  await fs.writeFile(v.output, '', { flag: 'wx' });
  const save = () => fs.writeFile(v.output, JSON.stringify(result, null, 2) + '\n');
  let browser;
  try {
    browser = await chromium.launch(); result.environment.browser = browser.version();
    for (const dir of v.fixture) {
      const fixture = await loadFixture(path.resolve(dir));
      const series = { fixture: fixture.identity, samples: [] }; result.series.push(series);
      const server = await startServer(dll, fixture.database);
      const context = await browser.newContext({ locale: 'ru-RU', viewport: result.environment.viewport, serviceWorkers: 'block' });
      try {
        const page = await context.newPage(); page.setDefaultTimeout(timeout);
        const cdp = await context.newCDPSession(page); await cdp.send('Network.enable');
        const active = new Map(), events = []; series.events = events;
        cdp.on('Network.requestWillBeSent', e => { const url = new URL(e.request.url); if (!url.pathname.startsWith('/api/v1/documents/' + fixture.identity.documentId)) return; const item = { id: e.requestId, path: url.pathname, startedAt: Date.now(), sse: url.pathname.endsWith('/events') }; active.set(e.requestId, item); events.push({ ...item, type: 'start' }); });
        for (const type of ['loadingFinished', 'loadingFailed']) cdp.on('Network.' + type, e => { const item = active.get(e.requestId); if (item) { active.delete(e.requestId); events.push({ id: e.requestId, type, at: Date.now(), error: e.errorText }); } });
        const counts = () => ({ subscriptions: [...active.values()].filter(x => x.sse).length, requests: [...active.values()].filter(x => !x.sse).length });
        const settle = async expected => { const until = Date.now() + timeout; while (Date.now() < until) { const c = counts(); if (c.subscriptions === expected && c.requests === 0) return c; await new Promise(resolve => setTimeout(resolve, 50)); } throw Error('Timed out waiting for active document requests: ' + JSON.stringify(counts())); };
        const memory = async () => { await cdp.send('HeapProfiler.collectGarbage'); return { heap: await cdp.send('Runtime.getHeapUsage'), dom: await cdp.send('Memory.getDOMCounters') }; };
        await page.goto(server.url + '/', { waitUntil: 'domcontentloaded' });
        await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer); await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
        const link = page.locator(`a[data-navigation][href="/documents/${fixture.identity.documentId}"]`);
        await expect(link).toBeVisible({ timeout });
        series.initial = { counts: await settle(0), memory: await memory() };
        for (let i = 0; i < cycles; i++) {
          const start = Date.now(); await link.click();
          await expect(page.locator(`#screen-boundary [data-visual-node="${fixture.screens[0].probeNodeId}"] > .visual-surface`)).toHaveText(fixture.screens[0].name, { timeout });
          const open = await settle(1); const openMs = Date.now() - start;
          await page.locator('#editor-view a[data-navigation][href="/"]').click(); await expect(link).toBeVisible({ timeout });
          const closed = await settle(0); const after = await memory();
          series.samples.push({ cycle: i + 1, openMs, open, closed, after }); await save();
          console.log(fixture.identity.shape.name, i + 1, JSON.stringify(closed), after.heap.usedSize);
        }
      } finally { await context.close(); await server.close(); }
    }
    result.status = 'complete';
  } catch (e) { result.status = 'failed'; result.error = e.stack; throw e; }
  finally { await browser?.close(); result.finishedAt = new Date().toISOString(); await save(); }
}
main().catch(e => { console.error(e); process.exitCode = 1; });
