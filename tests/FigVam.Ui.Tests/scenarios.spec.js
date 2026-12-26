const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');
const headers = { Authorization: 'Bearer ' + bearer };
const str = value => ({ type: 'string', value });
const guids = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i;

async function setup(request, { duplicate = false, extra = false } = {}) {
  const id = randomUUID(), pageId = randomUUID(), screens = [randomUUID(), randomUUID(), randomUUID()];
  const source = randomUUID(), second = randomUUID(), target = randomUUID(), overlay = randomUUID();
  const base = '/api/v1/documents/' + id;
  async function command(action, data) {
    const result = await request.post(base + '/commands/' + action, { headers, data: { commandId: randomUUID(), ...data } });
    expect(result.ok(), action + ': ' + await result.text()).toBeTruthy();
    return result.json();
  }
  const created = await request.post('/api/v1/documents', { headers, data: { documentId: id, name: 'Scenarios' } });
  expect(created.ok()).toBeTruthy();
  await command('add-page', { pageId });
  for (const [index, screenId] of screens.entries()) {
    await command('add-screen', { pageId, screenId, dimensions: { width: 600, height: 400 } });
    await command('rename-screen', { screenId, name: ['Start', 'Destination', duplicate ? 'Destination' : 'Overlay'][index] });
  }
  await command('add-node', { nodeId: source, parentId: screens[0], kind: 'Button', properties: { text: str('Source') } });
  await command('add-node', { nodeId: second, parentId: screens[0], kind: 'Button', properties: { text: str('Second') } });
  await command('add-node', { nodeId: target, parentId: screens[1], kind: 'TextInput', properties: { placeholder: str('Target') } });
  await command('add-node', { nodeId: overlay, parentId: screens[2], kind: 'TextInput', properties: { placeholder: str('Overlay field'), inputType: { type: 'enum', value: 'Password' } } });
  let variant = null, dataset = null;
  if (extra) {
    variant = randomUUID(); dataset = randomUUID();
    await command('add-screen-variant', { screenId: screens[1], variantId: variant, name: 'Loading' });
    await command('add-dataset', { datasetId: dataset, name: 'Fixture', fixtureJson: '[1]' });
  }
  async function catalog() {
    const result = await request.get(base + '/scenarios?limit=100', { headers });
    expect(result.ok()).toBeTruthy();
    return result.json();
  }
  async function add(nodeId = source, actions = [{ type: 'resetPreview' }], event = 0) {
    const scenario = { id: randomUUID(), screenId: screens[0], nodeId, event, actions };
    await command('create-scenario', { scenario }); return scenario;
  }
  return { id, base, screens, source, second, target, overlay, variant, dataset, command, catalog, add };
}

async function open(page, fixture) {
  await page.goto('/documents/' + fixture.id);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await expect(page.locator('#screens .screen-select')).toHaveCount(3);
  await screen(page, 'Start');
  await show(page, 'prototype');
  await expect(page.locator('#scenarios-status')).not.toContainText('Загрузка');
}
async function screen(page, name) {
  await page.locator('#screens .screen-select').filter({ hasText: new RegExp('^' + name + '(?:\\s|$)') }).first().click();
}
async function layer(page, name) {
  await page.getByRole('treeitem', { name: new RegExp('^' + name + ',') }).click();
  await expect(page.locator('#scenarios-title')).toContainText(name);
}
const form = page => page.locator('#scenario-edit');
const actions = page => page.locator('#scenario-edit-actions > li');
async function removeInteraction(page){
  await card(page).getByRole('button',{name:/^Операции с взаимодействием/}).click();
  await page.getByRole('menuitem',{name:'Удалить взаимодействие',exact:true}).click();
}
const waitValid = page => expect(form(page)).toHaveAttribute('data-valid','true');
const save = page => page.getByRole('button', { name: 'Сохранить взаимодействие', exact: true });
const card = page => page.locator('#scenarios-list .scenario-entry');
const refresh = page => page.getByRole('button', { name: 'Обновить страницы' }).click();
async function create(page, name = 'Source') {
  await layer(page, name);
  await page.getByRole('button', { name: 'Добавить взаимодействие', exact: true }).click();
  await expect(page.getByLabel('Событие', { exact: true })).toHaveValue('0');
}
async function type(page, index, label) {
  await page.getByLabel('Тип действия ' + (index + 1), { exact: true }).selectOption({ label });
}
async function addAction(page, label) {
  const index = await actions(page).count();
  await page.getByRole('button', { name: 'Добавить действие', exact: true }).click();
  await type(page, index, label);
  return index;
}
async function pick(page, index, name, search) {
  const row = actions(page).nth(index);
  const select = row.getByLabel(name, { exact: true });
  await select.click();
  const searchBox=page.getByLabel('Поиск: '+name,{exact:true});
  await searchBox.fill(search);
  const option=page.getByRole('option').filter({hasText:search});
  await expect(option).toHaveCount(1);
  await option.click();
}
async function persist(page, command = 'create') {
  await waitValid(page);
  const response = page.waitForResponse(r => r.url().endsWith('/commands/' + command + '-scenario'));
  await save(page).click();
  const result = await response;
  expect(result.ok(), await result.text()).toBeTruthy();
  await expect(page.locator('#scenario-command-status')).toContainText('подтверждено');
  await expect(form(page)).toBeHidden();
}
async function resetDraft(page) {
  await create(page); await type(page, 0, 'Сбросить Preview'); await waitValid(page);
}
async function edit(page, name = 'Source') {
  await layer(page, name);
  await card(page).first().getByRole('button', { name: /^Изменить взаимодействие/ }).click();
  await expect(form(page)).toBeVisible();
}

