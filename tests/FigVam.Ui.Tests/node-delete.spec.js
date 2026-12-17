const { test, expect, bearer } = require('./fixtures');
const { randomUUID } = require('node:crypto');
async function setup(page, request) {
 const documentId=randomUUID(), pageId=randomUUID(), screenId=randomUUID();
 const id='11111111-1111-1111-1111-111111111111';
 const headers={Authorization:`Bearer ${bearer}`}, base=`/api/v1/documents/${documentId}`;
 async function post(path,data) { const response=await request.post(path,{headers,data}); expect(response.ok(),await response.text()).toBeTruthy(); }
 const command=(name,data)=>post(`${base}/commands/${name}`,{commandId:randomUUID(),...data});
 await post('/api/v1/documents',{documentId,name:'Delete layer'});
 await command('add-page',{pageId});
 await command('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
 await command('add-node',{nodeId:id,parentId:screenId,kind:'Frame'});
 await command('set-node-name',{nodeId:id,name:'Parent'});
 await page.goto(`/documents/${documentId}`); await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer); await page.getByRole('button',{name:'Продолжить',exact:true}).click();
 await page.locator('#screens button.screen-select').first().click();
 await page.getByRole('treeitem').first().click(); return {remove:()=>command('delete-node',{nodeId:id})};
}
async function openSelectionActions(page) {
 const trigger=page.getByRole('button',{name:'Действия с выделением'});
 await trigger.click();
 return page.getByRole('menu',{name:'Действия с выделением'});
}
async function deleteFromInspector(page) {
 const menu=await openSelectionActions(page);
 await menu.getByRole('menuitem',{name:'Удалить'}).click();
 await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click();
}
test('compact selection actions hide IDs and open from inspector, tree and canvas', async ({page,request})=>{
 await setup(page,request);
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
test('keyboard cancel, confirmation and retry after lost response', async ({page,request})=>{
 await setup(page,request); let calls=[];
 await page.route('**/commands/delete-node', async route=>{calls.push(route.request().postDataJSON()); if(calls.length===1){const response=await route.fetch(); expect(response.ok()).toBeTruthy(); return route.abort();} await route.continue();});
 let menu=await openSelectionActions(page); await menu.getByRole('menuitem',{name:'Удалить'}).focus(); await page.keyboard.press('Enter');
 const dialog=page.getByRole('alertdialog'); await expect(dialog).toContainText('Parent'); await expect(dialog).toContainText('поддерево');
 await expect(dialog.getByRole('button',{name:'Отмена'})).toBeFocused(); await page.keyboard.press('Escape'); await expect(dialog).toBeHidden(); expect(calls).toHaveLength(0);
 menu=await openSelectionActions(page); await menu.getByRole('menuitem',{name:'Удалить'}).focus(); await page.keyboard.press('Enter'); await dialog.getByRole('button',{name:'Удалить',exact:true}).click(); await expect(page.locator('#node-delete-status')).toContainText('неизвестен'); await page.locator('#node-delete-retry').click(); await expect(page.locator('#inspector-selection')).toHaveText('Выберите слой.'); expect(calls[1]).toEqual(calls[0]); expect(Object.keys(calls[0]).sort()).toEqual(['commandId','nodeId']);
});
test('references and concurrent deletion are explained', async ({page,request})=>{
 const fixture=await setup(page,request); let code='SCENARIO_IN_USE'; await page.route('**/commands/delete-node', async route=>{if(code==='NODE_NOT_FOUND') await fixture.remove(); await route.fulfill({status:409,json:{code}});});
 await deleteFromInspector(page); await expect(page.locator('#node-delete-status')).toContainText('сценариях'); code='SCREEN_VARIANT_IN_USE'; await deleteFromInspector(page); await expect(page.locator('#node-delete-status')).toContainText('вариантах'); code='NODE_NOT_FOUND'; await deleteFromInspector(page); await expect(page.locator('#node-delete-status')).toContainText('уже удалён'); await expect(page.locator('#inspector-selection')).toHaveText('Выберите слой.');
});
test('late access refusal cannot affect the document list', async ({page,request})=>{
 await setup(page,request); let release, entered; const waiting=new Promise(r=>entered=r), gate=new Promise(r=>release=r); await page.route('**/commands/delete-node', async route=>{entered(); await gate; await route.fulfill({status:403,json:{code:'FORBIDDEN'}});});
 await deleteFromInspector(page); await waiting; await page.getByRole('link',{name:'← Документы'}).click(); release(); await expect(page.locator('#documents-view')).toBeVisible();
});


test('viewer cannot delete and active access denial closes the document', async ({page,request})=>{
 await setup(page,request); await page.route('**/commands/delete-node', route=>route.fulfill({status:403,json:{code:'FORBIDDEN'}})); await deleteFromInspector(page); await expect(page.locator('#editor-view')).toBeHidden();
 await page.route('**/api/v1/documents?*',async route=>{const response=await route.fetch(), body=await response.json(); body.items=body.items.map(item=>({...item,role:'Viewer'})); await route.fulfill({response,json:body});});
 await page.goto('/'); await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer); await page.getByRole('button',{name:'Продолжить',exact:true}).click(); await page.getByRole('link',{name:'Delete layer'}).click(); await page.getByRole('button',{name:/Экран /}).click(); await page.getByRole('treeitem').first().click(); const menu=await openSelectionActions(page); await expect(menu.getByRole('menuitem',{name:'Удалить'})).toHaveCount(0);
});


