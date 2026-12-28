const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');
async function setup(request) {
 const id=randomUUID(), pageId=randomUUID(), screenId=randomUUID(), headers={Authorization:`Bearer ${bearer}`};
 expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'Variants'}})).ok()).toBeTruthy();
 for(const [name,data] of [['add-page',{pageId}],['add-screen',{pageId,screenId,dimensions:{width:640,height:480}}]]) expect((await request.post(`/api/v1/documents/${id}/commands/${name}`,{headers,data:{commandId:randomUUID(),...data}})).ok()).toBeTruthy();
 return {id,screenId,headers};
}
async function open(page,id) { await page.goto(`/documents/${id}`); await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer); await page.getByRole('button',{name:'Продолжить',exact:true}).click(); await page.locator('#screens button.screen-select').first().click(); await show(page, 'variants'); await expect(page.locator('#screen-variants-list')).toContainText('Базовое состояние'); }
test('creates and retries the same command after a lost response, then handles refusal',async({page,request})=>{
 const {id}=await setup(request); await open(page,id); const bodies=[];
 await page.route('**/commands/add-screen-variant',async route=>{bodies.push(route.request().postData()); if(bodies.length===1){await route.fetch(); await route.abort();}else await route.continue();});
 await page.getByLabel('Имя нового варианта').fill('Once'); await page.getByRole('button',{name:'Создать пустой вариант'}).click(); await expect(page.locator('#screen-variants-error')).toContainText('неизвестен'); await page.getByRole('button',{name:'Повторить создание варианта'}).click(); await expect(page.locator('#screen-variants-list')).toContainText('Once'); expect(bodies[0]).toBe(bodies[1]);
 await page.unroute('**/commands/add-screen-variant'); await page.route('**/commands/add-screen-variant',route=>route.fulfill({status:403,json:{code:'FORBIDDEN'}})); await page.getByLabel('Имя нового варианта').fill('Denied'); await page.getByRole('button',{name:'Создать пустой вариант'}).click(); await expect(page.locator('#screen-variants-error')).toContainText('Нет доступа');
 await show(page, 'layers'); await page.getByRole('button',{name:'Обновить страницы'}).click(); await show(page, 'variants');
 await expect(page.locator('#screen-variants-list')).toContainText('Once');
 await expect(page.locator('#screen-variants-error')).toContainText('Нет доступа');
});
test('Viewer reads saved variants without creation controls',async({page,request})=>{const {id,screenId,headers}=await setup(request); expect((await request.post(`/api/v1/documents/${id}/commands/add-screen-variant`,{headers,data:{commandId:randomUUID(),screenId,variantId:randomUUID(),name:'Saved'}})).ok()).toBeTruthy(); await page.route('**/api/v1/documents?*',async route=>{const response=await route.fetch(),body=await response.json(); for(const item of body.items)item.role='Viewer'; await route.fulfill({response,json:body});}); await open(page,id); await expect(page.locator('#screen-variants-list')).toContainText('Saved'); await expect(page.locator('#screen-variant-create')).toBeHidden();});
test('paginates pinned reads and retries errors',async({page,request})=>{const {id}=await setup(request); await open(page,id); let fail=true; await page.route('**/screens/*/variants?*',route=>{const url=new URL(route.request().url()), offset=Number(url.searchParams.get('offset')); if(fail){fail=false; return route.fulfill({status:403,json:{code:'FORBIDDEN'}});} return route.fulfill({json:{documentId:id,screenId:url.pathname.split('/')[6],revision:Number(url.searchParams.get('revision')),total:21,items:Array.from({length:offset?1:20},(_,i)=>({id:randomUUID(),name:`Variant ${offset+i+1}`}))}});}); await show(page, 'layers'); await page.getByRole('button',{name:'Обновить страницы'}).click(); await show(page, 'variants'); await expect(page.locator('#screen-variants-error')).toContainText('Нет доступа'); await page.getByRole('button',{name:'Повторить загрузку вариантов'}).click(); await expect(page.locator('#screen-variants-number')).toHaveText('1–20 из 21'); await page.getByRole('button',{name:'Следующие варианты'}).click(); await expect(page.locator('#screen-variants-number')).toHaveText('21–21 из 21');});
test('ignores a late response after changing screens',async({page,request})=>{const {id,headers}=await setup(request); const pageId=randomUUID(), screenId=randomUUID(); for(const [name,data] of [['add-page',{pageId}],['add-screen',{pageId,screenId,dimensions:{width:320,height:240}}]]) expect((await request.post(`/api/v1/documents/${id}/commands/${name}`,{headers,data:{commandId:randomUUID(),...data}})).ok()).toBeTruthy(); await open(page,id); let release,entered; const gate=new Promise(r=>release=r),held=new Promise(r=>entered=r); await page.route('**/screens/*/variants?*',async route=>{const response=await route.fetch(); entered(); await gate; await route.fulfill({response,json:{...(await response.json()),items:[{id:randomUUID(),name:'Stale'}],total:1}});},{times:1}); await show(page, 'layers'); await page.getByRole('button',{name:'Обновить страницы'}).click(); await show(page, 'variants'); await held; await show(page, 'layers'); await page.locator('#pages > li > .page-select').nth(1).click(); await expect(page.locator('#screens button.screen-select').first()).toContainText('320 × 240'); await page.locator('#screens button.screen-select').first().click(); await show(page, 'variants'); await expect(page.locator('#screen-variants-list')).toContainText('Базовое состояние'); release(); await expect(page.locator('#screen-variants-list')).not.toContainText('Stale');});