test('creates named interaction with multiple actions, overview, marker, and delete', async ({ page, request }) => {
  const f = await setup(request); await open(page, f);
  await expect(form(page)).toBeHidden();
  await expect(page.locator('#scenario-create')).toBeHidden();
  await create(page);
  await expect(actions(page).first().getByLabel('Целевой экран', { exact: true })).toHaveCount(0);
  await type(page, 0, 'Перейти на экран');
  await expect(actions(page).first().getByLabel('Датасет', { exact: true })).toHaveCount(0);
  await expect(actions(page).first().getByLabel('Целевой элемент', { exact: true })).toHaveCount(0);
  await pick(page, 0, 'Целевой экран', 'Destination');
  await addAction(page, 'Установить значение');
  await pick(page, 1, 'Целевой элемент', 'Target');
  await persist(page);
  await expect(card(page)).toHaveCount(1);
  await expect(card(page)).toContainText('2 действия');
  await expect(card(page).locator('.scenario-row-trigger')).toHaveAttribute('title',/Destination/);
  await expect(card(page)).not.toContainText(guids);
  await expect(page.getByRole('treeitem', { name: /Source, Button/ }).locator('.layer-interaction')).toHaveCount(1);
  const stored = (await f.catalog()).items;
  expect(stored).toHaveLength(1);
  expect(stored[0]).toMatchObject({ nodeId: f.source, event: 0, actions: [{ type: 'navigate', screenId: f.screens[1] }, { type: 'setDemoValue', nodeId: f.target, value: null }] });
  await layer(page, 'Second'); await expect(card(page)).toHaveCount(0);
  await screen(page, 'Start'); await expect(card(page)).toHaveCount(1);
  await card(page).getByRole('button', { name: 'Source · По нажатию' }).click();
  await expect(page.getByRole('treeitem', { name: /Source, Button/ })).toHaveAttribute('aria-selected', 'true');
  await removeInteraction(page);
  const dialog=page.getByRole('alertdialog'); await expect(dialog).toContainText('Source'); await expect(dialog).not.toContainText(guids);
  await dialog.getByRole('button',{name:'Отмена',exact:true}).click();
  expect((await f.catalog()).items).toHaveLength(1);
  await removeInteraction(page);
  await dialog.getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(page.locator('#scenario-command-status')).toContainText('подтверждено');
  await expect(card(page)).toHaveCount(0);
  await expect(page.getByRole('treeitem', { name: /Source, Button/ }).locator('.layer-interaction')).toHaveCount(0);
});

test('reads every API page for overview, selected element and indicators', async ({ page, request }) => {
  const f = await setup(request);
  for (let i = 0; i < 20; i++) await f.add();
  const last = await f.add(f.second);
  const offsets = [];
  await page.route('**/scenarios?*', route => {
    const q = new URL(route.request().url()).searchParams;
    expect(route.request().headers().authorization).toBe('Bearer ' + bearer);
    offsets.push(Number(q.get('offset'))); return route.continue();
  });
  await open(page, f);
  await expect(page.locator('#scenarios-count')).toHaveText('21');
  await expect(page.locator('#scenarios-pagination')).toBeHidden();
  await expect(page.locator('.scenario-group')).toHaveCount(2);
  await expect(card(page)).toHaveCount(21);
  await expect(card(page).last()).toHaveAttribute('data-scenario-id', last.id);
  await expect(page.getByRole('treeitem', { name: /Second, Button/ }).locator('.layer-interaction')).toHaveCount(1);
  expect(offsets).toContain(20);
  await layer(page, 'Second'); await expect(card(page)).toHaveCount(1);
  await layer(page, 'Source'); await expect(card(page)).toHaveCount(20);
});

