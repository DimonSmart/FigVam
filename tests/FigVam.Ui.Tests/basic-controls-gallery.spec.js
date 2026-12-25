const {test,expect,bearer}=require('./fixtures');
const {openMcp}=require('./synchronization-mcp');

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
  const mcp=await openMcp(page,server,90_000);
  await page.locator('#screens .screen-select[data-screen-id="'+g.screens.form+'"]').click();
  const c=g.controls;
  const before=await mcp.call('render_screen',{screenId:g.screens.form,revision:g.revision});
  const after=await mcp.call('simulate_preview',{responseMode:'Full',screenId:g.screens.form,revision:g.revision,includeImage:true,events:[
    {nodeId:c.checkbox,role:'ClickSurface',event:'Click'},
    {nodeId:c.radioB,role:'ClickSurface',event:'Click'},
    {nodeId:c.switch,role:'ClickSurface',event:'Click'},
    {nodeId:c.slider,role:'SliderSurface',event:'Change',value:'75'},
    {nodeId:c.advance,event:'Click'}
  ]});
  expect(after.structuredContent.simulationStatus).toBe('Completed');
  for(const [id,value] of [[c.checkbox,'true'],[c.radioB,'true'],[c.radioA,'false'],[c.switch,'true'],[c.slider,'75'],[c.progress,'75']])
    expect(after.structuredContent.demoValues[id]).toBe(value);
  const beforeImage=before.content.find(p=>p.type==='image'),afterImage=after.content.find(p=>p.type==='image');
  expect(beforeImage?.data).toBeTruthy();expect(afterImage?.data).toBeTruthy();
  expect(beforeImage.data).not.toEqual(afterImage.data);
  const fs=require('node:fs/promises');
  await fs.writeFile(testInfo.outputPath('basic-controls-mcp-before.png'),Buffer.from(beforeImage.data,'base64'));
  await fs.writeFile(testInfo.outputPath('basic-controls-mcp-after.png'),Buffer.from(afterImage.data,'base64'));
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport [data-preview-screen="'+g.screens.form+'"]');
  const owner=id=>preview.locator('[data-visual-node="'+id+'"]');
  const check=owner(c.checkbox).getByRole('checkbox');
  await expect(check).toBeVisible();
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
  await expect(preview.getByRole('progressbar',{name:'Completion',exact:true})).toHaveAttribute('aria-valuenow','75');
  await preview.screenshot({path:testInfo.outputPath('basic-controls-light.png')});
  await page.getByRole('button',{name:'Тёмная тема',exact:true}).click();
  await expect(slider).toHaveAttribute('aria-valuenow','95');
  await expect(check).toHaveAttribute('aria-checked','true');
  await preview.screenshot({path:testInfo.outputPath('basic-controls-dark.png')});
  await page.getByRole('button',{name:'Сбросить',exact:true}).click();
  await expect(check).toHaveAttribute('aria-checked','false');
  await expect(slider).toHaveAttribute('aria-valuenow','25');
  await expect(preview.getByRole('progressbar',{name:'Completion',exact:true})).toHaveAttribute('aria-valuenow','25');
});
