const { test,expect,bearer }=require('./fixtures');
const {randomUUID}=require('node:crypto');
const visual=id=>'[data-visual-node="'+id+'"]';
const n=value=>({type:'number',value}),e=value=>({type:'enum',value});
test('NumericInput uses a user-defined component and independent role interactions',async({page,request})=>{
  const documentId=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),owner=randomUUID(),second=randomUUID(),root=randomUUID(),editor=randomUUID(),up=randomUUID(),down=randomUUID(),definitionId=randomUUID();
  const base='/api/v1/documents/'+documentId,headers={Authorization:'Bearer '+bearer};
  async function post(path,data){const r=await request.post(path,{headers,data});expect(r.ok(),await r.text()).toBeTruthy();return r.json();}
  async function read(path){const r=await request.get(base+'/'+path,{headers});expect(r.ok(),await r.text()).toBeTruthy();return r.json();}
  let revision=0;
  async function command(name,data){const r=await post(base+'/commands/'+name,{commandId:randomUUID(),...data});revision=r.revision;return r;}
  await post('/api/v1/documents',{documentId,name:'Numeric template E2E'});
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,dimensions:{width:800,height:500}});
  await command('edit-nodes',{expectedRevision:revision,operations:[
    {action:'add',nodeId:root,parentId:screenId,kind:'Frame',name:'Rounded source',properties:{x:n(400),y:n(20),width:n(200),height:n(48),layout:e('Horizontal'),gap:n(4)}},
    {action:'add',nodeId:editor,parentId:root,kind:'TextInput',properties:{widthMode:e('Fill'),heightMode:e('Fill')}},
    {action:'add',nodeId:up,parentId:root,kind:'Ellipse',properties:{width:n(36),height:n(36)}},
    {action:'add',nodeId:down,parentId:root,kind:'Ellipse',properties:{width:n(36),height:n(36)}},
    {action:'add',nodeId:owner,parentId:screenId,kind:'NumericInput',properties:{x:n(20),y:n(40),width:n(200),height:n(48),minimum:n(0),maximum:n(2),step:n(1),value:n(1)}},
    {action:'add',nodeId:second,parentId:screenId,kind:'NumericInput',properties:{x:n(20),y:n(120),width:n(200),height:n(48),minimum:n(0),maximum:n(2),step:n(1),value:n(1)}}
  ]});
  await command('add-component-definition',{componentId:definitionId,rootNodeId:root,name:'Rounded',description:''});
  const config={full:{assignment:{definitionId,contextBindings:{},stateVariants:[]},parameterOverrides:{}},partTemplates:{}};
  await command('edit-nodes',{expectedRevision:revision,operations:[
    {action:'set-control-template-roles',nodeId:definitionId,controlTemplateRoles:{controlKind:'NumericInput',roles:{[editor]:'ValueEditor',[up]:'Increment',[down]:'Decrement'}}},
    {action:'set-control-template',nodeId:owner,controlTemplate:config},{action:'set-control-template',nodeId:second,controlTemplate:config}
  ]});
  const pinned=revision;
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens button.screen-select').first().click();
  const design=page.locator('#screen-boundary').locator(visual(owner));
  const designIncrement = design.locator('[data-control-part="Increment"]');
  await expect(designIncrement).toHaveCount(1);
  const projectedId = await designIncrement.getAttribute('data-visual-node');
  expect(projectedId).toBeTruthy();
  await expect(page.locator(`#layers [data-id="${owner}"]`)).toBeVisible();
  await expect(page.locator(`#layers [data-id="${projectedId}"]`)).toHaveCount(0);
  await expect(design.locator('[data-control-part="Increment"] > .visual-surface')).toHaveCSS('border-radius','50%');
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport [data-preview-screen="'+screenId+'"]');
  const first=preview.locator(visual(owner)),other=preview.locator(visual(second));
  const field=first.getByRole('spinbutton'),increment=first.getByRole('button',{name:'Increment',exact:true}),decrement=first.getByRole('button',{name:'Decrement',exact:true});
  await expect(field).toHaveValue('1');
  const viewport=page.locator('#preview-viewport');
  const sessionId=await viewport.getAttribute('data-preview-session-id');
  expect(sessionId).toBeTruthy();
  const version=async()=>Number(await viewport.getAttribute('data-preview-session-version'));
  const error=page.getByText('Не удалось выполнить взаимодействие Preview.',{exact:false}).first();
  // Reproduce an ambiguous interaction failure followed by a failed reconciliation GET.
  // The next pointer event must reconcile the same session, not start a new one.
  let failInteraction=true,failRead=true;
  await page.route('**/preview/sessions/*/interact',async route=>{
    const command=route.request().postDataJSON();
    if(failInteraction&&command.interactions?.some(i=>i.event==='SetState')){
      failInteraction=false;
      await route.fulfill({status:503,json:{code:'TEST_TRANSIENT_FAILURE'}});
    }else await route.continue();
  });
  await page.route('**/preview/sessions/*',async route=>{
    if(failRead&&route.request().method()==='GET'){
      failRead=false;
      await route.fulfill({status:503,json:{code:'TEST_TRANSIENT_FAILURE'}});
    }else await route.continue();
  });
  await increment.hover();
  await expect(error).toBeVisible();
  expect(failInteraction).toBe(false);
  expect(failRead).toBe(false);
  const beforeRecovery=await version();
  await decrement.hover();
  await expect.poll(version).toBeGreaterThan(beforeRecovery);
  await expect(error).not.toBeVisible();
  await expect(viewport).toHaveAttribute('data-preview-session-id',sessionId);
  await expect(field).toHaveValue('1');

  // Use real pointer events, not direct HTTP interaction calls.
  const upBox=await increment.boundingBox(),downBox=await decrement.boundingBox();
  expect(upBox).toBeTruthy();expect(downBox).toBeTruthy();
  const beforeBurst=await version();
  for(let i=0;i<24;i++){
    await page.mouse.move(upBox.x+upBox.width/2,upBox.y+upBox.height/2);
    await page.mouse.move(downBox.x+downBox.width/2,downBox.y+downBox.height/2);
    await page.mouse.move(1,1);
  }
  await expect.poll(version).toBeGreaterThan(beforeBurst);
  await expect(viewport).toHaveAttribute('data-preview-session-id',sessionId);
  await expect(field).toHaveValue('1');
  await expect(error).not.toBeVisible();
  await increment.click();
  await expect(field).toHaveValue('2');
  await expect(increment).toHaveAttribute('aria-disabled','true');
  await expect(decrement).toHaveAttribute('aria-disabled','false');
  await expect(other.getByRole('spinbutton')).toHaveValue('1');
  const fieldHandle = await field.elementHandle();
  const decrementHandle = await decrement.elementHandle();
  await field.clear();
  const beforeBlankRefresh=await version();
  await decrement.hover();
  await expect.poll(version).toBeGreaterThan(beforeBlankRefresh);
  await expect.poll(() => field.evaluate(el => el.validity.valueMissing)).toBe(true);
  await expect(field).toHaveAttribute('aria-invalid','true');
  await expect(other.getByRole('spinbutton')).toHaveValue('1');
  await field.fill('1.5');
  await expect(field).toHaveAttribute('aria-invalid','true');
  // Hover and pointer-down can request a new template projection before pointer-up.
  // The actual role and input nodes must survive the response, not just keep their IDs.
  await decrement.hover();
  await expect(decrement).toHaveAttribute('aria-disabled','false');
  await expect.poll(() => decrementHandle.evaluate(el => el.isConnected)).toBe(true);
  await decrement.click();
  await expect(field).toHaveValue('1');
  await expect(field).toHaveAttribute('aria-invalid','false');
  expect(await fieldHandle.evaluate(el => el.isConnected)).toBe(true);
  expect(await decrementHandle.evaluate(el => el.isConnected)).toBe(true);
  await fieldHandle.dispose();
  await decrementHandle.dispose();
  await field.press('ArrowDown');
  await expect(field).toHaveValue('0');
  await expect(decrement).toHaveAttribute('aria-disabled','true');
  await page.getByRole('button',{name:'Сбросить Preview',exact:true}).click();
  await expect(field).toHaveValue('1');
  expect((await read('nodes/'+owner+'?fields=controlTemplate')).revision).toBe(pinned);
});

