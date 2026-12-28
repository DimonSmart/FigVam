const { test, expect, bearer } = require('./fixtures');
const { fulfillLayerPage } = require('./layer-fixture');
const { randomUUID } = require('node:crypto');
const { show, renameRow, openSize} = require('./ui-panels');

async function open(page, id) {
  await page.goto(`/documents/${id}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await expect(page.locator('#editor-view')).toBeVisible();
}
async function create(request, name) {
  const id = randomUUID();
  expect((await request.post('/api/v1/documents', { headers: { Authorization: `Bearer ${bearer}` }, data: { documentId: id, name } })).ok()).toBeTruthy();
  return id;
}
async function command(page, name, data) {
  return page.evaluate(async ({ name, data, bearer }) => {
    const response = await fetch(`/api/v1${location.pathname}/commands/${name}`, {
      method: 'POST', headers: { Authorization: `Bearer ${bearer}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ commandId: crypto.randomUUID(), ...data })
    });
    if (!response.ok) throw new Error(await response.text());
    return response.json();
  }, { name, data, bearer });
}
const connected = page => expect(page.locator('#connection-status')).toContainText('Подключено');

test('Preview preserves its session on independent changes and closes it on a conflicting change', async ({ page, context, request }) => {
  const documentId = await create(request, 'Shared Preview');
  const pageId = randomUUID(), source = randomUUID(), target = randomUUID(), unrelated = randomUUID(), button = randomUUID();
  const input = randomUUID(), split = randomUUID();
  const editor = await context.newPage();
  await open(editor, documentId);
  await command(editor, 'add-page', { pageId });
  for (const screenId of [source, target, unrelated])
    await command(editor, 'add-screen', { pageId, screenId, dimensions: { width: 640, height: 480 } });
  await command(editor, 'add-node', { nodeId: button, parentId: source, kind: 'Button' });
  await command(editor, 'add-node', { nodeId: split, parentId: target, kind: 'Frame', properties: {
    x: { type: 'number', value: 160 }, width: { type: 'number', value: 400 }, height: { type: 'number', value: 200 },
    layout: { type: 'enum', value: 'Split' }
  } });
  for (let index = 0; index < 2; index++)
    await command(editor, 'add-node', { nodeId: randomUUID(), parentId: split, kind: 'Frame' });
  await command(editor, 'add-node', { nodeId: input, parentId: target, kind: 'TextInput' });
  await command(editor, 'create-scenario', { scenario: {
    id: randomUUID(), screenId: source, nodeId: button, event: 0, actions: [{ type: 'navigate', screenId: target }]
  } });

  const sessions = `/api/v1/documents/${documentId}/preview/sessions`;
  const headers = { Authorization: `Bearer ${bearer}` };
  const nextSession = () => page.waitForResponse(response =>
    new URL(response.url()).pathname === sessions && response.request().method() === 'POST');
  async function opened(responsePromise) {
    const response = await responsePromise;
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  }
  async function expectClosed(sessionId) {
    await expect.poll(async () => {
      const response = await request.get(`${sessions}/${sessionId}`, { headers });
      return response.status();
    }).toBe(404);
  }
  const sourceView = page.locator(`#preview-viewport [data-preview-screen="${source}"]`);
  const targetView = page.locator(`#preview-viewport [data-preview-screen="${target}"]`);
  const field = targetView.locator(`[data-visual-node="${input}"] input`);
  const splitter = targetView.locator(`[data-splitter="${split}"]`);
  const back = page.getByRole('button',{name:'Назад',exact:true});
  async function navigate() {
    await sourceView.locator(`[data-visual-node="${button}"] button`).click();
    await expect(targetView).toBeVisible();
    await expect(back).toBeEnabled();
  }

  await open(page, documentId);
  await page.locator(`#screens .screen-select[data-screen-id="${source}"]`).click();
  await connected(page);
  const initial = nextSession();
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const current = await opened(initial);
  await navigate();

  const previousSplit = await splitter.getAttribute('aria-valuenow');
  await splitter.press('ArrowRight');
  await expect(splitter).not.toHaveAttribute('aria-valuenow', previousSplit);
  const changedSplit = await splitter.getAttribute('aria-valuenow');
  await field.fill('Retained draft');
  const { revision } = await command(editor, 'add-node', { nodeId: randomUUID(), parentId: unrelated, kind: 'Frame' });
  await expect(targetView).toHaveAttribute('data-revision', String(revision));
  await expect(field).toHaveValue('Retained draft');
  await expect(field).toBeFocused();
  await expect(splitter).toHaveAttribute('aria-valuenow', changedSplit);
  await expect(back).toBeEnabled();
  const advanced = await request.get(`${sessions}/${current.sessionId}`, { headers });
  expect(advanced.ok(), await advanced.text()).toBeTruthy();
  expect((await advanced.json()).preview.revision).toBe(revision);

  await back.click();
  await expect(sourceView).toHaveAttribute('data-revision', String(revision));
  await navigate();

  const replacement = nextSession();
  const changedNode = randomUUID();
  const conflict = await command(editor, 'add-node', { nodeId: changedNode, parentId: target, kind: 'Frame' });
  const next = await opened(replacement);
  expect(next.preview.revision).toBe(conflict.revision);
  expect(next.sessionId).not.toBe(current.sessionId);
  await expectClosed(current.sessionId);
  await expect(sourceView).toHaveAttribute('data-revision', String(conflict.revision));
  await expect(back).toBeDisabled();
  await navigate();
  await expect(targetView.locator(`[data-visual-node="${changedNode}"]`)).toBeVisible();
  await expect(field).toHaveValue('');
  await expect(splitter).toHaveAttribute('aria-valuenow', previousSplit);

  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await expect(targetView).toHaveCount(0);
  await expectClosed(next.sessionId);
});

