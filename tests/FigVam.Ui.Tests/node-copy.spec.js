const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');

test('copies selected nodes across screens from the copied revision and duplicates the result', async ({page,request})=>{
  const id=randomUUID(), pageId=randomUUID(), a=randomUUID(), b=randomUUID(), text=randomUUID(), button=randomUUID();
  const headers={Authorization:'Bearer '+bearer},base='/api/v1/documents/'+id;
  async function post(url,data){const r=await request.post(url,{headers,data});expect(r.ok(),await r.text()).toBeTruthy();return r.json();}
  const command=(name,data)=>post(base+'/commands/'+name,{commandId:randomUUID(),...data});
  await post('/api/v1/documents',{documentId:id,name:'Copy'});
  await command('add-page',{pageId});
  for(const screenId of [a,b])await command('add-screen',{pageId,screenId,dimensions:{width:400,height:600}});
  await command('add-node',{nodeId:text,parentId:a,kind:'Text',name:'Original text',properties:{text:{type:'string',value:'Original'}}});
  await command('add-node',{nodeId:button,parentId:a,kind:'Button',name:'Action',properties:{x:{type:'number',value:100}}});
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'layers');
  const layer=nodeId=>page.locator('#layers [data-id="'+nodeId+'"]');
  await expect(layer(text)).toBeVisible();
  await layer(text).locator('.layer-label').click();
  await layer(button).locator('.layer-label').click({modifiers:['Control']});
  await expect(layer(text)).toHaveAttribute('aria-selected','true');
  await expect(layer(button)).toHaveAttribute('aria-selected','true');
  // The tree selection can update before the canvas model and selection
  // actions. Wait for the actual keyboard action to become available.
  const trigger=page.getByRole('button',{name:'Действия с выделением'});
  const menu=page.getByRole('menu',{name:'Действия с выделением'});
  async function readyForShortcut(name){
    await expect(trigger).toBeEnabled();
    await trigger.click();
    await expect(menu.getByRole('menuitem',{name,exact:true})).toBeEnabled();
    // Closing the menu restores focus on the next animation frame.
    await page.keyboard.press('Escape');
    await expect(menu).toBeHidden();
    await expect(trigger).toBeFocused();
    const viewport=page.locator('#viewport');
    await viewport.focus();
    await expect(viewport).toBeFocused();
  }
  await readyForShortcut('Копировать элементы');
  await page.keyboard.press('Control+c');
  await page.locator(`.screen-select[data-screen-id="${b}"]`).click();
  await expect(page.locator(`.screen-select[data-screen-id="${b}"]`)).toHaveAttribute('aria-pressed','true');
  await expect(layer(text)).toHaveCount(0);
  // Paste availability proves the clipboard and new screen's model are ready.
  await readyForShortcut('Вставить элементы');
  const pending=page.waitForResponse(r=>r.url().endsWith('/commands/copy-nodes')&&r.request().method()==='POST');
  await page.keyboard.press('Control+v');
  const response=await pending;expect(response.ok(),await response.text()).toBeTruthy();
  const copied=(await response.json()).affectedIds;
  expect(copied).toHaveLength(2);expect(copied).not.toContain(text);expect(copied).not.toContain(button);
  for(const node of copied)await expect(layer(node)).toHaveAttribute('aria-selected','true');
  const original=await (await request.get(base+'/nodes/'+copied[0]+'?fields=properties',{headers})).json();
  expect(original.items[0].properties.text.value).toBe('Original');
  await readyForShortcut('Дублировать элементы');
  const again=page.waitForResponse(r=>r.url().endsWith('/commands/copy-nodes')&&r.request().method()==='POST');
  await page.keyboard.press('Control+d');
  const second=await again;expect(second.ok(),await second.text()).toBeTruthy();
  expect((await second.json()).affectedIds).toHaveLength(2);
});
