const {test,expect,bearer}=require('./fixtures');
const {openMcp}=require('./synchronization-mcp');
const {randomUUID}=require('node:crypto');

test('Prototype Behavior Gallery uses the same state transitions in Browser, HTTP and MCP',async({server,page},testInfo)=>{
  test.setTimeout(480_000);
  const {createPrototypeBehaviorGallery}=await import('../../docs/examples/create-prototype-behavior-gallery.mjs');
  const g=await createPrototypeBehaviorGallery(server.url,bearer),c=g.controls,v=g.variables;
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+g.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select[data-screen-id="'+g.main+'"]').click();
  const mcp=await openMcp(page,server,90_000);
  const click=(nodeId,targetSurfaceId,role,partKey)=>({nodeId,event:'Click',...(targetSurfaceId?{targetSurfaceId}:{}),...(role?{role}:{}),...(partKey?{partKey}:{})});
  const change=(nodeId,value,targetSurfaceId)=>({nodeId,event:'Change',value,hasValue:true,...(targetSurfaceId?{targetSurfaceId}:{})});
  const simulate=async(events,session,extra={})=>{
    const result=await mcp.call('simulate_preview',{responseMode:'Full',screenId:g.main,revision:g.revision,events,
      ...(session?{sessionId:session.sessionId,sessionVersion:session.sessionVersion,operationId:randomUUID()}:{}),
      includeBehaviorTrace:true,...extra});
    expect(result.structuredContent,JSON.stringify(result.content)).toBeTruthy();
    return result.structuredContent;
  };
  const effective=(result,id,property)=>result.effectiveProperties.find(n=>n.nodeId===id)?.[property];
  const completed=result=>expect(result.simulationStatus,JSON.stringify(result.diagnostics)).toBe('Completed');
  const footerBounds=async(read)=>{
    for(let offset=0;;offset+=100){
      const layout=await read(offset);
      const footer=layout.boxes.find(b=>b.objectId===c.advancedFooter);
      if(footer)return footer.bounds;
      if(layout.boxes.length<100)throw Error('Missing Advanced Settings footer in Preview layout');
    }
  };
  const mcpFooter=session=>footerBounds(async offset=>{
    const result=await mcp.call('get_screen_layout',{includeRenderNodes:true,screenId:g.main,revision:g.revision,offset,limit:100,
      previewSessionId:session.sessionId,previewSessionVersion:session.sessionVersion});
    return result.structuredContent;
  });
  const form=await simulate([],null,{effectiveNodeIds:[c.submit,c.total,c.minus,c.plus]});
  completed(form);
  expect(effective(form,c.submit,'enabled')).toBe(false);
  expect(effective(form,c.total,'text')).toBe('Total €29');
  const mcpCollapsed=await mcpFooter(form);
  const filled=await simulate([change(c.name,'Ada'),change(c.email,'ada@example.test'),click(c.terms)],form,{effectiveNodeIds:[c.submit]});
  completed(filled);
  expect(effective(filled,c.submit,'enabled')).toBe(true);
  const advanced=await simulate([click(c.advanced)],filled,{effectiveNodeIds:[c.advancedPanel]});
  completed(advanced);
  expect(effective(advanced,c.advancedPanel,'visible')).toBe(true);
  const mcpExpanded=await mcpFooter(advanced);
  expect(mcpExpanded.y).toBeGreaterThan(mcpCollapsed.y);
  const rendered=await mcp.call('render_screen',{screenId:g.main,revision:g.revision,
    previewSessionId:advanced.sessionId,previewSessionVersion:advanced.sessionVersion});
  expect(rendered.content.some(part=>part.type==='image')).toBe(true);
  const checkout=await simulate([click(c.delivery),click(c.delivery,undefined,'OptionItem','pickup')],advanced,{effectiveNodeIds:[c.total,c.address]});
  completed(checkout);
  expect(effective(checkout,c.total,'text')).toBe('Total €24');
  expect(effective(checkout,c.address,'visible')).toBe(false);
  const count=await simulate([click(c.plus),click(c.plus)],checkout,{effectiveNodeIds:[c.count,c.progress]});
  completed(count);
  expect(count.variables[v.counter].number).toBe(2);
  expect(effective(count,c.count,'text')).toBe('2');
  expect(effective(count,c.progress,'value')).toBe(2);
  expect(count.steps[0].changedVariableIds).toContain(v.counter);
  const dialog=await simulate([click(c.openDelete)],count);
  completed(dialog);
  const modal=dialog.overlayInstances[0].id;
  const confirm=await simulate([change(c.confirm,'acme/design-system',modal)],dialog,{previewSurfaceId:modal,effectiveNodeIds:[c.delete]});
  completed(confirm);
  expect(effective(confirm,c.delete,'enabled')).toBe(true);
  const deleted=await simulate([click(c.delete,modal)],confirm);
  completed(deleted);
  expect(deleted.variables[v.deleted].boolean).toBe(true);
  expect(deleted.overlayInstances).toHaveLength(0);
  const wizard=await simulate([click(c.skip),click(c.next)],deleted);
  completed(wizard);
  expect(wizard.activeScreenId).toBe(g.wizardB);
  expect(wizard.variables[v.step].number).toBe(3);
  expect(wizard.steps[1].behaviorTrace.some(a=>a.type==='if'&&a.branch==='Then')).toBe(true);
  const restarted=await simulate([click(c.restart)],wizard);
  completed(restarted);
  expect(restarted.activeScreenId).toBe(g.main);
  expect(restarted.variables[v.counter].number).toBe(0);
  const overlays=await simulate([click(c.openFirst),click(c.openSecond)],restarted);
  completed(overlays);
  expect(overlays.overlayInstances).toHaveLength(2);
  const [first,second]=overlays.overlayInstances.map(o=>o.id);
  const independent=await simulate([change(c.local,'first',first),change(c.local,'second',second),click(c.shared,first)],overlays);
  completed(independent);
  expect(independent.variables[v.global].number).toBe(1);
  expect(independent.surfaceValues[first][c.local]).toBe('first');
  expect(independent.surfaceValues[second][c.local]).toBe('second');
  const closed=await simulate([{nodeId:first,event:'CloseOverlay'}],independent);
  completed(closed);
  expect(closed.demoValues[c.local]).toBe('second');

  // A separately authorized HTTP session uses the same engine and supports idempotent retry.
  const base=new URL('/api/v1/documents/'+g.documentId+'/preview/sessions',server.url);
  const headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
  const start=await fetch(base,{method:'POST',headers,body:JSON.stringify({revision:g.revision,
    selection:{screenId:g.main,variantId:null,datasetId:null,theme:0,viewport:{width:1000,height:800}}})});
  expect(start.ok,await start.clone().text()).toBe(true);
  const session=await start.json();
  const httpFooter=version=>footerBounds(async offset=>{
    const url=new URL('/api/v1/documents/'+g.documentId+'/screens/'+g.main+'/layout',server.url);
    url.search=new URLSearchParams({revision:g.revision,offset,limit:100,previewWidth:1000,previewHeight:800,
      previewSessionId:session.sessionId,previewSessionVersion:version}).toString();
    const response=await fetch(url,{headers});
    expect(response.ok,await response.clone().text()).toBe(true);
    return response.json();
  });
  expect(await httpFooter(session.version)).toEqual(mcpCollapsed);
  const command={operationId:randomUUID(),expectedVersion:session.version,operation:0,interactions:[click(c.plus),click(c.plus)]};
  const interact=()=>fetch(base+'/'+session.sessionId+'/interact',{method:'POST',headers,body:JSON.stringify(command)});
  const http=await interact();
  expect(http.ok,await http.clone().text()).toBe(true);
  const updated=await http.json();
  expect(updated.preview.session.variableValues[v.counter].number).toBe(count.variables[v.counter].number);
  const retry=await interact();
  expect(retry.ok).toBe(true);
  expect((await retry.json()).version).toBe(updated.version);
  const inspect=await fetch(base+'/'+session.sessionId+'/behavior?version='+updated.version,{headers});
  expect(inspect.ok,await inspect.clone().text()).toBe(true);
  const inspection=await inspect.json();
  expect(inspection.items.find(i=>i.nodeId===c.count&&i.property==='text').value.value).toBe('2');
  expect(inspection.lastActions.some(a=>a.type==='setVariable')).toBe(true);
  const expanded=await fetch(base+'/'+session.sessionId+'/interact',{method:'POST',headers,body:JSON.stringify({
    operationId:randomUUID(),expectedVersion:updated.version,operation:0,interactions:[click(c.advanced)]
  })});
  expect(expanded.ok,await expanded.clone().text()).toBe(true);
  expect(await httpFooter((await expanded.json()).version)).toEqual(mcpExpanded);
  await fetch(base+'/'+session.sessionId,{method:'DELETE',headers});
  const variables=await mcp.call('list_variables',{revision:g.revision});
  expect(variables.structuredContent.items.find(i=>i.id===v.counter).initialValue.number).toBe(0);

  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const root=page.locator('#preview-viewport');
  const screen=id=>root.locator('[data-preview-screen="'+id+'"]');
  const owner=id=>screen(g.main).locator('[data-visual-node="'+id+'"]');
  const button=id=>owner(id).getByRole('button');
  const input=id=>owner(id).locator('input');
  await expect(button(c.submit)).toBeDisabled();
  await input(c.name).fill('Ada');
  await input(c.name).press('Tab');
  await input(c.email).fill('ada@example.test');
  await input(c.email).press('Tab');
  await owner(c.terms).getByRole('checkbox').click();
  await expect(button(c.submit)).toBeEnabled();
  await expect(owner(c.advancedPanel)).toBeHidden();
  const collapsedFooter=await owner(c.advancedFooter).boundingBox();
  await owner(c.advanced).getByRole('switch').click();
  await expect(owner(c.advancedPanel)).toBeVisible();
  // Compare the actual DOM displacement with both server transports in screen units.
  const scale=(await screen(g.main).boundingBox()).width/1000;
  await expect.poll(async()=>Math.abs(((await owner(c.advancedFooter).boundingBox()).y-collapsedFooter.y)/scale
    -(mcpExpanded.y-mcpCollapsed.y))).toBeLessThan(1);
  await button(c.plus).click();
  await button(c.plus).click();
  await expect(owner(c.progress).getByRole('progressbar')).toHaveAttribute('aria-valuenow','2');
  await button(c.openDelete).click();
  const overlay=screen(g.dialog);
  await expect(overlay.getByRole('button',{name:'Delete',exact:true})).toBeDisabled();
  await overlay.locator('[data-visual-node="'+c.confirm+'"] input').fill('acme/design-system');
  await overlay.locator('[data-visual-node="'+c.confirm+'"] input').press('Tab');
  await expect(overlay.getByRole('button',{name:'Delete',exact:true})).toBeEnabled();
  await overlay.getByRole('button',{name:'Delete',exact:true}).click();
  await expect(overlay).toHaveCount(0);
  await expect(owner(c.deleteResult)).toContainText('Deleted (demo)');
  await owner(c.delivery).locator('[data-control-role="Trigger"] > button').click();
  await root.locator('[data-control-owner="'+c.delivery+'"][data-control-role="OptionItem"][data-control-part-key="pickup"] > button').click();
  await expect(owner(c.address)).toBeHidden();
  await expect(owner(c.total)).toContainText('Total €24');
  const inspector=page.locator('#preview-state-inspector');
  await page.locator('#preview-more').click();
  await page.getByRole('menuitem',{name:'Инспектор состояния',exact:true}).click();
  await expect(inspector.getByRole('row').filter({hasText:'Counter value'})).toContainText('2');
  await expect(inspector.getByRole('row').filter({hasText:'Total'})).toContainText('Total €24');
  await inspector.getByRole('button',{name:'Закрыть инспектор состояния'}).click();
  await root.screenshot({path:testInfo.outputPath('prototype-behavior-gallery.png')});
  await owner(c.skip).getByRole('checkbox').click();
  await button(c.next).click();
  await expect(screen(g.wizardB)).toBeVisible();
  await expect(screen(g.wizardB).locator('[data-visual-node="'+c.completeStep+'"]')).toContainText('3');
  await screen(g.wizardB).getByRole('button',{name:'Reset wizard',exact:true}).click();
  await expect(screen(g.main)).toBeVisible();
  await expect(owner(c.progress).getByRole('progressbar')).toHaveAttribute('aria-valuenow','0');
  await button(c.openFirst).click();
  await button(c.openSecond).click();
  const instances=screen(g.overlay);
  await expect(instances).toHaveCount(2);
  const local=(surface)=>surface.locator('[data-visual-node="'+c.local+'"] input');
  await local(instances.nth(0)).fill('first');
  await local(instances.nth(0)).press('Tab');
  await local(instances.nth(1)).fill('second');
  await local(instances.nth(1)).press('Tab');
  await expect(local(instances.nth(0))).toHaveValue('first');
  await expect(local(instances.nth(1))).toHaveValue('second');
  await instances.nth(0).locator('[data-visual-node="'+c.localChoice+'"] [data-control-role="Trigger"] > button').click();
  await root.locator('[data-control-owner="'+c.localChoice+'"][data-control-role="OptionItem"][data-control-part-key="b"] > button').click();
  await expect(instances.nth(0).locator('[data-visual-node="'+c.localChoice+'"]')).toContainText('Beta');
  await expect(instances.nth(1).locator('[data-visual-node="'+c.localChoice+'"]')).toContainText('Alpha');
  await instances.nth(0).getByRole('button',{name:'Global +1',exact:true}).click();
  for(let i=0;i<2;i++)await expect(instances.nth(i).locator('[data-visual-node="'+c.sharedLabel+'"]')).toContainText('1');
  await instances.nth(0).getByRole('button',{name:'Close',exact:true}).click();
  await expect(instances).toHaveCount(1);
  await expect(local(instances)).toHaveValue('second');
});
