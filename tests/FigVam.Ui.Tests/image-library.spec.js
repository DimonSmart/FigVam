const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');

test('image library practical document, metadata, thumbnail cache and dependency protection',async({server,page,request},testInfo)=>{
  test.setTimeout(180_000);
  const {createImageAssetLibrary,createNearLimitImageLibrary}=await import('../../docs/examples/create-image-asset-library.mjs');
  const g=await createImageAssetLibrary(server.url,bearer);
  const base='/api/v1/documents/'+g.documentId,headers={Authorization:'Bearer '+bearer};
  expect(g.assets.length).toBeGreaterThanOrEqual(30);
  expect(g.usageCount).toBeGreaterThanOrEqual(3);
  const manifest=async()=>(await request.get(base+'/assets',{headers})).json();
  await page.setViewportSize({width:1400,height:850});
  await page.goto('/documents/'+g.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  const thumbnails=[];
  page.on('request',req=>{const url=new URL(req.url());if(url.searchParams.get('thumbnail')==='true')thumbnails.push(url.pathname);});
  await page.locator('#document-mode-library').click();
  await page.locator('#library-images').click();
  const library=page.locator('#image-workspace'),cards=library.locator('.asset-gallery .asset-card');
  await expect(cards).toHaveCount(g.assets.length);
  const selected=cards.filter({hasText:'Sample 01'});
  await expect(selected.locator('img')).toBeVisible();
  expect(thumbnails.length).toBeLessThan(g.assets.length);
  await selected.click();
  const inspector=library.getByLabel('Свойства изображения');
  await expect(inspector.locator('img')).toHaveCount(0);
  await inspector.getByRole('button',{name:'Найти использования'}).click();
  await expect(inspector).toContainText('Сохранённые ссылки');
  await expect(inspector.locator('li')).not.toHaveCount(0);
  await library.getByRole('button',{name:'List',exact:true}).click();
  await expect(library.locator('.asset-list tbody tr')).toHaveCount(g.assets.length);
  await library.getByRole('button',{name:'Grid',exact:true}).click();
  await expect(selected).toHaveAttribute('aria-pressed','true');
  await library.getByLabel('Поиск изображений').fill('Sample 01');
  await expect(cards).toHaveCount(1);
  const countBefore=thumbnails.filter(path=>path.endsWith('/'+g.assets[0])).length;
  const before=await manifest();
  const response=await request.post(base+'/assets/metadata',{headers,data:{commandId:randomUUID(),expectedRevision:before.revision,names:{[g.assets[0]]:'Brand/Retitled'}}});
  expect(response.ok(),await response.text()).toBeTruthy();
  await library.getByLabel('Поиск изображений').fill('Retitled');
  await expect(cards).toHaveCount(1);
  await expect(cards.first().locator('img')).toBeVisible();
  expect(thumbnails.filter(path=>path.endsWith('/'+g.assets[0])).length).toBe(countBefore);
  const current=await manifest();
  const blocked=await request.post(base+'/assets/delete',{headers,data:{commandId:randomUUID(),expectedRevision:current.revision,assetIds:[g.assets[0]]}});
  expect(blocked.status()).toBe(409);
  expect((await blocked.json()).code).toBe('ASSET_IN_USE');
  await library.getByLabel('Поиск изображений').fill('');
  await expect(cards).toHaveCount(g.assets.length);
  await page.screenshot({path:testInfo.outputPath('image-library-acceptance.png')});
  // A real dataset cell uses the same visual picker and writes the local draft.
  await page.locator('#document-mode-datasets').click();
  await page.locator('#datasets-list .dataset-select').filter({hasText:'Products'}).click();
  await expect(page.locator('#dataset-title')).toHaveText('Products');
  const field=page.getByRole('button',{name:'image 1',exact:true});
  await expect(field).toHaveAttribute('data-asset-id',g.assets[0]);
  await field.click();
  const picker=page.locator('dialog.asset-picker-dialog[open]');
  await picker.locator('.asset-card[data-asset-id="'+g.assets[1]+'"]').click();
  await expect(field).toHaveAttribute('data-asset-id',g.assets[1]);
  // The JSON view is another editor of that same draft, including nested asset references.
  await page.getByRole('tab',{name:'JSON',exact:true}).click();
  await page.locator('.dataset-asset-references summary').click();
  const jsonField=page.getByRole('button',{name:'Изображение 0.image',exact:true});
  await expect(jsonField).toHaveAttribute('data-asset-id',g.assets[1]);
  await jsonField.click();
  await picker.locator('.asset-card[data-asset-id="'+g.assets[2]+'"]').click();
  const fixture=page.locator('#dataset-fixture');
  const currentImage=async()=>JSON.parse(await fixture.inputValue())[0].image.assetId;
  await expect.poll(currentImage).toBe(g.assets[2]);
  const save=page.getByRole('button',{name:'Сохранить',exact:true});
  await expect(save).toBeEnabled();
  const [saved]=await Promise.all([
    page.waitForResponse(r=>r.request().method()==='POST'&&r.url().endsWith('/commands/replace-dataset-fixture'),{timeout:15_000}),
    save.click()
  ]);
  expect(saved.ok()).toBeTruthy();
  await expect(save).toBeDisabled();
  await expect.poll(currentImage).toBe(g.assets[2]);
  await page.locator('#document-mode-library').click();
  await page.locator('#library-images').click();
  await expect(cards).toHaveCount(g.assets.length);
  const stress=await createNearLimitImageLibrary(server.url,bearer);
  await page.goto('/documents/'+stress);
  // Local development bearer credentials are intentionally cleared on pagehide.
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#document-mode-library').click();
  await page.locator('#library-images').click();
  const stressCards=page.locator('#image-workspace .asset-gallery .asset-card');
  await expect(stressCards).toHaveCount(250);
  await expect(stressCards.first().locator('img')).toBeVisible();
  await stressCards.first().click();
  await expect(page.getByRole('button',{name:'Вставить на холст',exact:true})).toBeDisabled();
  const stressRequests=()=>thumbnails.filter(path=>path.includes('/'+stress+'/')).length;
  expect(stressRequests()).toBeLessThan(250);
  await stressCards.last().scrollIntoViewIfNeeded();
  await expect(stressCards.last().locator('img')).toBeVisible();
  expect(stressRequests()).toBeLessThan(250);
});

test('newest-first shortcut sorts across folders without a recency filter',async({page,request})=>{
  const documentId=randomUUID(),headers={Authorization:'Bearer '+bearer};
  const created=await request.post('/api/v1/documents',{headers,data:{documentId,name:'Image order'}});
  expect(created.ok(),await created.text()).toBeTruthy();
  for(const [name,size] of [['Match A',8],['Other',9],['Audit/Match B',10]]){
    const query=new URLSearchParams({commandId:randomUUID(),name});
    const result=await request.put('/api/v1/documents/'+documentId+'/assets/'+randomUUID()+'?'+query,{headers:{...headers,'Content-Type':'image/svg+xml'},data:'<svg xmlns="http://www.w3.org/2000/svg" width="'+size+'" height="'+size+'"><rect width="'+size+'" height="'+size+'" fill="blue"/></svg>'});
    expect(result.ok(),await result.text()).toBeTruthy();
  }
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#document-mode-library').click();
  await page.locator('#library-images').click();
  const library=page.locator('#image-workspace'),cards=library.locator('.asset-gallery .asset-card strong');
  const shortcut=library.getByRole('button',{name:'Сначала новые',exact:true});
  const search=library.getByLabel('Поиск изображений'),format=library.getByLabel('Формат',{exact:true});
  await expect(cards).toHaveText(['Match A','Other','Audit/Match B']);
  await expect(shortcut).toHaveAttribute('aria-pressed','false');
  await format.selectOption('image/svg+xml');
  await search.fill('Match');
  await library.getByRole('button',{name:'Audit',exact:true}).click();
  await expect(cards).toHaveText(['Match B']);
  await shortcut.click();
  await expect(shortcut).toHaveAttribute('aria-pressed','true');
  await expect(library.getByLabel('Сортировка',{exact:true})).toHaveValue('added');
  await expect(library.getByRole('button',{name:'Обратный порядок',exact:true})).toHaveAttribute('aria-pressed','true');
  await expect(format).toHaveValue('image/svg+xml');
  await expect(search).toHaveValue('Match');
  await expect(cards).toHaveText(['Audit/Match B','Match A']);
  await search.clear();
  await expect(cards).toHaveText(['Audit/Match B','Other','Match A']);
  await library.getByRole('button',{name:'Обратный порядок',exact:true}).click();
  await expect(shortcut).toHaveAttribute('aria-pressed','false');
  await expect(cards).toHaveText(['Match A','Other','Audit/Match B']);
});

test('cancelling the image file chooser leaves the import dialog open',async({browserName,page,request})=>{
  test.skip(browserName!=='chromium','Native file chooser cancellation uses Chromium CDP.');
  test.setTimeout(60_000);
  const documentId=randomUUID(),headers={Authorization:'Bearer '+bearer};
  const created=await request.post('/api/v1/documents',{headers,data:{documentId,name:'File chooser cancellation'}});
  expect(created.ok(),await created.text()).toBeTruthy();
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  const {openImport}=require('./image-library-helpers');
  const input=await openImport(page),dialog=page.locator('.asset-import-dialog');
  const png=Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGP4z8DA8J8BAAf/Af8Bf4mnAAAAAElFTkSuQmCC','base64');
  const firstChooser=page.waitForEvent('filechooser');
  await input.click();
  await (await firstChooser).setFiles({name:'One image.png',mimeType:'image/png',buffer:png});
  await expect(dialog.locator('[data-upload-status="done"]')).toHaveCount(1);

  const readAssets=async()=>{
    const response=await request.get('/api/v1/documents/'+documentId+'/assets',{headers});
    expect(response.ok(),await response.text()).toBeTruthy();
    return response.json();
  };
  const assetsBefore=await readAssets();
  expect(assetsBefore.assets.map(a=>a.name)).toEqual(['One image']);

  // Request cancellation from Chromium; clearing the input via setInputFiles([]) does
  // not simulate cancelling a picker and would not catch this bubbling-event regression.
  await input.evaluate(element=>{
    element.addEventListener('cancel',event=>{
      element.dataset.nativeCancel=String(event.isTrusted&&event.bubbles);
    },{once:true});
  });
  const session=await page.context().newCDPSession(page);
  try{
    await session.send('Page.setInterceptFileChooserDialog',{enabled:true,cancel:true});
    await input.click();
    await expect(input).toHaveAttribute('data-native-cancel','true');
    await expect(dialog).toBeVisible();
    await expect(dialog.locator('[data-upload-status="done"]')).toHaveCount(1);
    expect(await readAssets()).toEqual(assetsBefore);
  }finally{await session.detach();}

  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await openImport(page);
  await dialog.getByRole('button',{name:'Закрыть',exact:true}).click();
  await expect(dialog).toBeHidden();
  await expect(page.locator('#image-workspace .asset-gallery .asset-card')).toHaveCount(1);
});