test('rename updates names without changing stable references', async ({ page, request }) => {
  const f = await setup(request); const original = await f.add(f.source, [{ type: 'navigate', screenId: f.screens[1] }]);
  await open(page, f); await expect(card(page)).toContainText('Destination');
  await f.command('rename-screen', { screenId: f.screens[1], name: 'Renamed destination' });
  await f.command('set-node-name', { nodeId: f.source, name: 'Renamed source' });
  await refresh(page);
  await expect(card(page)).toContainText('Renamed destination');
  await expect(page.locator('.scenario-group-name')).toHaveText('Renamed source');
  expect((await f.catalog()).items).toEqual([original]);
});

test('identical screen paths are distinguished without GUIDs', async ({ page, request }) => {
  const f = await setup(request, { duplicate: true }); await open(page, f); await create(page);
  await type(page, 0, 'Перейти на экран');
  const picker = actions(page).first().getByLabel('Целевой экран', { exact: true });
  await picker.click();
  const options = page.getByRole('option', { name: /Destination/ });
  await expect(options).toHaveCount(2);
  const labels = await options.allTextContents();
  expect(new Set(labels).size).toBe(2); expect(labels.join(' ')).not.toMatch(guids);
  await options.nth(1).click(); await persist(page);
  expect((await f.catalog()).items[0].actions).toEqual([{ type: 'navigate', screenId: f.screens[2] }]);
  await expect(card(page)).toContainText(labels[1]);
});

test('overlay context and navigation variant context stay distinct; null and empty values survive reopening', async ({ page, request }) => {
  test.setTimeout(120_000);
  const f = await setup(request, { extra: true }); await open(page, f); await create(page);
  await type(page, 0, 'Перейти на экран'); await pick(page, 0, 'Целевой экран', 'Destination');
  await addAction(page, 'Переключить вариант'); await pick(page, 1, 'Вариант', 'Loading');
  await addAction(page, 'Открыть оверлей'); await pick(page, 2, 'Целевой экран', 'Overlay');
  await addAction(page, 'Установить значение'); await pick(page, 3, 'Целевой элемент', 'Overlay field');
  await actions(page).nth(3).getByLabel('Целевой элемент',{exact:true}).click();
  await expect(page.getByRole('option',{name:/Target/})).toHaveCount(0);
  await page.keyboard.press('Escape');
  await addAction(page, 'Закрыть оверлей');
  await addAction(page, 'Установить значение'); await pick(page, 5, 'Целевой элемент', 'Target');
  await actions(page).nth(5).getByLabel('Значение null', { exact: true }).uncheck();
  await addAction(page, 'Переключить вариант'); await pick(page, 6, 'Вариант', 'Базовое состояние');
  await addAction(page, 'Выбрать датасет'); await pick(page, 7, 'Датасет', 'Fixture');
  await addAction(page, 'Выбрать датасет'); await pick(page, 8, 'Датасет', 'Без датасета');
  await persist(page);
  const expected = [
    { type: 'navigate', screenId: f.screens[1] }, { type: 'showVariant', variantId: f.variant },
    { type: 'openOverlay', screenId: f.screens[2] }, { type: 'setDemoValue', nodeId: f.overlay, value: null },
    { type: 'closeOverlay' }, { type: 'setDemoValue', nodeId: f.target, value: '' },
    { type: 'showVariant', variantId: null }, { type: 'selectDataset', datasetId: f.dataset },
    { type: 'selectDataset', datasetId: null }
  ];
  expect((await f.catalog()).items[0].actions).toEqual(expected);
  await open(page, f);
  await edit(page);
  await expect(actions(page)).toHaveCount(9);
  await expect(actions(page).nth(3).getByLabel('Значение null')).toBeChecked();
  await expect(actions(page).nth(5).getByLabel('Значение null')).not.toBeChecked();
  await waitValid(page);
  await persist(page, 'update');
  expect((await f.catalog()).items[0].actions).toEqual(expected);
});

test('unknown navigation screen allows eligible targets with context and preserves password privacy', async ({ page, request }) => {
  const f = await setup(request); await open(page, f); await create(page);
  await type(page, 0, 'Закрыть оверлей');
  await addAction(page, 'Установить значение'); await pick(page, 1, 'Целевой элемент', 'Overlay field');
  await actions(page).nth(1).getByLabel('Значение null').uncheck();
  const password = actions(page).nth(1).locator('input[type=password]');
  await expect(password).toBeVisible(); await password.fill('example-only');
  await expect(actions(page).nth(1)).toContainText('состоянием Preview');
  await persist(page);
  await expect(card(page)).not.toContainText('example-only');
  await expect(card(page).locator('.scenario-row-trigger')).toHaveAttribute('title',/Значение задано/);
});

