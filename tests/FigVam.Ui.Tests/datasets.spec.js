const { openCreateDocument } = require('./home-dialogs');
const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');
async function enter(page) {
 await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
 await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
}
async function workspace(page) {
 await page.getByRole('tab', {name:'Датасеты',exact:true}).click();
}
async function open(page) {
 await page.goto('/'); await enter(page);
 await openCreateDocument(page); await page.getByLabel('Имя нового документа').fill('Data'); await page.getByRole('button', {name:'Создать документ',exact:true}).click();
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
function cell(page,label){return page.getByRole('button',{name:label,exact:true});}
async function editText(page,label,value){
 await cell(page,label).dblclick();
 const input=page.getByRole('textbox',{name:label,exact:true});
 await input.fill(value);await input.press('Enter');
}
async function editBoolean(page,label,value,changeType=false){
 if(changeType)await cell(page,label).click({button:'right'});else await cell(page,label).dblclick();
 const dialog=page.getByRole('dialog');
 if(changeType)await dialog.getByLabel('Тип '+label,{exact:true}).selectOption('boolean');
 await dialog.getByRole('checkbox',{name:label,exact:true}).setChecked(value);
 await dialog.getByRole('button',{name:'Применить',exact:true}).click();
}
async function menu(page,name) {
 const trigger=page.getByRole('button',{name:'Операции: '+name,exact:true});
 if(await trigger.getAttribute('aria-expanded')!=='true')await trigger.click();
 await expect(page.getByRole('menu')).toBeVisible();
}
test('table and JSON share one draft; save, rename, duplicate and delete',async ({page})=>{
 await open(page);await create(page,'People','[{"name":"Ana","active":false},{"name":"Bob","active":null}]');
 await expect(page.locator('#dataset-title')).toHaveText('People');
 await editText(page,'name 1','Anna');
 const field=await json(page);await expect(field).toHaveValue('[{"name":"Anna","active":false},{"name":"Bob","active":null}]');
 await page.getByRole('tab',{name:'Таблица',exact:true}).click();
 await expect(cell(page,'name 1')).toHaveText('Anna');
 await page.getByRole('button',{name:'Сохранить',exact:true}).click();
 await expect(page.getByRole('button',{name:'Сохранить',exact:true})).toBeDisabled();
 await menu(page,'People');page.once('dialog',d=>d.accept('People renamed'));await page.getByRole('menuitem',{name:'Переименовать',exact:true}).click();
 await expect(page.locator('#dataset-title')).toHaveText('People renamed');
 await menu(page,'People renamed');page.once('dialog',d=>d.accept('Copy'));await page.getByRole('menuitem',{name:'Дублировать',exact:true}).click();
 await expect(page.locator('#dataset-title')).toHaveText('Copy');
 await expect(await json(page)).toHaveValue('[{"name":"Anna","active":false},{"name":"Bob","active":null}]');
 await page.getByRole('tab',{name:'Связи',exact:true}).click();await expect(page.getByText('Датасет не используется.')).toBeVisible();
 await menu(page,'Copy');await page.getByRole('menuitem',{name:'Удалить датасет',exact:true}).click();await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click();
 await expect(page.locator('#datasets-list')).not.toContainText('Copy');
 await create(page,'CSV','name\nC','csv');await expect(page.locator('#dataset-title')).toHaveText('CSV');await expect(await json(page)).toHaveValue('[{"name":"C"}]');
});
test('dataset common actions stay visible and transfer tools are available through compact menus',async({page})=>{
 await open(page);await create(page,'Example','[{"name":"Ana"}]');
 await expect(page.locator('#dataset-title')).toHaveText('Example');
 await page.getByRole('button',{name:'Импорт и экспорт',exact:true}).click();
 await expect(page.getByRole('menuitem',{name:'Импорт',exact:true})).toBeVisible();
 const downloaded=page.waitForEvent('download');await page.getByRole('menuitem',{name:'Экспорт JSON',exact:true}).click();
 expect((await downloaded).suggestedFilename()).toBe('Example.json');
 await page.getByRole('button',{name:'Операции с таблицей'}).click();
 await expect(page.getByRole('menuitem',{name:'Вставить TSV'})).toBeEnabled();
 await page.keyboard.press('Escape');
 await editText(page,'name 1','Anna');
 await page.getByRole('button',{name:'Отменить',exact:true}).click();
 await expect(cell(page,'name 1')).toHaveText('Ana');
 await page.getByRole('button',{name:'Повторить',exact:true}).click();
 await expect(cell(page,'name 1')).toHaveText('Anna');
 await page.getByRole('button',{name:'Сохранить',exact:true}).click();
 await expect(page.getByRole('button',{name:'Сохранить',exact:true})).toBeDisabled();
});
test('table dimensions describe the selected array, not the JSON root',async({page})=>{
 await open(page);
 await create(page,'Nested inventory','{"rows":[{"id":1,"name":"Ana"},{"id":2,"active":true},{"id":3}]}');
 const dimensions=page.locator('.dataset-table-dimensions');
 await expect(dimensions).toHaveText('3 строки · 3 столбца');
 await expect(page.locator('#datasets-list')).not.toContainText('1 полей');
 const search=page.getByRole('textbox',{name:'Поиск по содержимому',exact:true});
 await search.fill('Ana');
 await expect(page.locator('.dataset-grid tbody tr')).toHaveCount(1);
 await expect(dimensions).toHaveText('3 строки · 3 столбца');

 const fixture=await json(page);
 await expect(dimensions).not.toBeVisible();
 await fixture.fill('{"rows":[{"id":1}],"archive":[{"a":1,"b":2},{"a":3}]}');
 await page.getByRole('tab',{name:'Таблица',exact:true}).click();
 await expect(dimensions).toHaveText('1 строка · 1 столбец');
 const source=page.getByRole('combobox',{name:'Источник строк',exact:true});
 const archive=source.locator('option').filter({hasText:'archive'});
 await source.selectOption(await archive.getAttribute('value'));
 await expect(dimensions).toHaveText('2 строки · 2 столбца');
});
test('Enter in JSON search selects a match without changing the draft',async({page})=>{
 await open(page);await create(page,'Prices','[{"price":10},{"price":20}]');
 const code=await json(page), original=await code.inputValue(), search=page.getByRole('textbox',{name:'Поиск JSON',exact:true});
 await search.fill('price');await search.press('Enter');
 await expect(code).toBeFocused();
 const selection=()=>code.evaluate(el=>({start:el.selectionStart,value:el.value.slice(el.selectionStart,el.selectionEnd)}));
 const first=await selection();expect(first).toEqual({start:original.indexOf('price'),value:'price'});
 await expect(code).toHaveValue(original);
 await page.getByRole('button',{name:'Найти',exact:true}).click();
 expect(await selection()).toEqual({start:original.lastIndexOf('price'),value:'price'});
 await expect(code).toHaveValue(original);
});
test('RES-045 copies absolute row and field paths without changing the dataset',async({page,context,request})=>{
 await context.grantPermissions(['clipboard-read','clipboard-write']);
 await open(page);await create(page,'Nested paths','{"rows":[{"id":2,"name":"Beta"},{"id":1,"name":"Alpha"}]}');
 await expect(page.locator('#dataset-title')).toHaveText('Nested paths');
 const doc=page.url().split('/').pop(),headers={Authorization:'Bearer '+bearer};
 const snapshot=async()=>await (await request.get('/api/v1/documents/'+doc+'/document.json',{headers})).json();
 const before=await snapshot();
 const clipboard=async()=>JSON.parse(await page.evaluate(()=>navigator.clipboard.readText()));
 const prop=name=>({type:'property',name}),idx=index=>({type:'index',index});
 await page.getByRole('tab',{name:'Структура',exact:true}).click();
 const idRow=page.locator('.dataset-schema-row').filter({has:page.locator('strong[title="id"]')});
 const relative=idRow.getByRole('button',{name:'Копировать путь элемента',exact:true});
 await relative.click();await expect(relative).toHaveAttribute('title','Скопировано');expect(await clipboard()).toEqual([prop('id')]);
 await page.getByRole('button',{name:'Открыть таблицу: rows',exact:true}).click();
 const grid=page.locator('.dataset-grid'), rows=grid.locator('tbody tr');
 const copyRow=async index=>{
   await page.getByRole('button',{name:'Операции записи '+(index+1),exact:true}).click();
   await page.getByRole('menuitem',{name:'Копировать путь записи',exact:true}).click();
   await expect.poll(clipboard).toEqual([prop('rows'),idx(index)]);
   await expect(page.getByRole('status',{exact:false}).filter({hasText:'Скопировано'})).toBeVisible();
 };
 await copyRow(0);
 await grid.getByRole('button',{name:/^id/}).first().click();await expect(rows.first()).toContainText('Alpha');
 await copyRow(1);
 const search=page.getByRole('textbox',{name:'Поиск по содержимому',exact:true});
 await search.fill('Alpha');await expect(rows).toHaveCount(1);await copyRow(1);
 await cell(page,'id 2').click({button:'right'});
 const dialog=page.getByRole('dialog'), fieldCopy=dialog.getByRole('button',{name:'Копировать путь поля',exact:true});
 await fieldCopy.click();await expect(fieldCopy).toHaveAttribute('title','Скопировано');
 expect(await clipboard()).toEqual([prop('rows'),idx(1),prop('id')]);
 await dialog.getByRole('button',{name:'Отмена',exact:true}).click();
 await search.fill('');await search.press('Control+V');
 await expect(search).toHaveValue(JSON.stringify([prop('rows'),idx(1),prop('id')]));
 await expect(page.getByRole('button',{name:'Сохранить',exact:true})).toBeDisabled();
 expect(await snapshot()).toEqual(before);
});
test('retries a lost response with the same command',async({page})=>{
 await open(page);const bodies=[];await page.route('**/commands/add-dataset',async route=>{bodies.push(route.request().postData());if(bodies.length===1){await route.fetch();await route.abort();}else await route.continue();});
 await create(page,'Once','[]');await expect(page.locator('#datasets-error')).toContainText('неизвестен');
 await page.getByRole('button',{name:'Повторить операцию с датасетом'}).click();await expect(page.locator('#dataset-title')).toHaveText('Once');await expect(await json(page)).toHaveValue('[]');
 expect(bodies).toHaveLength(2);expect(bodies[0]).toBe(bodies[1]);
});
test('viewer reads fixture without mutation controls',async({page,request,context})=>{
 await context.grantPermissions(['clipboard-read','clipboard-write']);
 const id=randomUUID(),datasetId=randomUUID(),headers={Authorization:`Bearer ${bearer}`};
 expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'View'}})).ok()).toBeTruthy();
 expect((await request.post(`/api/v1/documents/${id}/commands/add-dataset`,{headers,data:{commandId:randomUUID(),datasetId,name:'Fixture',fixtureJson:'[{"n":1}]'}})).ok()).toBeTruthy();
 await page.route('**/api/v1/documents?*',async route=>{const response=await route.fetch(),body=await response.json();for(const item of body.items)item.role='Viewer';await route.fulfill({response,json:body});});
 await page.goto(`/documents/${id}`);await enter(page);await workspace(page);await page.locator('#datasets-list .dataset-select').filter({hasText:'Fixture'}).click();
 await expect(page.locator('#dataset-fixture')).toHaveValue('[{"n":1}]');await expect(page.locator('#dataset-fixture')).not.toBeEditable();await expect(page.getByRole('button',{name:'Новый датасет'})).toBeDisabled();
 await menu(page,'Fixture');
 const rowActions=page.getByRole('menu');
 for(const name of ['Переименовать','Дублировать','Импортировать','Удалить датасет'])
  await expect(rowActions.getByRole('menuitem',{name,exact:true})).toBeDisabled();
 for(const name of ['Использования','Экспортировать JSON'])
  await expect(rowActions.getByRole('menuitem',{name,exact:true})).toBeEnabled();
 await page.keyboard.press('Escape');

 await page.getByRole('tab',{name:'Таблица',exact:true}).click();
 await page.getByRole('button',{name:'Операции записи 1',exact:true}).click();
 const actions=page.getByRole('menu');
 await expect(actions.getByRole('menuitem')).toHaveCount(1);
 await actions.getByRole('menuitem',{name:'Копировать путь записи',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>navigator.clipboard.readText())).toBe('[{"type":"index","index":0}]');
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
 return route.fulfill({json:{revision:Number(url.searchParams.get('revision')),total:1000,items:Array.from({length:100},(_,i)=>({id:randomUUID(),name:`Dataset ${offset+i+1}`,fixtureBytes:2}))}});});
 // Reload through a document refresh, which invalidates the catalog revision.
 await page.reload();await enter(page);await workspace(page);await expect(page.locator('#datasets-list')).toContainText('Dataset 1000');
 await page.getByLabel('Поиск датасетов').fill('Dataset 1000');await expect(page.locator('#datasets-list li')).toHaveCount(1);expect(listReads).toBeGreaterThanOrEqual(10);expect(fixtureReads).toBe(0);
});

