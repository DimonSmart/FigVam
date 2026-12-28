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
      // Pace the finger movement like a drag (not a fling), then rest before releasing.
      // This prevents a second tap being consumed by platform-specific kinetic scrolling.
      await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x,y}]});
      for(let i=1;i<=8;i++){
        await new Promise(resolve=>setTimeout(resolve,40));
        await cdp.send('Input.dispatchTouchEvent',{type:'touchMove',touchPoints:[{x:x-i*box.width*.065,y}]});
      }
      await new Promise(resolve=>setTimeout(resolve,300));
      await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
      await expect.poll(()=>scroll.evaluate(el=>el.scrollLeft)).toBeGreaterThan(0);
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

for(const viewport of [{width:390,height:844},{width:768,height:1024}]){
  test('two real touch pointers zoom and pan the design canvas without editing nodes at '+viewport.width,async({page,request,context},testInfo)=>{
    await page.setViewportSize(viewport);
    const model=await seed(request);
    await page.goto('/documents/'+model.root.split('/').at(-1));
    await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
    await page.getByRole('button',{name:'Продолжить',exact:true}).tap();
    const left=page.getByRole('button',{name:'Показать или скрыть слои'});
    await left.tap();await expect(page.locator('.layers-sidebar')).toBeVisible();
    await page.locator('#screens .screen-select[data-screen-id="'+model.screenId+'"]').tap();
    await left.tap();await expect(page.locator('.layers-sidebar')).toBeHidden();
    const node=page.locator('#screen-boundary [data-visual-node="'+model.buttonId+'"]');
    await expect(node).toBeVisible();await page.locator('#fit-screen').tap();
    await expect(page.locator('#connection-status')).toContainText('Подключено');
    const layout=async()=>{
      const response=await request.get(model.root+'/screens/'+model.screenId+'/layout',{headers:model.headers});
      expect(response.ok(),await response.text()).toBeTruthy();return response.json();
    };
    const original=await layout(),bounds=await node.boundingBox(),area=await page.locator('#viewport').boundingBox();
    const current=()=>page.locator('#screen-boundary').evaluate(el=>{
      const m=new DOMMatrix(el.style.transform);return {scale:m.a,x:m.e,y:m.f};
    });
    const writes=[];
    page.on('request',req=>{if(req.method()==='POST'&&req.url().includes('/commands/'))writes.push(req.url());});
    const client=await context.newCDPSession(page);
    const touch=(type,points)=>client.send('Input.dispatchTouchEvent',{type,touchPoints:points});
    const p=(id,x,y)=>({id,x,y});
    const clamp=(n,lo,hi)=>Math.max(lo,Math.min(hi,n));
    try{
      const x=clamp(bounds.x+bounds.width/2,area.x+35,area.x+area.width-100),y=clamp(bounds.y+bounds.height/2,area.y+35,area.y+area.height-35);
      expect(await node.evaluate((el,point)=>el.contains(document.elementFromPoint(point.x,point.y)),{x,y})).toBeTruthy();
      const before=await current(), originalLeft=await node.evaluate(el=>el.style.left);
      await page.screenshot({path:testInfo.outputPath('pinch-before.png')});
      // First contact starts on a real node. The second contact must cancel any
      // uncommitted geometry gesture, including one that has already moved.
      await touch('touchStart',[p(1,x,y)]);
      await touch('touchMove',[p(1,x+12,y)]);
      await expect.poll(()=>node.evaluate(el=>el.style.left)).not.toBe(originalLeft);
      const a=p(1,x+12,y),b=p(2,x+72,y),mid=(a.x+b.x)/2;
      await touch('touchStart',[a,b]);
      await expect.poll(()=>node.evaluate(el=>el.style.left)).toBe(originalLeft);
      await touch('touchMove',[p(1,a.x-18,y+12),p(2,b.x+18,y+12)]);
      await expect.poll(async()=> (await current()).scale).toBeGreaterThan(before.scale*1.45);
      const zoomed=await current();
      expect(zoomed.scale).toBeCloseTo(Math.min(4,before.scale*1.6),2);
      expect(zoomed.x+(mid-area.x-before.x)/before.scale*zoomed.scale).toBeCloseTo(mid-area.x,0);
      expect(zoomed.y+(y-area.y-before.y)/before.scale*zoomed.scale).toBeCloseTo(y+12-area.y,0);
      await expect(page.locator('#zoom-level')).toHaveText(Math.round(zoomed.scale*100)+'%');
      await page.screenshot({path:testInfo.outputPath('pinch-zoomed.png')});
      // Both fingers translate together without changing scale.
      await touch('touchMove',[p(1,a.x-8,y+22),p(2,b.x+28,y+22)]);
      await expect.poll(async()=> (await current()).x).toBeCloseTo(zoomed.x+10,0);
      const panned=await current();expect(panned.scale).toBeCloseTo(zoomed.scale,3);expect(panned.y).toBeCloseTo(zoomed.y+10,0);
      // Lifting one finger and moving the remaining one must not start a drag.
      await touch('touchEnd',[p(1,a.x-8,y+22)]);
      await touch('touchMove',[p(2,b.x+40,y+30)]);
      await touch('touchEnd',[]);
      expect(await current()).toEqual(panned);
      // A fresh two-finger gesture can zoom back down, then cancel cleanly.
      await touch('touchStart',[p(3,mid-40,y),p(4,mid+40,y)]);
      await touch('touchMove',[p(3,mid-20,y),p(4,mid+20,y)]);
      await expect.poll(async()=> (await current()).scale).toBeLessThan(panned.scale*.6);
      await touch('touchCancel',[]);
      await page.locator('#fit-screen').tap();
      await expect.poll(async()=> (await current()).scale).toBeCloseTo(before.scale,3);
      await inViewport(page,viewport.width);
      expect((await layout()).boxes).toEqual(original.boxes);
      expect(writes).toEqual([]);
    }finally{await client.detach();}
  });
}
