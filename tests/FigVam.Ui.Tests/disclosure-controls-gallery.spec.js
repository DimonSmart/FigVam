const {test,expect,bearer}=require('./fixtures');
const {openMcp}=require('./synchronization-mcp');
const {randomUUID}=require('node:crypto');
const fs=require('node:fs/promises');

test('Disclosure Controls Gallery works in Browser, HTTP layout and MCP Preview',async({server,page},testInfo)=>{
  test.setTimeout(480_000);
  const {createDisclosureControlsGallery}=await import('../../docs/examples/create-disclosure-controls-gallery.mjs');
  const g=await createDisclosureControlsGallery(server.url,bearer);
  expect(g.controls).toHaveProperty('select');
  expect(g.controls).toHaveProperty('customSelect');
  expect(g.controls).toHaveProperty('comboBox');
  expect(g.controls).toHaveProperty('datePicker');
  expect(g.controls).toHaveProperty('timePicker');
  expect(g.controls).toHaveProperty('colorPicker');
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+g.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select[data-screen-id="'+g.screenId+'"]').click();

  const mcp=await openMcp(page,server,90_000);
  const empty='00000000-0000-0000-0000-000000000000';
  const simulate=async(events,session,extra={})=>mcp.call('simulate_preview',{responseMode:'Full',
    screenId:g.screenId,revision:g.revision,events,
    ...(session?{sessionId:session.sessionId,sessionVersion:session.sessionVersion,operationId:randomUUID()}:{}),
    ...extra
  });
  const click=(nodeId,role,partKey)=>({nodeId,event:'Click',...(role?{role}:{}),...(partKey?{partKey}:{})});
  const change=(nodeId,role,value)=>({nodeId,event:'Change',role,value,hasValue:true});
  const key=(nodeId,role,value)=>({nodeId,event:'KeyDown',role,value,hasValue:true});
  const assertCompleted=result=>expect(result.structuredContent.simulationStatus).toBe('Completed');

  // Select: stable dynamic identity, isolated popup layout, PNG and selection.
  const opened=await simulate([click(g.controls.select)]);
  assertCompleted(opened);
  expect(opened.structuredContent.overlayInstances).toHaveLength(1);
  const selectSurface=opened.structuredContent.overlaySurfaces[1];
  expect(selectSurface.contentSource).toBe('ControlTemplatePart');
  expect(selectSurface.dynamicRole).toBe('OptionItem');
  expect(selectSurface.dynamicParts.map(p=>p.key)).toEqual(['basic','pro','enterprise']);
  const popupId=opened.structuredContent.overlayInstances[0].id;
  const layout=await mcp.call('get_screen_layout',{includeRenderNodes:true,
    screenId:g.screenId,revision:g.revision,
    previewSessionId:opened.structuredContent.sessionId,
    previewSessionVersion:opened.structuredContent.sessionVersion,previewSurfaceId:popupId
  });
  expect(layout.structuredContent.renderNodes.some(node=>node.disclosurePart?.role==='OptionItem')).toBeTruthy();
  expect(selectSurface.bounds.height).toBeLessThan(160);

  // HTTP sessions have a different authorization scope from MCP grants.
  const httpBase=new URL('/api/v1/documents/'+g.documentId+'/preview/sessions',server.url);
  const headers={Authorization:'Bearer '+bearer,'Content-Type':'application/json'};
  const started=await fetch(httpBase,{method:'POST',headers,body:JSON.stringify({
    revision:g.revision,selection:{screenId:g.screenId,variantId:null,datasetId:null,theme:0,viewport:{width:960,height:720}}
  })});
  expect(started.ok).toBeTruthy();
  const httpSession=await started.json();
  const httpInteracted=await fetch(httpBase+'/'+httpSession.sessionId+'/interact',{method:'POST',headers,
    body:JSON.stringify({operationId:randomUUID(),expectedVersion:httpSession.version,operation:0,
      interactions:[click(g.controls.select)]})});
  expect(httpInteracted.ok).toBeTruthy();
  const httpOpened=await httpInteracted.json();
  const httpPopup=httpOpened.preview.overlaySurfaces.find(surface=>surface.contentSource==='ControlTemplatePart');
  expect(httpPopup.dynamicParts.map(p=>p.id)).toEqual(selectSurface.dynamicParts.map(p=>p.id));
  const httpUrl=new URL('/api/v1/documents/'+g.documentId+'/screens/'+g.screenId+'/layout'+
    '?revision='+g.revision+'&previewWidth=960&previewHeight=720'+
    '&previewSessionId='+httpOpened.sessionId+
    '&previewSessionVersion='+httpOpened.version+'&previewSurfaceId='+httpPopup.instanceId,server.url);
  const httpLayout=await fetch(httpUrl,{headers});
  expect(httpLayout.ok).toBeTruthy();
  const httpJson=await httpLayout.json();
  expect(httpJson.renderNodes.some(node=>node.disclosurePart?.role==='OptionItem')).toBeTruthy();
  const crossScope=new URL(httpUrl);
  crossScope.searchParams.set('previewSessionId',opened.structuredContent.sessionId);
  crossScope.searchParams.set('previewSessionVersion',opened.structuredContent.sessionVersion);
  crossScope.searchParams.set('previewSurfaceId',popupId);
  expect((await fetch(crossScope,{headers})).ok).toBeFalsy();
  await fetch(httpBase+'/'+httpOpened.sessionId,{method:'DELETE',headers});

  const rendered=await mcp.call('render_screen',{
    screenId:g.screenId,revision:g.revision,
    previewSessionId:opened.structuredContent.sessionId,
    previewSessionVersion:opened.structuredContent.sessionVersion
  });
  const renderedImage=rendered.content.find(part=>part.type==='image');
  expect(renderedImage?.data).toBeTruthy();
  await fs.writeFile(testInfo.outputPath('disclosure-controls-gallery-mcp.png'),Buffer.from(renderedImage.data,'base64'));
  await fs.writeFile(testInfo.outputPath('wave7a1-select-mcp.png'),Buffer.from(renderedImage.data,'base64'));
  const selected=await simulate([click(g.controls.select,'OptionItem','enterprise')],opened.structuredContent);
  assertCompleted(selected);
  expect(selected.structuredContent.demoValues[g.controls.select]).toBe('enterprise');
  expect(selected.structuredContent.overlayInstances).toHaveLength(0);

  // Typeahead, custom templates and ClearButton.
  const typed=await simulate([key(g.controls.select,'Trigger','e')]);
  expect(typed.structuredContent.overlayInstances).toHaveLength(1);
  expect(typed.structuredContent.overlaySurfaces[1].dynamicParts.find(p=>p.key==='enterprise').active).toBeTruthy();
  const typedSelected=await simulate([key(g.controls.select,'Trigger','Enter')],typed.structuredContent);
  expect(typedSelected.structuredContent.demoValues[g.controls.select]).toBe('enterprise');
  const cleared=await simulate([click(g.controls.select,'ClearButton')],typedSelected.structuredContent);
  expect(cleared.structuredContent.demoValues[g.controls.select]).toBe('');
  const secondOpen=await simulate([click(g.controls.select)]);
  expect(secondOpen.structuredContent.overlaySurfaces[1].dynamicParts.map(p=>p.id))
    .toEqual(opened.structuredContent.overlaySurfaces[1].dynamicParts.map(p=>p.id));
  const customSelect=await simulate([click(g.controls.customSelect)]);
  const customSelected=await simulate([click(g.controls.customSelect,'OptionItem','enterprise')],customSelect.structuredContent);
  expect(customSelected.structuredContent.demoValues[g.controls.customSelect]).toBe('enterprise');

  // ComboBox: filtering is separate from the selected value; custom values respect allowCustom.
  const combo=await simulate([change(g.controls.comboBox,'InputEditor','ger')]);
  expect(combo.structuredContent.overlaySurfaces[1].dynamicParts.map(p=>p.key)).toEqual(['de']);
  const comboSelected=await simulate([click(g.controls.comboBox,'OptionItem','de')],combo.structuredContent);
  expect(comboSelected.structuredContent.demoValues[g.controls.comboBox]).toBe('de');
  const customQuery=await simulate([change(g.controls.comboBox,'InputEditor','Atlantis')],comboSelected.structuredContent);
  const customValue=await simulate([{nodeId:g.controls.comboBox,event:'Submit',role:'InputEditor',value:'Atlantis',hasValue:true}],customQuery.structuredContent);
  expect(customValue.structuredContent.demoValues[g.controls.comboBox]).toBe('Atlantis');
  const fixedQuery=await simulate([change(g.controls.comboBoxNoCustom,'InputEditor','Atlantis')]);
  const fixedValue=await simulate([{nodeId:g.controls.comboBoxNoCustom,event:'Submit',role:'InputEditor',value:'Atlantis',hasValue:true}],fixedQuery.structuredContent);
  expect(fixedValue.structuredContent.demoValues[g.controls.comboBoxNoCustom]).toBe('');

  // DatePicker: six weeks, inclusive bounds, both week starts and keyboard selection.
  const date=await simulate([click(g.controls.datePicker,'InputEditor')]);
  const dateSurface=date.structuredContent.overlaySurfaces[1];
  expect(dateSurface.dynamicRole).toBe('CalendarDay');
  expect(dateSurface.dynamicParts).toHaveLength(42);
  expect(dateSurface.dynamicParts.find(p=>p.key==='2026-12-04').enabled).toBeFalsy();
  expect(dateSurface.dynamicParts.find(p=>p.key==='2026-12-21').enabled).toBeFalsy();
  expect(dateSurface.secondaryDynamicRole).toBe('WeekdayHeader');
  expect(dateSurface.secondaryDynamicParts.map(p=>p.label)).toEqual(['Mon','Tue','Wed','Thu','Fri','Sat','Sun']);
  const dateSelected=await simulate([click(g.controls.datePicker,'CalendarDay','2026-12-15')],date.structuredContent);
  expect(dateSelected.structuredContent.demoValues[g.controls.datePicker]).toBe('2026-12-15');
  // A month with no selectable dates must not trap keyboard navigation.
  const monthNavigation=await simulate([click(g.controls.datePicker,'InputEditor')]);
  const nextMonth=await simulate([click(g.controls.datePicker,'NextMonth')],monthNavigation.structuredContent);
  expect(nextMonth.structuredContent.overlaySurfaces[1].dynamicParts.every(p=>!p.enabled)).toBeTruthy();
  const backMonth=await simulate([key(g.controls.datePicker,'InputEditor','PageUp')],nextMonth.structuredContent);
  expect(backMonth.structuredContent.overlaySurfaces[1].dynamicParts.some(p=>p.key==='2026-12-15'&&p.enabled)).toBeTruthy();
  const sunday=await simulate([click(g.controls.datePickerSunday,'InputEditor')]);
  expect(sunday.structuredContent.overlaySurfaces[1].secondaryDynamicParts.map(p=>p.label))
    .toEqual(['Sun','Mon','Tue','Wed','Thu','Fri','Sat']);
  const keyboardOpen=await simulate([click(g.controls.datePicker,'InputEditor')]);
  const keyboardDate=await simulate([key(g.controls.datePicker,'InputEditor','ArrowRight')],keyboardOpen.structuredContent);
  const keyboardSelected=await simulate([key(g.controls.datePicker,'InputEditor','Enter')],keyboardDate.structuredContent);
  expect(keyboardSelected.structuredContent.demoValues[g.controls.datePicker]).not.toBe('2026-12-10');

  // TimePicker: separate scrollable columns, step/range constraints and 12/24-hour labels.
  const time=await simulate([click(g.controls.timePicker,'InputEditor')]);
  const timeSurface=time.structuredContent.overlaySurfaces[1];
  expect(timeSurface.dynamicRole).toBe('HourOption');
  expect(timeSurface.dynamicParts).toHaveLength(24);
  expect(timeSurface.dynamicParts.find(p=>p.key==='07').enabled).toBeFalsy();
  expect(timeSurface.secondaryDynamicRole).toBe('MinuteOption');
  expect(timeSurface.secondaryDynamicParts.map(p=>p.key)).toEqual(['00','15','30','45']);
  const hour=await simulate([click(g.controls.timePicker,'HourOption','16')],time.structuredContent);
  const timeSelected=await simulate([click(g.controls.timePicker,'MinuteOption','45')],hour.structuredContent);
  expect(timeSelected.structuredContent.demoValues[g.controls.timePicker]).toBe('16:45');
  // Compare actual PNG output and runtime geometry before and after scrolling.
  const scrollOpen=await simulate([click(g.controls.timePicker,'InputEditor')],undefined,{includeImage:true});
  assertCompleted(scrollOpen);
  const scrollSurface=scrollOpen.structuredContent.overlaySurfaces[1];
  const scrollSid=scrollOpen.structuredContent.overlayInstances[0].id;
  const scrollLayout=async session=>(await mcp.call('get_screen_layout',{includeRenderNodes:true,
    screenId:g.screenId,revision:g.revision,previewSessionId:session.sessionId,
    previewSessionVersion:session.sessionVersion,previewSurfaceId:scrollSid,limit:100
  })).structuredContent;
  const initial=await scrollLayout(scrollOpen.structuredContent);
  const hourId=initial.renderNodes.find(n=>n.disclosureVisualPart?.role==='HourColumn').id;
  const minuteId=initial.renderNodes.find(n=>n.disclosureVisualPart?.role==='MinuteColumn').id;
  const state=(r,id)=>r.structuredContent.scrollStates.find(s=>s.nodeId===id&&s.surfaceId===scrollSid).state;
  expect(state(scrollOpen,hourId).y).toBeGreaterThan(0);
  const top=await simulate([{nodeId:hourId,event:'ScrollTo',pointX:0,pointY:0,targetSurfaceId:scrollSid}],scrollOpen.structuredContent,{includeImage:true});
  assertCompleted(top);
  expect(state(top,hourId).y).toBe(0);
  expect(state(top,minuteId).y).toBe(state(scrollOpen,minuteId).y);
  const firstPng=scrollOpen.content.find(p=>p.type==='image')?.data;
  const topPng=top.content.find(p=>p.type==='image')?.data;
  expect(firstPng).toBeTruthy();
  expect(topPng).toBeTruthy();
  expect(topPng).not.toBe(firstPng);
  await fs.writeFile(testInfo.outputPath('wave7a1-time-selected.png'),Buffer.from(firstPng,'base64'));
  await fs.writeFile(testInfo.outputPath('wave7a1-time-scrolled.png'),Buffer.from(topPng,'base64'));
  const by=await simulate([{nodeId:hourId,event:'ScrollBy',pointX:0,pointY:50}],top.structuredContent);
  assertCompleted(by);
  expect(state(by,hourId).y).toBe(50);
  const selectedId=scrollSurface.dynamicParts.find(p=>p.key==='18').id;
  const into=await simulate([{nodeId:selectedId,event:'ScrollIntoView',targetSurfaceId:scrollSid}],by.structuredContent);
  assertCompleted(into);
  expect(state(into,hourId).y).toBeGreaterThan(50);
  const closed=await simulate([{nodeId:empty,event:'Escape'}],into.structuredContent);
  const stale=await simulate([{nodeId:hourId,event:'ScrollTo',pointX:0,pointY:0,targetSurfaceId:scrollSid}],closed.structuredContent);
  expect(stale.structuredContent.simulationStatus).not.toBe('Completed');
  const time12=await simulate([click(g.controls.timePicker12,'InputEditor')]);
  expect(time12.structuredContent.overlaySurfaces[1].dynamicParts.map(p=>p.label)).toContain('02 PM');

  // ColorPicker: custom field, HEX, alpha, swatches, Apply and Cancel.
  const color=await simulate([click(g.controls.colorPicker,'Trigger')]);
  expect(color.structuredContent.overlaySurfaces[1].dynamicRole).toBe('PresetSwatch');
  expect(color.structuredContent.overlaySurfaces[1].dynamicParts).toHaveLength(64);
  const colorSid=color.structuredContent.overlayInstances[0].id;
  const colorLayout=async session=>(await mcp.call('get_screen_layout',{includeRenderNodes:true,
    screenId:g.screenId,revision:g.revision,previewSessionId:session.sessionId,
    previewSessionVersion:session.sessionVersion,previewSurfaceId:colorSid,limit:12
  })).structuredContent;
  const colorGeometry=await colorLayout(color.structuredContent);
  const contentHost=colorGeometry.renderNodes.find(n=>n.name==='ColorContent').id;
  const colorState=r=>r.structuredContent.scrollStates.find(s=>s.nodeId===contentHost&&s.surfaceId===colorSid).state;
  expect(colorState(color).maximumY).toBeGreaterThan(0);
  const colorPng=async session=>{
    const rendered=await mcp.call('render_screen',{screenId:g.screenId,revision:g.revision,
      previewSessionId:session.sessionId,previewSessionVersion:session.sessionVersion});
    return rendered.content.find(p=>p.type==='image')?.data;
  };
  const colorInitialPng=await colorPng(color.structuredContent);
  const colorScrolled=await simulate([{nodeId:contentHost,event:'ScrollBy',pointX:0,pointY:70,targetSurfaceId:colorSid}],color.structuredContent);
  assertCompleted(colorScrolled);
  expect(colorState(colorScrolled).y).toBeGreaterThan(0);
  const colorScrolledPng=await colorPng(colorScrolled.structuredContent);
  expect(colorInitialPng).toBeTruthy();
  expect(colorScrolledPng).toBeTruthy();
  expect(colorScrolledPng).not.toBe(colorInitialPng);
  await fs.writeFile(testInfo.outputPath('wave7a1-color-initial.png'),Buffer.from(colorInitialPng,'base64'));
  await fs.writeFile(testInfo.outputPath('wave7a1-color-scrolled.png'),Buffer.from(colorScrolledPng,'base64'));
  const fieldChanged=await simulate([change(g.controls.colorPicker,'ColorField','#FF0000FF')],colorScrolled.structuredContent);
  const canceled=await simulate([click(g.controls.colorPicker,'Cancel')],fieldChanged.structuredContent);
  expect(canceled.structuredContent.demoValues[g.controls.colorPicker]).toBe('#2F57BFFF');
  const colorAgain=await simulate([click(g.controls.colorPicker,'Trigger')],canceled.structuredContent);
  const hexChanged=await simulate([change(g.controls.colorPicker,'HexEditor','#E5A00080')],colorAgain.structuredContent);
  const colorApplied=await simulate([click(g.controls.colorPicker,'Apply')],hexChanged.structuredContent);
  expect(colorApplied.structuredContent.demoValues[g.controls.colorPicker]).toBe('#E5A00080');
  const noAlpha=await simulate([click(g.controls.colorPickerNoAlpha,'Trigger')]);
  const alphaPart=noAlpha.structuredContent.functionalParts.find(p=>p.nodeId===g.controls.colorPickerNoAlpha&&p.role==='AlphaSlider');
  expect(alphaPart?.enabled).toBeFalsy();
  const hueChanged=await simulate([change(g.controls.colorPickerNoAlpha,'HueSlider','120')],noAlpha.structuredContent);
  const noAlphaApplied=await simulate([click(g.controls.colorPickerNoAlpha,'Apply')],hueChanged.structuredContent);
  expect(noAlphaApplied.structuredContent.demoValues[g.controls.colorPickerNoAlpha].slice(-2)).toBe('80');

  // Disabled/Invalid, transient states, Dark theme and session isolation.
  const disabled=await simulate([click(g.controls.disabled.select,'Trigger')]);
  expect(disabled.structuredContent.overlayInstances).toHaveLength(0);
  const states=await simulate([]);
  for(const family of ['select','comboBox','datePicker','timePicker','colorPicker']){
    const nodeId=g.controls.invalid[family];
    expect(states.structuredContent.functionalParts.some(p=>p.nodeId===nodeId&&p.invalid)).toBeTruthy();
  }
  const disabledRoles={select:'Trigger',comboBox:'InputEditor',datePicker:'InputEditor',timePicker:'InputEditor',colorPicker:'Trigger'};
  for(const family of Object.keys(disabledRoles)){
    const result=await simulate([click(g.controls.disabled[family],disabledRoles[family])]);
    expect(result.structuredContent.overlayInstances).toHaveLength(0);
  }
  const transientRoles={select:'Trigger',comboBox:'InputEditor',datePicker:'InputEditor',timePicker:'InputEditor',colorPicker:'Trigger'};
  for(const family of Object.keys(transientRoles)){
    const nodeId=g.controls[family];
    const hover=await simulate([{nodeId,event:'Hover',role:transientRoles[family]}]);
    expect(hover.structuredContent.functionalParts.some(p=>p.nodeId===nodeId&&p.role===transientRoles[family]&&p.state.includes('Hover'))).toBeTruthy();
    const focused=await simulate([{nodeId,event:'Focused',role:transientRoles[family]}],hover.structuredContent);
    expect(focused.structuredContent.functionalParts.some(p=>p.nodeId===nodeId&&p.role===transientRoles[family]&&p.state.includes('Focused'))).toBeTruthy();
  }

  const dark=await simulate([],undefined,{theme:'Dark',includeImage:true});
  expect(dark.structuredContent.theme).toBe('Dark');
  expect(dark.content.some(part=>part.type==='image')).toBeTruthy();

  const isolatedA=await simulate([click(g.controls.select)]);
  const isolatedB=await simulate([]);
  const isolatedSelected=await simulate([click(g.controls.select,'OptionItem','basic')],isolatedA.structuredContent);
  expect(isolatedSelected.structuredContent.demoValues[g.controls.select]).toBe('basic');
  const isolatedRead=await simulate([],isolatedB.structuredContent);
  expect(isolatedRead.structuredContent.demoValues[g.controls.select]).toBe('pro');
  expect(isolatedRead.structuredContent.overlayInstances).toHaveLength(0);

  const outsideOpen=await simulate([click(g.controls.select)]);
  const outsideClosed=await simulate([{nodeId:empty,event:'OutsideClick',targetSurfaceId:empty}],outsideOpen.structuredContent);
  expect(outsideClosed.structuredContent.overlayInstances).toHaveLength(0);
  const escapeOpen=await simulate([click(g.controls.datePicker,'InputEditor')]);
  const escapeClosed=await simulate([{nodeId:empty,event:'Escape'}],escapeOpen.structuredContent);
  expect(escapeClosed.structuredContent.overlayInstances).toHaveLength(0);

  const idempotentOpen=await simulate([click(g.controls.select)]);
  const idempotencyArgs={
    screenId:g.screenId,revision:g.revision,
    sessionId:idempotentOpen.structuredContent.sessionId,
    sessionVersion:idempotentOpen.structuredContent.sessionVersion,
    operationId:randomUUID(),events:[click(g.controls.select,'OptionItem','basic')]
  };
  const idempotentFirst=await mcp.call('simulate_preview',{...idempotencyArgs,responseMode:'Full'});
  const idempotentRetry=await mcp.call('simulate_preview',{...idempotencyArgs,responseMode:'Full'});
  expect(idempotentRetry.structuredContent.sessionVersion).toBe(idempotentFirst.structuredContent.sessionVersion);
  expect(idempotentRetry.structuredContent.demoValues[g.controls.select]).toBe('basic');
  const document=await mcp.call('get_document');
  expect(document.structuredContent.revision).toBe(g.revision);

  // Browser preview uses the same dynamic roles and behavior as MCP.
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const root=page.locator('#preview-viewport');
  const base=root.locator('.preview-screen[data-preview-instance=""]');
  const popup=root.locator('.preview-screen[data-preview-instance]:not([data-preview-instance=""])');
  const owner=id=>base.locator('[data-visual-node="'+id+'"]');
  // Every closed trigger must fit its own owner, even beside a custom template.
  for(const id of [g.controls.select,g.controls.customSelect]){
    const trigger=owner(id).locator('[data-control-role="Trigger"] > button');
    await expect(trigger).toBeVisible();
    await expect.poll(()=>trigger.evaluate(el=>{
      const a=el.getBoundingClientRect(),b=el.closest('[data-visual-node="'+el.closest('[data-control-owner]').dataset.controlOwner+'"]').getBoundingClientRect();
      return a.width>0&&a.left>=b.left-1&&a.right<=b.right+1&&a.top>=b.top-1&&a.bottom<=b.bottom+1;
    })).toBe(true);
  }
  const selectTrigger=owner(g.controls.select).locator('[data-control-role="Trigger"] > button');
  await expect(selectTrigger).toBeEnabled();
  const selectedLabel=owner(g.controls.select).locator('[data-control-role="Value"] > .visual-surface');
  const placeholderLabel=owner(g.controls.select).locator('[data-control-role="Placeholder"] > .visual-surface');
  await expect(selectedLabel).toHaveText('Professional');
  await expect(selectedLabel).toBeVisible();
  await expect(placeholderLabel).toBeHidden();
  await expect.poll(()=>selectedLabel.evaluate(el=>{
    const a=el.getBoundingClientRect();
    const b=el.closest('[data-control-role="Trigger"]').getBoundingClientRect();
    return a.width>0&&a.height>0&&a.left>=b.left-1&&a.right<=b.right+1&&a.top>=b.top-1&&a.bottom<=b.bottom+1;
  })).toBe(true);
  await expect.poll(()=>selectTrigger.evaluate(el=>!!el.closest('[inert]'))).toBe(false);
  await selectTrigger.click({timeout:10_000});
  const option=popup.locator('[data-control-owner="'+g.controls.select+'"][data-control-role="OptionItem"][data-control-part-key="basic"]');
  await expect(option).toBeVisible();
  const popupSurface=popup.locator('[data-control-owner="'+g.controls.select+'"][data-control-role="Popup"] > .visual-surface');
  await expect(popupSurface).toBeVisible();
  await expect(popupSurface).toHaveCSS('background-color','rgb(255, 255, 255)');
  await root.screenshot({path:testInfo.outputPath('wave7a1-select-browser.png')});
  const optionButton=option.locator('> button');
  await expect.poll(()=>optionButton.evaluate(el=>!!el.closest('[inert]'))).toBe(false);
  await optionButton.click({timeout:10_000});
  await expect(selectTrigger).toHaveAttribute('aria-label','Basic');
  await expect(selectedLabel).toHaveText('Basic');
  await expect(selectedLabel).toBeVisible();
  await expect(popup.locator('[data-control-owner="'+g.controls.select+'"][data-control-role="OptionItem"]')).toHaveCount(0);

  const comboInput=owner(g.controls.comboBox).locator('[data-control-role="InputEditor"] input');
  await comboInput.fill('ger');
  const germany=popup.locator('[data-control-owner="'+g.controls.comboBox+'"][data-control-role="OptionItem"][data-control-part-key="de"]');
  await expect(germany).toBeVisible();
  await germany.locator('> button').click({timeout:10_000});
  await expect(comboInput).toHaveValue('Germany');

  // Issue #105: clearing must work through the actual browser control in both modes.
  for(const id of [g.controls.comboBox,g.controls.comboBoxNoCustom]){
    const input=owner(id).locator('[data-control-role="InputEditor"] input');
    const clear=owner(id).locator('[data-control-role="ClearButton"] > button');
    const options=popup.locator('[data-control-owner="'+id+'"][data-control-role="OptionItem"]');
    await input.fill('ger');
    await popup.locator('[data-control-owner="'+id+'"][data-control-role="OptionItem"][data-control-part-key="de"] > button').click();
    await expect(input).toHaveValue('Germany');
    await expect(clear).toBeEnabled();
    await clear.click();
    await expect(input).toHaveValue('');
    await expect(input).toHaveAttribute('placeholder',id===g.controls.comboBox?'Search a country':'Choose a country');
    await expect(input).toHaveAttribute('aria-expanded','false');
    await expect(options).toHaveCount(0);
    await expect(clear).toBeDisabled();

    await input.fill('ger');
    await expect(options).toHaveCount(1);
    await expect(clear).toBeEnabled();
    await clear.click();
    await expect(input).toHaveValue('');
    await expect(input).toHaveAttribute('aria-expanded','false');
    await expect(options).toHaveCount(0);
    await expect(clear).toBeDisabled();
  }
  await expect(owner(g.controls.disabled.comboBox).locator('[data-control-role="ClearButton"] > button')).toBeDisabled();

  await owner(g.controls.datePicker).locator('[data-control-role="InputEditor"] input').click();
  await expect(popup.locator('[data-control-owner="'+g.controls.datePicker+'"][data-control-role="CalendarDay"]')).toHaveCount(42);
  await root.screenshot({path:testInfo.outputPath('disclosure-controls-gallery-browser.png')});
  const dateInput=owner(g.controls.datePicker).locator('[data-control-role="InputEditor"] input');
  await page.keyboard.press('Escape');
  await expect(popup.locator('[data-control-owner="'+g.controls.datePicker+'"][data-control-role="CalendarDay"]')).toHaveCount(0);
  await expect(dateInput).toBeFocused();
  const authoredDate=await dateInput.inputValue();
  const days=popup.locator('[data-control-owner="'+g.controls.datePicker+'"][data-control-role="CalendarDay"]');
  for(const role of ['PreviousMonth','NextMonth']){
    await dateInput.click();await expect(days).toHaveCount(42);
    const nav=popup.locator('[data-control-owner="'+g.controls.datePicker+'"][data-control-role="'+role+'"] > button');
    await nav.click();await nav.focus();await expect(nav).toBeFocused();await page.keyboard.press('Escape');
    await expect(days).toHaveCount(0);await expect(dateInput).toHaveValue(authoredDate);await expect(dateInput).toBeFocused();
  }

  await owner(g.controls.timePicker).locator('[data-control-role="InputEditor"] input').click();
  await expect(popup.locator('[data-control-owner="'+g.controls.timePicker+'"][data-control-role="HourOption"]')).toHaveCount(24);
  await expect(popup.locator('[data-control-owner="'+g.controls.timePicker+'"][data-control-role="MinuteOption"]')).toHaveCount(4);
  const browserHour=popup.locator('[data-control-owner="'+g.controls.timePicker+'"][data-control-role="HourOption"][data-control-part-key="18"] > button');
  await expect(browserHour).toBeInViewport();
  await root.screenshot({path:testInfo.outputPath('wave7a1-time-browser.png')});
  await popup.locator('[data-control-owner="'+g.controls.timePicker+'"][data-control-role="HourOption"][data-control-part-key="16"] > button').click({timeout:10_000});
  await popup.locator('[data-control-owner="'+g.controls.timePicker+'"][data-control-role="MinuteOption"][data-control-part-key="45"] > button').click({timeout:10_000});
  await expect(owner(g.controls.timePicker).locator('[data-control-role="InputEditor"] input')).toHaveValue('16:45');

  await owner(g.controls.colorPicker).locator('[data-control-role="Trigger"] button').click();
  await expect(popup.locator('[data-control-owner="'+g.controls.colorPicker+'"][data-control-role="ColorField"]')).toBeVisible();
  await expect(popup.locator('[data-control-owner="'+g.controls.colorPicker+'"][data-control-role="PresetSwatch"]')).toHaveCount(64);
  const browserApply=popup.locator('[data-control-owner="'+g.controls.colorPicker+'"][data-control-role="Apply"] button');
  const browserCancel=popup.locator('[data-control-owner="'+g.controls.colorPicker+'"][data-control-role="Cancel"] button');
  await expect(browserApply).toBeInViewport();
  await expect(browserCancel).toBeInViewport();
  await root.screenshot({path:testInfo.outputPath('wave7a1-color-browser.png')});
  await expect(root.locator('input[type="color"]')).toHaveCount(0);
  await popup.locator('[data-control-owner="'+g.controls.colorPicker+'"][data-control-role="HexEditor"] input').fill('#E5A00080');
  await popup.locator('[data-control-owner="'+g.controls.colorPicker+'"][data-control-role="Apply"] button').click();
  await expect(owner(g.controls.colorPicker).locator('[data-control-role="Trigger"] > button')).toHaveText('#E5A00080');

  const disabledTrigger=owner(g.controls.disabled.select).locator('[data-control-role="Trigger"] button');
  await expect(disabledTrigger).toBeDisabled();
  const invalidTrigger=owner(g.controls.invalid.select).locator('[data-control-role="Trigger"] button');
  await expect(invalidTrigger).toHaveAttribute('aria-invalid','true');
});