test('RadioManager dataset workspace updates real collections and keeps references',async({server,page,request},testInfo)=>{
 test.setTimeout(180_000);
 const {connection}=await import('../../docs/examples/create-collections-gallery.mjs');
 const documentId=randomUUID(),mcp=await connection(server.url,bearer,documentId,'RadioManager — Dataset acceptance');
 const pageId=randomUUID(),screenId=randomUUID(),ops=[];
 const op=(command,args)=>ops.push({id:'step'+ops.length,command,arguments:args});
 const datasetIds={};
 const fixtures={
  Topics:[{id:'ai',title:'AI',active:true},{id:'dev',title:'Programming',active:true}],
  News:[{id:'n1',title:'Compiler update',active:true},{id:'n2',title:'Local AI',active:false}],
  Sources:[{id:'s1',name:'Engineering blog'}],
  Authors:[{id:'a1',name:'Editor'}],
  Empty:[],
  'Edge cases':[{id:'e1',title:'Длинный текст '.repeat(60),description:null},{id:'e2',title:'Missing description'}]
 };
 for(const [name,rows] of Object.entries(fixtures)){
  const datasetId=randomUUID();datasetIds[name]=datasetId;
  op('create_dataset',{datasetId,name:'RM / '+name,fixtureJson:JSON.stringify(rows)});
 }
 const geom=(x,y,width,height)=>({x,y,width,height,widthMode:'Fixed',heightMode:'Fixed'});
 function node(parentId,kind,name,properties){
  const nodeId=randomUUID();op('create_node',{parentId,nodeId,kind,name,properties});return nodeId;
 }
 const field=(name,expectedType='String')=>({path:[{type:'property',name}],operation:'Value',expectedType});
 op('create_page',{pageId,name:'RadioManager'});
 op('create_screen',{pageId,screenId,name:'News desk',width:1000,height:650});
 node(screenId,'Text','Heading',{...geom(20,12,900,50),text:'RadioManager · News desk',fontSize:24,fontWeight:'Bold'});
 function collection(name,x,width){
  const owner=node(screenId,'Frame',name+' collection',{...geom(x,80,width,500),layout:'Vertical',gap:12});
  const template=node(owner,'Frame',name+' row',{width,height:50,layout:'Horizontal',gap:10});
  const title=node(template,'Text',name+' title',{width:width-130,height:40,text:'Title'});
  const check=node(template,'Checkbox',name+' active',{width:100,height:32,text:'Active'});
  const empty=node(owner,'Text','Empty '+name,{width,height:40,text:'No records'});
  op('set_repeater',{nodeId:owner,repeater:{datasetId:datasetIds[name],items:{path:[],operation:'Value',expectedType:'Array'},templateNodeId:template,emptyViewNodeId:empty,itemKey:'id',
   bindings:[{nodeId:title,property:'text',binding:field('title')},{nodeId:check,property:'checked',binding:field('active','Boolean')}] }});
  return {owner,title,check};
 }
 const topics=collection('Topics',20,300),news=collection('News',340,630);
 let revision=(await mcp.call('get_document')).structuredContent.revision;
 const created=(await mcp.call('execute_batch',{expectedRevision:revision,operations:ops})).structuredContent;
 expect(created.revision).toBe(revision+1);revision=created.revision;
 const root='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer};
 const getFixture=async name=>{
  const response=await request.get(root+'/datasets/'+datasetIds[name]+'/fixture',{headers});
  expect(response.ok(),await response.text()).toBeTruthy();return response.json();
 };
 async function select(name){await page.locator('#datasets-list .dataset-select').filter({hasText:'RM / '+name}).click();await expect(page.locator('#dataset-title')).toHaveText('RM / '+name);}
 async function save(){
  const response=page.waitForResponse(r=>r.request().method()==='POST'&&r.url().endsWith('/commands/replace-dataset-fixture'));
  await page.getByRole('button',{name:'Сохранить',exact:true}).click();
  const result=await response;expect(result.ok(),await result.text()).toBeTruthy();
  revision=(await result.json()).revision;
  await expect(page.getByRole('button',{name:'Сохранить',exact:true})).toBeDisabled();
 }
 await page.goto('/documents/'+documentId);await enter(page);
 await page.setViewportSize({width:1440,height:900});
 await expect(page.locator('#screen-boundary')).toBeVisible();
 await page.locator('#layers [data-id="'+topics.owner+'"]').click();
 await expect(page.locator('#layers [aria-selected=true]')).toHaveAttribute('data-id',topics.owner);
 const zoom=await page.locator('#zoom-level').textContent();
 await workspace(page);await expect(page.locator('#datasets-list .dataset-select')).toHaveCount(6);
 await select('Topics');
 await editText(page,'title 1','Artificial Intelligence');
 await editBoolean(page,'active 1',false);
 // Unsaved changes never reach the persisted fixture.
 expect(JSON.parse((await getFixture('Topics')).fixtureJson)[0].title).toBe('AI');
 await page.locator('#document-mode-editor').click();
 await expect(page.locator('#layers [aria-selected=true]')).toHaveAttribute('data-id',topics.owner);
 await expect(page.locator('#zoom-level')).toHaveText(zoom);
 await workspace(page);await expect(cell(page,'title 1')).toHaveText('Artificial Intelligence');
 await page.screenshot({path:testInfo.outputPath('dataset-radiomanager-table.png')});
 await save();expect(JSON.parse((await getFixture('Topics')).fixtureJson)[0]).toEqual({id:'ai',title:'Artificial Intelligence',active:false});
 await select('News');
 await page.getByRole('button',{name:'+ Добавить запись',exact:true}).click();
 await editText(page,'id 3','n3');
 await editText(page,'title 3','New release');
 await editBoolean(page,'active 3',true,true);
 await save();
 await page.getByRole('tab',{name:'JSON',exact:true}).click();
 await page.screenshot({path:testInfo.outputPath('dataset-radiomanager-json.png')});
 await page.getByRole('tab',{name:'Структура',exact:true}).click();
 await expect(page.locator('.dataset-schema')).toContainText('title');
 await page.screenshot({path:testInfo.outputPath('dataset-radiomanager-schema.png')});
 await page.getByRole('tab',{name:'Связи',exact:true}).click();
 await expect(page.locator('.dataset-usage-inspector')).toContainText('News collection');
 await page.screenshot({path:testInfo.outputPath('dataset-radiomanager-usages.png')});
 await select('Topics');
 await menu(page,'RM / News');await expect(page.locator('#dataset-title')).toHaveText('RM / Topics');
 await page.getByRole('menuitem',{name:'Удалить датасет',exact:true}).click();
 await expect(page.locator('#dataset-title')).toHaveText('RM / News');
 await expect(page.getByRole('alertdialog')).toHaveCount(0);
 await expect(page.locator('.dataset-usage-inspector')).toContainText('News collection');
 const use=(await mcp.call('get_dataset_usages',{datasetId:datasetIds.News,revision})).structuredContent;
 expect(use.items.some(item=>item.nodeId===news.owner)).toBeTruthy();
 const blocked=await request.post(root+'/commands/delete-dataset',{headers,data:{commandId:randomUUID(),datasetId:datasetIds.News,expectedRevision:revision}});
 expect(blocked.status()).toBe(409);
 await page.getByRole('button',{name:'Перейти к элементу: News collection',exact:true}).click();
 await expect(page.locator('#layers [aria-selected=true]')).toHaveAttribute('data-id',news.owner);
 const newsProjection=page.locator('#screen-boundary [data-design-collection]').filter({hasText:'New release'});
 await expect(newsProjection).toHaveCount(1);
 await expect(newsProjection).toHaveAttribute('data-design-collection',/RM \/ News · 3 items/);
 await expect(newsProjection.locator('[data-design-occurrence-root]')).toHaveCount(3);
 const layout=(await mcp.call('get_screen_layout',{includeRenderNodes:true,screenId,revision,designDataPreview:true,limit:100})).structuredContent;
 const generated=layout.renderNodes.find(n=>n.designOccurrence?.repeaterId===news.owner);
 expect(generated).toBeTruthy();
 expect(generated.designOccurrence.occurrenceId).toBe(generated.id);
 await expect(page.locator('#layers [data-id="'+generated.id+'"]')).toHaveCount(0);
 await newsProjection.getByText('New release',{exact:true}).click();
 await expect(page.locator('#layers [aria-selected=true]')).toHaveAttribute('data-id',news.owner);
 await page.screenshot({path:testInfo.outputPath('dataset-radiomanager-design-collection.png')});
 await show(page,'canvas-view');
 await page.locator('#show-data-preview').click();
 await expect(page.locator('#screen-boundary [data-design-occurrence]')).toHaveCount(0);
 await page.locator('#show-data-preview').click();
 await page.keyboard.press('Escape');
 await expect(newsProjection).toHaveCount(1);
 expect((await mcp.call('get_document')).structuredContent.revision).toBe(revision);
 await page.locator('#open-preview').click();
 await expect(page.locator('#editor-preview')).toBeVisible();
 await expect(page.locator('#editor-preview [data-design-collection]')).toHaveCount(0);
 await page.screenshot({path:testInfo.outputPath('dataset-radiomanager-preview.png')});
 for(const [collection,key,title,active,count] of [[topics,'s:ai','Artificial Intelligence',false,2],[news,'s:n3','New release',true,3]]){
  const args={screenId,revision,responseMode:'Full',events:[],collectionRepeaterId:collection.owner};
  const first=(await mcp.call('simulate_preview',args)).structuredContent;
  expect(first.simulationStatus).toBe('Completed');expect(first.collection.sourceCount).toBe(count);
  const titleId=first.collection.items.find(x=>x.itemKey===key&&x.nodeId===collection.title).occurrenceId;
  const checkId=first.collection.items.find(x=>x.itemKey===key&&x.nodeId===collection.check).occurrenceId;
  const details=(await mcp.call('simulate_preview',{...args,effectiveNodeIds:[titleId,checkId]})).structuredContent;
  expect(details.effectiveProperties.find(n=>n.occurrenceId===titleId).text).toBe(title);
  expect(details.effectiveProperties.find(n=>n.occurrenceId===checkId).value).toBe(active);
 }
});

