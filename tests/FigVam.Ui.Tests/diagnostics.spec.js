const { test, expect, bearer } = require('./fixtures');
const { show, openSize} = require('./ui-panels');
const { randomUUID } = require('node:crypto');

async function setup(request) {
  const id = randomUUID(), pageId = randomUUID(), screens = [randomUUID(), randomUUID()];
  const headers = { Authorization: `Bearer ${bearer}` };
  expect((await request.post('/api/v1/documents', { headers, data: { documentId: id, name: 'Diagnostics' } })).ok()).toBeTruthy();
  for (const [name, data] of [['add-page', { pageId }], ...screens.map((screenId, i) => ['add-screen', { pageId, screenId, dimensions: { width: 600 + i, height: 400 } }])])
    expect((await request.post(`/api/v1/documents/${id}/commands/${name}`, { headers, data: { commandId: randomUUID(), ...data } })).ok()).toBeTruthy();
  return { id, screens, headers };
}
async function open(page, id) {
  await page.goto(`/documents/${id}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await expect(page.locator('#screens button.screen-select')).toHaveCount(2);
  await show(page, 'diagnostics');
}
function response(route, items, total = items.length) {
  const url = new URL(route.request().url()), q = url.searchParams;
  return route.fulfill({ json: { documentId: url.pathname.split('/')[4], screenId: q.get('screenId'), revision: Number(q.get('revision')), offset: Number(q.get('offset')), limit: Number(q.get('limit')), items, total } });
}

test('reads selected screen and revision, shows all issues without paging controls, retries and renders fields as text', async ({ page, request }) => {
  const { id, screens, headers } = await setup(request), calls = [];
  let fail = true;
  await page.route('**/diagnostics?*', route => {
    const url = new URL(route.request().url()); calls.push(url);
    expect(route.request().headers().authorization).toBe(`Bearer ${bearer}`);
    if (fail) { fail = false; return route.fulfill({ status: 403, json: { code: 'FORBIDDEN' } }); }
    const offset = Number(url.searchParams.get('offset'));
    return response(route, Array.from({ length: offset ? 1 : 20 }, (_, i) => ({ code: `CODE-${offset + i}`, path: '/nodes/<img>', message: 'Message', referenceId: 'ref', property: 'color' })), 21);
  });
  await open(page, id);
  // The workspace automatically selects its first screen after opening.
  // Do not race its initial diagnostics request with another selection.
  await expect(page.locator('#screens button.screen-select').first()).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('#diagnostics-error')).toContainText('Нет доступа');
  expect(calls[0].searchParams.get('screenId')).toBe(screens[0]);
  await page.getByRole('button', { name: 'Повторить загрузку диагностики' }).click();
  await expect(page.locator('#diagnostics-trigger')).toHaveAccessibleName('Ошибки экрана: 21');
  await expect(page.locator('#diagnostics-list > li')).toHaveCount(21);
  await page.locator('#diagnostics-list li').first().getByText('Технические подробности').click();
  await expect(page.locator('#diagnostics-list').locator('li').first()).toContainText('CODE-0 — /nodes/<img> — Message — ID ссылки: ref — Свойство: color');
  await expect(page.locator('#diagnostics-list img')).toHaveCount(0);
  expect(calls.at(-1).searchParams.get('screenId')).toBe(screens[0]);
  expect(calls.at(-1).searchParams.get('revision')).toBe('3');
  expect(calls.map(url=>url.searchParams.get('offset'))).toContain('20');
  await expect(page.getByRole('button',{name:'Следующие диагностики'})).toHaveCount(0);
  await expect(page.getByRole('tab',{name:'Проверка',exact:true})).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog',{name:'Ошибки экрана'})).toHaveCount(0);
  await expect(page.locator('#diagnostics-trigger')).toBeFocused();
  const changed = await request.post(`/api/v1/documents/${id}/commands/add-page`, { headers, data: { commandId: randomUUID(), pageId: randomUUID() } });
  expect(changed.ok()).toBeTruthy();
  await page.getByRole('button', { name: 'Обновить страницы' }).click();
  await expect.poll(() => calls.at(-1).searchParams.get('revision')).toBe('4');
  await page.locator('#screens button.screen-select').nth(1).click();
  await expect.poll(() => calls.at(-1).searchParams.get('screenId')).toBe(screens[1]);
});

test('ignores delayed responses after screen change and logout', async ({ page, request }) => {
  const { id, screens } = await setup(request);
  let release, entered; const gate = new Promise(r => release = r), held = new Promise(r => entered = r);
  await page.route('**/diagnostics?*', async route => {
    const screen = new URL(route.request().url()).searchParams.get('screenId');
    if (screen === screens[0]) { entered(); await gate; return response(route, [{ code: 'STALE', path: '/', message: 'stale' }]).catch(() => {}); }
    return response(route, []);
  });
  await open(page, id);
  await page.locator('#screens button.screen-select').first().click(); await held; await show(page,'diagnostics');
  await expect(page.locator('#diagnostics-status')).toContainText('Загрузка');
  await page.locator('#screens button.screen-select').nth(1).click();
  await expect(page.locator('#diagnostics-trigger')).toHaveAccessibleName('Ошибок нет');
  await show(page,'diagnostics');
  await expect(page.locator('#diagnostics-status')).toHaveText('Диагностик для выбранного экрана нет.');
  release(); await expect(page.locator('#diagnostics-list')).not.toContainText('STALE');
  await show(page, 'account'); await page.locator('#profile-signout').click();
  await expect(page.locator('#diagnostics-list > li')).toHaveCount(0);
});

test('Viewer can read diagnostics without sending mutations', async ({ page, request }) => {
  const { id } = await setup(request); const methods = [];
  await page.route('**/api/v1/documents?*', async route => {
    const result = await route.fetch(), body = await result.json();
    for (const item of body.items) item.role = 'Viewer';
    await route.fulfill({ response: result, json: body });
  });
  await page.route('**/diagnostics?*', route => { methods.push(route.request().method()); return response(route, [{ code: 'VIEW', path: '/nodes/a', message: 'Readable' }]); });
  await open(page, id); await page.locator('#screens button.screen-select').first().click(); await show(page,'diagnostics');
  await expect(page.locator('#diagnostics-list')).toContainText('VIEW');
  expect(methods).toEqual(['GET']);
  await openSize(page,'#screen-resize');
  await expect(page.locator('#resize-width')).toHaveAttribute('readonly','');
  await expect(page.locator('#resize-height')).toHaveAttribute('readonly','');
});

test('discards an outstanding response after logout', async ({ page, request }) => {
  const { id } = await setup(request);
  let release, entered; const gate = new Promise(r => release = r), held = new Promise(r => entered = r);
  await page.route('**/diagnostics?*', async route => {
    entered(); await gate;
    await response(route, [{ code: 'AFTER-LOGOUT', path: '/', message: 'stale' }]).catch(() => {});
  });
  await open(page, id); await page.locator('#screens button.screen-select').first().click(); await show(page,'diagnostics'); await held; await show(page,'diagnostics');
  await show(page, 'account'); await page.locator('#profile-signout').click(); release();
  await expect(page.locator('#diagnostics-list > li')).toHaveCount(0);
  await expect(page.locator('#diagnostics-trigger')).toHaveCount(0);
});

test('discards an outstanding response after navigating to documents', async ({ page, request }) => {
  const { id } = await setup(request);
  let release, entered; const gate = new Promise(r => release = r), held = new Promise(r => entered = r);
  await page.route('**/diagnostics?*', async route => {
    entered(); await gate;
    await response(route, [{ code: 'AFTER-NAVIGATION', path: '/', message: 'stale' }]).catch(() => {});
  });
  await open(page, id); await page.locator('#screens button.screen-select').first().click(); await show(page,'diagnostics'); await held; await show(page,'diagnostics');
  await page.getByRole('link', { name: '← Документы' }).click(); release();
  await expect(page.locator('#diagnostics-list > li')).toHaveCount(0);
  await expect(page.locator('#editor-view')).toBeHidden();
});

test('rejects a malformed response and retries successfully', async ({ page, request }) => {
  const { id } = await setup(request);
  let malformed = true;
  await page.route('**/diagnostics?*', route => {
    if (!malformed) return response(route, [{ code: 'RECOVERED', path: '/', message: 'OK' }]);
    malformed = false;
    return route.fulfill({ json: { items: [], total: 0 } });
  });
  await open(page, id); await page.locator('#screens button.screen-select').first().click(); await show(page,'diagnostics');
  await expect(page.locator('#diagnostics-error')).toHaveText('Не удалось получить корректный ответ сервера.');
  await page.getByRole('button', { name: 'Повторить загрузку диагностики' }).click();
  await expect(page.locator('#diagnostics-list')).toContainText('RECOVERED');
  await expect(page.locator('#diagnostics-error')).toBeEmpty();
});

test('discards an outstanding response after revision changes', async ({ page, request }) => {
  const { id, headers } = await setup(request);
  let release, entered; const gate = new Promise(r => release = r), held = new Promise(r => entered = r);
  await page.route('**/diagnostics?*', async route => {
    if (new URL(route.request().url()).searchParams.get('revision') === '3') {
      entered(); await gate;
      return response(route, [{ code: 'STALE-REVISION', path: '/', message: 'stale' }]).catch(() => {});
    }
    return response(route, [{ code: 'CURRENT-REVISION', path: '/', message: 'current' }]);
  });
  await open(page, id); await page.locator('#screens button.screen-select').first().click(); await show(page,'diagnostics'); await held; await show(page,'diagnostics');
  const changed = await request.post(`/api/v1/documents/${id}/commands/add-page`, { headers, data: { commandId: randomUUID(), pageId: randomUUID() } });
  expect(changed.ok()).toBeTruthy();
  await page.getByRole('button', { name: 'Обновить страницы' }).click();
  await show(page,'diagnostics');
  await expect(page.locator('#diagnostics-list')).toContainText('CURRENT-REVISION');
  release();
  await expect(page.locator('#diagnostics-list')).not.toContainText('STALE-REVISION');
});

test('explains a real missing repeater path and navigates to its layer and dataset without mutations', async ({ page, request }, testInfo) => {
  const { id, screens, headers } = await setup(request);
  const datasetId = randomUUID(), parentId = randomUUID(), nodeId = randomUUID(), templateNodeId = randomUUID(), emptyViewNodeId = randomUUID();
  const command = async (name, data) => {
    const response = await request.post(`/api/v1/documents/${id}/commands/${name}`, { headers, data: { commandId: randomUUID(), ...data } });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).revision;
  };
  const fixture = '{"rows":[{"title":"Test"}]}';
  await command('add-dataset', { datasetId, name: 'Audit diagnostics fixture', fixtureJson: fixture });
  await command('add-node', { nodeId: parentId, parentId: screens[0], kind: 'Frame', name: 'Parent' });
  await command('add-node', { nodeId, parentId, kind: 'Frame', name: 'Audit repeater' });
  await command('add-node', { nodeId: templateNodeId, parentId: nodeId, kind: 'Text', name: 'Item' });
  let revision = await command('add-node', { nodeId: emptyViewNodeId, parentId: nodeId, kind: 'Text', name: 'Empty' });
  revision = await command('set-node-repeater', { nodeId, expectedRevision: revision, repeater: {
    datasetId, templateNodeId, emptyViewNodeId, bindings: [], items: { path: [{ type: 'property', name: 'rows' }], expectedType: 5, operation: 0 }
  } });
  await open(page, id);
  await expect(page.locator('#diagnostics-status')).toHaveText('Диагностик для выбранного экрана нет.');
  revision = await command('replace-dataset-fixture', { datasetId, expectedRevision: revision, fixtureJson: '{}' });
  await page.getByRole('button', { name: 'Обновить страницы' }).click();
  await expect(page.locator('#diagnostics-trigger')).toHaveAccessibleName('Ошибки экрана: 1');
  await show(page,'diagnostics');
  const entry = page.locator('#diagnostics-list > li').filter({ hasText: 'Audit repeater' });
  await expect(entry.getByText('Путь «$.rows» отсутствует в датасете «Audit diagnostics fixture».', { exact: true })).toBeVisible();
  await expect(entry.getByText('Слой: Audit repeater', { exact: true })).toBeVisible();
  await expect(page.locator('#diagnostics-list > li')).toHaveCount(1);
  await expect(page.locator('#design-render-diagnostics')).toHaveCount(0);
  await page.screenshot({path:testInfo.outputPath('screen-issues.png')});
  const technical = entry.locator('details > div');
  await expect(technical).toBeHidden();
  await entry.getByText('Технические подробности').click();
  await expect(technical).toBeVisible();
  await expect(technical).toContainText('DATA_MISSING_VALUE');
  await expect(technical).toContainText(`/nodes/${nodeId}/properties/repeater`);
  await expect(technical).toContainText(datasetId);
  const mutations = [];
  page.on('request', r => { if (r.method() === 'POST' && r.url().includes('/commands/')) mutations.push(r.url()); });
  await entry.getByRole('button', { name: 'Перейти к слою' }).click();
  await expect(page.locator('#tab-design')).toHaveAttribute('aria-selected', 'true');
  await show(page, 'layers');
  await expect(page.locator(`[role=treeitem][data-id="${nodeId}"]`)).toHaveAttribute('aria-selected', 'true');
  await show(page, 'diagnostics');
  await entry.getByRole('button', { name: 'Открыть датасет' }).click();
  await expect(page.locator('#dataset-title')).toHaveText('Audit diagnostics fixture');
  expect(mutations).toEqual([]);
  await page.locator('#document-mode-editor').click();
  await show(page, 'diagnostics');
  await page.locator('#screens button.screen-select').nth(1).click();
  await expect(page.locator('#diagnostics-trigger')).toHaveAccessibleName('Ошибок нет');
  await show(page,'diagnostics');
  await expect(page.locator('#diagnostics-status')).toHaveText('Диагностик для выбранного экрана нет.');
  await expect(page.locator('#diagnostics-list > li')).toHaveCount(0);
  await page.locator('#screens button.screen-select').first().click();
  await show(page,'diagnostics');
  await expect(entry).toBeVisible();
  await command('replace-dataset-fixture', { datasetId, expectedRevision: revision, fixtureJson: fixture });
  await page.getByRole('button', { name: 'Обновить страницы' }).click();
  await expect(page.locator('#diagnostics-trigger')).toHaveAccessibleName('Ошибок нет');
  await show(page,'diagnostics');
  await expect(page.locator('#diagnostics-status')).toHaveText('Диагностик для выбранного экрана нет.');
  await expect(page.locator('#diagnostics-list > li')).toHaveCount(0);
});

test('explains duplicate repeater keys without changing the saved collection', async ({ page, request }) => {
  const { id, screens, headers } = await setup(request);
  const datasetId = randomUUID(), nodeId = randomUUID(), templateNodeId = randomUUID(), emptyViewNodeId = randomUUID();
  const command = async (name, data) => {
    const response = await request.post(`/api/v1/documents/${id}/commands/${name}`, {
      headers, data: { commandId: randomUUID(), ...data }
    });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).revision;
  };
  await command('add-dataset', { datasetId, name: 'Repeater keys', fixtureJson:
    '{"rows":[{"id":"a","category":"same"},{"id":"b","category":"same"}]}' });
  await command('add-node', { nodeId, parentId: screens[0], kind: 'Frame', name: 'Keyed repeater' });
  await command('add-node', { nodeId: templateNodeId, parentId: nodeId, kind: 'Text', name: 'Record' });
  let revision = await command('add-node', { nodeId: emptyViewNodeId, parentId: nodeId, kind: 'Text', name: 'Empty' });
  revision = await command('set-node-repeater', { nodeId, expectedRevision: revision, repeater: {
    datasetId, templateNodeId, emptyViewNodeId, bindings: [], itemKey: 'id',
    items: { path: [{ type: 'property', name: 'rows' }], expectedType: 5, operation: 0 }
  } });
  await page.setViewportSize({ width: 1550, height: 1000 });
  await open(page, id);
  await show(page, 'layers');
  await show(page, 'design');
  await page.locator(`#layers [data-id="${nodeId}"] > .layer-label`).click();
  const inspector = page.locator('#visual-inspector');
  await inspector.getByText('Коллекция / Repeater', { exact: true }).click();
  const key = inspector.getByRole('textbox', { name: 'Поле стабильного ключа', exact: true });
  await expect(key).toHaveValue('id');
  await key.fill('category');
  const pending = page.waitForResponse(r => r.request().method() === 'POST' && r.url().endsWith('/commands/edit-nodes'));
  await inspector.getByRole('button', { name: 'Применить коллекцию', exact: true }).click();
  const rejected = await pending;
  expect(rejected.status()).toBe(409);
  expect((await rejected.json()).code).toBe('DUPLICATE_ITEM_KEY');
  await expect(page.locator('#canvas-edit-error')).toHaveText(
    'Record keys must be unique within the repeater. Choose a stable key field with a different value for each record.'
  );
  await expect(page.locator('#revision')).toContainText('ревизия ' + revision);
});

