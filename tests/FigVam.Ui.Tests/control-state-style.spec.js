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