test('nested dataset tables preserve the envelope and can be opened from structure',async({page,context})=>{
 await context.grantPermissions(['clipboard-read','clipboard-write']);
 await open(page);await create(page,'Nested','{"topics":[{"title":"AI"}],"meta":{"count":2},"other":[{"id":"x"}]}');
 await expect(page.locator('#dataset-title')).toHaveText('Nested');
 await editText(page,'title 1','Updated');
 const field=await json(page);
 expect(JSON.parse(await field.inputValue())).toEqual({topics:[{title:'Updated'}],meta:{count:2},other:[{id:'x'}]});
 await page.getByRole('tab',{name:'Структура',exact:true}).click();
 await page.getByRole('button',{name:'Открыть таблицу: other'}).focus();
 await page.getByRole('button',{name:'Открыть таблицу: other'}).click();
 await expect(cell(page,'id 1')).toHaveText('x');
 await page.getByLabel('Источник строк').selectOption({label:'$ · поля'});
 await expect(cell(page,'meta')).toBeVisible();
 await (await json(page)).fill('{"topics":[{"n":9007199254740993}]}');
 await page.getByRole('tab',{name:'Таблица',exact:true}).click();
 await page.getByLabel('Источник строк').selectOption({label:'$.topics · записи'});
 await expect(page.locator('.dataset-raw-value').filter({hasText:'9007199254740993'})).toBeVisible();
 await expect(page.getByText('Таблица только для чтения:',{exact:false})).toBeVisible();
 const clipboard=()=>page.evaluate(()=>navigator.clipboard.readText());
 await page.getByRole('button',{name:'Копировать путь записи 1',exact:true}).click();
 await expect.poll(clipboard).toBe('[{"type":"property","name":"topics"},{"type":"index","index":0}]');
 await page.getByRole('button',{name:'Копировать путь поля n 1',exact:true}).click();
 await expect.poll(clipboard).toBe('[{"type":"property","name":"topics"},{"type":"index","index":0},{"type":"property","name":"n"}]');
 await expect(await json(page)).toHaveValue('{"topics":[{"n":9007199254740993}]}');
});

