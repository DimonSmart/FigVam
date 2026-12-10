const { randomUUID } = require('node:crypto');
const { test, expect, bearer } = require('./fixtures');
const { createDemo } = require('./demo-overlay');

test('switches screens and pages locally, ignoring superseded reads and reconciling new revisions', async ({ page, request }) => {
  const documentId = randomUUID(), root = `/api/v1/documents/${documentId}`;
  const headers = { Authorization: `Bearer ${bearer}` };
  const sections = ['Первая', 'Вторая', 'Третья'].map(name => ({ id: randomUUID(), name }));
  const [first, second, third] = sections;
  const screens = ['A', 'B', 'C', 'D'].map(name => ({ id: randomUUID(), node: randomUUID(), name }));
  const [a, b, c, d] = screens;
  async function post(url, data) {
    const result = await request.post(url, { headers, data });
    expect(result.ok(), `${url}: ${await result.text()}`).toBeTruthy();
    return result.json();
  }
  const command = (name, data) => post(`${root}/commands/${name}`, { commandId: randomUUID(), ...data });
  await post('/api/v1/documents', { documentId, name: 'Локальная навигация' });
  for (const section of sections) await command('add-page', { pageId: section.id, name: section.name });
  for (const [screen, section] of [[a, first], [b, first], [c, second], [d, third]]) {
    await command('add-screen', { pageId: section.id, screenId: screen.id, dimensions: { width: 320, height: 240 } });
    await command('rename-screen', { screenId: screen.id, name: screen.name });
    await command('add-node', { nodeId: screen.node, parentId: screen.id, kind: 'Frame', name: `Узел ${screen.name}` });
  }
  const selectId = randomUUID();
  await command('add-node', { nodeId: selectId, parentId: a.id, kind: 'Select', name: 'Статус', properties: {
    x: { type: 'number', value: 27 },
    options: { type: 'string', value: 'draft=Черновик\npublished=Опубликован' },
    value: { type: 'string', value: 'published' }
  } });
  const colorId = randomUUID();
  const colorAdded = await command('add-node', {
    nodeId: colorId, parentId: d.node, kind: 'ColorPicker', name: 'Цвет',
    properties: { value: { type: 'string', value: '#2A446680' } }
  });
  const extraNodes = Array.from({ length: 200 }, () => randomUUID());
  let expectedRevision = colorAdded.revision;
  for (const ids of [extraNodes.slice(0, 100), extraNodes.slice(100)]) {
    const result = await command('edit-nodes', { expectedRevision, operations: ids.map(nodeId => ({
      action: 'add', nodeId, parentId: b.id, kind: 'Frame'
    })) });
    expectedRevision = result.revision;
  }
  const screenButton = screen => page.locator(`.screen-select[data-screen-id="${screen.id}"]`);
  const pageButton = section => page.locator(`.page-select[data-page-id="${section.id}"]`);
  const visual = screen => page.locator(`#screen-boundary [data-visual-node="${screen.node}"]`);
  const lastVisual = page.locator(`#screen-boundary [data-visual-node="${extraNodes.at(-1)}"]`);
  const statusNode = page.locator(`#screen-boundary [data-visual-node="${selectId}"]`);
  const status = statusNode.locator('[data-control-role="Trigger"] > button');
  const layer = screen => page.locator(`#layers [data-id="${screen.node}"]`);
  async function ready(screen) {
    await expect(screenButton(screen)).toHaveAttribute('aria-pressed', 'true');
    await expect(layer(screen)).toBeVisible();
    await expect(visual(screen)).toBeVisible();
  }

  await page.goto(`/documents/${documentId}`);
  if (await page.evaluate(() => innerWidth < 1200)) await page.setViewportSize({ width: 1280, height: 800 });
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await ready(a);
  await expect(status).toHaveAttribute('aria-label', 'Опубликован');
  await expect(page.locator('#connection-status')).toContainText('Подключено');

  const requests = [];
  page.on('request', event => {
    const url = new URL(event.url());
    if (url.pathname === root || url.pathname.startsWith(`${root}/`)) requests.push(url);
  });
  const demo = createDemo(page, 4);
  await demo.step('Переключаем экран', 'Холст и слои загружаются параллельно с вариантами, сценариями и диагностикой.');
  const delayedNodes = Promise.withResolvers();
  const nodeResponded = Promise.withResolvers();
  const delayedLayout = Promise.withResolvers();
  const layoutOffsets = new Set();
  await page.route(url => url.pathname === `${root}/screens/${b.id}/layout` && url.searchParams.get('offset') !== '0', async route => {
    const response = await route.fetch();
    layoutOffsets.add(new URL(route.request().url()).searchParams.get('offset'));
    await delayedLayout.promise;
    await route.fulfill({ response });
  });
  await page.route(url => url.pathname === `${root}/nodes` && url.searchParams.get('screenId') === b.id, async route => {
    if (route.request().method() !== 'GET') return route.continue();
    const response = await route.fetch();
    nodeResponded.resolve();
    await delayedNodes.promise;
    await route.fulfill({ response });
  }, { times: 1 });
  try {
    await screenButton(b).click();
    await nodeResponded.promise;
    await expect.poll(() => [...layoutOffsets].sort()).toEqual(['100', '200']);
    await expect(layer(b)).toHaveCount(0);
    await screenButton(a).click();
    await ready(a);
  } finally {
    delayedNodes.resolve();
    delayedLayout.resolve();
  }
  await page.unrouteAll({ behavior: 'wait' });
  await expect(visual(b)).toHaveCount(0);
  await expect(lastVisual).toHaveCount(0);
  await expect(layer(b)).toHaveCount(0);
  expect(requests.map(url => url.pathname)).not.toContain(`${root}/pages/${first.id}/screens`);

  await demo.step('Быстро меняем страницу', 'Ответ отменённого перехода не может заменить выбранный экран.');
  const delayedScreens = Promise.withResolvers();
  const screensResponded = Promise.withResolvers();
  const secondScreens = `${root}/pages/${second.id}/screens`;
  await page.route(url => url.pathname === secondScreens, async route => {
    const response = await route.fetch();
    screensResponded.resolve();
    await delayedScreens.promise;
    await route.fulfill({ response });
  }, { times: 1 });
  try {
    await pageButton(second).click();
    await screensResponded.promise;
    await pageButton(third).click();
    await ready(d);
    const color = visual(d).locator(`[data-visual-node="${colorId}"]`);
    const trigger = color.locator('[data-control-role="Trigger"] > button');
    await expect(trigger).toHaveText('#2A446680');
    await expect(trigger).toHaveAttribute('tabindex', '-1');
    await expect(trigger).toHaveAttribute('aria-expanded', 'false');
  } finally {
    delayedScreens.resolve();
  }
  await page.unrouteAll({ behavior: 'wait' });
  await expect(screenButton(c)).toHaveCount(0);
  await expect(layer(c)).toHaveCount(0);
  await expect(visual(c)).toHaveCount(0);

  await demo.step('Возвращаемся на знакомую страницу', 'Список экранов уже загружен для этой ревизии.');
  await pageButton(second).click();
  await ready(c);
  await expect(pageButton(first)).toHaveAttribute('aria-expanded', 'false');
  await expect(pageButton(second)).toHaveAttribute('aria-expanded', 'true');
  await expect(pageButton(third)).toHaveAttribute('aria-pressed', 'false');
  expect(requests.filter(url => url.pathname === secondScreens)).toHaveLength(2);
  await pageButton(first).click();
  await ready(a);
  const delayedDiagnostics = Promise.withResolvers();
  const diagnosticsRequested = Promise.withResolvers();
  await page.route(url => url.pathname === `${root}/diagnostics` && url.searchParams.get('screenId') === b.id, async route => {
    diagnosticsRequested.resolve();
    await delayedDiagnostics.promise;
    await route.continue();
  }, { times: 1 });
  try {
    await screenButton(b).click();
    await Promise.all([diagnosticsRequested.promise, ready(b)]);
    await expect(lastVisual).toBeVisible();
    await layer(b).press('Enter');
    await expect(visual(b)).toHaveAttribute('data-selected', 'true');
  } finally {
    delayedDiagnostics.resolve();
  }
  const globals = ['', '/pages', '/tokens', '/styles', '/components', '/datasets', '/profile', '/assets', '/events', '/reconnect'];
  expect(requests.map(url => url.pathname).filter(path => globals.some(suffix => path === root + suffix))).toEqual([]);
  expect(requests.filter(url => url.pathname === `${root}/pages/${first.id}/screens`)).toHaveLength(0);

  const isModelRead = (url, screen) => url.pathname === `${root}/screens/${screen.id}/layout` ||
    (url.pathname === `${root}/nodes` && url.searchParams.get('screenId') === screen.id);
  const beforeReturn = requests.length;
  await screenButton(a).click();
  await ready(a);
  await expect(status).toHaveAttribute('aria-label', 'Опубликован');
  await expect(statusNode).toHaveCSS('left', '27px');
  await screenButton(b).click();
  await ready(b);
  expect(requests.slice(beforeReturn).filter(url => isModelRead(url, a) || isModelRead(url, b))).toEqual([]);

  await demo.step('Получаем изменение документа', 'Новая ревизия обновляет сведения о страницах и экранах.');
  const before = await page.locator('#revision').textContent();
  await command('rename-page', { pageId: third.id, name: 'Обновлённая страница' });
  await command('rename-screen', { screenId: c.id, name: 'Обновлённый экран' });
  const updated = await command('set-node-property', { nodeId: selectId, property: 'value', value: { type: 'string', value: 'draft' } });
  await expect(page.locator('#revision')).not.toHaveText(before);
  await expect(page.locator('#revision')).toContainText(`ревизия ${updated.revision}`);
  await expect(screenButton(b)).toHaveAttribute('aria-pressed', 'true');
  await expect(pageButton(third)).toHaveText('Обновлённая страница');
  const afterRevision = requests.length;
  await pageButton(second).click();
  await ready(c);
  await expect(screenButton(c)).toContainText('Обновлённый экран');
  // A screen rename changes navigator metadata, not its drawing or source nodes.
  expect(requests.slice(afterRevision).filter(url => isModelRead(url, c))).toEqual([]);
  expect(requests.filter(url => url.pathname === secondScreens)).toHaveLength(3);
  await pageButton(first).click();
  await ready(a);
  await expect(status).toHaveAttribute('aria-label', 'Черновик');

  // A real node edit on the cached, inactive screen must invalidate both models.
  const changed = await command('set-node-property', { nodeId: c.node, property: 'x', value: { type: 'number', value: 31 } });
  await expect(page.locator('#revision')).toContainText(`ревизия ${changed.revision}`);
  const afterEdit = requests.length;
  await pageButton(second).click();
  await ready(c);
  await expect(visual(c)).toHaveCSS('left', '31px');
  expect(requests.slice(afterEdit).filter(url => isModelRead(url, c)).map(url => url.pathname))
    .toEqual(expect.arrayContaining([`${root}/nodes`, `${root}/screens/${c.id}/layout`]));
});
