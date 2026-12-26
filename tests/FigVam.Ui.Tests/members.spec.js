const { openCreateDocument } = require('./home-dialogs');
const { randomUUID } = require('node:crypto');
const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');

async function openDocument(page) {
  await page.goto('/');
  await page.getByLabel('Bearer-токен').fill(bearer);
  await page.getByRole('button', { name: 'Продолжить' }).click();
  await openCreateDocument(page); await page.getByLabel('Имя нового документа').fill('Members target');
  await page.getByRole('button', { name: 'Создать документ' }).click();
  await expect(page.getByRole('heading', { name: 'Members target' })).toBeVisible();
  await show(page, 'share');
}

test('new sharing form grants Viewer by default', async ({page}) => {
  await openDocument(page);
  const role=page.getByLabel('Роль участника');
  await expect(role).toHaveValue('Viewer');
  await expect(role.locator('option:checked')).toHaveText('Просмотр');
  await page.getByLabel('ID участника').fill('default-viewer');
  const sent=page.waitForRequest(request=>request.method()==='PUT'&&request.url().endsWith('/members'));
  await page.getByRole('button',{name:'Назначить роль'}).click();
  expect((await sent).postDataJSON()).toEqual({memberId:'default-viewer',role:'Viewer'});
  await expect(page.locator('#member-status')).toContainText('Просмотр');
});

test('keyboard assignment and confirmed removal use the real API', async ({ page }) => {
  await openDocument(page);
  const member = page.getByLabel('ID участника');
  await member.focus(); await page.keyboard.type('another-user'); await page.keyboard.press('Tab');
  await expect(page.getByLabel('Роль участника')).toBeFocused();
  await page.getByLabel('Роль участника').selectOption('Editor');
  await page.keyboard.press('Tab'); await expect(page.getByRole('button', { name: 'Назначить роль' })).toBeFocused();
  await page.keyboard.press('Enter'); await expect(page.locator('#member-status')).toContainText('Редактирование');
  let requests = 0; page.on('request', req => { if (req.method() === 'DELETE' && req.url().includes('/members/')) requests++; });
  await page.getByRole('button', { name: 'Удалить участника' }).click();
  const dialog=page.getByRole('alertdialog');
  await expect(dialog).toContainText('another-user');
  await dialog.getByRole('button',{name:'Отмена',exact:true}).click(); expect(requests).toBe(0);
  await page.getByRole('button', { name: 'Удалить участника' }).click();
  await dialog.getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(page.locator('#member-status')).toContainText('Участник удалён'); expect(requests).toBe(1);
});

test('last owner, malformed IDs and server denial are explained', async ({ page }) => {
  await openDocument(page);
  await page.getByLabel('ID участника').fill('local-developer');
  await page.getByLabel('Роль участника').selectOption('Viewer');
  await page.getByRole('button', { name: 'Назначить роль' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'последнего Owner' })).toBeVisible();
  await page.getByRole('button', { name: 'Удалить участника' }).click();
  await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(page.locator('#member-error')).toContainText('последнего Owner');
  await page.getByLabel('ID участника').fill('   ');
  await page.getByRole('button', { name: 'Назначить роль' }).click();
  await expect(page.locator('#member-error')).toContainText('корректный ID');
  await page.getByLabel('ID участника').fill('other');
  await page.route('**/members', route => route.fulfill({ status: 403, json: { code: 'FORBIDDEN' } }));
  await page.getByRole('button', { name: 'Назначить роль' }).click();
  await expect(page.locator('#member-error')).toContainText('Нет прав');
});

for (const role of ['Editor', 'Viewer']) test(`${role} does not see controls`, async ({ page }) => {
  await openDocument(page);
  await page.route('**/api/v1/documents?*', async route => { const response = await route.fetch(); const body = await response.json(); body.items.forEach(item => item.role = role); await route.fulfill({ response, json: body }); });
  await page.getByRole('link', { name: '← Документы' }).click();
  await page.getByRole('link', { name: 'Members target' }).click(); await show(page, 'share');
  await expect(page.getByRole('heading', { name: 'Members target' })).toBeVisible();
  await expect(page.locator('#member-management')).toBeHidden();
  await page.unrouteAll({ behavior: 'wait' });
});