test('object and primitive arrays have usable table views',async({page})=>{
 await open(page);await create(page,'Values','{"name":"old","items":[1,false,null]}');
 await expect(page.locator('#dataset-title')).toHaveText('Values');
 await page.getByRole('tab',{name:'Таблица',exact:true}).click();
 await page.getByLabel('Источник строк').selectOption({label:'$ · поля'});
 await editText(page,'name','new');
 await page.getByLabel('Источник строк').selectOption({label:'$.items · элементы'});
 await expect(cell(page,'1')).toHaveText('false');
 await editBoolean(page,'1',true);
 expect(JSON.parse(await (await json(page)).inputValue())).toEqual({name:'new',items:[1,true,null]});
});

test('record grid stays compact and edits only the active cell',async({page})=>{
 await open(page);await create(page,'Grid',JSON.stringify([{id:'a',title:'a'.repeat(200),n:1,flag:true,optional:null},{id:'b',title:'short',n:'mixed',flag:false}]));
 await expect(page.locator('#dataset-title')).toHaveText('Grid');
 const grid=page.locator('.dataset-grid');
 await expect(grid.locator('tbody input, tbody select')).toHaveCount(0);
 await expect(grid.locator('thead th').filter({hasText:'id'}).locator('small')).toHaveText('string');
 await expect(grid.locator('thead th').nth(3).locator('small')).toHaveText('mixed');
 await expect(grid.locator('thead th').filter({hasText:'optional'}).locator('small')).toHaveText('null · optional');
 expect((await grid.locator('tbody tr').first().boundingBox()).height).toBeLessThan(42);
 await cell(page,'id 1').focus();await page.keyboard.press('Enter');
 const input=page.getByRole('textbox',{name:'id 1',exact:true});
 await input.fill('cancelled');await input.press('Escape');
 await expect(cell(page,'id 1')).toHaveText('a');
 await cell(page,'id 1').focus();await page.keyboard.press('Enter');
 await input.fill('changed');await input.press('Tab');
 await expect(cell(page,'title 1')).toBeFocused();
 await cell(page,'title 1').dblclick();
 const dialog=page.getByRole('dialog');
 await expect(dialog.getByRole('textbox',{name:'title 1',exact:true})).toHaveValue('a'.repeat(200));
 await dialog.getByRole('textbox',{name:'title 1',exact:true}).fill('long\ntext');
 await dialog.getByRole('button',{name:'Применить',exact:true}).click();
 await grid.getByRole('button',{name:'Операции записи 1'}).click();
 await page.getByRole('menuitem',{name:'Дублировать запись'}).click();
 await expect(grid.locator('tbody tr')).toHaveCount(3);
 await grid.getByRole('button',{name:'Операции записи 2'}).click();
 await page.getByRole('menuitem',{name:'Удалить запись'}).click();
 await expect(grid.locator('tbody tr')).toHaveCount(2);
 const handle=grid.getByRole('separator',{name:'Ширина id'});
 await handle.focus();await handle.press('ArrowRight');await expect(handle).toHaveAttribute('aria-valuenow','176');
 const data=JSON.parse(await (await json(page)).inputValue());
 expect(data[0]).toMatchObject({id:'changed',title:'long\ntext',n:1,flag:true,optional:null});
 expect(data[1].id).toBe('b');
});