test('two clients converge through authenticated events while local commands retain the displayed cursor', async ({ page, context, request }) => {
  const id = await create(request, 'Shared');
  const second = await context.newPage();
  const subscriptions = [];
  second.on('request', request => { if (request.url().includes('/events?')) subscriptions.push(request); });
  await open(page, id); await open(second, id); await connected(second);
  await page.getByRole('button', { name: 'Создать страницу' }).click();
  await expect(second.locator('#pages > li > .page-select')).toHaveCount(1);
  await renameRow(page.locator('#pages > li'), 'page');
  await page.getByLabel('Имя страницы', { exact: true }).fill('Renamed remotely');
  await page.getByLabel('Имя страницы', {exact:true}).press('Enter');
  await expect(second.locator('#pages > li > .page-select')).toHaveText('Renamed remotely');
  await show(second, 'screen');
  await openSize(second,'#screen-create'); await second.getByLabel('Ширина экрана').fill('640');
  await second.getByLabel('Высота экрана').fill('480');
  await second.getByRole('button', { name: 'Создать экран' }).click();
  await expect(page.locator('#screens button.screen-select')).toContainText('640 × 480');
  await expect(second.locator('#revision')).toHaveText(await page.locator('#revision').textContent());
  const screenId = await second.locator('#screens button.screen-select').getAttribute('data-screen-id');
  await page.locator('#screens button.screen-select').click();
  await connected(page);
  await command(second, 'resize-screen', { screenId, dimensions: { width: 800, height: 600 } });
  await expect(page.locator('#canvas-selection')).toHaveText('Экран: 800 × 600 uiUnit');
  await expect(page.locator('#screen-boundary')).toHaveCSS('width', '800px');
  expect(subscriptions.length).toBeGreaterThan(0);
  for (const subscription of subscriptions) {
    expect(subscription.headers().authorization).toBe(`Bearer ${bearer}`);
    expect([...new URL(subscription.url()).searchParams.keys()]).toEqual(['lastSeenRevision']);
    expect(subscription.url()).not.toContain(bearer);
  }
});

test('five open editors converge within the five-stream actor limit', async ({ page, context, request }) => {
  const id = await create(request, 'Five editors');
  const clients = [page];
  for (let index = 1; index < 5; index++) clients.push(await context.newPage());
  const captureConnections = [];
  for (const client of clients) {
    client.on('request', request => { if (request.url().endsWith('/screen-capture/providers')) captureConnections.push(request); });
    await open(client, id); await connected(client);
  }
  expect(captureConnections).toHaveLength(0);
  await command(page, 'add-page', { pageId: randomUUID() });
  for (const client of clients) {
    await expect(client.locator('#pages > li > .page-select')).toHaveCount(1);
    await expect(client.locator('#revision')).toContainText('ревизия 1');
  }
});