test('reordering an invalidated target preserves the target and prevents save', async ({ page, request }) => {
  const f = await setup(request); const original = await f.add(f.source, [{ type: 'navigate', screenId: f.screens[1] }, { type: 'setDemoValue', nodeId: f.target, value: null }]);
  await open(page, f); await edit(page); await waitValid(page);
  await page.getByRole('button',{name:'Операции с действием 2',exact:true}).click();
  await page.getByRole('menuitem',{name:'Поднять действие',exact:true}).click();
  await expect(actions(page).first().locator('.interaction-action-error')).toHaveCount(0);
  await save(page).click();
  await expect(actions(page).first()).toContainText('Цель недоступна');
  await expect(actions(page).first().getByLabel('Целевой элемент', { exact: true })).toContainText('Недоступное значение');
  await expect(form(page)).toHaveAttribute('data-valid','false');
  await page.getByRole('button',{name:'Операции с действием 1',exact:true}).click();
  await page.getByRole('menuitem',{name:'Опустить действие',exact:true}).click();
  await waitValid(page);
  await page.getByRole('button', { name: 'Отмена', exact: true }).click();
  expect((await f.catalog()).items).toEqual([original]);
});

test('draft cancellation and selection change require explicit choice', async ({ page, request }) => {
  const f = await setup(request); await open(page, f); await resetDraft(page);
  let writes = 0;
  await page.route('**/commands/create-scenario', route => { writes++; return route.continue(); });
  await screen(page, 'Destination');
  await expect(page.locator('#scenario-leave-dialog')).toBeVisible();
  await page.getByRole('button', { name: 'Продолжить редактирование' }).click();
  await expect(page.locator('#screens .screen-select[aria-pressed="true"]')).toContainText('Start');
  await expect(form(page)).toBeVisible();
  await page.getByRole('treeitem', { name: /Second, Button/ }).click();
  await expect(page.locator('#scenario-leave-dialog')).toBeVisible();
  await page.getByRole('button', { name: 'Продолжить редактирование' }).click();
  await expect(form(page)).toBeVisible();
  await page.getByRole('tab', { name: 'Дизайн' }).click();
  await expect(page.locator('#scenario-leave-dialog')).toBeVisible();
  await page.getByRole('button', { name: 'Отбросить изменения' }).click();
  await expect(form(page)).toBeHidden(); expect(writes).toBe(0);
  await show(page, 'prototype'); await resetDraft(page);
  await page.getByRole('treeitem', { name: /Second, Button/ }).click();
  await page.locator('#scenario-leave-save').click();
  await expect(page.locator('#scenarios-title')).toContainText('Second');
  expect(writes).toBe(1); expect((await f.catalog()).items).toHaveLength(1);
});

test('reopening a cancelled draft rebuilds event choices for the same and another source', async ({ page, request }) => {
  const f = await setup(request); await open(page, f);
  for (const name of ['Source', 'Source', 'Second']) {
    await create(page, name);
    const event = page.getByLabel('Событие', { exact: true });
    await expect(event.getByRole('option', { name: 'По нажатию', exact: true })).toHaveCount(1);
    await type(page, 0, 'Сбросить Preview');
    await waitValid(page);
    await page.getByRole('button', { name: 'Отмена', exact: true }).click();
    await expect(form(page)).toBeHidden();
  }
  expect((await f.catalog()).items).toHaveLength(0);
});

test('same event scenarios keep identity and order on edit', async ({ page, request }) => {
  const f = await setup(request); const first = await f.add(); const second = await f.add();
  await open(page, f); await edit(page);
  await type(page, 0, 'Перейти на экран'); await pick(page, 0, 'Целевой экран', 'Destination'); await persist(page, 'update');
  const stored = (await f.catalog()).items;
  expect(stored.map(s => s.id)).toEqual([first.id, second.id]);
  expect(stored[0].actions).toEqual([{ type: 'navigate', screenId: f.screens[1] }]);
  expect(stored[1]).toEqual(second);
});

test('remote changes preserve dirty draft until explicit reload', async ({ page, request }) => {
  const f = await setup(request); const original = await f.add();
  await open(page, f); await edit(page);
  await type(page, 0, 'Перейти на экран'); await pick(page, 0, 'Целевой экран', 'Destination');
  await waitValid(page);
  const revision = (await f.catalog()).revision;
  await f.command('update-scenario', { expectedRevision: revision, scenario: { ...original, actions: [{ type: 'closeOverlay' }] } });
  await refresh(page);
  await expect(page.locator('#scenario-edit-conflict')).toContainText('Документ изменился');
  await expect(actions(page).first().getByLabel('Тип действия 1')).toHaveValue('navigate');
  await expect(save(page)).toBeDisabled();
  await page.getByRole('button', { name: 'Загрузить актуальное взаимодействие' }).click();
  await expect(actions(page).first().getByLabel('Тип действия 1')).toHaveValue('closeOverlay');
  await waitValid(page);
  await page.getByRole('button', { name: 'Отмена', exact: true }).click();
});