test('usage inspector groups references, shows paths and filters draft diagnostics',async({page})=>{
 await open(page);
 const rootId=randomUUID(),otherId=randomUUID(),screenId=randomUUID(),pageId=randomUUID();
 const binding=(name)=>({path:[{type:'property',name}],expectedType:1});
 const usage=(nodeId,nodeName,kind,name)=>({nodeId,nodeName,kind,pageId,pageName:'RadioManager',screenId,screenName:'Presenter Console',ownerComponentId:null,ownerComponentName:null,binding:binding(name)});
 const items=[usage(rootId,'News collection','SearchField','title'),usage(rootId,'News collection','SortField','missing'),usage(otherId,'Title','DataBinding','title'),{...usage(otherId,'Title','Scenario','title'),binding:null}];
 await page.route('**/datasets/**/usages?*',route=>route.fulfill({json:{total:items.length,offset:0,limit:100,items}}));
 await create(page,'Usage fixture','{"title":"AI"}');
 await expect(page.locator('#dataset-title')).toHaveText('Usage fixture');
 await (await json(page)).fill('{"title":"Updated"}');
 await page.getByRole('tab',{name:'Связи',exact:true}).click();
 const panel=page.locator('.dataset-usage-inspector');
 await expect(panel.locator('.dataset-usage-group')).toHaveCount(2);
 await expect(panel.locator('.dataset-usage-row')).toHaveCount(4);
 await expect(panel.getByRole('button',{name:/Перейти к элементу:/})).toHaveCount(2);
 await expect(panel.locator('.dataset-usage-summary')).toContainText('Проблемы: 1');
 await expect(panel.locator('.dataset-usage-summary')).toContainText('Не проверено: 1');
 await expect(panel.getByText('$.missing',{exact:true})).toBeVisible();
 await expect(panel.locator('.dataset-usage-diagnostic')).toHaveText('Отсутствует значение.');
 await panel.getByLabel('Фильтр связей').selectOption('issue');
 await expect(panel.locator('.dataset-usage-row')).toHaveCount(1);
 await panel.getByLabel('Фильтр связей').selectOption('all');
 await panel.getByLabel('Поиск связей').fill('News collection');
 await expect(panel.locator('.dataset-usage-group')).toHaveCount(1);
 await expect(panel.locator('.dataset-usage-row')).toHaveCount(2);
 await panel.getByRole('button',{name:'Свернуть News collection',exact:true}).click();
 await expect(panel.locator('.dataset-usage-row')).toHaveCount(0);
 await panel.getByRole('button',{name:'Развернуть все'}).click();
 await expect(panel.locator('.dataset-usage-row')).toHaveCount(2);
 await (await json(page)).fill('{');
 await page.getByRole('tab',{name:'Связи',exact:true}).click();
 await expect(panel.locator('.dataset-usage-summary')).toContainText('Не проверено: 4');
});