test('page rename retains the expanded layer tree and selection without rereading nodes; deletion clears them', async ({ page, context, request }) => {
  const id = await create(request, 'Layers'), pageId = randomUUID(), screenId = randomUUID();
  // Install the fixture before the editor caches its first layer snapshot.
  let nodeReads = 0;
  await page.route('**/nodes?*', async route => {
    nodeReads++;
    const items = [
      { id: 'root', name: 'Fixture group', kind: 'FixtureContainer', childCount: 1 },
      { id: 'child', parentId: 'root', name: 'Original fixture', kind: 'FixtureLeaf', childCount: 0 }
    ];
    await fulfillLayerPage(route, items);
  });
  await open(page, id);
  await command(page, 'add-page', { pageId });
  await command(page, 'add-screen', { pageId, screenId, dimensions: { width: 640, height: 480 } });
  const other = await context.newPage(); await open(other, id);
  await expect(page.locator('#screens button.screen-select')).toHaveCount(1);
  await expect(page.locator('#screens button.screen-select')).toHaveAttribute('aria-pressed', 'true');
  await page.locator('#layers [data-id=root] .layer-label').click();
  await page.locator('#layers [data-id=child] .layer-label').click();
  await expect(page.locator('#inspector-selection')).toContainText('Original fixture');
  const readsBeforeRename = nodeReads;
  await command(other, 'rename-page', { pageId, name: 'Remote rename' });
  await expect(page.locator('#pages > li > .page-select')).toHaveText('Remote rename');
  await expect(page.locator('#revision')).toContainText('ревизия 3');
  await expect(page.locator('#layers [data-id=child] .layer-name')).toHaveText('Original fixture');
  expect(nodeReads).toBe(readsBeforeRename);
  await expect(page.locator('#layers [data-id=child]')).toHaveAttribute('aria-selected', 'true');
  await expect(page.locator('#inspector-selection')).toContainText('Original fixture');
  await expect(page.locator('#layers [data-id=root]')).toHaveAttribute('aria-expanded', 'true');
  await command(other, 'delete-page', { pageId, expectedRevision: 3 });
  await expect(page.locator('#pages > li > .page-select')).toHaveCount(0);
  await expect(page.locator('#layers [role=treeitem]')).toHaveCount(0);
  await expect(page.locator('#inspector-selection')).toHaveText('Выберите слой.');
  await expect(page.locator('#screen-boundary')).toBeHidden();
});

test('logout cancels a held remote refresh without showing its revision or objects', async ({ page, context, request }) => {
  const id = await create(request, 'Logout'), other = await context.newPage();
  await open(page, id); await open(other, id); await connected(page);
  let release, entered;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  await page.route('**/pages?*', async route => {
    if (new URL(route.request().url()).searchParams.get('revision') === '1') { entered(); await gate; }
    await route.continue().catch(() => {});
  });
  await command(other, 'add-page', { pageId: randomUUID() });
  await held;
  await show(page, 'account'); await page.locator('#profile-signout').click();
  release();
  await expect(page.locator('#authentication')).toBeVisible();
  await expect(page.locator('#revision')).toHaveText('');
  await expect(page.locator('#pages > li > .page-select')).toHaveCount(0);
  await expect(page.locator('#connection-status')).toHaveText('');
});