test('Design Inspector identifies and navigates to a real layout issue', async ({page,request})=>{
  const {id,screens,headers}=await setup(request),nodeId=randomUUID();
  const cmd=async(name,data)=>{
    const r=await request.post(`/api/v1/documents/${id}/commands/${name}`,{headers,data:{commandId:randomUUID(),...data}});
    expect(r.ok(),await r.text()).toBeTruthy();
  };
  await cmd('add-node',{parentId:screens[0],nodeId,kind:'Button'});
  await cmd('set-node-properties',{nodeId,properties:{x:{type:'number',value:580},y:{type:'number',value:30},width:{type:'number',value:44},height:{type:'number',value:30},text:{type:'string',value:'Outside'}}});
  await open(page,id);
  const inspector=page.locator('.design-inspector');
  await inspector.getByRole('button',{name:'Анализ макета',exact:true}).click();
  await expect(inspector.getByText('Элемент выходит за границы экрана.',{exact:true})).toBeVisible();
  await expect(inspector.locator('.design-inspector-evidence')).toContainText('R: 24.0');
  await inspector.getByText('Элемент выходит за границы экрана.',{exact:true}).click();
  await expect(page.locator('#layers [data-id="'+nodeId+'"] > .layer-label')).toBeVisible();
  await expect(page.locator('#diagnostics-trigger')).toHaveAttribute('aria-expanded','false');
  await cmd('set-node-properties',{nodeId,properties:{x:{type:'number',value:20}}});
  await page.getByRole('button',{name:'Обновить страницы'}).click();
  await show(page,'diagnostics');
  await inspector.getByRole('button',{name:'Анализ макета',exact:true}).click();
  await expect(inspector.getByText('Нет замечаний среди выполненных проверок.')).toBeVisible();
});

