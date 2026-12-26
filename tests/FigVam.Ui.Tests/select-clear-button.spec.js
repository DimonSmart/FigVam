const {test, expect, bearer} = require('./fixtures');
const {openMcp} = require('./synchronization-mcp');
const {randomUUID} = require('node:crypto');

test('Required Select uses the full trigger width without a clear button', async ({server, page, request}, testInfo) => {
  test.setTimeout(120_000);
  const documentId = randomUUID(), pageId = randomUUID(), screenId = randomUUID();
  const required = randomUUID(), optional = randomUUID();
  const headers = {Authorization: 'Bearer ' + bearer, 'Content-Type': 'application/json'};
  const base = '/api/v1/documents/' + documentId;
  const number = value => ({type: 'number', value});
  const text = value => ({type: 'string', value});
  const bool = value => ({type: 'boolean', value});
  let revision = 0;
  const post = async (path, data) => {
    const response = await request.post(path, {headers, data});
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  };
  const command = async (name, data) => {
    const result = await post(base + '/commands/' + name, {commandId: randomUUID(), ...data});
    revision = result.revision;
    return result;
  };
  await post('/api/v1/documents', {documentId, name: 'Required Select regression'});
  await command('add-page', {pageId, name: 'Page'});
  await command('add-screen', {pageId, screenId, name: 'Screen', dimensions: {width: 600, height: 280}});
  for (const [nodeId, x, allowEmpty] of [[required, 24, false], [optional, 300, true]])
    await command('add-node', {nodeId, parentId: screenId, kind: 'Select', name: allowEmpty ? 'Optional' : 'Required', properties: {
      x: number(x), y: number(24), width: number(220), height: number(36),
      options: text('a=Alpha\nb=Beta'), value: text('a'), placeholder: text('Choose'), allowEmpty: bool(allowEmpty)
    }});

  await page.goto('/documents/' + documentId);
  await page.getByLabel('Bearer-токен', {exact: true}).fill(bearer);
  await page.getByRole('button', {name: 'Продолжить', exact: true}).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  const mcp = await openMcp(page, server, 90_000);
  const layout = await mcp.call('get_screen_layout', {screenId, revision, includeRenderNodes: true});
  const projected = layout.structuredContent;
  expect(projected.diagnostics).toEqual([]);
  const triggerWidth = owner => {
    const trigger = projected.renderNodes.find(node => node.disclosurePart?.controlId === owner && node.disclosurePart.role === 'Trigger');
    return projected.boxes.find(box => box.objectId === trigger.id).bounds.width;
  };
  expect(triggerWidth(required)).toBe(220);
  expect(triggerWidth(optional)).toBe(188);

  await page.getByRole('button', {name: 'Preview', exact: true}).click();
  const baseScreen = page.locator('#preview-viewport .preview-screen[data-preview-instance=""]');
  const owner = id => baseScreen.locator('[data-visual-node="' + id + '"]');
  const trigger = id => owner(id).locator('[data-control-role="Trigger"] > button');
  const clear = id => owner(id).locator('[data-control-role="ClearButton"] > button');
  await expect(trigger(required)).toBeVisible();
  await expect(clear(required)).toBeHidden();
  await expect(clear(optional)).toBeEnabled();
  await expect.poll(() => trigger(required).evaluate(el => {
    const outer = el.closest('[data-visual-node="' + el.closest('[data-control-owner]').dataset.controlOwner + '"]');
    return Math.abs(el.getBoundingClientRect().width - outer.getBoundingClientRect().width);
  })).toBeLessThan(1);
  await trigger(required).click();
  await page.locator('#preview-viewport [data-control-owner="' + required + '"][data-control-role="OptionItem"][data-control-part-key="b"] > button').click();
  await expect(trigger(required)).toHaveAttribute('aria-label', 'Beta');
  await expect(clear(required)).toBeHidden();
  await clear(optional).click();
  await expect(trigger(optional)).toHaveAttribute('aria-label', 'Choose');
  await expect(clear(optional)).toBeDisabled();
  await baseScreen.screenshot({path: testInfo.outputPath('select-clear-button-browser.png')});
  const png = await mcp.call('render_screen', {screenId, revision});
  const image = png.content.find(part => part.type === 'image');
  expect(image?.data).toBeTruthy();
  await require('node:fs/promises').writeFile(testInfo.outputPath('select-clear-button-mcp.png'), Buffer.from(image.data, 'base64'));
});
