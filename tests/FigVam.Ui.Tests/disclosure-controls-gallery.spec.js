const {test,expect,bearer}=require('./fixtures');
const {openMcp}=require('./synchronization-mcp');
const {randomUUID}=require('node:crypto');
const fs=require('node:fs/promises');

test('Disclosure Controls Gallery works in Browser, HTTP layout and MCP Preview',async({server,page},testInfo)=>{
  test.setTimeout(480_000);
  const {createDisclosureControlsGallery}=await import('../../docs/examples/create-disclosure-controls-gallery.mjs');
  const g=await createDisclosureControlsGallery(server.url,bearer);
  expect(Object.keys(g.controls)).toHaveLength(5);
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+g.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select[data-screen-id="'+g.screenId+'"]').click();

  const mcp=await openMcp(page,server,90_000);
  const simulate=async(events,session)=>mcp.call('simulate_preview',{
    screenId:g.screenId,revision:g.revision,events,
    ...(session?{sessionId:session.sessionId,sessionVersion:session.sessionVersion,operationId:randomUUID()}:{})
  });
  const click=(nodeId,role,partKey)=>({nodeId,event:'Click',...(role?{role}:{}),...(partKey?{partKey}:{})});
  const opened=await simulate([click(g.controls.select)]);
  expect(opened.structuredContent.simulationStatus).toBe('Completed');
  expect(opened.structuredContent.overlayInstances).toHaveLength(1);
  const selectSurface=opened.structuredContent.overlaySurfaces[1];
  expect(selectSurface.contentSource).toBe('ControlTemplatePart');
  expect(selectSurface.dynamicRole).toBe('OptionItem');
  expect(selectSurface.dynamicParts.map(p=>p.key)).toEqual(['basic','pro','enterprise']);
  const layout=await mcp.call('get_screen_layout',{
    screenId:g.screenId,revision:g.revision,
    previewSessionId:opened.structuredContent.sessionId,
    previewSessionVersion:opened.structuredContent.sessionVersion,
    previewSurfaceId:opened.structuredContent.overlayInstances[0].id
  });
  expect(layout.structuredContent.renderNodes.some(node=>node.disclosurePart?.role==='OptionItem')).toBeTruthy();
  const rendered=await mcp.call('render_screen',{
    screenId:g.screenId,revision:g.revision,
    previewSessionId:opened.structuredContent.sessionId,
    previewSessionVersion:opened.structuredContent.sessionVersion
  });
  const renderedImage=rendered.content.find(part=>part.type==='image');
  expect(renderedImage?.data).toBeTruthy();
  await fs.writeFile(testInfo.outputPath('disclosure-controls-gallery-mcp.png'),Buffer.from(renderedImage.data,'base64'));
  const selected=await simulate([click(g.controls.select,'OptionItem','enterprise')],opened.structuredContent);
  expect(selected.structuredContent.values[g.controls.select]).toBe('enterprise');
  expect(selected.structuredContent.overlayInstances).toHaveLength(0);

  const combo=await simulate([{nodeId:g.controls.comboBox,event:'Change',role:'InputEditor',value:'ger',hasValue:true}]);
  expect(combo.structuredContent.overlaySurfaces[1].dynamicParts.map(p=>p.key)).toEqual(['de']);
  const comboSelected=await simulate([click(g.controls.comboBox,'OptionItem','de')],combo.structuredContent);
  expect(comboSelected.structuredContent.values[g.controls.comboBox]).toBe('de');

  const date=await simulate([click(g.controls.datePicker,'InputEditor')]);
  const dateSurface=date.structuredContent.overlaySurfaces[1];
  expect(dateSurface.dynamicRole).toBe('CalendarDay');
  expect(dateSurface.dynamicParts).toHaveLength(42);
  expect(dateSurface.secondaryDynamicRole).toBe('WeekdayHeader');
  expect(dateSurface.secondaryDynamicParts).toHaveLength(7);
  const dateSelected=await simulate([click(g.controls.datePicker,'CalendarDay','2026-12-15')],date.structuredContent);
  expect(dateSelected.structuredContent.values[g.controls.datePicker]).toBe('2026-12-15');

  const time=await simulate([click(g.controls.timePicker,'InputEditor')]);
  const timeSurface=time.structuredContent.overlaySurfaces[1];
  expect(timeSurface.dynamicRole).toBe('HourOption');
  expect(timeSurface.dynamicParts).toHaveLength(24);
  expect(timeSurface.secondaryDynamicRole).toBe('MinuteOption');
  expect(timeSurface.secondaryDynamicParts.map(p=>p.key)).toEqual(['00','15','30','45']);
  const hour=await simulate([click(g.controls.timePicker,'HourOption','16')],time.structuredContent);
  const timeSelected=await simulate([click(g.controls.timePicker,'MinuteOption','45')],hour.structuredContent);
  expect(timeSelected.structuredContent.values[g.controls.timePicker]).toBe('16:45');

  const color=await simulate([click(g.controls.colorPicker,'Trigger')]);
  expect(color.structuredContent.overlaySurfaces[1].dynamicRole).toBe('PresetSwatch');
  expect(color.structuredContent.overlaySurfaces[1].dynamicParts).toHaveLength(6);
  const swatch=await simulate([click(g.controls.colorPicker,'PresetSwatch','#E5A000FF')],color.structuredContent);
  const colorSelected=await simulate([click(g.controls.colorPicker,'Apply')],swatch.structuredContent);
  expect(colorSelected.structuredContent.values[g.controls.colorPicker]).toBe('#E5A000FF');

  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const root=page.locator('#preview-viewport');
  const owner=id=>root.locator('[data-visual-node="'+id+'"]');
  await owner(g.controls.select).locator('[data-control-role="Trigger"]').click();
  const option=root.locator('[data-control-owner="'+g.controls.select+'"][data-control-role="OptionItem"][data-control-part-key="basic"]');
  await expect(option).toBeVisible();
  await option.click();
  await expect(root.locator('[data-control-owner="'+g.controls.select+'"][data-control-role="OptionItem"]')).toHaveCount(0);

  await owner(g.controls.datePicker).locator('[data-control-role="InputEditor"]').click();
  await expect(root.locator('[data-control-owner="'+g.controls.datePicker+'"][data-control-role="CalendarDay"]')).toHaveCount(42);
  await root.screenshot({path:testInfo.outputPath('disclosure-controls-gallery-browser.png')});
  await page.keyboard.press('Escape');
  await expect(root.locator('[data-control-owner="'+g.controls.datePicker+'"][data-control-role="CalendarDay"]')).toHaveCount(0);

  await owner(g.controls.colorPicker).locator('[data-control-role="Trigger"]').click();
  await expect(root.locator('[data-control-owner="'+g.controls.colorPicker+'"][data-control-role="ColorField"]')).toBeVisible();
  await expect(root.locator('[data-control-owner="'+g.controls.colorPicker+'"][data-control-role="PresetSwatch"]')).toHaveCount(6);
});