test('Viewer can navigate from overview but not edit', async ({ page, request }) => {
  const f = await setup(request); await f.add();
  await page.route('**/api/v1/documents?*', async route => {
    const result = await route.fetch(), body = await result.json(); body.items.forEach(item => item.role = 'Viewer');
    await route.fulfill({ response: result, json: body });
  });
  await open(page, f);
  await expect(page.locator('.scenario-group-name')).toHaveText('Source');
  await card(page).getByRole('button', { name: 'Source · По нажатию' }).click();
  await expect(page.locator('#scenarios-title')).toContainText('Source');
  await expect(page.locator('#scenario-create')).toBeHidden();
  await expect(card(page).getByRole('button', { name: /^Изменить взаимодействие|^Операции с взаимодействием/ })).toHaveCount(0);
});

for (const kind of ['create', 'update', 'delete']) test('unknown ' + kind + ' result retries the identical payload', async ({ page, request }) => {
  const f = await setup(request); if (kind !== 'create') await f.add();
  await open(page, f); const bodies = [];
  await page.route('**/commands/' + kind + '-scenario', async route => {
    bodies.push(route.request().postData());
    if (bodies.length === 1) { await route.fetch(); await route.abort(); }
    else await route.continue();
  });
  if (kind === 'create') { await resetDraft(page); await save(page).click(); }
  if (kind === 'update') { await edit(page); await type(page, 0, 'Закрыть оверлей'); await waitValid(page); await save(page).click(); }
  if (kind === 'delete') { await layer(page, 'Source'); await removeInteraction(page); await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click(); }
  await expect(page.locator('#scenario-command-error')).toContainText('неизвестен');
  await page.locator('#scenario-command-retry').click();
  await expect(page.locator('#scenario-command-status')).toContainText('подтверждено');
  expect(bodies).toHaveLength(2); expect(bodies[0]).toBe(bodies[1]);
  expect((await f.catalog()).items).toHaveLength(kind === 'delete' ? 0 : 1);
});

test('server rejection retains draft without writing document', async ({ page, request }) => {
  const f = await setup(request); await open(page, f); await resetDraft(page);
  await page.route('**/commands/create-scenario', route => route.fulfill({ status: 400, json: { code: 'INVALID_SCENARIO', message: 'At most 1000 scenarios are allowed.' } }));
  await save(page).click();
  await expect(page.locator('#scenario-command-error')).toContainText('отклонена');
  await expect(form(page)).toBeVisible();
  await expect(actions(page).first().getByLabel('Тип действия 1')).toHaveValue('resetPreview');
  expect((await f.catalog()).items).toHaveLength(0);
});

test('catalog error is not an empty state and can be retried', async ({ page, request }) => {
  const f = await setup(request); await f.add();
  await page.route('**/scenarios?*', route => route.fulfill({ status: 503, json: {} }), { times: 1 });
  await open(page, f);
  await expect(page.locator('#scenarios-status')).toContainText('Не удалось');
  await page.getByRole('button', { name: 'Повторить загрузку взаимодействий' }).click();
  await expect(card(page)).toHaveCount(1);
});

test('late screen response is not shown in new screen', async ({ page, request }) => {
  const f = await setup(request); await f.add();
  let release, entered;
  const gate = new Promise(r => release = r), held = new Promise(r => entered = r);
  await page.route('**/scenarios?*', async route => {
    const q = new URL(route.request().url()).searchParams;
    if (q.get('screenId') !== f.screens[0]) return route.continue();
    const response = await route.fetch(); entered(); await gate;
    await route.fulfill({ response }).catch(() => {});
  });
  await page.goto('/documents/' + f.id);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await screen(page, 'Start'); await held; await show(page, 'prototype');
  await screen(page, 'Destination');
  await expect(page.locator('#scenarios-status')).toContainText(/нет/i);
  release(); await expect(card(page)).toHaveCount(0);
});

test('potential action types are available before choosing a target; server restrictions are authoritative', async ({ page, request }) => {
  const f = await setup(request); await open(page, f);
  await page.route('**/scenario-capabilities?*', async route => {
    const response = await route.fetch(), body = await response.json();
    body.potentialActions = ['navigate']; body.actions = [];
    await route.fulfill({ response, json: body });
  });
  await create(page); await type(page, 0, 'Перейти на экран');
  await expect(actions(page).first().getByRole('option', { name: 'Сбросить Preview' })).toHaveCount(0);
  await pick(page, 0, 'Целевой экран', 'Destination');
  await expect(actions(page).first().locator('.interaction-action-error')).toHaveCount(0);
  await save(page).click();
  await expect(actions(page).first()).toContainText('Параметры не поддерживаются');
  await expect(form(page)).toHaveAttribute('data-valid','false');
});