test('dataset actions open a popup without resizing the list row',async({page})=>{
 await open(page);await create(page,'Topics · synthetic editorial fixture','[{"id":1}]');
 await expect(page.locator('#dataset-title')).toHaveText('Topics · synthetic editorial fixture');
 const row=page.locator('#datasets-list li').first(),label=row.locator('.dataset-select');
 const trigger=row.getByRole('button',{name:'Операции: Topics · synthetic editorial fixture',exact:true});
 const before=await label.boundingBox(),rowBefore=await row.boundingBox();
 await trigger.click();
 const popup=page.getByRole('menu');
 await expect(popup).toBeVisible();
 await expect(popup.getByRole('menuitem')).toHaveCount(6);
 await expect(row.getByRole('menu')).toHaveCount(0);
 expect(await label.boundingBox()).toEqual(before);
 expect(await row.boundingBox()).toEqual(rowBefore);
 const bounds=await popup.boundingBox(),viewport=page.viewportSize();
 expect(bounds.x).toBeGreaterThanOrEqual(0);
 expect(bounds.x+bounds.width).toBeLessThanOrEqual(viewport.width+1);
 await page.keyboard.press('Escape');
 await expect(popup).toBeHidden();
 await expect(trigger).toBeFocused();
 await trigger.press('Enter');
 await expect(popup).toBeVisible();
 await page.keyboard.press('ArrowDown');
 await expect(popup.locator('[data-highlighted]')).toHaveCount(1);
 await page.keyboard.press('Escape');
 await trigger.click();
 await popup.getByRole('menuitem',{name:'Использования',exact:true}).click();
 await expect(popup).toBeHidden();
 await expect(page.getByRole('tab',{name:'Связи',exact:true})).toHaveAttribute('aria-selected','true');
 expect(await label.boundingBox()).toEqual(before);
});

