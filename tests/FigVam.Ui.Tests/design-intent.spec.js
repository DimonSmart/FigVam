const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');

test('legacy document opens; author intent on a node and list it without modifying visual properties', async ({ page, request }) => {
  const id=randomUUID(), pageId=randomUUID(), screenId=randomUUID(), nodeId=randomUUID(), gear=randomUUID();
  const headers={Authorization:'Bearer '+bearer};
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'Emergency'}})).ok()).toBeTruthy();
  const base='/api/v1/documents/'+id;
  for(const [command,data] of [
    ['add-page',{pageId}],['add-screen',{pageId,screenId,dimensions:{width:400,height:800}}],
    ['add-node',{nodeId,parentId:screenId,kind:'Button',name:'SOS',properties:{text:{type:'string',value:'SOS'}}}],
    ['add-node',{nodeId:gear,parentId:screenId,kind:'Button',name:'Settings'}]
  ])expect((await request.post(base+'/commands/'+command,{headers,data:{commandId:randomUUID(),...data}})).ok()).toBeTruthy();
  const original=await (await request.get(base+'/nodes/'+nodeId+'?fields=name,properties',{headers})).json();
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'layers');
  const layer=page.locator('#layers [data-id="'+nodeId+'"]');
  await expect(layer).toBeVisible();
  await layer.locator('.layer-label').click();
  await show(page,'design');
  const panel=page.locator('details.design-intent-panel');
  await panel.locator('summary').click();
  const user=panel.getByLabel('Интент пользователя',{exact:true});
  await expect(user).toBeEditable();
  await expect(user).toHaveValue('');
  await expect(layer.locator('.layer-intent-mark')).toHaveCount(0);
  await user.fill('Большая красная кнопка');
  await panel.getByLabel('Обоснование дизайна',{exact:true}).fill('Высокий контраст');
  await panel.getByRole('button',{name:'Сохранить',exact:true}).click();
  await expect.poll(async()=>{
    const r=await (await request.get(base+'/nodes/'+nodeId+'?fields=name,intent,properties',{headers})).json();
    return r.items[0].intent?.userIntent;
  }).toBe('Большая красная кнопка');
  await expect(layer.locator('.layer-intent-mark')).toHaveCount(1);
  await expect(page.locator('#layers [data-id="'+gear+'"] .layer-intent-mark')).toHaveCount(0);
  await panel.getByRole('button',{name:'Все интенты',exact:true}).click();
  await expect(panel.locator('.design-intent-row')).toHaveCount(1);
  await expect(panel.locator('.design-intent-row')).toContainText('Большая красная кнопка');
  const updated=await (await request.get(base+'/nodes/'+nodeId+'?fields=name,properties',{headers})).json();
  expect(updated.items[0].properties).toEqual(original.items[0].properties);
  await user.fill('');
  await panel.getByLabel('Обоснование дизайна',{exact:true}).fill('');
  await panel.getByRole('button',{name:'Сохранить',exact:true}).click();
  await expect.poll(async()=> (await (await request.get(base+'/intents',{headers})).json()).total).toBe(0);
});
