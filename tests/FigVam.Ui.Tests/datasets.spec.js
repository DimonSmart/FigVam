const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');
async function enter(page) {
 await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
 await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
}
async function workspace(page) {
 await page.getByRole('button', {name:'Датасеты',exact:true}).click();
}
async function open(page) {
 await page.goto('/'); await enter(page);
 await page.getByLabel('Имя нового документа').fill('Data'); await page.getByRole('button', {name:'Создать документ',exact:true}).click();
 await workspace(page); await expect(page.locator('#datasets-status')).toContainText('Датасетов пока нет');
}
async function create(page,name,fixture,format='json') {
 await page.getByRole('button',{name:'Новый датасет',exact:true}).click();
 const dialog=page.getByRole('dialog');
 await dialog.getByLabel('Имя датасета').fill(name);
 await dialog.getByLabel('Формат нового снимка').selectOption(format);
 await dialog.getByLabel('Содержимое нового снимка').fill(fixture);
 await dialog.getByRole('button',{name:'Создать датасет'}).click();
}
async function json(page) {
 await page.getByRole('tab',{name:'JSON',exact:true}).click();
 return page.locator('#dataset-fixture');
}
async function menu(page,name) {
 const trigger=page.getByLabel('Операции: '+name,{exact:true});
 if(!await trigger.locator('..').evaluate(el=>el.open))await trigger.click();
}
test('table and JSON share one draft; save, rename, duplicate and delete',async ({page})=>{
 await open(page);await create(page,'People','[{"name":"Ana","active":false},{"name":"Bob","active":null}]');
 await expect(page.locator('#dataset-title')).toHaveText('People');
 await page.getByRole('textbox',{name:'name 1',exact:true}).fill('Anna');
 const field=await json(page);await expect(field).toHaveValue('[{"name":"Anna","active":false},{"name":"Bob","active":null}]');
 await page.getByRole('tab',{name:'Таблица',exact:true}).click();
 await expect(page.getByRole('textbox',{name:'name 1',exact:true})).toHaveValue('Anna');
 await page.getByRole('button',{name:'Сохранить',exact:true}).click();
 await expect(page.getByRole('button',{name:'Сохранить',exact:true})).toBeDisabled();
 await menu(page,'People');page.once('dialog',d=>d.accept('People renamed'));await page.getByRole('button',{name:'Переименовать',exact:true}).click();
 await expect(page.locator('#dataset-title')).toHaveText('People renamed');
 await menu(page,'People renamed');page.once('dialog',d=>d.accept('Copy'));await page.getByRole('button',{name:'Дублировать',exact:true}).click();
 await expect(page.locator('#dataset-title')).toHaveText('Copy');
 await expect(await json(page)).toHaveValue('[{"name":"Anna","active":false},{"name":"Bob","active":null}]');
 await page.getByRole('tab',{name:'Связи',exact:true}).click();await expect(page.getByText('Датасет не используется.')).toBeVisible();
 await menu(page,'Copy');page.once('dialog',d=>d.accept());await page.getByRole('button',{name:'Удалить датасет',exact:true}).click();
 await expect(page.locator('#datasets-list')).not.toContainText('Copy');
 await create(page,'CSV','name\nC','csv');await expect(page.locator('#dataset-title')).toHaveText('CSV');await expect(await json(page)).toHaveValue('[{"name":"C"}]');
});
test('retries a lost response with the same command',async({page})=>{
 await open(page);const bodies=[];await page.route('**/commands/add-dataset',async route=>{bodies.push(route.request().postData());if(bodies.length===1){await route.fetch();await route.abort();}else await route.continue();});
 await create(page,'Once','[]');await expect(page.locator('#datasets-error')).toContainText('неизвестен');
 await page.getByRole('button',{name:'Повторить операцию с датасетом'}).click();await expect(page.locator('#dataset-title')).toHaveText('Once');await expect(await json(page)).toHaveValue('[]');
 expect(bodies).toHaveLength(2);expect(bodies[0]).toBe(bodies[1]);
});
test('viewer reads fixture without mutation controls',async({page,request})=>{
 const id=randomUUID(),datasetId=randomUUID(),headers={Authorization:`Bearer ${bearer}`};
 expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'View'}})).ok()).toBeTruthy();
 expect((await request.post(`/api/v1/documents/${id}/commands/add-dataset`,{headers,data:{commandId:randomUUID(),datasetId,name:'Fixture',fixtureJson:'[1]'}})).ok()).toBeTruthy();
 await page.route('**/api/v1/documents?*',async route=>{const response=await route.fetch(),body=await response.json();for(const item of body.items)item.role='Viewer';await route.fulfill({response,json:body});});
 await page.goto(`/documents/${id}`);await enter(page);await workspace(page);await page.locator('#datasets-list').getByRole('button',{name:/Fixture/}).click();
 await expect(page.locator('#dataset-fixture')).toHaveValue('[1]');await expect(page.locator('#dataset-fixture')).not.toBeEditable();await expect(page.getByRole('button',{name:'Новый датасет'})).toBeDisabled();
});
test('invalid JSON and conflict keep the draft',async({page})=>{
 await open(page);await create(page,'Fixture','[]');await expect(page.locator('#dataset-title')).toHaveText('Fixture');
 const field=await json(page);await field.fill('{');await expect(page.getByRole('button',{name:'Сохранить',exact:true})).toBeDisabled();
 await expect(page.getByRole('tab',{name:'Таблица'})).toBeDisabled();await field.fill('[1]');
 await page.route('**/commands/replace-dataset-fixture',route=>route.fulfill({status:409,json:{code:'REVISION_CONFLICT'}}));
 await page.getByRole('button',{name:'Сохранить',exact:true}).click();await expect(page.locator('#datasets-error')).toContainText('Документ изменился');
 await expect(field).toHaveValue('[1]');await expect(page.getByRole('button',{name:'Копировать черновик'})).toBeVisible();
});
test('search spans metadata pages without visible pagination or fixture reads',async({page})=>{
 await open(page);let listReads=0,fixtureReads=0;await page.route('**/datasets/**/fixture?*',route=>{fixtureReads++;return route.continue();});
 await page.route('**/datasets?*',async route=>{listReads++;const url=new URL(route.request().url()),offset=Number(url.searchParams.get('offset'));
 return route.fulfill({json:{revision:Number(url.searchParams.get('revision')),total:101,items:Array.from({length:offset?1:100},(_,i)=>({id:randomUUID(),name:`Dataset ${offset+i+1}`,fixtureBytes:2}))}});});
 // Reload through a document refresh, which invalidates the catalog revision.
 await page.reload();await enter(page);await workspace(page);await expect(page.locator('#datasets-list')).toContainText('Dataset 101');
 await page.getByLabel('Поиск датасетов').fill('Dataset 101');await expect(page.locator('#datasets-list li')).toHaveCount(1);expect(listReads).toBeGreaterThanOrEqual(2);expect(fixtureReads).toBe(0);
});