test('retains an uncertain command when changing screens', async ({ page, request }) => {
  const { id, headers } = await setup(request), pageId = randomUUID(), screenId = randomUUID(), bodies = [];
  for (const [name, data] of [['add-page', { pageId }], ['add-screen', { pageId, screenId, dimensions: { width: 320, height: 240 } }]])
    expect((await request.post(`/api/v1/documents/${id}/commands/${name}`, { headers, data: { commandId: randomUUID(), ...data } })).ok()).toBeTruthy();
  await open(page, id);
  await page.route('**/commands/add-screen-variant', async route => {
    bodies.push(route.request().postData());
    if (bodies.length === 1) { await route.fetch(); await route.abort(); } else await route.continue();
  });
  await page.getByLabel('Имя нового варианта').fill('Retained');
  await page.getByRole('button', { name: 'Создать пустой вариант' }).click();
  await expect(page.locator('#screen-variants-error')).toContainText('неизвестен');
  await show(page, 'layers'); await page.locator('#pages > li > .page-select').nth(1).click();
  await expect(page.locator('#screens button.screen-select').first()).toContainText('320 × 240');
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'variants');
  await expect(page.getByRole('button', { name: 'Повторить создание варианта' })).toBeHidden();
  await show(page, 'layers'); await page.locator('#pages > li > .page-select').first().click();
  await expect(page.locator('#screens button.screen-select').first()).toContainText('640 × 480');
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'variants');
  await page.getByRole('button', { name: 'Повторить создание варианта' }).click();
  await expect(page.locator('#screen-variants-list')).toContainText('Retained');
  expect(bodies[0]).toBe(bodies[1]);
});

test('responsive breakpoint edits inherit the manual variant and follow the Preview viewport', async ({page,request},testInfo)=>{
  const {id,screenId,headers}=await setup(request),nodeId=randomUUID(),variantId=randomUUID();
  const root='/api/v1/documents/'+id;
  async function command(name,data){
    const r=await request.post(root+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});
    expect(r.ok(),await r.text()).toBeTruthy();return r.json();
  }
  await command('add-node',{nodeId,parentId:screenId,kind:'Text',properties:{width:{type:'number',value:300},height:{type:'number',value:30},text:{type:'string',value:'Shared'}}});
  await command('add-screen-variant',{screenId,variantId,name:'Alternative'});
  await command('set-screen-variant-override',{screenId,variantId,nodeId,property:'width',value:{type:'number',value:220}});
  await open(page,id);
  await page.locator('#screen-variants-list [data-variant-id="'+variantId+'"]').click();
  await show(page,'variants');
  const create=page.locator('.screen-breakpoint-create').last();
  await create.getByLabel('Имя диапазона').fill('Mobile');
  await create.getByLabel('До (исключая)').fill('600');
  await create.getByRole('button',{name:'Создать диапазон'}).click();
  await expect(page.locator('.screen-breakpoints-list')).toContainText('Mobile');
  await expect(page.locator('#screen-variants-trigger')).toContainText('Alternative');
  await expect(page.locator('#screen-variants-trigger')).toContainText('Mobile');
  await page.keyboard.press('Escape');
  await page.locator('[role=treeitem][data-id="'+nodeId+'"]').press('Enter');
  const panel=page.locator('#visual-inspector');
  const width=panel.getByLabel('Ширина',{exact:true});
  await expect(width).toHaveValue('220');
  await width.fill('110');await width.press('Enter');
  await expect(panel.getByRole('status')).toHaveText('Свойства сохранены.');
  await expect(page.locator('[data-visual-node="'+nodeId+'"]')).toHaveCSS('width','110px');
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport'),visual=preview.locator('[data-visual-node="'+nodeId+'"]');
  await expect(visual).toHaveCSS('width','110px');
  await page.screenshot({path:testInfo.outputPath('mobile-preview.png')});
  await page.getByLabel('Ширина Responsive').selectOption('768');
  await expect(visual).toHaveCSS('width','220px');
  await page.screenshot({path:testInfo.outputPath('tablet-preview.png')});
  await page.getByLabel('Ширина Responsive').selectOption('390');
  await expect(visual).toHaveCSS('width','110px');
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  const response=await request.get(root+'/screens/'+screenId+'/variants',{headers});
  const variants=(await response.json()).items;
  const mobile=variants.find(v=>v.name==='Mobile');
  expect(mobile.widthRange.maxWidth).toBe(600);
  expect(mobile.overrides.find(o=>o.property==='width').value.value).toBe(110);
  expect(variants.find(v=>v.id===variantId).overrides.find(o=>o.property==='width').value.value).toBe(220);
});