test('DatePicker Today selects the current date and honors the date range', async ({ page, request }, testInfo) => {
  test.setTimeout(60_000);
  const documentId = randomUUID(), pageId = randomUUID(), screenId = randomUUID();
  const base = '/api/v1/documents/' + documentId, headers = { Authorization: 'Bearer ' + bearer };
  const n = value => ({ type: 'number', value }), s = value => ({ type: 'string', value });
  async function post(url, data) {
    const response = await request.post(url, { headers, data });
    expect(response.ok(), await response.text()).toBe(true);
    return response.json();
  }
  const command = (name, data) => post(base + '/commands/' + name, { commandId: randomUUID(), ...data });
  await post('/api/v1/documents', { documentId, name: 'DatePicker Today' });
  await command('add-page', { pageId });
  await command('add-screen', { pageId, screenId, dimensions: { width: 850, height: 630 } });
  const past = '2000-01-15', today = new Date().toISOString().slice(0, 10);
  const allowed = randomUUID(), limited = randomUUID(), changed = randomUUID();
  for (const [nodeId, x, maximum] of [[allowed, 40, ''], [limited, 420, '2000-12-31']]) {
    await command('add-node', { nodeId, parentId: screenId, kind: 'DatePicker',
      properties: { x: n(x), y: n(35), width: n(245), height: n(40), value: s(past), maximumDate: s(maximum) } });
  }
  await command('add-node', { nodeId: changed, parentId: screenId, kind: 'TextInput',
    properties: { x: n(40), y: n(455), width: n(245), height: n(40), value: s('Not changed') } });
  const design = await command('create-scenario', { scenario: { id: randomUUID(), screenId, nodeId: allowed,
    event: 1, actions: [{ type: 'setDemoValue', nodeId: changed, value: 'Changed' }] } });

  await page.setViewportSize({ width: 1500, height: 1000 });
  await page.goto('/documents/' + documentId);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  await page.getByRole('button', { name: 'Preview', exact: true }).click();

  const root = page.locator('#preview-viewport');
  const input = id => root.locator('[data-visual-node="' + id + '"][data-control]').locator('input');
  const date = id => root.locator('[data-control-owner="' + id + '"][data-control-role="InputEditor"] input');
  const todayButton = id => root.locator('[data-control-owner="' + id + '"][data-control-role="TodayAction"] > button');
  const field = date(allowed);
  await expect(field).toHaveValue(past);
  await field.click();
  await expect(todayButton(allowed)).toBeEnabled();
  await todayButton(allowed).click();
  await expect(field).toHaveValue(today);
  await expect(todayButton(allowed)).toHaveCount(0);
  await expect(field).toBeFocused();
  await expect(input(changed)).toHaveValue('Changed');

  // Reselecting the same value still closes the popup.
  await field.click();
  await todayButton(allowed).click();
  await expect(todayButton(allowed)).toHaveCount(0);
  await expect(field).toHaveValue(today);

  await date(limited).click();
  await expect(todayButton(limited)).toBeVisible();
  await expect(todayButton(limited)).toBeDisabled();
  await expect(date(limited)).toHaveValue(past);
  const saved = await request.get(base + '/nodes/' + allowed + '?fields=properties', { headers });
  expect(saved.ok(), await saved.text()).toBe(true);
  const persisted = await saved.json();
  expect(persisted.revision).toBe(design.revision);
  expect(persisted.items[0].properties.value).toEqual(s(past));
  await root.screenshot({ path: testInfo.outputPath('today-selection.png') });
});