test('Rendered Inspector measures actual plain text overflow and labels unsupported clamp', async ({page,request})=>{
  const {id,screens,headers}=await setup(request),textId=randomUUID(),clampId=randomUUID();
  const cmd=async(name,data)=>{
    const r=await request.post(`/api/v1/documents/${id}/commands/${name}`,{headers,data:{commandId:randomUUID(),...data}});
    expect(r.ok(),await r.text()).toBeTruthy();
  };
  const n=value=>({type:'number',value}),t=value=>({type:'string',value}),b=value=>({type:'boolean',value}),e=value=>({type:'enum',value});
  await cmd('add-node',{parentId:screens[0],nodeId:textId,kind:'Text'});
  await cmd('set-node-properties',{nodeId:textId,properties:{text:t('A very long heading that cannot fit into twenty units'),width:n(20),height:n(24),wrap:b(false),textOverflow:e('Auto')}});
  await cmd('add-node',{parentId:screens[0],nodeId:clampId,kind:'Text'});
  await cmd('set-node-properties',{nodeId:clampId,properties:{text:t('First line\nSecond line\nThird line'),width:n(150),height:n(40),y:n(60),wrap:b(true),maxLines:n(1),textOverflow:e('Ellipsis')}});
  const response=await request.get(`/api/v1/documents/${id}/design-inspection?screenId=${screens[0]}&mode=rendered&limit=100`,{headers});
  expect(response.ok(),await response.text()).toBeTruthy();
  const result=await response.json();
  expect(result.items,JSON.stringify(result)).toEqual(expect.arrayContaining([expect.objectContaining({code:'TEXT_OVERFLOW',nodeId:textId,evidence:expect.objectContaining({extraWidth:expect.any(Number)})})]));
  expect(result.items.find(x=>x.nodeId===textId&&x.code==='TEXT_OVERFLOW').evidence.extraWidth).toBeGreaterThan(1);
  expect(result.coverage).toEqual(expect.arrayContaining([expect.objectContaining({rule:'TEXT_TRUNCATED',status:'Partial'})]));
  expect(result.items.some(x=>x.nodeId===clampId&&x.code==='TEXT_OVERFLOW')).toBeFalsy();
});
