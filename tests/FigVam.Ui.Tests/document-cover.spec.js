const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');

test('choose, replace and clear the document cover from uploaded images',async({page,request})=>{
  const id=randomUUID(), images=[randomUUID(),randomUUID()], name='Document with cover';
  const base='/api/v1/documents/'+id,headers={Authorization:'Bearer '+bearer};
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name}})).status()).toBe(201);
  for(let i=0;i<images.length;i++){
    const response=await request.put(base+'/assets/'+images[i]+'?commandId='+randomUUID()+'&name=Cover%20'+(i+1),{headers:{...headers,'Content-Type':'image/svg+xml'},data:'<svg xmlns="http://www.w3.org/2000/svg" width="180" height="100"><rect width="180" height="100" fill="'+(i?'blue':'red')+'"/></svg>'});
    expect(response.ok(),await response.text()).toBeTruthy();
  }
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  async function settings(){
    await page.locator('#document-mode-settings').click();
    await page.locator('#settings-section-general').click();
    await expect(page.getByRole('button',{name:'Обложка документа',exact:true})).toBeEnabled();
  }
  async function pick(assetId){
    const button=page.getByRole('button',{name:'Обложка документа',exact:true});
    await button.click();
    await page.locator('dialog.asset-picker-dialog[open] .asset-card[data-asset-id="'+assetId+'"]').click();
    await expect(button).toHaveAttribute('data-asset-id',assetId);
    await expect(button).toBeEnabled();
  }
  async function home(hasCover){
    await page.getByRole('link',{name:'← Документы'}).click();
    await expect(page.getByRole('link',{name,exact:true})).toBeVisible();
    if(hasCover){
      const cover=page.locator('.document-cover-image');
      await expect(cover).toHaveAttribute('data-loaded','true');
      await expect.poll(()=>cover.evaluate(img=>img.naturalWidth)).toBeGreaterThan(0);
    }else{
      await expect(page.locator('.document-cover-image')).toHaveCount(0);
      await expect(page.locator('.document-art-window')).toBeVisible();
    }
  }
  await settings();await pick(images[0]);await home(true);
  await page.getByRole('link',{name,exact:true}).click();
  await settings();
  await expect(page.getByRole('button',{name:'Обложка документа',exact:true})).toHaveAttribute('data-asset-id',images[0]);
  await pick(images[1]);
  await home(true);
  const items=await (await request.get('/api/v1/documents',{headers})).json();
  expect(items.items[0].coverAssetId).toBe(images[1]);
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await settings();
  await expect(page.getByRole('button',{name:'Обложка документа',exact:true})).toHaveAttribute('data-asset-id',images[1]);
  const clear=page.getByRole('button',{name:'Очистить Обложка документа',exact:true});
  await clear.click();
  await expect(page.getByRole('button',{name:'Обложка документа',exact:true})).toHaveAttribute('data-asset-id','');
  await home(false);
  const manifest=await (await request.get(base+'/assets',{headers})).json();
  expect(manifest.assets).toHaveLength(2);
  expect(manifest.coverAssetId).toBeNull();
});
