const { test, expect, bearer } = require('./fixtures');
const { show, openSize} = require('./ui-panels');
const { randomUUID } = require('node:crypto');
async function open(page, id) {
  await page.goto(`/documents/${id}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await expect(page.locator('#editor-view')).toBeVisible();
}
async function setup(request) {
  const id = randomUUID(), pageId = randomUUID(), screenId = randomUUID();
  const headers = { Authorization: `Bearer ${bearer}` };
  expect((await request.post('/api/v1/documents', { headers, data: { documentId: id, name: 'Resize' } })).ok()).toBeTruthy();
  for (const [name, data] of [['add-page', { pageId }], ['add-screen', { pageId, screenId, dimensions: { width: 640, height: 480 } }]])
    expect((await request.post(`/api/v1/documents/${id}/commands/${name}`, { headers, data: { commandId: randomUUID(), ...data } })).ok()).toBeTruthy();
  return { id, pageId, screenId };
}
const width = page => page.locator('#screen-resize').getByLabel('Ширина', { exact: true });
const height = page => page.locator('#screen-resize').getByLabel('Высота', { exact: true });
const selectedScreen = page => page.locator('#screens button.screen-select[aria-pressed="true"]');
async function expectConfirmed(page, widthValue, heightValue) {
  const screen = selectedScreen(page);
  await expect(screen).toBeVisible();
  await expect(screen).toContainText(`${widthValue} × ${heightValue}`);
}
async function select(page) {
  await page.locator('#screens button.screen-select').first().click();
  await expectConfirmed(page, 640, 480);
  await openSize(page,'#screen-resize'); await expect(width(page)).toHaveValue('640');
  await openSize(page,'#screen-resize'); await expect(height(page)).toHaveValue('480');
}
test('version errors remain independent of resize errors', async ({ page, request }) => {
  const { id } = await setup(request); await open(page, id); await select(page);
  await show(page, 'version'); await page.getByLabel('Имя версии (необязательно)').fill('Исходная');
  await show(page, 'version'); await page.getByRole('button', { name: 'Создать версию', exact:true }).click();
  const restore = page.getByRole('button', { name: 'Действия с версией Исходная' });
  await expect(restore).toBeVisible();
  await page.locator('#close-version-history').click();
  await openSize(page,'#screen-resize'); await width(page).fill('-1');
  await page.locator('#resize-width').press('Enter');
  await expect(page.locator('#screen-size-error')).toContainText('неотрицательные');
  await page.route('**/commands/save', route => route.fulfill({ status: 403, json: { code: 'FORBIDDEN' } }), { times: 1 });
  await show(page, 'version'); await page.getByRole('button', { name: 'Создать версию', exact:true }).click();
  await expect(page.locator('#version-error')).toContainText('Нет доступа');
  await page.route('**/commands/restore', route => route.fulfill({ status: 409, json: { code: 'REVISION_CONFLICT' } }), { times: 1 });
  await restore.click(); await page.getByRole('menuitem',{name:/Восстановить версию Исходная/}).click();
  await page.getByRole('alertdialog').getByRole('button',{name:'Восстановить',exact:true}).click();
  await expect(page.locator('#restore-error')).toContainText('конфликтует');
  await expect(page.locator('#screen-size-error')).toContainText('неотрицательные');
});
test('edits dimensions and receives a second client resize', async ({ page, context, request }) => {
  const { id } = await setup(request), second = await context.newPage();
  await open(page, id); await open(second, id); await select(page); await select(second);
  await openSize(page,'#screen-resize'); await width(page).fill('800');
  await openSize(page,'#screen-resize'); await height(page).fill('600');
  await page.locator('#resize-width').press('Enter');
  await expectConfirmed(page, 800, 600);
  await expectConfirmed(second, 800, 600);
  await openSize(second,'#screen-resize'); await width(second).fill('900');
  await second.locator('#resize-width').press('Enter');
  await expectConfirmed(page, 900, 600);
});
test('validates and retries the same uncertain command', async ({ page, request }) => {
  const { id } = await setup(request); await open(page, id); await select(page);
  await openSize(page,'#screen-resize'); await width(page).fill('-1');
  await page.locator('#resize-width').press('Enter');
  await expect(page.locator('#screen-size-error')).toContainText('неотрицательные');
  const bodies = [];
  await page.route('**/commands/resize-screen', async route => {
    bodies.push(route.request().postData());
    if (bodies.length === 1) { await route.abort(); return; }
    await route.continue();
  });
  await openSize(page,'#screen-resize'); await width(page).fill('700');
  await page.locator('#resize-width').press('Enter');
  await expectConfirmed(page, 640, 480);
  await page.locator('#resize-retry').click();
  await expectConfirmed(page, 700, 480);
  expect(bodies[0]).toBe(bodies[1]);
});
test('refusal leaves confirmed dimensions unchanged and Viewer sees read-only values', async ({ page, context, request }) => {
  const { id } = await setup(request); await open(page, id); await select(page);
  await page.route('**/commands/resize-screen', route => route.fulfill({ status: 403, json: { code: 'FORBIDDEN' } }));
  await openSize(page,'#screen-resize'); await width(page).fill('999');
  await page.locator('#resize-width').press('Enter');
  await expect(page.locator('#screen-size-error')).toContainText('Нет доступа');
  await expectConfirmed(page, 640, 480);
  const viewer = await context.newPage();
  await viewer.route('**/api/v1/documents?*', async route => { const response = await route.fetch(), body = await response.json(); for (const item of body.items) item.role = 'Viewer'; await route.fulfill({ response, json: body }); });
  await open(viewer, id); await select(viewer);
  await expect(viewer.locator('#screen-resize')).toBeVisible();
  await expect(width(viewer)).not.toBeEditable();
  await expect(height(viewer)).not.toBeEditable();
});
test('keeps a refusal visible when an overlapping state refresh redraws the screen', async ({ page, request }) => {
  const { id } = await setup(request); await open(page, id); await select(page);
  let release, entered;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  await page.route('**/pages/*/screens?*', async route => {
    const response = await route.fetch(); entered(); await gate; await route.fulfill({ response });
  });
  try {
    const added = await request.post(`/api/v1/documents/${id}/commands/add-page`, {
      headers: { Authorization: `Bearer ${bearer}` },
      data: { commandId: randomUUID(), pageId: randomUUID() }
    });
    expect(added.ok()).toBeTruthy();
    await held;
    await page.route('**/commands/resize-screen', route => route.fulfill({ status: 403, json: { code: 'FORBIDDEN' } }));
    await openSize(page,'#screen-resize'); await width(page).fill('999');
    await page.locator('#resize-width').press('Enter');
    await expect(page.locator('#screen-size-error')).toContainText('Нет доступа');
    release();
    await page.unrouteAll({ behavior: 'wait' });
    await expect(page.locator('#pages > li > .page-select')).toHaveCount(2);
    await expect(page.locator('#screen-size-error')).toContainText('Нет доступа');
    await expectConfirmed(page, 640, 480);
    await openSize(page,'#screen-resize'); await width(page).fill('700');
    await expect(page.locator('#screen-size-error')).toBeEmpty();
  } finally {
    release();
    await page.unrouteAll({ behavior: 'wait' });
  }
});
test('retains a local draft while a remote resize updates the confirmed size', async ({ page, context, request }) => {
  const { id } = await setup(request), second = await context.newPage();
  await open(page, id); await open(second, id); await select(page); await select(second);
  let release, entered;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  await page.route('**/commands/resize-screen', async route => {
    entered(route.request().postDataJSON()); await gate; await route.continue();
  });
  try {
    await openSize(page,'#screen-resize'); await width(page).fill('750');
    const body = await held;
    expect(body).toMatchObject({ dimensions: { width: 750, height: 480 }, updateWidth: true, updateHeight: false });
    await openSize(second,'#screen-resize'); await height(second).fill('500');
    await second.locator('#resize-height').press('Enter');
    await expectConfirmed(page, 640, 500);
    await openSize(page,'#screen-resize'); await expect(width(page)).toHaveValue('750');
    await openSize(page,'#screen-resize'); await expect(height(page)).toHaveValue('500');
    release();
    await expectConfirmed(page, 750, 500);
    await expectConfirmed(second, 750, 500);
  } finally { release(); }
});
test('ignores a delayed resize response after logout', async ({ page, request }) => {
  const { id } = await setup(request); await open(page, id); await select(page);
  let release, entered;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  await page.route('**/commands/resize-screen', async route => { const response = await route.fetch(); entered(); await gate; await route.fulfill({ response }).catch(() => {}); });
  await openSize(page,'#screen-resize'); await width(page).fill('710');
  await page.locator('#resize-width').press('Enter'); await held;
  await show(page, 'account'); await page.locator('#profile-signout').click();
  release(); await page.unroute('**/commands/resize-screen');
  await expect(page.locator('#editor-view')).toBeHidden();
  await expect(page.locator('#authentication')).toBeVisible();
  await open(page, id); await page.locator('#screens button.screen-select').first().click();
  await expectConfirmed(page, 710, 480);
  await expect(page.locator('#resize-retry')).toBeHidden();
});
test('delayed resize response does not replace the newly selected screen', async ({ page, request }) => {
  const { id, pageId } = await setup(request), otherScreen = randomUUID();
  const response = await request.post(`/api/v1/documents/${id}/commands/add-screen`, {
    headers: { Authorization: `Bearer ${bearer}` },
    data: { commandId: randomUUID(), pageId, screenId: otherScreen, dimensions: { width: 320, height: 240 } }
  });
  expect(response.ok()).toBeTruthy();
  await open(page, id); await select(page);
  let release, entered, finished;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  const completed = new Promise(resolve => { finished = resolve; });
  await page.route('**/commands/resize-screen', async route => {
    const result = await route.fetch(); entered(); await gate;
    await route.fulfill({ response: result }).catch(() => {}); finished();
  });
  await openSize(page,'#screen-resize'); await width(page).fill('710');
  await page.locator('#resize-width').press('Enter'); await held;
  await page.locator('#screens button.screen-select[data-screen-id="' + otherScreen + '"]').click();
  await expectConfirmed(page, 320, 240);
  const delivered = page.waitForResponse(response => response.url().endsWith('/commands/resize-screen'));
  release(); await completed; await (await delivered).finished();
  await page.evaluate(() => new Promise(resolve => setTimeout(resolve, 0)));
  await expect(page.locator('#screens button.screen-select[data-screen-id="' + otherScreen + '"]')).toHaveAttribute('aria-pressed', 'true');
  await expectConfirmed(page, 320, 240);
  await openSize(page,'#screen-resize'); await expect(width(page)).toHaveValue('320');
  await expect(page.locator('#resize-retry')).toBeHidden();
});
test('delayed resize response does not alter another document', async ({ page, request }) => {
  const first = await setup(request), second = await setup(request);
  await open(page, first.id); await select(page);
  let release, entered, finished;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  const completed = new Promise(resolve => { finished = resolve; });
  await page.route('**/commands/resize-screen', async route => {
    const result = await route.fetch(); entered(); await gate;
    await route.fulfill({ response: result }).catch(() => {}); finished();
  });
  await openSize(page,'#screen-resize'); await width(page).fill('710');
  await page.locator('#resize-width').press('Enter'); await held;
  await page.getByRole('link', { name: '← Документы' }).click();
  await page.locator(`#document-list a[href="/documents/${second.id}"]`).click();
  await expect(page.locator('#editor-view')).toBeVisible(); await select(page);
  const delivered = page.waitForResponse(response => response.url().endsWith('/commands/resize-screen'));
  release(); await completed; await (await delivered).finished();
  await page.evaluate(() => new Promise(resolve => setTimeout(resolve, 0)));
  await expect(page).toHaveURL(new RegExp(second.id));
  await expectConfirmed(page, 640, 480);
  await openSize(page,'#screen-resize'); await expect(width(page)).toHaveValue('640');
  await expect(page.locator('#resize-retry')).toBeHidden();
});