test('storage owner cannot demote or remove themselves before another Owner accepts storage', async ({ page }) => {
  await openDocument(page);
  await page.getByLabel('ID участника').fill('another-owner');
  await page.getByLabel('Роль участника').selectOption('Owner');
  await page.getByRole('button', { name: 'Назначить роль' }).click();
  await expect(page.locator('#member-status')).toContainText('назначена');
  await page.getByLabel('ID участника').fill('local-developer');
  await page.getByLabel('Роль участника').selectOption('Viewer');
  await page.getByRole('button', { name: 'Назначить роль' }).click();
  await expect(page.locator('#member-error')).toContainText('Другой владелец должен принять хранилище');
  await expect(page.locator('#member-management')).toBeVisible();
  await page.getByRole('button', { name: 'Удалить участника' }).click();
  await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(page.locator('#member-error')).toContainText('Другой владелец должен принять хранилище');
  await expect(page.locator('#member-management')).toBeVisible();
});

// The loopback bearer identifies one fixed actor (the storage owner).
// Simulate the accepted response of a different, non-storage Owner to keep
// the UI reconciliation paths covered without violating the storage contract.
for (const remove of [false, true]) test(`non-storage Owner can ${remove ? 'remove' : 'demote'} themselves`, async ({ page }) => {
  await openDocument(page);
  const documentId = new URL(page.url()).pathname.split('/').pop();
  let changed = false;
  await page.route('**/api/v1/documents?*', async route => {
    const response = await route.fetch(), body = await response.json();
    if (changed) {
      if (remove) body.items = body.items.filter(item => item.documentId !== documentId);
      else body.items.forEach(item => { if (item.documentId === documentId) item.role = 'Viewer'; });
    }
    await route.fulfill({ response, json: body });
  });
  const memberUrl = '**/api/v1/documents/' + documentId + '/members' + (remove ? '/local-developer' : '');
  await page.route(memberUrl, async route => {
    expect(route.request().method()).toBe(remove ? 'DELETE' : 'PUT');
    if (!remove) expect(route.request().postDataJSON()).toEqual({memberId:'local-developer',role:'Viewer'});
    changed = true;
    await route.fulfill({ json: { code:'ACCEPTED', documentId } });
  });
  await page.getByLabel('ID участника').fill('local-developer');
  if (remove) {
    await page.getByRole('button', { name: 'Удалить участника' }).click();
    await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click();
    await expect(page.getByRole('heading', { name: 'Документы', exact: true })).toBeVisible();
    await expect(page.locator('#status')).toContainText('Доступ к документу больше не предоставлен');
  } else {
    await page.getByLabel('Роль участника').selectOption('Viewer');
    await page.getByRole('button', { name: 'Назначить роль' }).click();
    await show(page, 'share');
    await expect(page.locator('#member-management')).toBeHidden();
    await expect(page.locator('#status')).toContainText('Ваши права изменились');
  }
  expect(changed).toBe(true);
});