test('undo and redo update the scenario and layer marker together', async ({ page, request }) => {
  const f = await setup(request); await open(page, f); await resetDraft(page); await persist(page);
  const row = page.getByRole('treeitem', { name: /Source, Button/ });
  await expect(row.locator('.layer-interaction')).toHaveCount(1);
  await page.getByRole('button', { name: 'Отменить действие', exact: true }).click();
  await expect(row.locator('.layer-interaction')).toHaveCount(0);
  await expect(card(page)).toHaveCount(0);
  expect((await f.catalog()).items).toHaveLength(0);
  await page.getByRole('button', { name: 'Повторить действие', exact: true }).click();
  await expect(row.locator('.layer-interaction')).toHaveCount(1);
  await expect(card(page)).toHaveCount(1);
  expect((await f.catalog()).items).toHaveLength(1);
});

test('failed object catalog read cannot be mistaken for an empty scenario list', async ({ page, request }) => {
  const f = await setup(request); await f.add();
  await page.route('**/datasets?*', route => {
    if (new URL(route.request().url()).searchParams.get('limit') === '100') return route.fulfill({ status: 503, json: {} });
    return route.continue();
  });
  await open(page, f);
  await expect(page.locator('#scenarios-status')).toContainText('Не удалось');
  await expect(page.getByRole('treeitem', { name: /Source, Button/ }).locator('.layer-interaction')).toHaveCount(1);
  await page.unroute('**/datasets?*');
  await page.getByRole('button', { name: 'Повторить загрузку взаимодействий' }).click();
  await expect(card(page)).toHaveCount(1);
});

test('late capability response cannot populate another node draft', async ({ page, request }) => {
  const f = await setup(request); await open(page, f);
  let release, entered;
  const gate = new Promise(r => release = r), held = new Promise(r => entered = r);
  await page.route('**/scenario-capabilities?*', async route => {
    if (new URL(route.request().url()).searchParams.get('nodeId') !== f.source) return route.continue();
    const response = await route.fetch(); entered(); await gate;
    await route.fulfill({ response }).catch(() => {});
  });
  await layer(page, 'Source');
  await page.getByRole('button', { name: 'Добавить взаимодействие', exact: true }).click();
  await held;
  await layer(page, 'Second');
  await page.getByRole('button', { name: 'Добавить взаимодействие', exact: true }).click();
  await expect(page.locator('#scenario-edit-source')).toContainText('Second');
  release();
  await type(page, 0, 'Сбросить Preview'); await persist(page);
  expect((await f.catalog()).items[0].nodeId).toBe(f.second);
});

test('actions can be edited using keyboard controls and cannot exceed the action limit', async ({ page, request }) => {
  test.setTimeout(120_000);
  const f = await setup(request); await f.add(f.source, Array.from({ length: 32 }, () => ({ type: 'resetPreview' })));
  await open(page, f); await edit(page);
  await expect(actions(page)).toHaveCount(32);
  await expect(page.getByRole('button', { name: 'Добавить действие', exact: true })).toBeDisabled();
  const remove = page.getByRole('button', { name: 'Операции с действием 32', exact: true });
  await remove.focus(); await remove.press('Enter');
  await page.getByRole('menuitem',{name:'Удалить действие',exact:true}).press('Enter');
  await expect(actions(page)).toHaveCount(31);
  const add = page.getByRole('button', { name: 'Добавить действие', exact: true });
  await add.focus(); await add.press('Enter');
  await expect(actions(page)).toHaveCount(32);
  await type(page, 31, 'Закрыть оверлей');
  await persist(page, 'update');
  expect((await f.catalog()).items[0].actions.at(-1)).toEqual({ type: 'closeOverlay' });
});

test('overview groups by element, collapses independently and uses theme tokens', async ({ page, request }) => {
  const f = await setup(request);
  await f.add(f.source, [{ type: 'navigate', screenId: f.screens[1] }]);
  await f.add(f.second);
  await f.add(f.source, [{ type: 'resetPreview' }, { type: 'closeOverlay' }]);
  await open(page, f);
  const groups = page.locator('.scenario-group');
  await expect(groups).toHaveCount(2);
  const source = groups.filter({ has: page.locator('.scenario-group-name', { hasText: 'Source' }) });
  await expect(source.locator('.scenario-group-count')).toHaveText('2');
  await expect(source.locator('.scenario-entry')).toHaveCount(2);
  await expect(source.locator('.scenario-row-caption').first()).toContainText('Destination');
  await expect(source.locator('.scenario-row-caption').last()).toContainText('2 действия');
  await expect(page.locator('#scenarios-pagination')).toBeHidden();
  await source.locator('summary').focus();
  await source.locator('summary').press('Enter');
  await expect(source.locator('.scenario-group-items')).toBeHidden();
  await expect(groups.nth(1).locator('.scenario-group-items')).toBeVisible();
  await source.locator('summary').click();
  await expect(source.locator('.scenario-group-items')).toBeVisible();
  await page.emulateMedia({ colorScheme: 'light' });
  const light = await source.locator('summary').evaluate(el => getComputedStyle(el).backgroundColor);
  await page.emulateMedia({ colorScheme: 'dark' });
  await expect.poll(() => source.locator('summary').evaluate(el => getComputedStyle(el).backgroundColor)).not.toBe(light);
  await source.getByRole('button', { name: 'Source · По нажатию' }).first().click();
  await expect(page.locator('#scenarios-title')).toHaveText('Source');
  await expect(card(page)).toHaveCount(2);
  await expect(card(page).first().getByRole('button', { name: /^Изменить взаимодействие/ })).toBeVisible();
});

