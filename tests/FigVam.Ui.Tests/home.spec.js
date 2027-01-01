const { test, expect, bearer } = require('./fixtures');
const { openCreateDocument, openImportDocument } = require('./home-dialogs');

async function login(page) {
  await page.goto('/');
  await page.getByLabel('Bearer-токен').fill(bearer);
  await page.getByRole('button', { name: 'Продолжить' }).click();
  await expect(page.locator('#documents-view')).toBeVisible();
}

test('document dashboard preserves the primary create and import actions', async ({ page }) => {
  await login(page);
  await expect(page.getByRole('heading', { name: 'Документы', exact: true })).toBeVisible();
  await expect(page.locator('.home-sidebar')).toBeVisible();
  await expect(page.locator('#home-mcp')).toBeVisible();
  await expect(page.locator('#home-empty')).toBeVisible();
  await expect(page.locator('#home-storage')).toHaveText('Мои документы: 0 Б / 1.0 ГиБ');
  await expect(page.locator('#home-users')).toBeHidden();
  await expect(page.getByLabel('Файл документа (document.json или .figvam)')).toBeHidden();
  await expect(page.getByLabel('Имя нового документа')).toBeHidden();
  await openImportDocument(page);
  await expect(page.getByRole('dialog',{name:'Импорт документа'})).toBeVisible();
  await expect(page.getByLabel('Файл документа (document.json или .figvam)')).toBeFocused();
  await expect(page.getByLabel('Файл документа (document.json или .figvam)')).toHaveAccessibleDescription(/Повторный импорт того же документа не создаёт копию/);

  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog',{name:'Импорт документа'})).toBeHidden();
  await expect(page.locator('#open-import-document')).toBeFocused();
  await page.locator('#home-empty').getByRole('button',{name:'Создать первый документ'}).click();
  await expect(page.getByLabel('Имя нового документа')).toBeFocused();
  await page.getByLabel('Имя нового документа').fill('My first design');
  await page.getByRole('button', { name: 'Создать документ' }).click();
  await expect(page.getByRole('heading', { name: 'My first design' })).toBeVisible();

  await page.getByRole('link', { name: '← Документы' }).click();
  await expect(page.locator('#home-empty')).toBeHidden();
  await expect(page.locator('#document-list .document-art')).toHaveCount(1);
  await expect(page.locator('#home-count')).toHaveText('1');
  await expect(page.getByRole('link', { name: 'My first design' })).toBeVisible();
  const size=page.locator('#document-list .document-size');
  await expect(size).toHaveText(/^[1-9]\d*(?:\.\d+)? КиБ$/);
  await expect(page.locator('#home-storage')).toHaveText('Мои документы: '+await size.innerText()+' / 1.0 ГиБ');
});

test('small screens keep the document actions within the viewport', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await login(page);
  await expect(page.locator('#open-create-document')).toBeVisible();
  await expect(page.locator('#open-import-document')).toBeVisible();
  await openCreateDocument(page);
  await expect(page.getByRole('dialog',{name:'Новый документ'})).toBeVisible();
  const dialogSize = await page.getByRole('dialog',{name:'Новый документ'}).boundingBox();
  expect(dialogSize.x).toBeGreaterThanOrEqual(0);
  expect(dialogSize.x+dialogSize.width).toBeLessThanOrEqual(390);
  await page.keyboard.press('Escape');
  const overflowing = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
  expect(overflowing).toBe(false);
});

test('a rejected first Bearer sign-in is distinct from an expired established session', async ({ page }) => {
  await page.goto('/');
  const token = page.getByLabel('Bearer-токен', { exact: true });
  const submit = page.getByRole('button', { name: 'Продолжить', exact: true });
  await token.fill('incorrect-disposable-token');
  await submit.click();
  await expect(page.locator('#authentication-error')).toHaveText('Не удалось войти. Проверьте токен и попробуйте снова.');
  await expect(page.locator('#documents-view')).toBeHidden();
  await expect(page.locator('#error')).toBeEmpty();
  await expect(token).toBeFocused();

  await token.fill(bearer);
  await submit.click();
  await expect(page.locator('#home-count')).toHaveText('0');
  await page.route('**/api/v1/documents?*', route => route.fulfill({ status: 401 }), { times: 1 });
  await page.locator('#refresh').click();
  await expect(token).toBeVisible();
  await expect(page.locator('#error')).toHaveText('Сессия завершена. Войдите повторно.');
  await expect(page.locator('#authentication-error')).toBeEmpty();
});