for (const action of ['navigate', 'logout']) test(`pending requests do not update after ${action}`, async ({ page }) => {
  await openDocument(page);
  let release; const gate = new Promise(resolve => release = resolve); let count = 0;
  await page.route('**/members', async route => { count++; await gate; await route.fulfill({ status: 409, json: { code: 'LAST_OWNER' } }).catch(() => {}); });
  await page.getByLabel('ID участника').fill('someone');
  await page.getByRole('button', { name: 'Назначить роль' }).click();
  await expect(page.getByRole('button', { name: 'Назначить роль' })).toBeDisabled();
  if (action === 'navigate') await page.getByRole('link', { name: '← Документы' }).click();
  else {await show(page, 'account'); await page.locator('#profile-signout').click();}
  release();
  if (action === 'navigate') { await page.getByRole('link', { name: 'Members target' }).click(); await show(page, 'share'); await expect(page.locator('#member-error')).toBeEmpty(); }
  else await expect(page.getByRole('heading', { name: 'Вход', exact: true })).toBeVisible();
  expect(count).toBe(1);
});
test('unknown outcome leaves stale Owner view and explains how to recover', async ({ page }) => {
  await openDocument(page);
  await page.route('**/members', route => route.abort('failed'));
  await page.getByLabel('ID участника').fill('local-developer');
  await page.getByRole('button', { name: 'Назначить роль' }).click();
  await expect(page.getByRole('heading', { name: 'Документы', exact: true })).toBeVisible();
  await expect(page.locator('#error')).toContainText('Не удалось подтвердить результат');
});

test('live access reconciliation demotes and restores an open document', async ({page, request}) => {
  test.setTimeout(70000);
  await openDocument(page);
  const documentUrl=page.url();
  const root = '/api/v1' + new URL(documentUrl).pathname;
  const pageId = randomUUID();
  const [a, b] = Array.from({ length: 2 }, () => ({ id: randomUUID(), node: randomUUID() }));
  async function command(name, data) {
    const response = await request.post(`${root}/commands/${name}`, {
      headers: { Authorization: `Bearer ${bearer}` },
      data: { commandId: randomUUID(), ...data }
    });
    expect(response.ok()).toBeTruthy();
  }
  await command('add-page', { pageId });
  for (const screen of [a, b]) {
    await command('add-screen', { pageId, screenId: screen.id, dimensions: { width: 320, height: 240 } });
    await command('add-node', { nodeId: screen.node, parentId: screen.id, kind: 'Frame' });
  }
  await page.reload();
  await page.getByLabel('Bearer-токен').fill(bearer);
  await page.getByRole('button', { name: 'Продолжить' }).click();
  const button = screen => page.locator(`.screen-select[data-screen-id="${screen.id}"]`);
  const visual = screen => page.locator(`#screen-boundary [data-visual-node="${screen.node}"]`);
  await expect(visual(a)).toBeVisible();
  await button(b).click();
  await expect(visual(b)).toBeVisible();
  await show(page, 'share');
  await expect(page.locator('#member-management')).toBeVisible();

  await page.locator('#document-mode-editor').click();
  const screenReads = [];
  page.on('request', request => {
    const url = new URL(request.url());
    if (url.pathname === `${root}/screens/${a.id}/layout` ||
      (url.pathname === `${root}/nodes` && url.searchParams.get('screenId') === a.id)) {
      screenReads.push(url.pathname);
    }
  });
  let role='Viewer';
  await page.route('**/api/v1/documents?*', async route=>{
    const response=await route.fetch(), body=await response.json();
    body.items.forEach(item=>item.role=role);
    await route.fulfill({response,json:body});
  });
  await expect(page.locator('#page-access')).toHaveText('Только просмотр страниц.',{timeout:25000});
  await expect(visual(b)).toBeVisible();
  await show(page,'share');
  await expect(page.locator('#member-management')).toBeHidden();
  await page.locator('#document-mode-editor').click();
  await expect(page.getByRole('heading',{name:'Members target'})).toBeVisible();
  expect(page.url()).toBe(documentUrl);
  await button(a).click();
  await expect(visual(a)).toBeVisible();
  await expect(page.locator(`#layers [data-id="${a.node}"]`)).toBeVisible();
  expect(screenReads).toEqual(expect.arrayContaining([`${root}/nodes`, `${root}/screens/${a.id}/layout`]));
  role='Owner';
  await expect(page.locator('#page-access')).toHaveText('',{timeout:25000});
  expect(page.url()).toBe(documentUrl);
});
