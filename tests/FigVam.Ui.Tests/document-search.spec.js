const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');

test('finds literal text across screens and replaces it in one revision',async ({page,request})=>{
  const id=randomUUID(), pageId=randomUUID(), a=randomUUID(), b=randomUUID(), first=randomUUID(), second=randomUUID();
  const headers={Authorization:'Bearer '+bearer},base='/api/v1/documents/'+id;
  async function post(url,data){const r=await request.post(url,{headers,data});expect(r.ok(),await r.text()).toBeTruthy();return r.json();}
  const command=(name,data)=>post(base+'/commands/'+name,{commandId:randomUUID(),...data});
  await post('/api/v1/documents',{documentId:id,name:'Find'});
  await command('add-page',{pageId});
  for(const screenId of [a,b])await command('add-screen',{pageId,screenId,dimensions:{width:400,height:600}});
  await command('add-node',{nodeId:first,parentId:a,kind:'Text',name:'First',properties:{text:{type:'string',value:'Hello'}}});
  await command('add-node',{nodeId:second,parentId:b,kind:'Text',name:'Second',properties:{text:{type:'string',value:'Hello again'}}});
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'layers');
  await expect(page.locator('#layers [data-id="'+first+'"]')).toBeVisible();
  await page.getByRole('button',{name:'Поиск и замена',exact:true}).click();
  const panel=page.getByRole('dialog',{name:'Поиск и замена'});
  await panel.getByLabel('Искать',{exact:true}).fill('Hello');
  await panel.getByLabel('Поле',{exact:true}).selectOption('text');
  await panel.getByRole('button',{name:'Найти',exact:true}).click();
  await expect(panel.locator('.document-search-results li')).toHaveCount(2);
  await panel.locator('.document-search-result').filter({hasText:'Second'}).click();
  await expect(page.locator('#layers [data-id="'+second+'"]')).toHaveAttribute('aria-selected','true');
  await page.getByRole('button',{name:'Поиск и замена',exact:true}).click();
  await panel.getByLabel('Искать',{exact:true}).fill('Hello');
  await panel.getByLabel('Поле',{exact:true}).selectOption('text');
  await panel.getByRole('button',{name:'Найти',exact:true}).click();
  await expect(panel.locator('.document-search-results li')).toHaveCount(2);
  await panel.getByLabel('Заменить на',{exact:true}).fill('Hi');
  await panel.getByRole('button',{name:'Заменить все (2)',exact:true}).click();
  await expect(panel.getByText('Изменено элементов: 2',{exact:true})).toBeVisible();
  for(const [node,value] of [[first,'Hi'],[second,'Hi again']]){
    const r=await (await request.get(base+'/nodes/'+node+'?fields=properties',{headers})).json();
    expect(r.items[0].properties.text.value).toBe(value);
  }
});


test('search opens the exact saved variant and responsive breakpoint',async ({page,request})=>{
  const id=randomUUID(), pageId=randomUUID(), a=randomUUID(), b=randomUUID(), nodeId=randomUUID(), manual=randomUUID(), breakpoint=randomUUID();
  const headers={Authorization:'Bearer '+bearer},base='/api/v1/documents/'+id;
  async function post(url,data){const r=await request.post(url,{headers,data});expect(r.ok(),await r.text()).toBeTruthy();return r.json();}
  const command=(name,data)=>post(base+'/commands/'+name,{commandId:randomUUID(),...data});
  await post('/api/v1/documents',{documentId:id,name:'Variant Search'});
  await command('add-page',{pageId});
  for(const screenId of [a,b])await command('add-screen',{pageId,screenId,dimensions:{width:400,height:600}});
  await command('add-node',{nodeId,parentId:b,kind:'Text',name:'Variant label',properties:{text:{type:'string',value:'Base value'}}});
  await command('add-screen-variant',{screenId:b,variantId:manual,name:'Manual state'});
  await command('set-screen-variant-override',{screenId:b,variantId:manual,nodeId,property:'text',value:{type:'string',value:'Manual unique text'}});
  await command('add-screen-variant',{screenId:b,variantId:breakpoint,name:'Tablet state',widthRange:{minWidth:600,maxWidth:1000}});
  await command('set-screen-variant-override',{screenId:b,variantId:breakpoint,nodeId,property:'text',value:{type:'string',value:'Tablet unique text'}});
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'layers');
  for(const [query,name] of [['Manual unique text','Manual state'],['Tablet unique text','Tablet state']]){
    await page.getByRole('button',{name:'Поиск и замена',exact:true}).click();
    const panel=page.getByRole('dialog',{name:'Поиск и замена'});
    await panel.getByLabel('Искать',{exact:true}).fill(query);
    await panel.getByLabel('Поле',{exact:true}).selectOption('text');
    await panel.getByRole('button',{name:'Найти',exact:true}).click();
    await panel.locator('.document-search-result').filter({hasText:name}).click();
    await expect(page.locator('#layers [data-id="'+nodeId+'"]')).toHaveAttribute('aria-selected','true');
    await expect(page.locator('#screen-variants-trigger')).toContainText(name);
    await expect(page.locator('#screen-boundary [data-visual-node="'+nodeId+'"]')).toContainText(query);
  }
});
