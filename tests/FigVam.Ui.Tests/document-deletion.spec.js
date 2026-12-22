const { openCreateDocument } = require('./home-dialogs');
const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');

async function createAndClose(page) {
  await page.goto('/');
  await page.getByLabel('Bearer-токен').fill(bearer);
  await page.getByRole('button',{name:'Продолжить'}).click();
  await openCreateDocument(page); await page.getByLabel('Имя нового документа').fill('Deletion target');
  await page.getByRole('button',{name:'Создать документ'}).click();
  await expect(page.getByRole('heading',{name:'Deletion target'})).toBeVisible();
  await show(page,'file');
  await expect(page.getByRole('menuitem',{name:'Удалить документ'})).toHaveCount(0);
  await page.keyboard.press('Escape');
  await page.getByRole('link',{name:'← Документы'}).click();
  await expect(page.locator('#documents-view')).toBeVisible();
}
async function remove(page, accept=true) {
  await page.getByRole('button',{name:'Действия с документом «Deletion target»'}).click();
  await page.getByRole('menuitem',{name:'Удалить документ'}).click();
  const dialog=page.getByRole('alertdialog');
  await expect(dialog).toContainText('Deletion target');
  await expect(dialog.getByRole('button',{name:'Отмена',exact:true})).toBeFocused();
  if(accept)await dialog.getByRole('button',{name:'Удалить',exact:true}).click();
  else await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
}
test('close does not delete; catalog confirmation cancels or deletes exactly once',async({page})=>{
  let count=0,body;
  await page.route('**/commands/delete-document',async route=>{count++;body=route.request().postDataJSON();await route.continue();});
  await createAndClose(page);
  expect(count).toBe(0);
  await remove(page,false);
  expect(count).toBe(0);
  await expect(page.getByRole('link',{name:'Deletion target'})).toBeVisible();
  await remove(page);
  await expect(page.getByRole('link',{name:'Deletion target'})).toHaveCount(0);
  await expect(page.locator('#status')).toContainText('Документ удалён');
  expect(count).toBe(1);expect(body.expectedRevision).toBe(0);
});
test('catalog deletion reports conflict and access refusal',async({page})=>{
  await createAndClose(page);
  for(const [status,code,message] of [[409,'REVISION_CONFLICT','Документ изменился'],[403,'FORBIDDEN','Нет доступа']]){
    await page.route('**/commands/delete-document',route=>route.fulfill({status,json:{code}}),{times:1});
    await remove(page);
    await expect(page.locator('#error')).toContainText(message);
    await expect(page.getByRole('link',{name:'Deletion target'})).toBeVisible();
    await expect(page.locator('#editor-view')).toBeHidden();
  }
});
test('catalog deletion retries a lost acknowledgement with the same payload',async({page})=>{
  await createAndClose(page);
  const bodies=[];
  await page.route('**/commands/delete-document',async route=>{
    bodies.push(route.request().postData());
    if(bodies.length===1){await route.fetch();await route.abort();}else await route.continue();
  });
  await remove(page);
  await expect(page.locator('#error')).toContainText('неизвестен');
  await page.locator('#retry').click();
  await expect(page.getByRole('link',{name:'Deletion target'})).toHaveCount(0);
  expect(bodies).toHaveLength(2);expect(bodies[1]).toBe(bodies[0]);
});
