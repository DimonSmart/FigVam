const { test, expect, bearer } = require('./fixtures');
const { performance } = require('node:perf_hooks');
const fs = require('node:fs');

const id = n => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const number = value => ({ type: 'number', value });

test('measure warm screen navigation', async ({ page, request }) => {
  test.setTimeout(300000);
  const output = process.env.FIGVAM_NAVIGATION_OUTPUT;
  if (!output) throw new Error('Set FIGVAM_NAVIGATION_OUTPUT to an absolute JSON path');
  const headers = { Authorization: `Bearer ${bearer}` };
  const documentId = id(1), pageId = id(2), screens = [id(3), id(4)];
  const nodeCount = Number(process.env.FIGVAM_BENCH_NODES_PER_SCREEN || 20);
  if (!Number.isSafeInteger(nodeCount) || nodeCount < 1 || nodeCount > 500)
    throw new Error('FIGVAM_BENCH_NODES_PER_SCREEN must be between 1 and 500');
  const base = `/api/v1/documents/${documentId}`;
  let commandId = 10000;
  async function post(url, data) {
    const response = await request.post(url, { headers, data });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  }
  let revision = 0;
  const command = async (name, data) => {
    const result = await post(`${base}/commands/${name}`, { commandId: id(commandId++), ...data });
    revision = result.revision;
    return result;
  };
  await post('/api/v1/documents', { documentId, name: 'Navigation benchmark' });
  await command('add-page', { pageId });
  for (let screen = 0; screen < screens.length; screen++) {
    await command('add-screen', { pageId, screenId: screens[screen], name: `Screen ${screen}`, dimensions: { width: 800, height: 600 } });
    for (let offset = 0; offset < nodeCount; offset += 100) {
      const operations = [];
      for (let i = offset; i < Math.min(offset + 100, nodeCount); i++) operations.push({ action: 'add', nodeId: id(100 + screen * 500 + i), parentId: screens[screen], kind: 'Text', properties: {
        x: number(20 + (i % 5) * 140), y: number(20 + Math.floor(i / 5) * 60), width: number(120), height: number(30),
        text: { type: 'string', value: `Screen ${screen} item ${i}` }
      } });
      await command('edit-nodes', { expectedRevision: revision, operations });
    }
  }
  await page.goto(`/documents/${documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  const screenButton = screen => page.locator(`#screens .screen-select[data-screen-id="${screens[screen]}"]`);
  const node = screen => page.locator(`#screen-boundary [data-visual-node="${id(100 + screen * 500)}"]`);
  await expect(node(0)).toBeVisible();
  const samples = [];
  let requests = 0;
  page.on('request', req => { if (req.url().includes('/api/v1/documents/')) requests++; });
  for (let i = 0; i < 34; i++) {
    const target = 1 - (i % 2), before = requests, start = performance.now();
    await screenButton(target).click();
    await expect(screenButton(target)).toHaveAttribute('aria-pressed', 'true');
    await expect(node(target)).toBeVisible();
    const elapsedMs = performance.now() - start;
    if (i >= 4) samples.push({ elapsedMs, requests: requests - before });
  }
  const sorted = samples.map(s => s.elapsedMs).sort((a, b) => a - b);
  fs.writeFileSync(output, JSON.stringify({ scenario: `warm switch, ${nodeCount} text nodes per screen`, samples,
    summary: { min: sorted[0], mean: sorted.reduce((a, b) => a + b, 0) / sorted.length,
      p50: (sorted[14] + sorted[15]) / 2, p95: sorted[Math.ceil(sorted.length * .95) - 1], max: sorted.at(-1) } }, null, 2));
});
