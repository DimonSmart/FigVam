const {test,expect,bearer}=require('./fixtures');

test('Basic Controls Gallery uses real templates in both themes and Form Showcase is interactive',async({server,request,page},testInfo)=>{
  test.setTimeout(480_000);
  const {createBasicControlsGallery}=await import('../../docs/examples/create-basic-controls-gallery.mjs');
  const g=await createBasicControlsGallery(server.url,bearer);
  expect(Object.keys(g.screens)).toEqual(['Checkbox','RadioButton','Switch','TextInput','Slider','ProgressBar','form']);
  for(const [kind,screenId] of Object.entries(g.screens)){
    for(const theme of ['Light','Dark']){
      const query=new URLSearchParams({revision:String(g.revision),theme,previewWidth:'1000',previewHeight:'680',limit:'1000'});
      // Layout API limit is capped; paginate renderNodes using the ordinary contract.
      query.set('limit','100');
      const response=await request.get('/api/v1/documents/'+g.documentId+'/screens/'+screenId+'/layout?'+query,{headers:{Authorization:'Bearer '+bearer}});
      expect(response.ok(),await response.text()).toBeTruthy();
      const layout=await response.json();
      expect(layout.diagnostics,kind+' '+theme).toEqual([]);
      expect(layout.renderNodes.length).toBeGreaterThan(0);
    }
  }
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+g.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens button.screen-select').filter({hasText:'Form Showcase'}).click();
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport [data-preview-screen="'+g.screens.form+'"]');
  const c=g.controls;
  const owner=id=>preview.locator('[data-visual-node="'+id+'"]');
  const check=owner(c.checkbox).getByRole('checkbox');
  await check.click();
  await expect(check).toHaveAttribute('aria-checked','true');
  await owner(c.radioB).getByRole('radio').click();
  await expect(owner(c.radioB).getByRole('radio')).toHaveAttribute('aria-checked','true');
  await expect(owner(c.radioA).getByRole('radio')).toHaveAttribute('aria-checked','false');
  await owner(c.switch).getByRole('switch').click();
  await expect(owner(c.switch).getByRole('switch')).toHaveAttribute('aria-checked','true');
  const input=owner(c.text).locator('input');
  await input.fill('example@domain.test');
  await input.press('Tab');
  await expect(input).toHaveValue('example@domain.test');
  const handle=await input.elementHandle();
  await owner(c.text).getByRole('button',{name:'Clear',exact:true}).click();
  await expect(input).toHaveValue('');
  expect(await handle.evaluate(el=>el.isConnected)).toBe(true);
  await handle.dispose();
  const password=owner(c.password).locator('input[type=password]');
  await password.fill('preview-only-password');
  await password.press('Tab');
  await expect(password).toHaveValue('preview-only-password');
  const slider=owner(c.slider).getByRole('slider');
  await slider.press('End');
  await expect(slider).toHaveAttribute('aria-valuenow','100');
  await slider.press('ArrowLeft');
  await expect(slider).toHaveAttribute('aria-valuenow','95');
  await owner(c.advance).getByRole('button').click();
  await expect(owner(c.progress).getByRole('progressbar')).toHaveAttribute('aria-valuenow','75');
  await preview.screenshot({path:testInfo.outputPath('basic-controls-light.png')});
  await page.getByRole('button',{name:'Тёмная тема',exact:true}).click();
  await expect(slider).toHaveAttribute('aria-valuenow','95');
  await expect(check).toHaveAttribute('aria-checked','true');
  await preview.screenshot({path:testInfo.outputPath('basic-controls-dark.png')});
  await page.getByRole('button',{name:'Сбросить Preview',exact:true}).click();
  await expect(check).toHaveAttribute('aria-checked','false');
  await expect(slider).toHaveAttribute('aria-valuenow','25');
  await expect(owner(c.progress).getByRole('progressbar')).toHaveAttribute('aria-valuenow','25');
});
