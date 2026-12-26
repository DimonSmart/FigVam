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
  await expect(page.locator('.member-table tbody tr')).toHaveCount(1);
}

test('new sharing form grants Viewer by default', async ({page}) => {
  await openDocument(page);
  const role=page.getByLabel('Роль участника');
  await expect(role).toHaveValue('Viewer');
  await expect(role.locator('option:checked')).toHaveText('Просмотр');
  await page.getByLabel('Email или ID пользователя').fill('default-viewer');
  const sent=page.waitForRequest(request=>request.method()==='POST'&&request.url().endsWith('/members'));
  await page.getByRole('button',{name:'Добавить',exact:true}).click();
  expect((await sent).postDataJSON()).toEqual({memberId:'default-viewer',role:'Viewer'});
  await expect(page.locator('#member-status')).toContainText('Просмотр');
  const row=page.locator('.member-table tbody tr').filter({hasText:'default-viewer'});
  await expect(row.getByRole('combobox')).toHaveValue('Viewer');
  await expect(page.locator('#presence-list')).not.toContainText('default-viewer');
  await expect(page.getByLabel('Email или ID пользователя')).toHaveValue('');
});

test('keyboard assignment and confirmed removal use the real API', async ({ page }) => {
  await openDocument(page);
  const member = page.getByLabel('Email или ID пользователя');
  await member.focus(); await page.keyboard.type('another-user'); await page.keyboard.press('Tab');
  await expect(page.getByLabel('Роль участника')).toBeFocused();
  await page.getByLabel('Роль участника').selectOption('Editor');
  await page.keyboard.press('Tab'); await expect(page.getByRole('button', { name: 'Добавить',exact:true })).toBeFocused();
  await page.keyboard.press('Enter'); await expect(page.locator('#member-status')).toContainText('Редактирование');
  const row=page.locator('.member-table tbody tr').filter({hasText:'another-user'});
  await expect(row.getByRole('combobox')).toHaveValue('Editor');
  const changed=page.waitForRequest(request=>request.method()==='PATCH'&&request.url().endsWith('/members'));
  await row.getByRole('combobox').selectOption('Viewer');
  expect((await changed).postDataJSON()).toEqual({memberId:'another-user',role:'Viewer'});
  await expect(row.getByRole('combobox')).toHaveValue('Viewer');
  let requests = 0; page.on('request', req => { if (req.method() === 'DELETE' && req.url().includes('/members/')) requests++; });
  await page.getByRole('button', { name: 'Удалить участника another-user',exact:true }).click();
  const dialog=page.getByRole('alertdialog');
  await expect(dialog).toContainText('another-user');
  await dialog.getByRole('button',{name:'Отмена',exact:true}).click(); expect(requests).toBe(0);
  await page.getByRole('button', { name: 'Удалить участника another-user',exact:true }).click();
  await dialog.getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(page.locator('#member-status')).toContainText('Участник удалён'); await expect(row).toHaveCount(0); expect(requests).toBe(1);
});

