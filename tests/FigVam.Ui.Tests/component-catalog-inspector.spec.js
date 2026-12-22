const {test,expect,bearer}=require('./fixtures');

test('catalog keeps all components accessible and switches the inspector without changing the document',async({server,page,request},testInfo)=>{
  const {createCoffeeUiKit}=await import('../../docs/examples/create-coffee-ui-kit.mjs');
  const kit=await createCoffeeUiKit(server.url,bearer);
  const headers={Authorization:'Bearer '+bearer};
  const base='/api/v1/documents/'+kit.documentId;
  const before=await (await request.get(base+'/components/'+kit.productCard,{headers})).json();
  await page.goto('/documents/'+kit.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#tab-components').click();
  const card=page.getByRole('button',{name:'ProductCard',exact:true});
  await card.click();
  const detail=page.locator('.properties-sidebar #component-detail');
  await expect(detail).toBeVisible();
  await expect(page.locator('#shell-components #component-detail')).toHaveCount(0);
  await expect(detail.locator('#component-title')).toHaveText('ProductCard');
  await expect(detail.locator('#component-parameters')).toContainText('Title');
  await expect(detail.locator('.component-visual-large')).toContainText('Espresso beans');
  await expect(detail.locator('#component-slots')).toBeHidden();
  await expect(detail.locator('#component-variants')).toBeHidden();
  await expect(page.locator('#components-list .component-row')).toHaveCount(6);
  const allVisible=await page.locator('#components-list').evaluate(list=>{
    const bounds=list.getBoundingClientRect();
    return [...list.querySelectorAll('.component-row')].every(row=>{
      const r=row.getBoundingClientRect();return r.top>=bounds.top-1&&r.bottom<=bounds.bottom+1;
    });
  });
  expect(allVisible).toBeTruthy();
  await expect(page.locator('#tab-design')).toBeHidden();
  await page.screenshot({path:testInfo.outputPath('catalog-after.png'),animations:'disabled'});
  await page.locator('#component-catalog-menu').click();
  await expect(page.getByRole('menuitem',{name:'Импорт пакета…',exact:true})).toBeVisible();
  await expect(page.getByRole('menuitem',{name:'Экспорт пакета…',exact:true})).toBeVisible();
  await page.keyboard.press('Escape');
  await detail.getByRole('combobox',{name:'Вариант',exact:true}).selectOption({label:'Featured'});
  await expect(detail.locator('#component-parameters')).toContainText('Featured espresso');
  await page.locator('#screen-boundary').getByText('Favorite',{exact:true}).first().click();
  await expect(page.locator('#tab-design')).toBeVisible();
  await expect(detail).toBeHidden();
  await card.click();
  await expect(detail).toBeVisible();
  await expect(detail.getByRole('combobox',{name:'Вариант',exact:true})).toHaveValue(kit.variantId);
  expect(await (await request.get(base+'/components/'+kit.productCard,{headers})).json()).toEqual(before);
  await page.locator('#tab-layers').click();
  await expect(page.locator('#tab-design')).toBeVisible();
  await expect(detail).toBeHidden();
});