test('a local command converges with a held remote refresh without regressing the cursor', async ({ page, context, request }) => {
  const id = await create(request, 'Concurrent commands'), other = await context.newPage();
  await open(page, id); await open(other, id); await connected(page);
  let release, entered, heldOnce = false;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  await page.route('**/pages?*', async route => {
    if (!heldOnce && new URL(route.request().url()).searchParams.get('revision') === '1') {
      heldOnce = true; entered(); await gate;
    }
    await route.continue().catch(() => {});
  });
  await command(other, 'add-page', { pageId: randomUUID() }); await held;
  const ack = page.waitForResponse(response => response.url().endsWith('/commands/add-page') && response.ok());
  await page.getByRole('button', { name: 'Создать страницу' }).click();
  await ack;
  release(); await connected(page);
  await expect(page.locator('#pages > li > .page-select')).toHaveCount(2);
  await expect(page.locator('#revision')).toContainText('ревизия 2');
  await expect(other.locator('#pages > li > .page-select')).toHaveCount(2);
  await expect(page.locator('#revision')).toContainText('ревизия 2');
  await expect(page.locator('#pages > li > .page-select')).toHaveCount(2);
});

test('logout during a local command leaves the next session editable', async ({ page, request }) => {
  const id = await create(request, 'New session'); await open(page, id);
  await page.getByRole('button', { name: 'Создать страницу' }).click();
  await expect(page.locator('#pages > li > .page-select')).toHaveCount(1);
  let release, entered;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  await page.route('**/commands/add-screen', async route => {
    const response = await route.fetch(); entered(); await gate;
    await route.fulfill({ response }).catch(() => {});
  });
  await show(page, 'screen');
  await openSize(page,'#screen-create'); await page.getByLabel('Ширина экрана').fill('640');
  await page.getByLabel('Высота экрана').fill('480');
  await page.getByRole('button', { name: 'Создать экран' }).click(); await held;
  await show(page, 'account'); await page.locator('#profile-signout').click();
  release(); await page.unroute('**/commands/add-screen');
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#document-list a[href="/documents/'+id+'"]').click();
  await connected(page);
  await expect(page.locator('#screens button.screen-select')).toHaveCount(1);
  await show(page, 'screen');
  await show(page, 'screen');
  await openSize(page,'#screen-create'); await page.getByLabel('Ширина экрана').fill('800');
  await page.getByLabel('Высота экрана').fill('600');
  await page.getByRole('button', { name: 'Создать экран' }).click();
  await expect(page.locator('#screens button.screen-select')).toHaveCount(2);
});

for (const mode of ['gap', 'RECONNECT_REQUIRED', 'EOF']) {
  test(`recovers after ${mode}, ignores duplicates and does not advance past an unrendered revision`, async ({ page, context, request }) => {
    const id = await create(request, mode), other = await context.newPage();
    await open(other, id);
    let streams = 0, release, staged;
    const gate = new Promise(resolve => { release = resolve; });
    const ready = new Promise(resolve => { staged = resolve; });
    await page.route('**/events?*', async route => {
      streams++;
      if (streams > 1) return route.continue();
      await gate;
      const change = revision => `data: ${JSON.stringify({ code: 'CHANGE', revision, change: { documentId: id } })}\n\n`;
      const suffix = mode === 'gap' ? change(3) : mode === 'RECONNECT_REQUIRED' ? 'data: {"code":"RECONNECT_REQUIRED"}\n\n' : '';
      await route.fulfill({ contentType: 'text/event-stream', body: change(0) + suffix });
    });
    await open(page, id);
    await expect.poll(() => streams).toBe(1);
    await other.getByRole('button', { name: 'Создать страницу' }).click();
    await expect(other.locator('#pages > li > .page-select')).toHaveCount(1);
    let pinned = false;
    await page.route('**/pages?*', async route => {
      if (new URL(route.request().url()).searchParams.get('revision') === '1' && !pinned) {
        pinned = true; staged(); await gate2;
      }
      await route.continue();
    });
    let finish; const gate2 = new Promise(resolve => { finish = resolve; });
    release(); await ready;
    await expect(page.locator('#revision')).toContainText('ревизия 0');
    await expect(page.locator('#pages > li > .page-select')).toHaveCount(0);
    finish();
    await expect(page.locator('#pages > li > .page-select')).toHaveCount(1);
    await expect(page.locator('#revision')).toContainText('ревизия 1');
    await connected(page);
    expect(streams).toBeGreaterThan(1);
  });
}