test('protected storage owner, duplicate grants, malformed IDs and server denial are explained', async ({page})=>{
  await openDocument(page);
  const owner=page.locator('.member-table tbody tr').filter({hasText:'local-developer'});
  await expect(owner).toContainText('Владелец хранилища');
  await expect(owner.getByRole('combobox')).toHaveCount(0);
  await expect(owner.getByRole('button')).toHaveCount(0);
  const input=page.getByLabel('Email или ID пользователя');
  await input.fill('local-developer');
  await page.getByRole('button',{name:'Добавить',exact:true}).click();
  await expect(page.locator('#member-error')).toContainText('Пользователь уже имеет доступ');
  await input.fill('   ');
  await page.getByRole('button',{name:'Добавить',exact:true}).click();
  await expect(page.locator('#member-error')).toContainText('корректный ID');
  await input.fill('other');
  await page.route('**/members', route => route.request().method()==='POST'?route.fulfill({ status:403,json:{code:'FORBIDDEN'} }):route.fallback());
  await page.getByRole('button',{name:'Добавить',exact:true}).click();
  await expect(page.locator('#member-error')).toContainText('Нет прав');
  await expect(page.locator('.member-table')).toHaveCount(0);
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

test('primary owner remains protected even after granting another Owner', async ({ page }) => {
  await openDocument(page);
  await page.getByLabel('Email или ID пользователя').fill('another-owner');
  await page.getByLabel('Роль участника').selectOption('Owner');
  await page.getByRole('button', { name:'Добавить',exact:true }).click();
  await expect(page.locator('#member-status')).toContainText('Участник добавлен');
  const primary=page.locator('.member-table tbody tr').filter({hasText:'local-developer'});
  const another=page.locator('.member-table tbody tr').filter({hasText:'another-owner'});
  await expect(primary.getByRole('combobox')).toHaveCount(0);
  await expect(primary.getByRole('button')).toHaveCount(0);
  await expect(another.getByRole('combobox')).toHaveValue('Owner');
  await expect(another.getByRole('button')).toBeVisible();
});

test('roster refresh sees offline grants, retries reads and fits a narrow screen',async({page,request},testInfo)=>{
  await openDocument(page);
  const root='/api/v1'+new URL(page.url()).pathname;
  const response=await request.post(root+'/members',{headers:{Authorization:'Bearer '+bearer},data:{memberId:'offline@example.invalid',role:'Editor'}});
  expect(response.ok()).toBeTruthy();
  await page.route('**/members',route=>route.request().method()==='GET'?route.fulfill({status:503,json:{code:'SERVICE_UNAVAILABLE'}}):route.fallback(),{times:1});
  await page.locator('#member-management').getByRole('button',{name:'Обновить список'}).click();
  await expect(page.locator('#member-management').getByRole('button',{name:'Повторить'})).toBeVisible();
  await expect(page.getByRole('button',{name:'Добавить',exact:true})).toBeDisabled();
  await page.locator('#member-management').getByRole('button',{name:'Повторить'}).click();
  const row=page.locator('.member-table tbody tr').filter({hasText:'offline@example.invalid'});
  await expect(row.getByRole('combobox')).toHaveValue('Editor');
  await expect(page.locator('#presence-list')).not.toContainText('offline@example.invalid');
  await page.setViewportSize({width:320,height:640});
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  await expect(row.getByRole('button')).toBeVisible();
  await page.setViewportSize({width:1440,height:940});
  await page.screenshot({path:testInfo.outputPath('collaboration-member-list.png')});
  expect((await request.delete(root+'/members/offline%40example.invalid',{headers:{Authorization:'Bearer '+bearer}})).ok()).toBeTruthy();
  await row.getByRole('combobox').selectOption('Viewer');
  await expect(page.locator('#member-error')).toContainText('Доступ этого пользователя уже отозван');
  await expect(row).toHaveCount(0);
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
  const listUrl='**/api/v1/documents/'+documentId+'/members';
  await page.route(listUrl, route=>route.request().method()==='GET'?route.fulfill({json:{items:[
    {memberId:'other-owner',role:'Owner',name:'Storage owner',email:'other@example.invalid',isStorageOwner:true,isCurrentUser:false,isDisabled:false},
    {memberId:'local-developer',role:'Owner',name:'Current owner',email:'current@example.invalid',isStorageOwner:false,isCurrentUser:true,isDisabled:false}
  ]}}):route.fallback());
  await page.locator('#member-management').getByRole('button',{name:'Обновить список'}).click();
  const self=page.locator('.member-table tbody tr').filter({hasText:'Current owner'});
  await expect(self.getByRole('combobox')).toBeVisible();
  await expect(self).toContainText('current@example.invalid');
  const memberUrl = listUrl + (remove ? '/local-developer' : '');
  await page.route(memberUrl, async route => {
    if(route.request().method()==='GET')return route.fallback();
    expect(route.request().method()).toBe(remove ? 'DELETE' : 'PATCH');
    if (!remove) expect(route.request().postDataJSON()).toEqual({memberId:'local-developer',role:'Viewer'});
    changed = true;
    await route.fulfill({ json: { code:'ACCEPTED', documentId } });
  });
  if (remove) {
    await self.getByRole('button',{name:'Удалить участника Current owner'}).click();
    await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click();
    await expect(page.getByRole('heading', { name: 'Документы', exact: true })).toBeVisible();
    await expect(page.locator('#status')).toContainText('Доступ к документу больше не предоставлен');
  } else {
    await self.getByRole('combobox').selectOption('Viewer');
    await page.getByRole('alertdialog').getByRole('button',{name:'Изменить',exact:true}).click();
    await show(page, 'share');
    await expect(page.locator('#member-management')).toBeHidden();
    await expect(page.locator('#status')).toContainText('Ваши права изменились');
  }
  expect(changed).toBe(true);
});

for (const action of ['navigate', 'logout']) test(`pending requests do not update after ${action}`, async ({ page }) => {
  await openDocument(page);
  let release; const gate = new Promise(resolve => release = resolve); let count = 0;
  await page.route('**/members', async route => { if(route.request().method()!=='POST')return route.fallback(); count++; await gate; await route.fulfill({ status: 409, json: { code: 'LAST_OWNER' } }).catch(() => {}); });
  await page.getByLabel('Email или ID пользователя').fill('someone');
  await page.getByRole('button', { name: 'Добавить',exact:true }).click();
  await expect(page.getByRole('button', { name: 'Добавить',exact:true })).toBeDisabled();
  if (action === 'navigate') await page.getByRole('link', { name: '← Документы' }).click();
  else {await show(page, 'account'); await page.locator('#profile-signout').click();}
  release();
  if (action === 'navigate') { await page.getByRole('link', { name: 'Members target' }).click(); await show(page, 'share'); await expect(page.locator('#member-error')).toBeEmpty(); }
  else await expect(page.getByRole('heading', { name: 'Вход', exact: true })).toBeVisible();
  expect(count).toBe(1);
});
test('unknown outcome leaves stale Owner view and explains how to recover', async ({ page }) => {
  await openDocument(page);
  await page.route('**/members', route => route.request().method()==='POST'?route.abort('failed'):route.fallback());
  await page.getByLabel('Email или ID пользователя').fill('new-user');
  await page.getByRole('button', { name: 'Добавить',exact:true }).click();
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
