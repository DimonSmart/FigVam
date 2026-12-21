const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');

test('authors a public property by pointing at a layer, then edits only one instance',async({server,page,request},testInfo)=>{
  test.setTimeout(60_000);
  page.setDefaultTimeout(10_000);
  await page.setViewportSize({width:1440,height:940});
  const {createCoffeeUiKit}=await import('../../docs/examples/create-coffee-ui-kit.mjs');
  const kit=await createCoffeeUiKit(server.url,bearer);
  const base='/api/v1/documents/'+kit.documentId,headers={Authorization:'Bearer '+bearer};
  async function get(path){const r=await request.get(base+path,{headers});expect(r.ok(),await r.text()).toBeTruthy();return r.json();}
  async function command(name,body){
    const r=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...body}});
    expect(r.ok(),await r.text()).toBeTruthy();return r.json();
  }
  const componentPath='/components/'+kit.productCard;
  const before=await get(componentPath);
  const snapshot=(await get('/document.json')).document;
  const screen=snapshot.screens.find(s=>s.name==='Library'),root=before.component.rootNodeId;
  expect(screen).toBeTruthy();
  const addedLayer=randomUUID(),first=randomUUID(),second=randomUUID();
  await command('add-node',{nodeId:addedLayer,parentId:root,kind:'Text',name:'Subtitle',properties:{
    text:{type:'string',value:'Medium roast'},width:{type:'number',value:210},height:{type:'number',value:24},fontSize:{type:'number',value:14}
  }});
  await command('move-node',{nodeId:addedLayer,expectedParentId:root,targetParentId:root,position:1});
  for(const [id,x] of [[first,370],[second,695]])
    await command('insert-component-instance',{nodeId:id,parentId:screen.id,definitionId:kit.productCard,position:id===first?0:1,placement:{x:{type:'number',value:x},y:{type:'number',value:100}}});
  await page.goto('/documents/'+kit.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select').filter({hasText:'Library'}).click();
  await show(page,'components');
  await page.getByLabel('Поиск компонентов',{exact:true}).fill('ProductCard');
  await page.getByRole('button',{name:'ProductCard',exact:true}).click();
  await page.locator('#component-detail').getByRole('button',{name:'Редактировать исходный компонент'}).click();
  const editor=page.getByRole('region',{name:'Свойства компонента',exact:true});
  await expect(editor).toBeVisible();
  await expect(editor.getByText('Title',{exact:false}).first()).toBeVisible();
  await expect(editor.getByText('Привязки и настройки (1)',{exact:true})).toBeVisible();
  const form=page.getByRole('region',{name:'Новое свойство',exact:true});
  await editor.getByRole('button',{name:'Добавить свойство',exact:true}).click();
  await form.getByLabel('Имя нового свойства').fill('Подпись');
  await form.getByRole('button',{name:'Указать на холсте',exact:true}).click();
  await expect(page.locator('.component-property-picker-banner')).toBeVisible();
  await form.getByLabel('Имя нового свойства').press('Escape');
  await expect(form).toHaveCount(0);
  expect((await get(componentPath)).component.parameters).toEqual(before.component.parameters);

  await editor.getByRole('button',{name:'Добавить свойство',exact:true}).click();
  await form.getByLabel('Имя нового свойства').fill('Подпись');
  await form.getByRole('button',{name:'Указать на холсте',exact:true}).click();
  const target=page.locator('#viewport [data-visual-node="'+addedLayer+'"]');
  await expect(target).toHaveAttribute('data-component-binding-highlight','');
  await target.click();
  await expect(form.getByText('По умолчанию: Medium roast')).toBeVisible();
  expect((await get(componentPath)).component.parameters).toEqual(before.component.parameters);
  await page.screenshot({path:testInfo.outputPath('choose-component-property.png'),animations:'disabled'});
  await form.getByRole('button',{name:'Готово',exact:true}).click();
  await expect.poll(async()=> (await get(componentPath)).component.parameters.length).toBe(before.component.parameters.length+1);
  const after=(await get(componentPath)).component;
  const property=after.parameters.find(p=>p.name==='Подпись');
  expect(after.parameters.find(p=>p.id===kit.parameterId)).toEqual(before.component.parameters.find(p=>p.id===kit.parameterId));
  expect(after.bindings).toContainEqual({parameterId:property.id,nodeId:addedLayer,property:'text'});
  expect(property.defaultValue).toEqual({valueType:'text',value:'Medium roast'});
  await expect(editor.getByText('Подпись',{exact:false}).first()).toBeVisible();
  await page.screenshot({path:testInfo.outputPath('source-component-properties.png'),animations:'disabled'});

  await page.locator('.component-authoring-bar').getByRole('button',{name:'← Назад',exact:true}).click();
  await page.locator('#viewport [data-visual-node="'+second+'"]').click();
  const instance=page.getByRole('region',{name:'Экземпляр компонента',exact:true});
  const row=instance.locator('.component-property-value').filter({hasText:'Подпись'});
  await row.getByRole('textbox').fill('Decaf roast');
  await row.getByRole('button',{name:'Применить',exact:true}).click();
  const parameterRead=(id)=>get('/components/instances/'+id);
  await expect.poll(async()=> (await parameterRead(second)).effectiveParameters[property.id].value.value).toBe('Decaf roast');
  expect((await parameterRead(first)).effectiveParameters[property.id].value.value).toBe('Medium roast');
  expect((await get(componentPath)).component.parameters.find(p=>p.id===property.id).defaultValue.value).toBe('Medium roast');
  await expect(row.getByText('Изменено в этом экземпляре',{exact:false})).toBeVisible();
  await page.screenshot({path:testInfo.outputPath('component-instance-properties.png'),animations:'disabled'});
  await row.getByRole('button',{name:'Наследовать',exact:true}).click();
  await expect.poll(async()=> (await parameterRead(second)).effectiveParameters[property.id].value.value).toBe('Medium roast');
});
