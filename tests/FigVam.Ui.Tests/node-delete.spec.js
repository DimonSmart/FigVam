const { test, expect, bearer } = require('./fixtures');
const { fulfillLayerPage } = require('./layer-fixture');
const { show } = require('./ui-panels');
async function setup(page) {
 await page.goto('/'); await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer); await page.getByRole('button',{name:'Продолжить',exact:true}).click();
 await page.getByLabel('Имя нового документа').fill('Delete layer'); await page.getByRole('button',{name:'Создать документ',exact:true}).click(); await page.getByRole('button',{name:'Создать страницу'}).click(); await show(page, 'screen'); await page.getByLabel('Ширина экрана').fill('800'); await page.getByLabel('Высота экрана').fill('600'); await page.getByRole('button',{name:'Создать экран'}).click();
 await expect(page.locator('#screens button.screen-select')).toHaveCount(1);
 const id='11111111-1111-1111-1111-111111111111'; let exists=true;
 await page.route('**/children/**', route=>fulfillLayerPage(route,exists?[{id,name:'Parent',kind:'Frame',childCount:0}]:[]));
 await page.route(`**/nodes/${id}?*`, route=>route.fulfill({json:{revision:Number(new URL(route.request().url()).searchParams.get('revision')),items:[{id,name:'Parent',semanticKey:null}]}}));
 await page.getByRole('button',{name:'Обновить страницы'}).click(); await page.getByRole('treeitem').first().click(); return {remove:()=>{exists=false;}};
}
async function openSelectionActions(page) {
 const trigger=page.getByRole('button',{name:'Действия с выделением'});
 await trigger.click();
 return page.getByRole('menu',{name:'Действия с выделением'});
}
async function deleteFromInspector(page) {
 const menu=await openSelectionActions(page);
 await menu.getByRole('menuitem',{name:'Удалить'}).click();
}
test('compact selection actions hide IDs and open from inspector, tree and canvas', async ({page})=>{
 await setup(page);
 await expect(page.locator('#inspector-selection')).toHaveText('Слой: Parent · Frame');
 await expect(page.locator('#inspector-selection')).not.toContainText('11111111-1111-1111-1111-111111111111');
 await expect(page.getByRole('group',{name:'Выравнивание и распределение'}).getByRole('button')).toHaveCount(8);
 await page.setViewportSize({width:1200,height:900});
 const sidebar=page.locator('.properties-sidebar');
 await expect(sidebar).toHaveCSS('width','283px');
 expect(await page.locator('#shell-design').evaluate(element=>element.scrollWidth<=element.clientWidth)).toBe(true);
 await page.emulateMedia({colorScheme:'dark'});
 expect(await sidebar.evaluate(element=>getComputedStyle(element).colorScheme)).toContain('dark');
 await page.emulateMedia({colorScheme:'light'});
 let menu=await openSelectionActions(page);
 await expect(menu.getByText('11111111-1111-1111-1111-111111111111',{exact:true})).toBeVisible();
 await expect(menu.getByRole('menuitem',{name:'Копировать ID'})).toBeVisible();
 await expect(menu.getByRole('menuitem',{name:'Удалить'})).toBeVisible();
 await page.keyboard.press('End');
 await expect(menu.getByRole('menuitem',{name:'Удалить'})).toBeFocused();
 await page.keyboard.press('Home');
 await expect(menu.getByRole('menuitem').first()).toBeFocused();
 await page.keyboard.press('Escape');
 await page.getByRole('treeitem').first().click({button:'right'});
 await expect(page.getByRole('menu',{name:'Действия с выделением'})).toBeVisible();
 await page.keyboard.press('Escape');
 await page.getByRole('button',{name:'Показать или скрыть инспектор'}).click();
 await expect(sidebar).toBeHidden();
 await page.locator('#viewport').click({button:'right',position:{x:12,y:12}});
 await expect(page.getByRole('menu',{name:'Действия с выделением'})).toBeVisible();
});
test('keyboard cancel, confirmation and retry after lost response', async ({page})=>{
 const fixture=await setup(page); let calls=[];
 await page.route('**/commands/delete-node', async route=>{const body=route.request().postDataJSON(); calls.push(body); if(calls.length===1){fixture.remove(); return route.abort();} await route.fulfill({json:{status:'ACCEPTED',documentId:page.url().split('/').at(-1),commandId:body.commandId,revision:10, pageId:null, screenId:null, nodeId:body.nodeId, versionId:null, affectedIds:[body.nodeId]}});});
 page.once('dialog', async d=>{expect(d.message()).toContain('Parent'); expect(d.message()).toContain('поддерево'); await d.dismiss();}); let menu=await openSelectionActions(page); await menu.getByRole('menuitem',{name:'Удалить'}).focus(); await page.keyboard.press('Enter'); expect(calls).toHaveLength(0);
 page.once('dialog', d=>d.accept()); menu=await openSelectionActions(page); await menu.getByRole('menuitem',{name:'Удалить'}).focus(); await page.keyboard.press('Enter'); await expect(page.locator('#node-delete-status')).toContainText('неизвестен'); await page.locator('#node-delete-retry').click(); await expect(page.locator('#inspector-selection')).toHaveText('Выберите слой.'); expect(calls[1]).toEqual(calls[0]); expect(Object.keys(calls[0]).sort()).toEqual(['commandId','nodeId']);
});
test('references and concurrent deletion are explained', async ({page})=>{
 const fixture=await setup(page); let code='SCENARIO_IN_USE'; await page.route('**/commands/delete-node', route=>route.fulfill({status:409,json:{code}})); page.on('dialog', d=>d.accept());
 await deleteFromInspector(page); await expect(page.locator('#node-delete-status')).toContainText('сценариях'); code='SCREEN_VARIANT_IN_USE'; await deleteFromInspector(page); await expect(page.locator('#node-delete-status')).toContainText('вариантах'); code='NODE_NOT_FOUND'; fixture.remove(); await deleteFromInspector(page); await expect(page.locator('#node-delete-status')).toContainText('уже удалён'); await expect(page.locator('#inspector-selection')).toHaveText('Выберите слой.');
});
test('late access refusal cannot affect the document list', async ({page})=>{
 await setup(page); let release, entered; const waiting=new Promise(r=>entered=r), gate=new Promise(r=>release=r); await page.route('**/commands/delete-node', async route=>{entered(); await gate; await route.fulfill({status:403,json:{code:'FORBIDDEN'}});});
 page.once('dialog', d=>d.accept()); await deleteFromInspector(page); await waiting; await page.getByRole('link',{name:'← Документы'}).click(); release(); await expect(page.locator('#documents-view')).toBeVisible();
});


test('viewer cannot delete and active access denial closes the document', async ({page})=>{
 await setup(page); await page.route('**/commands/delete-node', route=>route.fulfill({status:403,json:{code:'FORBIDDEN'}})); page.once('dialog', d=>d.accept()); await deleteFromInspector(page); await expect(page.locator('#editor-view')).toBeHidden();
 await page.route('**/api/v1/documents?*',async route=>{const response=await route.fetch(), body=await response.json(); body.items=body.items.map(item=>({...item,role:'Viewer'})); await route.fulfill({response,json:body});});
 await page.goto('/'); await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer); await page.getByRole('button',{name:'Продолжить',exact:true}).click(); await page.getByRole('link',{name:'Delete layer'}).click(); await page.getByRole('button',{name:/Экран /}).click(); await page.getByRole('treeitem').first().click(); const menu=await openSelectionActions(page); await expect(menu.getByRole('menuitem',{name:'Удалить'})).toHaveCount(0);
});