test('DAT-034 row operations target a different dataset without selecting it simply by opening the menu',async({page,request})=>{
 test.setTimeout(60_000);
 await open(page);await create(page,'D2','[{"id":"second"}]');await expect(page.locator('#dataset-title')).toHaveText('D2');
 await create(page,'D1','[{"id":"first"}]');await expect(page.locator('#dataset-title')).toHaveText('D1');
 const headers={Authorization:'Bearer '+bearer},root='/api/v1'+new URL(page.url()).pathname;
 const catalog=async()=>(await (await request.get(root+'/datasets',{headers})).json()).items;
 const original=(await catalog()).find(row=>row.name==='D2');
 const draft=await json(page);await draft.fill('[{"id":"first draft"}]');
 const title=page.locator('#dataset-title');
 const selectRow=name=>page.locator('#datasets-list .dataset-select').filter({has:page.getByText(name,{exact:true})});
 const popup=page.getByRole('menu');
 const operation=name=>popup.getByRole('menuitem',{name,exact:true});
 await expect(page.getByRole('button',{name:'Операции: D1',exact:true})).toBeVisible();
 const trigger=page.getByRole('button',{name:'Операции: D2',exact:true});
 const secondReads=[];
 const read=r=>{if(r.method()==='GET'&&new URL(r.url()).pathname===root+'/datasets/'+original.id+'/fixture')secondReads.push(r.url());};
 page.on('request',read);
 await trigger.press('Enter');
 await expect(popup).toBeVisible();await expect(popup.getByRole('menuitem')).toHaveCount(6);
 await expect(title).toHaveText('D1');await expect(selectRow('D2')).toHaveAttribute('aria-pressed','false');
 await page.keyboard.press('Escape');await expect(popup).toBeHidden();await expect(trigger).toBeFocused();
 expect(secondReads).toHaveLength(0);page.off('request',read);
 await menu(page,'D2');const downloading=page.waitForEvent('download');await operation('Экспортировать JSON').click();
 const file=await downloading;expect(file.suggestedFilename()).toBe('D2.json');
 expect(JSON.parse(await require('node:fs/promises').readFile(await file.path(),'utf8'))).toEqual([{id:'second'}]);
 await expect(title).toHaveText('D1');await expect(draft).toHaveValue('[{"id":"first draft"}]');
 await menu(page,'D2');page.once('dialog',d=>{expect(d.defaultValue()).toBe('D2');return d.accept('Renamed D2');});await operation('Переименовать').click();
 await expect(selectRow('Renamed D2')).toBeVisible();await expect(title).toHaveText('D1');
 expect((await catalog()).find(row=>row.name==='Renamed D2').id).toBe(original.id);
 await menu(page,'Renamed D2');page.once('dialog',d=>{expect(d.defaultValue()).toBe('Renamed D2 — копия');return d.accept('Copy of D2');});await operation('Дублировать').click();
 await expect(selectRow('Copy of D2')).toBeVisible();await expect(title).toHaveText('D1');
 const copy=(await catalog()).find(row=>row.name==='Copy of D2');
 expect(copy.id).not.toBe(original.id);
 const copyFixture=await (await request.get(root+'/datasets/'+copy.id+'/fixture',{headers})).json();
 expect(JSON.parse(copyFixture.fixtureJson)).toEqual([{id:'second'}]);
 await menu(page,'Renamed D2');await operation('Удалить датасет').click();
 const confirmation=page.getByRole('alertdialog');await expect(confirmation).toContainText('Renamed D2');
 await confirmation.getByRole('button',{name:'Удалить',exact:true}).click();
 await expect(selectRow('Renamed D2')).toHaveCount(0);await expect(title).toHaveText('D1');await expect(draft).toHaveValue('[{"id":"first draft"}]');
 await menu(page,'Copy of D2');await operation('Использования').click();
 await expect(title).toHaveText('Copy of D2');await expect(page.getByRole('tab',{name:'Связи',exact:true})).toHaveAttribute('aria-selected','true');
 await selectRow('D1 •').click();await expect(title).toHaveText('D1');
 await menu(page,'Copy of D2');await operation('Импортировать').click();
 await expect(title).toHaveText('Copy of D2');
 await expect(page.getByRole('dialog').getByRole('heading',{name:'Импорт содержимого',exact:true})).toBeVisible();
 await page.getByRole('dialog').getByRole('button',{name:'Отмена',exact:true}).click();
 await selectRow('D1 •').click();await expect(await json(page)).toHaveValue('[{"id":"first draft"}]');
});
