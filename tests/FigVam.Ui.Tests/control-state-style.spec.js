const { test, expect, bearer } = require('./fixtures');
const { openMcp } = require('./synchronization-mcp');
const { randomUUID: id } = require('node:crypto');
const fs = require('node:fs/promises');

const n = value => ({ type: 'number', value });
const s = value => ({ type: 'string', value });
const b = value => ({ type: 'boolean', value });
const rgba = ([red, green, blue]) => ({ type: 'color', red, green, blue, alpha: 255 });
const token = tokenId => ({ valueType: 'token', tokenId });
const number = value => ({ valueType: 'number', value });
const css = rgb => 'rgb(' + rgb.join(', ') + ')';

test('Authored state appearances win over native fallback in Browser and MCP Preview', async ({ server, page, request }, testInfo) => {
  test.setTimeout(180_000);
  const documentId = id(), pageId = id(), screenId = id(), destination = id();
  const nativeSelect = id(), customSelect = id(), nativeButton = id(), customButton = id();
  const selectDefinition = id(), buttonDefinition = id();
  const headers = { Authorization: 'Bearer ' + bearer };
  const base = '/api/v1/documents/' + documentId;
  let revision = 0;
  async function post(url, data) {
    const response = await request.post(url, { headers, data });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  }
  async function command(name, data) {
    const result = await post(base + '/commands/' + name, { commandId: id(), ...data });
    revision = result.revision;
  }
  async function readComponent(componentId) {
    const response = await request.get(base + '/components/' + componentId + '?revision=' + revision, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).component;
  }
  const geo = (x, y) => ({ x: n(x), y: n(y), width: n(220), height: n(48) });
  await post('/api/v1/documents', { documentId, name: 'Authored state styles' });
  await command('add-page', { pageId });
  for (const sid of [screenId, destination]) await command('add-screen', { pageId, screenId: sid, dimensions: { width: 660, height: 420 } });
  await command('edit-nodes', { expectedRevision: revision, operations: [
    { action: 'add', nodeId: nativeSelect, parentId: screenId, kind: 'Select', name: 'Native select', properties: { ...geo(28, 25), options: s('one=One\ntwo=Two'), value: s('one'), allowEmpty: b(false) } },
    { action: 'add', nodeId: customSelect, parentId: screenId, kind: 'Select', name: 'Custom select', properties: { ...geo(300, 25), options: s('one=One\ntwo=Two'), value: s('one'), allowEmpty: b(false) } },
    { action: 'add', nodeId: nativeButton, parentId: screenId, kind: 'Button', name: 'Native disabled', properties: { ...geo(28, 250), text: s('Native disabled'), enabled: b(false) } },
    { action: 'add', nodeId: customButton, parentId: screenId, kind: 'Button', name: 'Custom disabled', properties: { ...geo(300, 250), text: s('Custom disabled'), enabled: b(false) } }
  ] });
  await command('edit-nodes', { expectedRevision: revision, operations: [
    { action: 'create-default-control-template', nodeId: customSelect, nodeIds: [selectDefinition] },
    { action: 'create-default-control-template', nodeId: customButton, nodeIds: [buttonDefinition] }
  ] });
  for (const nodeId of [nativeButton, customButton])
    await command('create-scenario', { scenario: { id: id(), screenId, nodeId, event: 0, actions: [{ type: 'navigate', screenId: destination }] } });

  const baseFill = { Light: [240, 233, 220], Dark: [46, 40, 35] };
  const selectedFill = { Light: [225, 190, 130], Dark: [191, 170, 130] };
  const baseInk = { Light: [60, 32, 12], Dark: [235, 221, 193] };
  const selectedInk = { Light: [55, 20, 70], Dark: [35, 18, 60] };
  async function colorToken(name, palette) {
    const tokenId = id();
    await command('add-token', { tokenId, name, type: 0, values: Object.fromEntries(
      Object.entries(palette).map(([theme, rgb]) => [theme, { expression: 'literal', value: rgba(rgb) }])) });
    return token(tokenId);
  }
  const normalColor = await colorToken('Normal fill', baseFill);
  const normalInk = await colorToken('Normal ink', baseInk);
  const activeColor = await colorToken('Selected fill', selectedFill);
  const activeInk = await colorToken('Selected ink', selectedInk);
  const select = await readComponent(selectDefinition);
  const optionId = Object.entries(select.controlTemplate.roles).find(([, role]) => role === 'OptionItem')[0];
  const selected = select.variants.find(v => v.name === 'Selected');
  const custom = await readComponent(buttonDefinition);
  const disabled = custom.variants.find(v => v.name === 'Disabled');
  async function variantParameter(definitionId, variantId, nodeId, property, type, defaultValue, value) {
    const parameterId = id();
    await command('add-component-parameter', {
      definitionId, parameterId, nodeId, property, name: property, type, defaultValue,
      ...(type === 4 ? { tokenType: 0 } : {})
    });
    await command('set-component-variant-parameter-change', { definitionId, variantId, parameterId, value });
  }
  await variantParameter(selectDefinition, selected.id, optionId, 'backgroundColor', 4, normalColor, activeColor);
  await variantParameter(selectDefinition, selected.id, optionId, 'textColor', 4, normalInk, activeInk);
  await variantParameter(buttonDefinition, disabled.id, custom.rootNodeId, 'backgroundColor', 4, normalColor, activeColor);
  await variantParameter(buttonDefinition, disabled.id, custom.rootNodeId, 'textColor', 4, normalInk, activeInk);
  await variantParameter(buttonDefinition, disabled.id, custom.rootNodeId, 'opacity', 3, number(1), number(.8));

  await page.setViewportSize({ width: 1400, height: 900 });
  await page.goto('/documents/' + documentId);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  const mcp = await openMcp(page, server, 90_000);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const viewport = page.locator('#preview-viewport');
  const screen = viewport.locator('[data-preview-screen="' + screenId + '"]');
  const surface = owner => screen.locator('[data-visual-node="' + owner + '"] > .visual-surface');
  const trigger = owner => screen.locator('[data-control-owner="' + owner + '"][data-control-role="Trigger"] > button');
  const option = (owner, key) => viewport.locator('[data-control-owner="' + owner + '"][data-control-role="OptionItem"][data-control-part-key="' + key + '"] > button');

  for (const theme of ['Light', 'Dark']) {
    await page.locator('#preview-theme button[data-theme=' + theme + ']').click();
    await expect(surface(nativeButton)).toBeDisabled();
    await expect(surface(customButton)).toBeDisabled();
    await expect(surface(nativeButton)).toHaveCSS('opacity', '0.55');
    await expect.soft(surface(customButton)).toHaveCSS('opacity', '1', { timeout: 1_000 });
    await expect(surface(customButton).locator('..')).toHaveCSS('opacity', '0.8');
    await expect(surface(customButton)).toHaveCSS('background-color', css(selectedFill[theme]));
    await expect(surface(customButton)).toHaveCSS('color', css(selectedInk[theme]));
    const hit = await surface(customButton).boundingBox();
    await page.mouse.click(hit.x + hit.width / 2, hit.y + hit.height / 2);
    await expect(screen).toBeVisible();

    await trigger(nativeSelect).click();
    await expect(option(nativeSelect, 'one')).toHaveAttribute('aria-selected', 'true');
    await expect(option(nativeSelect, 'one')).toHaveCSS('color', 'rgb(255, 255, 255)');
    await option(nativeSelect, 'one').click();

    await trigger(customSelect).click();
    const chosen = option(customSelect, 'one'), other = option(customSelect, 'two');
    await expect(chosen).toHaveAttribute('aria-selected', 'true');
    await expect.soft(chosen).toHaveCSS('background-color', css(selectedFill[theme]), { timeout: 1_000 });
    await expect.soft(chosen).toHaveCSS('color', css(selectedInk[theme]), { timeout: 1_000 });
    await expect(other).toHaveCSS('background-color', css(baseFill[theme]));
    await expect(other).toHaveCSS('color', css(baseInk[theme]));
    await viewport.screenshot({ path: testInfo.outputPath('state-' + theme + '-browser.png') });
    await chosen.hover();
    await page.mouse.move(10, 10);
    await expect.soft(chosen).toHaveCSS('background-color', css(selectedFill[theme]), { timeout: 1_000 });
    await other.click();
    await expect(trigger(customSelect)).toHaveAttribute('aria-label', 'Two');
    await trigger(customSelect).click();
    await expect.soft(option(customSelect, 'two')).toHaveCSS('background-color', css(selectedFill[theme]), { timeout: 1_000 });
    await option(customSelect, 'one').click();

    const opened = await mcp.call('simulate_preview', { screenId, revision, theme,
      responseMode: 'Full', events: [{ nodeId: customSelect, event: 'Click', role: 'Trigger' }] });
    const trace = opened.structuredContent;
    expect(trace.simulationStatus).toBe('Completed');
    const popupId = trace.overlayInstances[0].id;
    const layout = (await mcp.call('get_screen_layout', { screenId, revision, includeRenderNodes: true,
      previewSessionId: trace.sessionId, previewSessionVersion: trace.sessionVersion, previewSurfaceId: popupId })).structuredContent;
    const selectedNode = layout.renderNodes.find(node => node.disclosurePart?.role === 'OptionItem' && node.disclosurePart?.selected);
    expect(selectedNode).toBeTruthy();
    expect.soft(selectedNode.properties.backgroundColor).toEqual({ type: 'token', tokenId: activeColor.tokenId });
    expect.soft(selectedNode.properties.textColor).toEqual({ type: 'token', tokenId: activeInk.tokenId });
    const rendered = await mcp.call('render_screen', { screenId, revision,
      previewSessionId: trace.sessionId, previewSessionVersion: trace.sessionVersion, theme });
    const image = rendered.content.find(part => part.type === 'image');
    expect(image?.data).toBeTruthy();
    await fs.writeFile(testInfo.outputPath('state-' + theme + '-mcp.png'), Buffer.from(image.data, 'base64'));
    // Sample the painted fill away from corners, border and glyphs in the
    // real headless PNG, not just its JSON projection or a CSS declaration.
    const popup = trace.overlaySurfaces.find(surface => surface.instanceId === popupId);
    const bounds = layout.boxes.find(box => box.objectId === selectedNode.id).bounds;
    const pixel = await page.evaluate(async ({ base64, x, y }) => {
      const bitmap = await createImageBitmap(new Blob([Uint8Array.from(atob(base64), c => c.charCodeAt(0))], { type: 'image/png' }));
      const canvas = new OffscreenCanvas(bitmap.width, bitmap.height);
      const context = canvas.getContext('2d');
      context.drawImage(bitmap, 0, 0);
      bitmap.close();
      return Array.from(context.getImageData(x, y, 1, 1).data);
    }, { base64: image.data, x: Math.floor(popup.bounds.x + bounds.x + 10), y: Math.floor(popup.bounds.y + bounds.y + 8) });
    expect(pixel).toEqual([...selectedFill[theme], 255]);
    const blocked = await mcp.call('simulate_preview', { screenId, revision, theme, events: [{ nodeId: customButton, event: 'Click' }] });
    expect(blocked.structuredContent.simulationStatus).not.toBe('Completed');
    expect(blocked.structuredContent.activeScreenId).toBe(screenId);
  }
});