test('administration is a separate navigation section for permitted users', async ({ page }) => {
  await page.route('**/api/auth/config', route => route.fulfill({ json: { mode: 'google' } }));
  await page.route('**/api/auth/session', route => route.fulfill({ json: {
    authenticated: true, csrfToken: 'test-csrf', actorId: 'google:admin', email: 'admin@example.test', admin: true
  } }));
  await page.route('**/api/v1/documents?*', route => route.fulfill({ json: { items: [], nextCursor: null } }));
  await page.route('**/api/users', route => route.fulfill({ json: { users: [] } }));
  await page.route('**/api/users/invitations', route=>route.fulfill({json:{enabled:true,invitations:[]}}));
  await page.goto('/');
  await expect(page.locator('#home-users')).toBeVisible();
  await expect(page.locator('.home-sidebar')).toBeVisible();
  await expect(page.locator('#user-admin')).toBeHidden();
  await page.getByRole('button', { name: 'Пользователи' }).click();
  await expect(page.locator('#user-admin')).toBeVisible();
  await expect(page.locator('#home-documents-content')).toBeHidden();
  await page.getByRole('button',{name:'Приглашения',exact:true}).click();
  await expect(page.getByRole('button',{name:'Создать приглашение',exact:true})).toBeEnabled();
  await page.getByRole('button', { name: 'Документы', exact: true }).click();
  await expect(page.locator('#home-documents-content')).toBeVisible();
  await expect(page.locator('#home-admin-content')).toBeHidden();
});

test('desktop dashboard loads layout CSS and keeps navigation and actions separated', async ({ page }, testInfo) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  const failedStyles = [];
  page.on('response', response => {
    if (response.url().endsWith('/home.css') && !response.ok())
      failedStyles.push(response.status());
  });
  await login(page);
  const geometry = await page.evaluate(() => {
    const rect = selector => {
      const { x, y, right, bottom, width, height } = document.querySelector(selector).getBoundingClientRect();
      return { x, y, right, bottom, width, height };
    };
    return {
      sidebar: rect('.home-sidebar'),
      main: rect('.home-main'),
      title: rect('.home-heading-title'),
      projects: rect('.home-projects'),
      actions: rect('.home-toolbar'),
      overflow: document.documentElement.scrollWidth > window.innerWidth + 1
    };
  });
  expect(failedStyles).toEqual([]);
  expect(geometry.sidebar.width).toBeGreaterThan(0);
  expect(geometry.main.x).toBeGreaterThanOrEqual(geometry.sidebar.right);
  expect(geometry.main.width).toBeGreaterThan(1000);
  expect(geometry.title.y).toBeLessThan(geometry.actions.bottom);
  expect(geometry.title.right).toBeLessThan(geometry.actions.x);
  expect(geometry.projects.y).toBeGreaterThan(geometry.actions.bottom);
  expect(geometry.overflow).toBe(false);
  await openImportDocument(page);
  await expect(page.locator('.home-file-input')).toHaveCSS('opacity','0');
  await page.screenshot({path:testInfo.outputPath('home-import-dialog.png')});
  await page.keyboard.press('Escape');

  await openCreateDocument(page);
  await page.getByLabel('Имя нового документа').fill('Design review');
  await page.screenshot({path:testInfo.outputPath('home-create-dialog.png')});
  await page.getByRole('button', { name: 'Создать документ' }).click();
  await page.getByRole('link', { name: '← Документы' }).click();
  const card = await page.locator('#document-list li').first().boundingBox();
  expect(card.width).toBeGreaterThan(200);
  expect(card.height).toBeGreaterThan(190);
  await page.screenshot({ path: testInfo.outputPath('home-desktop.png'), fullPage: true });
});

test('localized file picker displays selected filename without native button text', async ({ page }) => {
  await login(page);
  await openImportDocument(page);
  await page.getByLabel('Файл документа (document.json или .figvam)').setInputFiles({
    name: 'my-design.figvam', mimeType: 'application/zip', buffer: Buffer.from('fake')
  });
  await expect(page.locator('#import-file-name')).toHaveText('my-design.figvam');
  await expect(page.locator('.home-file-picker')).toBeVisible();
});

