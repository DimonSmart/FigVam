const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');

test('Preview compares a stored screenshot and a transient screenshot in either direction', async ({page,request}) => {
  const documentId=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),nodeId=randomUUID(),assetId=randomUUID();
  const base='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer};
  async function post(url,data) {
    const r=await request.post(url,{headers,data});expect(r.ok(),await r.text()).toBeTruthy();return r.json();
  }
  await post('/api/v1/documents',{documentId,name:'Visual Compare'});
  const command=(name,data)=>post(base+'/commands/'+name,{commandId:randomUUID(),...data});
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,dimensions:{width:420,height:260}});
  await command('add-node',{nodeId,parentId:screenId,kind:'Text',properties:{
    x:{type:'number',value:35},y:{type:'number',value:50},width:{type:'number',value:340},height:{type:'number',value:50},
    text:{type:'string',value:'Workspace overview'}
  }});
  // Generate a static external screenshot; no dependency on browser screenshot scaling.
  const data=await page.evaluate(()=>{
    const canvas=document.createElement('canvas');canvas.width=420;canvas.height=260;
    const c=canvas.getContext('2d');c.fillStyle='white';c.fillRect(0,0,420,260);
    c.fillStyle='#182a3c';c.font='20px Arial';c.fillText('Workspace overview',35,62);
    return canvas.toDataURL('image/png').split(',')[1];
  });
  const image=Buffer.from(data,'base64');
  const uploaded=await request.put(base+'/assets/'+assetId+'?commandId='+randomUUID(),{headers:{...headers,'Content-Type':'image/png'},data:image});
  expect(uploaded.ok(),await uploaded.text()).toBeTruthy();
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'layers');
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('#open-preview').click();
  await expect(page.locator('#preview-viewport')).toHaveAttribute('data-preview-session-id',/.+/);
  await page.locator('#preview-compare').click();
  const dialog=page.getByRole('dialog',{name:'Сравнение экранов'});
  await expect(dialog).toBeVisible();
  await dialog.getByLabel('Выберите снимок').selectOption(assetId);
  const run=dialog.getByRole('button',{name:'Сравнить',exact:true});
  await run.click();
  await expect(dialog.getByAltText('Карта смещений')).toBeVisible({timeout:40000});
  await expect(dialog.locator('.preview-compare-stats')).toContainText('пикселей сглаживания:');
  await expect(dialog.locator('.preview-compare-stats')).toContainText('Остаток без смещений и сглаживания:');
  await expect(dialog.locator('figcaption')).toContainText('жёлтый — вероятное сглаживание');
  await dialog.getByRole('button',{name:'Рядом',exact:true}).click();
  await expect(dialog.getByAltText('Исправляемый экран')).toBeVisible();
  await dialog.getByRole('button',{name:'Наложение',exact:true}).click();
  await expect(dialog.locator('input[type=range]')).toBeVisible();
  await dialog.getByRole('combobox',{name:'Эталон',exact:true}).selectOption('Preview');
  await dialog.getByRole('combobox',{name:'Источник снимка',exact:true}).selectOption('file');
  await dialog.locator('input[type=file]').setInputFiles({name:'external.png',mimeType:'image/png',buffer:image});
  const response=page.waitForResponse(r=>r.request().method()==='POST'&&r.url().endsWith('/preview/compare'));
  await run.click();
  const completed=await response;
  expect(completed.ok(),await completed.text()).toBeTruthy();
  expect((await completed.json()).comparison.referenceSide).toBe('Preview');
  await expect(dialog.locator('.preview-compare-stats')).toBeVisible({timeout:40000});
  const manifest=await request.get(base+'/assets',{headers});
  expect((await manifest.json()).assets).toHaveLength(1);
  await dialog.getByRole('button',{name:'Закрыть',exact:true}).click();
  await expect(dialog).toBeHidden();
  await page.locator('#preview-compare').click();
  await expect(dialog.getByRole('combobox',{name:'Эталон',exact:true})).toHaveValue('Preview');
});