test('Native disabled colors and directional focus strokes render consistently in Preview and capture', async ({ server, page, request }) => {
  test.setTimeout(180_000);
  const documentId = id(), pageId = id(), screenId = id();
  const nativeButton = id(), oldButton = id(), input = id(), select = id(), focusSelect = id(), focusButton = id();
  const focused = Object.fromEntries(['Top','Right','Bottom','Left'].map(side=>[side,id()]));
  const headers = { Authorization: 'Bearer ' + bearer }, base = '/api/v1/documents/' + documentId;
  let revision = 0;
  async function post(url, data) {
    const response = await request.post(url, { headers, data });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  }
  async function command(name, data) {
    revision = (await post(base + '/commands/' + name, { commandId: id(), ...data })).revision;
  }
  const geo = y => ({ x: n(20), y: n(y), width: n(220), height: n(40) });
  const appearance = { borderWidth: n(1), borderColor: rgba([120,120,120]), cornerRadius: n(0) };
  await post('/api/v1/documents', { documentId, name: 'Native control colors' });
  await command('add-page', { pageId });
  await command('add-screen', { pageId, screenId, dimensions: { width: 300, height: 520 } });
  const fill = id(), ink = id();
  for (const [tokenId, name, light, dark] of [
    [fill, 'Disabled fill', [230,230,230], [20,20,20]],
    [ink, 'Disabled ink', [160,160,160], [92,92,92]]
  ]) await command('add-token', { tokenId, name, type: 0, values: {
    Light: { expression: 'literal', value: rgba(light) }, Dark: { expression: 'literal', value: rgba(dark) }
  } });
  const disabled = { ...appearance, enabled: b(false),
    backgroundColor: { type:'token', tokenId:fill }, textColor:{ type:'token', tokenId:ink } };
  await command('edit-nodes', { expectedRevision: revision, operations: [
    { action:'add', nodeId:nativeButton, parentId:screenId, kind:'Button', properties:{ ...geo(10), ...disabled, text:s('Disabled') } },
    { action:'add', nodeId:oldButton, parentId:screenId, kind:'Button', properties:{ ...geo(60), ...disabled, text:s('Old') } },
    { action:'add', nodeId:input, parentId:screenId, kind:'TextInput', properties:{ ...geo(110), ...disabled, value:s('Disabled input') } },
    { action:'add', nodeId:select, parentId:screenId, kind:'Select', properties:{ ...geo(160), ...disabled, options:s('one=One'), value:s('one') } },
    { action:'add', nodeId:focusSelect, parentId:screenId, kind:'Select', properties:{ ...geo(410), ...appearance, options:s('one=One'),value:s('one') } },
    { action:'add', nodeId:focusButton, parentId:screenId, kind:'Button', properties:{ ...geo(460), ...appearance, text:s('Focus button') } },
    ...Object.entries(focused).map(([side,nodeId],i)=>({ action:'add', nodeId, parentId:screenId, kind:'TextInput', properties:{ ...geo(210+i*50), ...appearance,
      value:s(side), focusBorderColor:rgba([0,100,200]), focusBorderWidth:n(3) } }))
  ] });
  await page.setViewportSize({ width:1400, height:900 });
  await page.goto('/documents/' + documentId);
  await page.getByLabel('Bearer-токен', { exact:true }).fill(bearer);
  await page.getByRole('button', { name:'Продолжить', exact:true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  const mcp = await openMcp(page, server, 90_000);
  // New properties use the existing compact MCP mutation, not separate tools.
  const opacity = await mcp.call('create_token', {name:'Native disabled opacity', type:'Number', category:'Opacity', light:1, dark:1});
  const opacityId = opacity.structuredContent.tokenId;
  expect(opacityId).toBeTruthy();
  for (const nodeId of [nativeButton, input, select]) {
    const changed = await mcp.call('set_node_properties', { nodeId, properties:{ disabledOpacity:nodeId===input?{tokenId:opacityId}:1 } });
    expect(changed.isError).not.toBe(true);
    revision = changed.structuredContent.revision;
  }
  const focusStyles = {};
  for (const [side,nodeId] of Object.entries(focused)) {
    const styleId = focusStyles[side] = id();
    // A regular reusable BorderStyle: the same field names as normal borders.
    // Left inherits Top, proving ordinary style inheritance and combinations.
    const fields = { ['border'+side+'Width']:n(3), ['border'+side+'Color']:rgba([0,100,200]) };
    const style = await mcp.call('upsert_style', {expectedRevision:revision,style:{id:styleId,name:'Focus '+side,type:'BorderStyle',fields,...(side==='Left'?{basedOnStyleId:focusStyles.Top}:{})}});
    revision = style.structuredContent.revision;
    const changed = await mcp.call('set_node_properties', { nodeId, properties:{ focusBorderStyle:{styleId} } });
    expect(changed.isError).not.toBe(true);
    revision = changed.structuredContent.revision;
    if(side==='Bottom') {
      for (const owner of [focusSelect,focusButton]) {
        const reused = await mcp.call('set_node_properties',{nodeId:owner,properties:{focusBorderStyle:{styleId}}});
        revision = reused.structuredContent.revision;
      }
    }
  }
  await page.reload();
  await page.getByLabel('Bearer-токен', { exact:true }).fill(bearer);
  await page.getByRole('button', { name:'Продолжить', exact:true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const screen = page.locator('#preview-viewport [data-preview-screen="' + screenId + '"]');
  const surface = owner => screen.locator('[data-visual-node="' + owner + '"] > .visual-surface');
  const trigger = screen.locator('[data-control-owner="' + select + '"][data-control-role="Trigger"] > button');
  const focusedTrigger = screen.locator('[data-control-owner="' + focusSelect + '"][data-control-role="Trigger"] > button');
  for (const theme of ['Light','Dark']) {
    await page.locator('#preview-theme button[data-theme=' + theme + ']').click();
    const rgb = theme === 'Light' ? [230,230,230] : [20,20,20];
    for (const control of [surface(nativeButton),surface(input),trigger]) {
      await expect(control).toBeDisabled();
      await expect(control).toHaveCSS('opacity','1');
      await expect(control).toHaveCSS('background-color',css(rgb));
    }
    await expect(surface(oldButton)).toBeDisabled();
    await expect(surface(oldButton)).toHaveCSS('opacity','0.55');
    for (const [side,nodeId] of Object.entries(focused)) {
      await surface(nodeId).focus();
      await expect(surface(nodeId)).toHaveCSS('outline-style','none');
      for (const edge of Object.keys(focused)) {
        const accent=side===edge || side==='Left' && edge==='Top';
        await expect(surface(nodeId)).toHaveCSS('border-'+edge.toLowerCase()+'-color',accent?'rgb(0, 100, 200)':'rgb(120, 120, 120)');
        await expect(surface(nodeId)).toHaveCSS('border-'+edge.toLowerCase()+'-width',accent?'3px':'1px');
      }
    }
    await focusedTrigger.focus();
    await expect(focusedTrigger).toHaveCSS('border-bottom-width','3px');
    await expect(focusedTrigger).toHaveCSS('border-bottom-color','rgb(0, 100, 200)');
    await expect(focusedTrigger).toHaveCSS('border-top-width','1px');
    await surface(focusButton).focus();
    await expect(surface(focusButton)).toHaveCSS('border-bottom-width','3px');
    await expect(surface(focusButton)).toHaveCSS('border-bottom-color','rgb(0, 100, 200)');
    await expect(surface(focusButton)).toHaveCSS('border-top-width','1px');
    await expect(surface(focused.Top)).toHaveCSS('border-top-width','1px');
    await expect(surface(focused.Top)).toHaveCSS('border-top-color','rgb(120, 120, 120)');
    const result = await mcp.call('render_screen',{screenId,revision,theme,partStates:[...Object.values(focused).map(nodeId=>({nodeId,state:'Focused'})),{nodeId:focusSelect,role:'Trigger',state:'Focused'},{nodeId:focusButton,state:'Focused'}]});
    const image = result.content.find(part=>part.type==='image');
    expect(image?.data).toBeTruthy();
    const pixels = await page.evaluate(async ({base64})=>{
      const bitmap=await createImageBitmap(new Blob([Uint8Array.from(atob(base64),c=>c.charCodeAt(0))],{type:'image/png'}));
      const canvas=new OffscreenCanvas(bitmap.width,bitmap.height), context=canvas.getContext('2d');
      context.drawImage(bitmap,0,0);bitmap.close();
      const points=[[30,20],[30,120],[30,170], [30,211],[238,270],[30,348],[21,370],[30,361],[30,448],[30,498],
        [30,249],[20,270],[30,310],[239,370]];
      return points.map(([x,y])=>Array.from(context.getImageData(x,y,1,1).data));
    },{base64:image.data});
    expect(pixels).toEqual([...Array(3).fill([...rgb,255]),...Array(7).fill([0,100,200,255]),...Array(4).fill([120,120,120,255])]);
  }
  // The same ordinary reference-picker workflow clears a focus style without
  // removing the library entry or modifying the normal border.
  await page.reload();
  await page.getByLabel('Bearer-токен', { exact:true }).fill(bearer);
  await page.getByRole('button', { name:'Продолжить', exact:true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  await page.locator('[role=treeitem][data-id="' + focusButton + '"]').press('Enter');
  const inspector = page.locator('#visual-inspector');
  await inspector.getByText('Фокус',{exact:true}).click();
  const picker = inspector.locator('#visual-property-focusBorderStyle');
  await expect(picker).toHaveValue(focusStyles.Bottom);
  await expect(inspector.getByLabel('Цвет рамки при фокусе',{exact:true})).toBeHidden();
  await picker.selectOption({label:'Без стиля'});
  const readNode = async () => {
    const response=await request.get(base+'/nodes?screenId='+screenId+'&fields=properties',{headers});
    expect(response.ok(),await response.text()).toBeTruthy();
    return (await response.json()).items.find(node=>node.id===focusButton).properties;
  };
  await expect.poll(async()=> (await readNode()).focusBorderStyle).toBeUndefined();
  await expect(inspector.getByLabel('Цвет рамки при фокусе',{exact:true})).toBeVisible();
  expect((await readNode()).borderWidth).toEqual(n(1));
  await page.locator('#undo').click();
  await expect.poll(async()=> (await readNode()).focusBorderStyle).toEqual({type:'style',styleId:focusStyles.Bottom});
});

test('Optional native text colors work in Design and Preview without replacing normal ink', async ({ server, page, request }) => {
  test.setTimeout(60_000);
  const documentId = id(), pageId = id(), screenId = id();
  const headers = { Authorization: 'Bearer ' + bearer }, base = '/api/v1/documents/' + documentId;
  async function post(url, data) {
    const response = await request.post(url, { headers, data });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  }
  async function command(name, data) {
    return post(base + '/commands/' + name, { commandId: id(), ...data });
  }
  await post('/api/v1/documents', { documentId, name: 'Native state text' });
  await command('add-page', { pageId });
  await command('add-screen', { pageId, screenId, dimensions: { width: 660, height: 420 } });
  const ink = [30, 40, 50], hover = [65, 80, 95], pressed = [100, 120, 140], focused = [130, 150, 170];
  const hoverToken = id();
  await command('add-token', { tokenId: hoverToken, name: 'Hover ink', type: 0,
    values: { Light: { expression: 'literal', value: rgba(hover) }, Dark: { expression: 'literal', value: rgba([200, 210, 220]) } } });
  const colors = { textColor: rgba(ink), hoverTextColor: { type: 'token', tokenId: hoverToken },
    pressedTextColor: rgba(pressed), focusTextColor: rgba(focused) };
  const cases = ['Default', 'Hover', 'Pressed', 'Focused', 'Disabled'].map(state => ({ id: id(), state }));
  const plain = id(), disabled = id(), input = id();
  for (const [i, c] of cases.entries())
    await command('add-node', { nodeId: c.id, parentId: screenId, kind: 'Button', properties: {
      x: n(20), y: n(20 + i * 70), width: n(220), height: n(50), text: s(c.state),
      designState: { type: 'enum', value: c.state }, ...colors } });
  for (const [nodeId, properties] of [
    [plain, { y: n(20), textColor: rgba(ink), text: s('Legacy') }],
    [disabled, { y: n(90), text: s('Disabled'), enabled: b(false), ...colors }]
  ])
    await command('add-node', { nodeId, parentId: screenId, kind: 'Button', properties: { x: n(280), width: n(220), height: n(50), ...properties } });
  await command('add-node', { nodeId: input, parentId: screenId, kind: 'TextInput', properties: {
    x: n(280), y: n(160), width: n(220), height: n(50), value: s('Text'), ...colors } });

  await page.setViewportSize({ width: 1400, height: 900 });
  await page.goto('/documents/' + documentId);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  const mcp = await openMcp(page, server, 90_000);
  const schema = await mcp.call('get_node_schema', { kind: 'Button', detail: 'compact',
    properties: ['hoverTextColor', 'pressedTextColor', 'focusTextColor'] });
  const discovered = JSON.stringify(schema.structuredContent);
  for (const name of ['hoverTextColor', 'pressedTextColor', 'focusTextColor']) expect(discovered).toContain(name);
  const updated = await mcp.call('set_node_properties', { nodeId: cases[0].id, properties: {
    hoverTextColor: { tokenId: hoverToken }, pressedTextColor: '#64788C', focusTextColor: '#8296AA' } });
  expect(updated.structuredContent.revision).toBeGreaterThan(0);
  await page.reload();
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  const surface = (root, nodeId) => root.locator('[data-visual-node="' + nodeId + '"] > .visual-surface');
  const design = page.locator('#screen-boundary');
  for (const [i, c] of cases.entries())
    await expect(surface(design, c.id)).toHaveCSS('color', css([ink, hover, pressed, focused, ink][i]));

  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = page.locator('#preview-viewport');
  const target = surface(preview, cases[0].id);
  await expect(target).toHaveCSS('color', css(ink));
  await target.hover();
  await expect(target).toHaveCSS('color', css(hover));
  await page.mouse.down();
  await expect(target).toHaveCSS('color', css(pressed));
  await page.mouse.up();
  await page.mouse.move(1, 1);
  await target.focus();
  await expect(target).toHaveCSS('color', css(focused));
  await target.evaluate(el => el.blur());
  await expect(target).toHaveCSS('color', css(ink));
  await surface(preview, plain).hover();
  await expect(surface(preview, plain)).toHaveCSS('color', css(ink));
  await expect(surface(preview, disabled)).toBeDisabled();
  await expect(surface(preview, disabled)).toHaveCSS('color', css(ink));
  await surface(preview, input).focus();
  await page.mouse.move(1, 1);
  await expect(surface(preview, input)).toHaveCSS('color', css(focused));
  await page.locator('#preview-theme button[data-theme=Dark]').click();
  await target.hover();
  await expect(target).toHaveCSS('color', css([200, 210, 220]));
});