test('a late recovery cannot overwrite another document, logout or an access refusal', async ({ page, context, request }) => {
  const first = await create(request, 'Old document'), next = await create(request, 'Next document');
  const other = await context.newPage(); await open(other, first);
  let release, entered;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  await page.route(`**/${first}/reconnect?*`, async route => { entered(); await gate; await route.fulfill({ json: { code: 'EVENTS', revision: 0, events: [] } }).catch(() => {}); });
  let nextStream, refuseAccess;
  const subscribed = new Promise(resolve => { nextStream = resolve; });
  const refusal = new Promise(resolve => { refuseAccess = resolve; });
  await page.route(`**/${next}/events?*`, async route => {
    nextStream();
    await refusal;
    await route.fulfill({ contentType: 'text/event-stream', body: 'data: {"code":"FORBIDDEN","revision":0}\n\n' });
  });
  await open(page, first); await held;
  // Same-page navigation keeps pending JavaScript alive, exercising its cancellation guards.
  await page.getByRole('link', { name: '← Документы' }).click();
  await page.locator(`#document-list a[href='/documents/${next}']`).click();
  await expect(page.locator('#document-title')).toHaveText('Next document');
  release(); await subscribed;
  await other.getByRole('button', { name: 'Создать страницу' }).click();
  await expect(page.locator('#document-title')).toHaveText('Next document');
  await expect(page.locator('#pages > li > .page-select')).toHaveCount(0);
  refuseAccess();
  await expect(page.locator('#editor-view')).toBeHidden();
  await expect(page.locator('#error')).toContainText('Доступ к документу потерян');
  await expect(page.locator('#revision')).toHaveText('');
  await expect(page.locator('#document-title')).toHaveText('');
  await expect(page.locator('#layers [role=treeitem]')).toHaveCount(0);
  if(!await page.locator('#documents-view').isVisible())await page.locator('.brand-mark').click();
  await page.locator('#home-profile').click();
  await page.locator('#profile-signout').click();
  await expect(page.locator('#authentication')).toBeVisible();
  await expect(page.locator('#revision')).toHaveText('');
});


test('two connected inspectors reconcile one structured shadow edit', async ({ page, context, request }) => {
  const id = await create(request, 'Shared drop shadow');
  const pageId = randomUUID(), screenId = randomUUID(), nodeId = randomUUID();
  const headers = { Authorization: 'Bearer ' + bearer };
  for (const [name, data] of [
    ['add-page', { pageId }], ['add-screen', { pageId, screenId, dimensions: { width: 640, height: 480 } }],
    ['add-node', { nodeId, parentId: screenId, kind: 'Frame' }]
  ]) expect((await request.post('/api/v1/documents/' + id + '/commands/' + name,
    { headers, data: { commandId: randomUUID(), ...data } })).ok()).toBeTruthy();
  const other = await context.newPage();
  for (const client of [page, other]) {
    await open(client, id);
    await client.locator('#screens button.screen-select').first().click();
    await client.locator('#layers [data-id="' + nodeId + '"]').press('Enter');
    await show(client, 'design');
    await connected(client);
    await expect(client.locator('.shadow-effects[data-effect-kind="shadow"]').getByRole('button', { name: 'Добавить тень' })).toBeVisible();
  }
  const effects = page.locator('.shadow-effects[data-effect-kind="shadow"]');
  await effects.getByRole('button', { name: 'Добавить тень' }).click();
  await effects.getByLabel('Тень: Размытие', { exact: true }).fill('32');
  await expect(page.locator('#visual-inspector').getByRole('status')).toHaveText('Свойства сохранены.');
  const otherEffects = other.locator('.shadow-effects[data-effect-kind="shadow"]');
  await expect(otherEffects.getByLabel('Тень: Размытие', { exact: true })).toHaveValue('32');
  await expect(other.locator('#revision')).toHaveText(await page.locator('#revision').textContent());
  const selector = '#screen-boundary [data-visual-node="' + nodeId + '"]';
  await expect(page.locator(selector)).not.toHaveCSS('box-shadow', 'none');
  const paint = await page.locator(selector).evaluate(el => getComputedStyle(el).boxShadow);
  expect(paint).not.toBe('none');
  await expect(other.locator(selector)).toHaveCSS('box-shadow', paint);
  const response = await request.get('/api/v1/documents/' + id + '/document.json', { headers });
  expect(response.ok()).toBeTruthy();
  expect((await response.json()).document.nodes.find(node => node.id === nodeId).properties.shadow).toEqual({
    type: 'shadow', offsetX: 0, offsetY: 4, blurRadius: 32, spreadRadius: 0,
    color: { red: 0, green: 0, blue: 0, alpha: 38 }
  });
});