test('incompatible documents remain visible and only owners can delete without opening', async ({ page }) => {
  const old = '00000000-0000-0000-0000-000000000001';
  const viewer = '00000000-0000-0000-0000-000000000002';
  let deleted = false;
  await page.route('**/api/v1/documents?*', route => route.fulfill({ json: { items: [
    ...(!deleted ? [{ documentId: old, name: 'Old design', role: 'Owner', profileVersion: 2,
      currentProfileVersion: 5, compatibilityIssue: 'UNSUPPORTED_PROFILE_VERSION', revision: 3 }] : []),
    { documentId: viewer, name: 'Shared old design', role: 'Viewer', profileVersion: 2,
      currentProfileVersion: 5, compatibilityIssue: 'UNSUPPORTED_PROFILE_VERSION', revision: 0 }
  ], nextCursor: null } }));
  await page.route('**/commands/delete-document', async route => {
    const body = route.request().postDataJSON();
    expect(route.request().url()).toContain(old);
    expect(body.expectedRevision).toBe(3);
    deleted = true;
    await route.fulfill({ json: { status: 'ACCEPTED', documentId: old, commandId: body.commandId, revision: 4, pageId: null, screenId: null, nodeId: null, versionId: null, affectedIds: [] } });
  });
  await login(page);
  await expect(page.getByText('Old design', { exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Old design', exact: true })).toHaveCount(0);
  await expect(page.getByText('Несовместимый профиль: v2 (текущий v5)')).toHaveCount(2);
  await page.getByRole('button', { name: 'Действия с документом «Shared old design»' }).click();
  await expect(page.getByRole('menuitem', {name:'Сведения о документе'})).toBeVisible();
  await expect(page.getByRole('menuitem', {name:'Удалить документ'})).toHaveCount(0);
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: 'Действия с документом «Old design»' }).click();
  await page.getByRole('menuitem', { name: 'Удалить документ', exact: true }).click();
  await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(page.getByText('Old design', { exact: true })).toHaveCount(0);
  await expect(page.getByText('Shared old design', { exact: true })).toBeVisible();
});

test('owner can delete a compatible document directly from its card after confirmation', async ({ page }) => {
  await login(page);
  await openCreateDocument(page);
  await page.getByLabel('Имя нового документа').fill('Catalog deletion target');
  await page.getByRole('button', { name: 'Создать документ' }).click();
  await expect(page.getByRole('heading', { name: 'Catalog deletion target' })).toBeVisible();
  await page.getByRole('link', { name: '← Документы' }).click();
  const link = page.getByRole('link', { name: 'Catalog deletion target', exact: true });
  const trigger = page.getByRole('button', { name: 'Действия с документом «Catalog deletion target»' });
  const action = page.getByRole('menuitem', { name: 'Удалить документ', exact: true });
  let count = 0;
  await page.route('**/commands/delete-document', async route => {
    count++;
    expect(route.request().postDataJSON().expectedRevision).toBe(0);
    await route.continue();
  });
  await expect(link).toBeVisible();
  await trigger.click();
  await expect(action).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(action).toBeHidden();
  await trigger.click();
  await page.getByRole('heading', { name: 'Документы', exact: true }).click();
  await expect(action).toBeHidden();
  await trigger.click();
  await action.click();
  const dialog=page.getByRole('alertdialog');
  await expect(dialog).toContainText('Catalog deletion target');
  await dialog.getByRole('button',{name:'Отмена',exact:true}).click();
  expect(count).toBe(0);
  await expect(link).toBeVisible();
  await expect(page.locator('#documents-view')).toBeVisible();
  await trigger.click();
  await action.click();
  await dialog.getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(link).toHaveCount(0);
  await expect(page.locator('#status')).toContainText('Документ удалён');
  expect(count).toBe(1);
});

test('catalog menu respects owner permissions and deletes an unavailable document', async ({ page }) => {
  const item = (id, name, role, revision) => ({
    documentId: '00000000-0000-0000-0000-00000000000' + id, name, role, revision,
    compatibilityIssue: revision === null ? 'METADATA_UNAVAILABLE' : null
  });
  let deleted = false;
  const unavailable = item(3, 'Unknown revision', 'Owner', null);
  await page.route('**/api/v1/documents?*', route => route.fulfill({ json: { items: [
    item(1, 'Editable', 'Editor', 0), item(2, 'Read only', 'Viewer', null),
    ...(deleted ? [] : [unavailable])
  ], nextCursor: null } }));
  await page.route('**/commands/delete-document', async route => {
    const body = route.request().postDataJSON();
    expect(route.request().url()).toContain(unavailable.documentId);
    expect(body.expectedRevision).toBeNull();
    deleted = true;
    await route.fulfill({ json: { status: 'ACCEPTED', documentId: unavailable.documentId, commandId: body.commandId,
      revision: 0, pageId: null, screenId: null, nodeId: null, versionId: null, affectedIds: [unavailable.documentId] } });
  });
  await login(page);
  await expect(page.getByRole('link', { name: 'Editable' })).toBeVisible();
  for (const name of ['Editable','Read only']) {
    await page.getByRole('button',{name:`Действия с документом «${name}»`}).click();
    await expect(page.getByRole('menuitem',{name:'Сведения о документе'})).toBeVisible();
    await expect(page.getByRole('menuitem',{name:'Удалить документ'})).toHaveCount(0);
    await page.keyboard.press('Escape');
  }
  await page.getByRole('button', { name: 'Действия с документом «Unknown revision»' }).click();
  const action = page.getByRole('menuitem', { name: 'Удалить документ', exact: true });
  await expect(action).toBeEnabled();
  await action.click();
  const dialog=page.getByRole('alertdialog');
  await expect(dialog).toContainText('Unknown revision');
  await dialog.getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(page.getByText('Unknown revision', { exact: true })).toHaveCount(0);
  await expect(page.locator('#status')).toContainText('Документ удалён');
});

test('catalog details are available on demand while ordinary cards stay compact', async ({page})=>{
  const id='00000000-0000-0000-0000-000000000001';
  await page.route('**/api/v1/documents?*',route=>route.fulfill({json:{items:[
    {documentId:id,name:'Coffee UI Kit',role:'Owner',storageBytes:2097152,profileVersion:6,storageSchemaVersion:3,revision:13},
    {documentId:'00000000-0000-0000-0000-000000000002',name:'Shared',role:'Viewer',storageBytes:524288,profileVersion:6,storageSchemaVersion:3,revision:1}
  ],nextCursor:null,ownedStorageBytes:3145728}}));
  await login(page);
  const card=page.locator('#document-list > li').filter({hasText:'Coffee UI Kit'});
  await expect(card.locator('.document-size')).toHaveText('2.0 МиБ');
  await expect(page.locator('#home-storage')).toHaveText('Мои документы: 3.0 МиБ');
  await expect(page.locator('#document-list > li').filter({hasText:'Shared'}).locator('.document-size')).toHaveText('512.0 КиБ');
  await expect(card).not.toContainText('Профиль');
  await expect(card).not.toContainText('Ревизия');
  await expect(card).not.toContainText('Владелец');
  await expect(page.locator('#document-list > li').filter({hasText:'Shared'})).toContainText('Просмотр');
  const menu=card.getByRole('button',{name:'Действия с документом «Coffee UI Kit»'});
  await menu.click();
  await page.getByRole('menuitem',{name:'Сведения о документе'}).click();
  const dialog=page.getByRole('dialog',{name:'Coffee UI Kit'});
  await expect(dialog).toContainText('Владелец');
  await expect(dialog).toContainText('v6');
  await expect(dialog).toContainText('v3');
  await expect(dialog).toContainText('13');
  await expect(dialog).toContainText('2.0 МиБ');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(menu).toBeFocused();
});


test('quota status bar updates to read-only and maintenance restores usage', async ({page})=>{
  const quota=10*1024*1024;
  let used=8*1024*1024;
  let usageRequests=0;
  await page.route('**/api/v1/documents?*',async route=>{
    const response=await route.fetch();
    const json=await response.json();
    if(new URL(route.request().url()).searchParams.get('includeStorageUsage')==='true'){
      json.ownedStorageBytes=used;
      json.userQuotaBytes=quota;
    }
    await route.fulfill({response,json});
  });
  await page.route('**/api/v1/documents/*/storage-usage',route=>{
    usageRequests++;
    return route.fulfill({json:{ownedStorageBytes:used,userQuotaBytes:quota,readOnly:used>=quota,canMaintain:true}});
  });
  await login(page);
  await expect(page.locator('#home-storage')).toHaveText('Мои документы: 8.0 МиБ / 10.0 МиБ');
  await expect(page.locator('.home-storage .storage-quota-warning')).toContainText('Хранилище почти заполнено');
  await openCreateDocument(page);
  await page.getByLabel('Имя нового документа').fill('Quota example');
  await page.getByRole('button',{name:'Создать документ'}).click();
  await expect(page.getByRole('heading',{name:'Quota example'})).toBeVisible();
  await expect(page.locator('#editor-storage-warning')).toContainText('8.0 МиБ / 10.0 МиБ');
  await expect(page.locator('.workspace-status-bar #editor-storage-warning')).toBeVisible();
  used=11*1024*1024;
  await expect(page.locator('#editor-storage-warning')).toContainText('Только чтение',{timeout:22000});
  expect(usageRequests).toBeGreaterThanOrEqual(2);
  await page.setViewportSize({width:390,height:844});
  const warning=await page.locator('#editor-storage-warning').boundingBox();
  expect(warning.x).toBeGreaterThanOrEqual(0);
  expect(warning.x+warning.width).toBeLessThanOrEqual(390);
  await page.route('**/storage-maintenance',route=>{
    expect(route.request().postDataJSON().clearHistory).toBe(true);
    expect(route.request().postDataJSON().deleteSavedVersions).toBe(false);
    used=4*1024*1024;
    return route.fulfill({json:{code:'OK',beforeBytes:11*1024*1024,afterBytes:used,compacted:true}});
  });
  await page.locator('#editor-storage-warning').click();
  const dialog=page.getByRole('dialog',{name:'Освободить место'});
  await dialog.getByLabel('Очистить историю изменений и Undo/Redo этого документа. Старые ревизии восстановить будет нельзя.').check();
  await dialog.getByRole('button',{name:'Очистить и сжать'}).click();
  await expect(dialog).toContainText('После: 4.0 МиБ');
  await dialog.getByRole('button',{name:'Закрыть'}).click();
  await expect(page.locator('#editor-storage-warning')).toHaveText('4.0 МиБ / 10.0 МиБ');
  used=11*1024*1024;
  await page.getByRole('link',{name:'← Документы'}).click();
  await expect(page.locator('#editor-storage-warning')).toBeHidden();
  await expect(page.locator('.home-storage .storage-quota-warning')).toContainText('11.0 МиБ из 10.0 МиБ');
});

test('profile is editable without a document and admin usage shows charged storage',async({page})=>{
  const profile={email:'admin@example.test',name:'Initial Name',about:null};
  await page.route('**/api/auth/account',route=>route.fulfill({json:{email:profile.email,emailConfirmed:true,googleLinked:true,googleEnabled:true,passwordEnabled:true,csrfToken:'test-csrf'}}));
  await page.route('**/api/auth/config',route=>route.fulfill({json:{mode:'google'}}));
  await page.route('**/api/auth/session',route=>route.fulfill({json:{authenticated:true,csrfToken:'test-csrf',actorId:'google:admin',email:profile.email,name:profile.name,admin:true}}));
  await page.route('**/api/v1/documents?*',route=>route.fulfill({json:{items:[],nextCursor:null}}));
  await page.route('**/api/users/me',route=>{
    if(route.request().method()==='PUT'){
      expect(route.request().headers()['x-csrf-token']).toBe('test-csrf');
      Object.assign(profile,route.request().postDataJSON());
    }
    return route.fulfill({json:profile});
  });
  await page.route('**/api/users',route=>route.fulfill({json:{users:[{id:'a',...profile,enabled:true,isAdmin:true,hasPassword:false,documentCount:3,ownedStorageBytes:900,userQuotaBytes:1000,documents:[{name:"Big project",storageBytes:500,isDeleted:false},{name:"Small project",storageBytes:250,isDeleted:false},{name:"Third project",storageBytes:100,isDeleted:false},{name:null,storageBytes:50,isDeleted:true}],createdUtc:'2026-12-01T10:00:00Z',lastLoginUtc:'2026-12-25T10:00:00Z'},{id:'b',email:'other@example.test',name:null,enabled:true,isAdmin:false,hasPassword:false,documentCount:0,ownedStorageBytes:0,userQuotaBytes:1000,documents:[]} ]}}));
  await page.goto('/');
  await page.locator('#home-profile').click();
  await expect(page.getByLabel('Отображаемое имя')).toHaveValue('Initial Name');
  await expect(page.getByLabel('Email',{exact:true})).toHaveAttribute('readonly','');
  await page.getByLabel('Отображаемое имя').fill('New Name');
  await page.getByLabel('О себе').fill('Designer');
  await page.getByRole('button',{name:'Сохранить',exact:true}).click();
  await expect(page.getByText('Профиль сохранён.')).toBeVisible();
  await page.locator('#home-users').click();
  const row=page.locator('#user-admin-list li').filter({hasText:'New Name'});
  await expect(row).toContainText('3 док.');
  await expect(row).toContainText('90%');
  await expect(row).toContainText('Последний вход:');
  await expect(row.locator('.user-row-usage')).toHaveAttribute('data-severity','near');
  await expect(page.getByText('other@example.test')).toBeVisible();
  const toggle=row.getByRole('button',{name:'Документы по размеру'});
  await expect(toggle).toHaveAttribute('aria-expanded','false');
  await expect(row.getByText('Big project')).toBeHidden();
  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-expanded','true');
  await expect(row.locator('.user-row-project')).toHaveText(['Big project500 Б','Small project250 Б','Third project100 Б','Удалённый документ (сохранённые данные)50 Б']);
  const emptyRow=page.locator('#user-admin-list li').filter({hasText:'other@example.test'});
  await emptyRow.getByRole('button',{name:'Документы по размеру'}).click();
  await expect(emptyRow.getByText('Нет документов')).toBeVisible();
  await toggle.click();
  await expect(row.getByText('Big project')).toBeHidden();
  await toggle.click();
  await page.setViewportSize({width:390,height:844});
  expect(await page.evaluate(()=>document.documentElement.scrollWidth>window.innerWidth+1)).toBe(false);
  await page.locator('#home-profile').click();
  await expect(page.getByLabel('Отображаемое имя')).toHaveValue('New Name');
  await expect(page.getByLabel('О себе')).toHaveValue('Designer');
});

test('admin MCP limits inherit the current default and allow individual overrides',async({page})=>{
  let defaultLimit=8, override=null;
  await page.route('**/api/auth/config',route=>route.fulfill({json:{mode:'google'}}));
  await page.route('**/api/auth/session',route=>route.fulfill({json:{authenticated:true,csrfToken:'test-csrf',actorId:'google:admin',email:'admin@example.test',admin:true}}));
  await page.route('**/api/v1/documents?*',route=>route.fulfill({json:{items:[],nextCursor:null}}));
  await page.route('**/api/users',route=>route.fulfill({json:{defaultMcpDocumentLimit:defaultLimit,maxMcpDocumentLimit:1000,users:[
    {id:'member',email:'member@example.test',enabled:true,isAdmin:false,hasPassword:false,mcpDocumentLimitOverride:override,mcpDocumentLimit:override??defaultLimit,mcpDocumentCount:3}
  ]}}));
  await page.route('**/api/users/mcp-document-limit',route=>{
    expect(route.request().headers()['x-csrf-token']).toBe('test-csrf');
    defaultLimit=route.request().postDataJSON().limit;
    return route.fulfill({json:{code:'ACCEPTED'}});
  });
  await page.route('**/api/users/member/mcp-document-limit',route=>{
    expect(route.request().headers()['x-csrf-token']).toBe('test-csrf');
    override=route.request().postDataJSON().limit;
    return route.fulfill({json:{code:'ACCEPTED'}});
  });
  await page.goto('/');await page.locator('#home-users').click();
  const global=page.locator('.mcp-default-limit');
  const row=page.locator('#user-admin-list li').filter({hasText:'member@example.test'});
  await expect(global.getByLabel('Лимит MCP по умолчанию')).toHaveValue('8');
  await expect(row).toContainText('MCP: 3 / 8');
  await expect(row).toContainText('Наследуется общий лимит');
  await global.getByLabel('Лимит MCP по умолчанию').fill('12');
  await global.getByRole('button',{name:'Сохранить',exact:true}).click();
  await expect(row).toContainText('MCP: 3 / 12');
  await row.getByLabel('Личный лимит MCP').fill('5');
  await row.getByRole('button',{name:'Сохранить',exact:true}).click();
  await expect(row).toContainText('MCP: 3 / 5');
  await row.getByLabel('Личный лимит MCP').fill('');
  await row.getByRole('button',{name:'Сохранить',exact:true}).click();
  await expect(row).toContainText('MCP: 3 / 12');
  await expect(row).toContainText('Наследуется общий лимит');
  await page.setViewportSize({width:390,height:844});
  expect(await page.evaluate(()=>document.documentElement.scrollWidth>window.innerWidth+1)).toBe(false);
});

test('regular account has a profile but no administration tab',async({page})=>{
  await page.route('**/api/auth/config',route=>route.fulfill({json:{mode:'google'}}));
  await page.route('**/api/auth/session',route=>route.fulfill({json:{authenticated:true,csrfToken:'test-csrf',actorId:'google:member',email:'member@example.test',admin:false}}));
  await page.route('**/api/v1/documents?*',route=>route.fulfill({json:{items:[],nextCursor:null}}));
  await page.route('**/api/users/me',route=>route.fulfill({json:{email:'member@example.test',name:null,about:null}}));
  await page.goto('/');
  await expect(page.locator('#home-profile')).toBeVisible();
  await expect(page.locator('#home-users')).toBeHidden();
  await page.locator('#home-profile').click();
  await expect(page.getByLabel('Отображаемое имя')).toHaveValue('');
});

test('slash-separated names form nested folders and rename moves the same document', async ({ page }) => {
  await login(page);
  async function create(name) {
    await openCreateDocument(page);
    await page.getByLabel('Имя нового документа').fill(name);
    await page.getByRole('button', {name:'Создать документ'}).click();
    await expect(page.getByRole('heading', {name, exact:true})).toBeVisible();
    const url = page.url();
    await page.getByRole('link', {name:'← Документы'}).click();
    await expect(page.locator('#home-count')).not.toHaveText('');
    return new URL(url).pathname;
  }
  const id = await create('Libraries/UI/Ant');
  await expect(page.getByText(/Папок: \d+/)).toBeVisible();
  await create('Root document');
  await expect(page.getByRole('link',{name:'Root document',exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Libraries',exact:true}).click();
  await page.getByRole('button',{name:'UI',exact:true}).click();
  await expect(page.getByRole('link',{name:'Ant',exact:true})).toHaveAttribute('href',id);
  await page.getByRole('link',{name:'Ant',exact:true}).click();
  await expect(page.getByRole('heading',{name:'Libraries/UI/Ant',exact:true})).toBeVisible();
  await page.getByRole('link',{name:'← Документы'}).click();
  await expect(page.getByRole('link',{name:'Ant',exact:true})).toHaveAttribute('href',id);
  await openCreateDocument(page);
  await expect(page.getByLabel('Имя нового документа')).toHaveValue('Libraries/UI/');
  await page.getByRole('button',{name:'Создать документ'}).click();
  await expect(page.getByRole('dialog',{name:'Новый документ'}).getByRole('alert')).toHaveText('Укажите непустые части имени через /.');
  await page.keyboard.press('Escape');
  await page.getByRole('button',{name:'Действия с документом «Libraries/UI/Ant»'}).click();
  await page.getByRole('menuitem',{name:'Переименовать / переместить'}).click();
  await page.getByLabel('Полное имя документа').fill('Ant');
  await page.getByRole('button',{name:'Сохранить',exact:true}).click();
  await expect(page.getByRole('dialog',{name:'Переименовать / переместить'})).toBeHidden();
  await page.getByRole('navigation',{name:'Папки документов'}).getByRole('button',{name:'Все документы'}).click();
  await expect(page.getByRole('button',{name:'Libraries',exact:true})).toHaveCount(0);
  await expect(page.getByRole('link',{name:'Ant',exact:true})).toHaveAttribute('href',id);
  await page.getByRole('searchbox',{name:'Поиск документов'}).fill('Ant');
  await page.getByRole('button',{name:'Найти',exact:true}).click();
  await expect(page.getByRole('link',{name:'Root document',exact:true})).toHaveCount(0);
  await expect(page.getByRole('link',{name:'Ant',exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Очистить поиск'}).click();
  await expect(page.getByRole('link',{name:'Root document',exact:true})).toBeVisible();
});