test('All six gallery templates project in Light and Dark',async({server,request})=>{
  test.setTimeout(300_000);
  const {createNumericInputGallery}=await import('../../docs/examples/create-numeric-input-gallery.mjs');
  const gallery=await createNumericInputGallery(server.url,bearer);
  expect(gallery.controls.map(c=>c.name)).toEqual(['Classic Desktop','Rounded Buttons','Mobile Stepper','Vertical Stepper','Input Only','Custom Capsule']);
  for(const theme of ['Light','Dark']){
    const query=new URLSearchParams({revision:String(gallery.revision),theme,previewWidth:'1000',previewHeight:'840',limit:'100'});
    const res=await request.get('/api/v1/documents/'+gallery.documentId+'/screens/'+gallery.screenId+'/layout?'+query,{headers:{Authorization:'Bearer '+bearer}});
    expect(res.ok(),await res.text()).toBeTruthy();
    const layout=await res.json();
    expect(layout.diagnostics).toEqual([]);
    for(const control of gallery.controls){
      const actual=layout.renderNodes.filter(n=>n.numericPart?.controlId===control.controlId);
      expect(actual.map(n=>n.numericPart.role).sort()).toEqual([...control.roles].sort());
      const disabled=layout.renderNodes.filter(n=>n.numericPart?.controlId===control.disabledId);
      expect(disabled).toHaveLength(control.roles.length);
      expect(disabled.every(n=>!n.numericPart.enabled)).toBeTruthy();
    }
  }
});