test('shared guides migrate once, synchronize, commit a drag once and support history', async ({ page, context, request, browser }) => {
  const id = await create(request, 'Shared guides');
  const pageId = randomUUID(), screenId = randomUUID(), guideId = randomUUID();
  const key = 'figvam:guides:' + id + ':' + screenId;
  const root = '/api/v1/documents/' + id;
  async function post(action, data) {
    const response = await request.post(root + '/commands/' + action, {
      headers: { Authorization: `Bearer ${bearer}` }, data: { commandId: randomUUID(), ...data }
    });
    expect(response.ok()).toBeTruthy();
  }
  await post('add-page', { pageId });
  await post('add-screen', { pageId, screenId, dimensions: { width: 640, height: 480 } });
  await page.addInitScript(({ key, guideId }) => {
    if (!sessionStorage.getItem('guide-test-seeded')) {
      localStorage.setItem(key, JSON.stringify([{ id: guideId, axis: 'x', position: 100 }]));
      sessionStorage.setItem('guide-test-seeded', '1');
    }
  }, { key, guideId });
  await open(page, id);
  const line = p => p.locator(`[data-guide-id="${guideId}"]`);
  await expect(line(page)).toBeVisible();
  await expect.poll(() => page.evaluate(key => localStorage.getItem(key), key)).toBeNull();
  const second = await context.newPage(); await open(second, id); await connected(second);
  await expect(line(second)).toHaveCSS('left', '100px');
  await expect(second.locator('#revision')).toContainText('ревизия 3');
  const writes = [];
  page.on('request', req => { if (req.url().endsWith('/commands/edit-screen-guides')) writes.push(req.postDataJSON()); });
  await expect(line(page)).toBeEnabled();
  const bounds = await line(page).boundingBox();
  const x = bounds.x + bounds.width / 2, y = bounds.y + bounds.height / 2;
  await page.mouse.move(x, y); await page.mouse.down();
  await page.mouse.move(x + 30, y, { steps: 5 });
  expect(writes).toHaveLength(0);
  await page.mouse.up();
  await expect.poll(() => writes.length).toBe(1);
  expect(writes[0].action).toBe('move');
  await expect(second.locator('#revision')).toContainText('ревизия 4');
  await expect(line(second)).toHaveCSS('left', writes[0].guides[0].position + 'px');
  await page.locator('#undo').click();
  await expect(line(second)).toHaveCSS('left', '100px');
  await page.locator('#redo').click();
  await expect(line(second)).toHaveCSS('left', writes[0].guides[0].position + 'px');
  await show(second,'canvas-view');
  await second.locator('#guides-visible').click();
  await expect(line(second)).toBeHidden();
  await expect(line(page)).toBeVisible();
  await second.locator('#guides-visible').click();
  await expect(line(second)).toBeVisible();
  await show(page,'canvas-view');
  await expect(page.locator('#guide-horizontal')).toBeEnabled();
  await page.locator('#guide-horizontal').click();
  await page.keyboard.press('Escape');
  await expect(second.locator('.canvas-manual-guide')).toHaveCount(2);
  await expect(line(page)).toBeEnabled();
  await line(page).focus(); await page.keyboard.press('Delete');
  await expect(line(second)).toHaveCount(0);
  await expect(second.locator('.canvas-manual-guide')).toHaveCount(1);
  const reopened = await browser.newPage({ locale: 'ru-RU', baseURL: new URL(page.url()).origin });
  try {
    await open(reopened, id);
    await expect(reopened.locator('.canvas-manual-guide')).toHaveCount(1);
    await expect(reopened.locator('.canvas-manual-guide')).toHaveAttribute('data-axis', 'y');
    await expect(line(reopened)).toHaveCount(0);
  } finally {
    await reopened.close();
  }
});