test('overview paginates whole groups and preserves collapsed state across pages', async ({ page, request }) => {
  test.setTimeout(120_000);
  const f = await setup(request);
  await f.add(); await f.add(f.second); await f.add();
  for (let i = 0; i < 19; i++) {
    const nodeId = randomUUID();
    await f.command('add-node', { nodeId, parentId: f.screens[0], kind: 'Button', properties: { text: str('Extra ' + i) } });
    await f.add(nodeId);
  }
  await open(page, f);
  const groups = page.locator('.scenario-group');
  await expect(page.locator('#scenarios-count')).toHaveText('22');
  await expect(page.locator('#scenarios-number')).toHaveText('1–20 из 21');
  await expect(groups).toHaveCount(20);
  await expect(groups.first().locator('.scenario-entry')).toHaveCount(2);
  await groups.first().locator('summary').click();
  await expect(groups.first().locator('.scenario-group-items')).toBeHidden();
  await page.getByRole('button', { name: 'Следующие взаимодействия' }).click();
  await expect(page.locator('#scenarios-number')).toHaveText('21–21 из 21');
  await expect(groups).toHaveCount(1);
  await expect(groups.first().locator('.scenario-group-name')).toHaveText('Extra 18');
  await page.getByRole('button', { name: 'Предыдущие взаимодействия' }).click();
  await expect(groups.first().locator('.scenario-group-items')).toBeHidden();
});

test('authors typed variables, property bindings and conditional actions without JSON or MCP', async ({page,request})=>{
  test.setTimeout(120_000);
  const f=await setup(request);
  await open(page,f);
  const behavior=page.getByRole('region',{name:'Поведение прототипа',exact:true});
  await behavior.getByText('Переменные документа (0)',{exact:true}).click();
  await behavior.getByRole('button',{name:'Добавить переменную',exact:true}).click();
  await behavior.getByLabel('Имя переменной',{exact:true}).fill('canContinue');
  await behavior.getByLabel('Тип переменной',{exact:true}).selectOption('0');
  await behavior.getByLabel('Логическое значение',{exact:true}).selectOption('false');
  const created=page.waitForResponse(r=>r.url().endsWith('/commands/create-variable')&&r.request().method()==='POST');
  await behavior.getByRole('button',{name:'Сохранить переменную',exact:true}).click();
  expect((await created).ok()).toBe(true);
  await expect(behavior.getByText('Переменные документа (1)',{exact:true})).toBeVisible();
  const vars=await request.get(f.base+'/behavior/variables',{headers});
  expect(vars.ok()).toBe(true);
  const variable=(await vars.json()).items[0];
  expect(variable.name).toBe('canContinue');
  expect(variable.initialValue.boolean).toBe(false);

  await layer(page,'Second');
  await behavior.getByText('Привязки свойств',{exact:true}).click();
  const enabled=behavior.locator('.behavior-variable-row').filter({has:page.getByText('enabled',{exact:true})});
  await enabled.getByRole('button',{name:'Привязать',exact:true}).click();
  await behavior.getByLabel('Источник выражения',{exact:true}).selectOption('variable');
  await behavior.getByLabel('Переменная',{exact:true}).selectOption(variable.id);
  const bound=page.waitForResponse(r=>r.url().endsWith('/commands/set-property-binding')&&r.request().method()==='POST');
  await behavior.getByRole('button',{name:'Сохранить привязку',exact:true}).click();
  expect((await bound).ok()).toBe(true);
  await expect(behavior.getByText('Переменные документа (1)',{exact:true})).toBeVisible();
  const stored=await request.get(f.base+'/behavior/bindings/'+f.second,{headers});
  expect(stored.ok()).toBe(true);
  expect((await stored.json()).bindings.enabled).toMatchObject({type:'variable',variableId:variable.id});

  await create(page);
  await type(page,0,'Если');
  const row=actions(page).first();
  await row.getByLabel('Источник выражения',{exact:true}).first().selectOption('variable');
  await row.getByLabel('Переменная',{exact:true}).selectOption(variable.id);
  await row.getByLabel('Действие «тогда» 1',{exact:true}).selectOption('resetVariable');
  await row.getByLabel('Целевая переменная',{exact:true}).first().selectOption(variable.id);
  await row.getByRole('button',{name:'+ Иначе',exact:true}).click();
  await row.getByLabel('Действие «иначе» 1',{exact:true}).selectOption('setVariable');
  await row.getByLabel('Целевая переменная',{exact:true}).last().selectOption(variable.id);
  // A structurally complete but mistyped nested expression cannot be saved.
  await row.getByLabel('Тип значения',{exact:true}).selectOption('1');
  await expect(page.locator('#scenario-edit')).not.toContainText('BEHAVIOR_TYPE');
  await save(page).click();
  await expect(page.locator('#scenario-edit')).toContainText('BEHAVIOR_TYPE');
  await expect(form(page)).toHaveAttribute('data-valid','false');
  await row.getByLabel('Тип значения',{exact:true}).selectOption('0');
  await row.getByLabel('Логическое значение',{exact:true}).selectOption('true');
  await persist(page);
  const scenario=(await f.catalog()).items[0];
  expect(scenario.actions[0]).toMatchObject({
    type:'if',condition:{type:'variable',variableId:variable.id},
    thenActions:[{type:'resetVariable',variableId:variable.id}],
    elseActions:[{type:'setVariable',variableId:variable.id,expression:{type:'literal',value:{type:0,boolean:true}}}]
  });
  const usage=await request.get(f.base+'/behavior/variables/'+variable.id+'/usages',{headers});
  expect(usage.ok()).toBe(true);
  expect((await usage.json()).total).toBeGreaterThanOrEqual(2);
  const revision=(await request.get(f.base+'/behavior/variables',{headers}));
  const current=(await revision.json()).revision;
  const session=await request.post(f.base+'/preview/sessions',{headers,data:{revision:current,selection:{screenId:f.screens[0],variantId:null,datasetId:null,theme:0,viewport:{width:600,height:400}}}});
  expect(session.ok(),await session.text()).toBe(true);
  let snapshot=await session.json();
  for(const expected of [true,false]){
    const result=await request.post(f.base+'/preview/sessions/'+snapshot.sessionId+'/interact',{headers,data:{
      operationId:randomUUID(),expectedVersion:snapshot.version,operation:0,interactions:[{nodeId:f.source,event:'Click'}]
    }});
    expect(result.ok(),await result.text()).toBe(true);
    snapshot=await result.json();
    expect(snapshot.preview.session.variableValues[variable.id].boolean).toBe(expected);
  }
  expect((await (await request.get(f.base+'/behavior/variables',{headers})).json()).revision).toBe(current);
});

