const {test,expect,bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');

test.use({hasTouch:true,isMobile:true,deviceScaleFactor:1});
async function seed(request){
  const documentId=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),nextId=randomUUID(),buttonId=randomUUID(),datasetId=randomUUID();
  const headers={Authorization:'Bearer '+bearer},root='/api/v1/documents/'+documentId;
  async function post(url,data){const response=await request.post(url,{headers,data});expect(response.ok(),await response.text()).toBeTruthy();}
  const command=(name,data)=>post(root+'/commands/'+name,{commandId:randomUUID(),...data});
  const number=value=>({type:'number',value}),text=value=>({type:'string',value});
  await post('/api/v1/documents',{documentId,name:'Mobile review'});
  await command('add-page',{pageId});
  for(const id of [screenId,nextId])await command('add-screen',{pageId,screenId:id,dimensions:{width:390,height:700}});
  await command('add-node',{nodeId:buttonId,parentId:screenId,kind:'Button',properties:{x:number(30),y:number(100),width:number(200),height:number(50),text:text('Continue')}});
  await command('add-node',{nodeId:randomUUID(),parentId:nextId,kind:'Text',properties:{x:number(30),y:number(30),width:number(260),height:number(50),text:text('Second screen')}});
  await command('create-scenario',{scenario:{id:randomUUID(),screenId,nodeId:buttonId,event:0,actions:[{type:'navigate',screenId:nextId}]}});
  const rows=Array.from({length:20},(_,i)=>({name:'Row '+i,description:'Sample',status:'Active',count:i}));
  await command('add-dataset',{datasetId,name:'Mobile sample records',fixtureJson:JSON.stringify(rows)});
  await command('add-dataset',{datasetId:randomUUID(),name:'Other data',fixtureJson:'[{"value":1}]'});
  return {headers,root,screenId,buttonId,datasetId};
}
async function inViewport(page,width){
  await expect.poll(()=>page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
}
async function target(button,min=40){
  const box=await button.boundingBox();
  expect(box.width).toBeGreaterThanOrEqual(min);expect(box.height).toBeGreaterThanOrEqual(min);
}
for(const viewport of [{width:320,height:640},{width:390,height:844},{width:768,height:1024}]){
  test('mobile site touch navigation, drawers and dataset editing at '+viewport.width,async({page,request,context},testInfo)=>{
    await page.setViewportSize(viewport);
    const model=await seed(request);
    await page.goto('/');
    await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
    await page.getByRole('button',{name:'Продолжить',exact:true}).tap();
    await expect(page.locator('#document-list li')).toHaveCount(1);
    await target(page.locator('#open-create-document'),44);
    await inViewport(page,viewport.width);
    await page.locator('#home-settings').tap();await expect(page.locator('#home-settings-content')).toBeVisible();
    await page.locator('#home-profile').tap();await expect(page.locator('#home-profile-content')).toBeVisible();
    await page.locator('#home-mcp').tap();await expect(page.locator('#home-mcp-content')).toBeVisible();
    await page.locator('#home-documents').tap();await page.getByRole('link',{name:'Mobile review'}).tap();
    const left=page.getByRole('button',{name:'Показать или скрыть слои'}),right=page.getByRole('button',{name:'Показать или скрыть инспектор'});
    const layers=page.locator('.layers-sidebar'),inspector=page.locator('.properties-sidebar');
    await expect(left).toBeVisible();await target(left,44);await target(right,44);
    const canvas=await page.locator('.design-canvas').boundingBox();
    for(const trigger of [left,right]){
      const box=await trigger.boundingBox();
      expect(box.y+box.height).toBeLessThanOrEqual(canvas.y+1);
    }
    await left.tap();await expect(layers).toBeVisible();await expect(inspector).toBeHidden();
    await page.locator('#screens .screen-select[data-screen-id="'+model.screenId+'"]').tap();
    await right.tap();await expect(layers).toBeHidden();await expect(inspector).toBeVisible();
    await left.tap();await expect(layers).toBeVisible();await expect(inspector).toBeHidden();
    await page.screenshot({path:testInfo.outputPath('editor-shell-mobile-layers.png')});
    await left.tap();await expect(layers).toBeHidden();await expect(inspector).toBeHidden();
    await inViewport(page,viewport.width);
    await page.screenshot({path:testInfo.outputPath('editor-shell-mobile-editor.png')});
    await page.locator('#document-mode-datasets').tap();
    await page.locator('#datasets-list .dataset-select').filter({hasText:'Mobile sample records'}).tap();
    const explorer=page.locator('.dataset-explorer'),editor=page.locator('.dataset-editor');
    await expect(explorer).toBeHidden();await expect(editor).toBeVisible();
    await expect(page.locator('#dataset-title')).toHaveText('Mobile sample records');
    const dataGrid=page.locator('.dataset-workspace-grid');
    await expect.poll(()=>dataGrid.evaluate(el=>el.scrollWidth-el.clientWidth)).toBeLessThanOrEqual(1);
    const scroll=page.locator('.dataset-table-scroll');
    await expect(scroll).toBeVisible();
    const geometry=await scroll.evaluate(el=>({width:el.clientWidth,height:el.clientHeight,scrollWidth:el.scrollWidth,scrollHeight:el.scrollHeight}));
    expect(geometry.width).toBeGreaterThan(viewport.width-50);
    expect(geometry.height).toBeGreaterThanOrEqual(140);
    expect(geometry.scrollHeight).toBeGreaterThan(geometry.height);
    await page.screenshot({path:testInfo.outputPath('editor-shell-mobile-dataset.png')});
    if(geometry.scrollWidth>geometry.width){
      await scroll.scrollIntoViewIfNeeded();
      const box=await scroll.boundingBox();
      const x=box.x+box.width*.8,y=Math.min(viewport.height-25,box.y+55);
      const cdp=await context.newCDPSession(page);
      // Chromium may consume the next tap to stop an ongoing inertial swipe.
      // Synchronize with the real scroll gesture completion, not just its first movement.
      await scroll.evaluate(el=>{
        el.addEventListener('scrollend',()=>el.setAttribute('data-test-scroll-ended','true'),{once:true});
      });
      await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x,y}]});
      for(let i=1;i<=8;i++)await cdp.send('Input.dispatchTouchEvent',{type:'touchMove',touchPoints:[{x:x-i*box.width*.065,y}]});
      await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
      await expect.poll(()=>scroll.evaluate(el=>el.scrollLeft)).toBeGreaterThan(0);
      await expect(scroll).toHaveAttribute('data-test-scroll-ended','true',{timeout:10000});
      await cdp.detach();
    }else expect(viewport.width).toBe(768);
    await page.screenshot({path:testInfo.outputPath('editor-shell-mobile-dataset-scrolled.png')});
    const firstCell=page.getByRole('button',{name:'name 1',exact:true});
    await firstCell.scrollIntoViewIfNeeded();
    await expect(firstCell).toBeInViewport();
    await firstCell.tap();
    const dialog=page.getByRole('dialog');
    await expect(dialog).toBeVisible();
    await page.screenshot({path:testInfo.outputPath('editor-shell-mobile-cell.png')});
    await dialog.getByLabel('Тип name 1',{exact:true}).selectOption('string');
    await dialog.getByRole('textbox',{name:'name 1',exact:true}).fill('Edited by touch');
    await dialog.getByRole('button',{name:'Применить',exact:true}).tap();
    await expect(page.getByRole('button',{name:'name 1',exact:true})).toHaveText('Edited by touch');
    await page.locator('.dataset-mobile-list').tap();
    await expect(explorer).toBeVisible();await expect(editor).toBeHidden();
    await page.locator('#datasets-list .dataset-select').filter({hasText:'Other data'}).tap();
    await expect(page.locator('#dataset-title')).toHaveText('Other data');
    await page.locator('.dataset-mobile-list').tap();
    await page.locator('#datasets-list .dataset-select').filter({hasText:'Mobile sample records'}).tap();
    await expect(page.getByRole('button',{name:'name 1',exact:true})).toHaveText('Edited by touch');
    await page.getByRole('tab',{name:'JSON',exact:true}).tap();
    await expect(page.locator('#dataset-fixture')).toHaveValue(/Edited by touch/);
    await expect.poll(()=>page.locator('#dataset-fixture').evaluate(el=>el.getBoundingClientRect().height)).toBeGreaterThan(100);
    await page.getByRole('button',{name:'Сохранить',exact:true}).tap();
    await expect(page.getByRole('button',{name:'Сохранить',exact:true})).toBeDisabled();
    const result=await request.get(model.root+'/datasets/'+model.datasetId+'/fixture',{headers:model.headers});
    expect(result.ok()).toBeTruthy();
    expect((await result.json()).fixtureJson).toContain('Edited by touch');
    await inViewport(page,viewport.width);
    await page.locator('#document-mode-library').tap();await expect(page.locator('#library-workspace')).toBeVisible();
    await page.locator('#library-images').tap();await expect(page.locator('#image-workspace')).toBeVisible();
    await page.locator('#document-mode-guided').tap();await expect(page.locator('#guided-workspace')).toBeVisible();
    await page.locator('#document-mode-settings').tap();await expect(page.locator('#settings-workspace')).toBeVisible();
    await page.locator('#document-mode-editor').tap();
    await page.locator('#open-preview').tap();await expect(page.locator('#editor-preview')).toBeVisible();
    await page.locator('#preview-viewport [data-visual-node="'+model.buttonId+'"]').tap();
    await expect(page.locator('#preview-viewport')).toContainText('Second screen');
    await inViewport(page,viewport.width);
    await page.screenshot({path:testInfo.outputPath('editor-shell-mobile-preview.png')});
  });
}