test('compact interaction rows expand in place and incomplete edits only show errors on Save',async({page,request},testInfo)=>{
  const f=await setup(request);
  await f.add(f.source,[{type:'navigate',screenId:f.screens[1]}]);
  await f.add(f.source,[{type:'resetPreview'},{type:'closeOverlay'}]);
  await open(page,f); await layer(page,'Source');
  await expect(card(page)).toHaveCount(2);
  const first=card(page).first().locator('.scenario-row-trigger');
  await expect(first).toHaveAttribute('aria-expanded','false');
  await expect(first).toContainText('Destination');
  await expect(card(page).last()).toContainText('2 действия');
  const collapsedHeight=await card(page).first().evaluate(el=>el.getBoundingClientRect().height);
  expect(collapsedHeight).toBeLessThan(48);
  await page.screenshot({path:testInfo.outputPath('interactions-collapsed.png')});
  await first.click();
  await expect(card(page).first().locator('#scenario-edit')).toBeVisible();
  await expect(first).toHaveAttribute('aria-expanded','true');
  await waitValid(page);
  await page.screenshot({path:testInfo.outputPath('interactions-expanded.png')});
  await first.click();
  await expect(form(page)).toBeHidden();
  await page.getByRole('button',{name:'Добавить взаимодействие',exact:true}).click();
  await page.getByRole('button',{name:'Операции с действием 1',exact:true}).click();
  await page.getByRole('menuitem',{name:'Удалить действие',exact:true}).click();
  await expect(page.locator('#scenario-edit-validation')).toHaveText('');
  await save(page).click();
  await expect(page.locator('#scenario-edit-validation')).toHaveText('Добавьте хотя бы одно действие.');
  await addAction(page,'Перейти на экран');
  await expect(actions(page).first().locator('.interaction-action-error')).toHaveCount(0);
  await expect(page.locator('#scenario-edit-validation')).toHaveText('');
  await expect(save(page)).toBeEnabled();
  await save(page).click();
  await expect(actions(page).first()).toContainText('Заполните параметры действия');
  expect((await f.catalog()).items).toHaveLength(2);
  await pick(page,0,'Целевой экран','Destination');
  await expect(actions(page).first().locator('.interaction-action-error')).toHaveCount(0);
  await persist(page);
  await expect(card(page)).toHaveCount(3);
});
