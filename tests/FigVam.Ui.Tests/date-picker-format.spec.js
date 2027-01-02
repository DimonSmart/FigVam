const { test, expect, bearer } = require('./fixtures');
const { openMcp } = require('./synchronization-mcp');
const { randomUUID: id } = require('node:crypto');

test('DatePicker formats the display while keeping ISO values and an editable calendar trigger', async ({ server, page, request }) => {
  test.setTimeout(90_000);
  const documentId = id(), pageId = id(), screenId = id(), modern = id(), legacy = id(), componentId = id();
  const base = '/api/v1/documents/' + documentId, headers = { Authorization: 'Bearer ' + bearer };
  const n = value => ({ type: 'number', value }), s = value => ({ type: 'string', value });
  let revision = 0;
  async function post(url, data) {
    const response = await request.post(url, { headers, data });
    expect(response.ok(), await response.text()).toBe(true);
    return response.json();
  }
  async function command(name, data) {
    const result = await post(base + '/commands/' + name, { commandId: id(), ...data });
    revision = result.revision;
  }
  await post('/api/v1/documents', { documentId, name: 'Date format and calendar trigger' });
  await command('add-page', { pageId });
  await command('add-screen', { pageId, screenId, dimensions: { width: 850, height: 630 } });
  for (const [nodeId, x] of [[modern, 40], [legacy, 420]]) {
    await command('add-node', { nodeId, parentId: screenId, kind: 'DatePicker',
      properties: { x: n(x), y: n(35), width: n(280), height: n(40), value: s('2024-02-28'),
        minimumDate: s('2024-02-01'), maximumDate: s('2024-03-31') } });
  }

  await page.setViewportSize({ width: 1500, height: 1000 });
  await page.goto('/documents/' + documentId);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens .screen-select[data-screen-id="' + screenId + '"]').click();
  const mcp = await openMcp(page, server, 90_000);
  const schema = (await mcp.call('get_node_schema', { kind: 'DatePicker', detail: 'full', properties: ['dateFormat'] })).structuredContent;
  expect(schema.properties.dateFormat.enumValues).toContain('dd MMM yyyy');
  expect(schema.controlTemplate.parts.find(p => p.name === 'Trigger').minimumCount).toBe(0);
  const setup = (await mcp.call('execute_batch', { expectedRevision: revision, operations: [
    { id: 'format', command: 'set_node_properties', arguments: { nodeId: modern, properties: { dateFormat: 'dd MMM yyyy' } } },
    { id: 'template', command: 'create_default_control_template', arguments: { nodeId: modern, componentId } }
  ] })).structuredContent;
  expect(setup.status).toBe('ACCEPTED');
  revision = setup.revision;
  const component = (await mcp.call('get_component', { componentId, revision })).structuredContent.component;
  const triggerId = Object.entries(component.controlTemplate.roles).find(([, role]) => role === 'Trigger')[0];
  const styled = (await mcp.call('execute_batch', { expectedRevision: revision, operations: [
    { id: 'style', command: 'set_node_properties', arguments: { nodeId: triggerId, properties: { width: 36, backgroundColor: '#DDEEFF' } } }
  ] })).structuredContent;
  expect(styled.status).toBe('ACCEPTED');
  revision = styled.revision;

  const dateInput = (root, owner) => root.locator('[data-control-owner="' + owner + '"][data-control-role="InputEditor"] input');
  const calendar = (root, owner) => root.locator('[data-control-owner="' + owner + '"][data-control-role="Trigger"] > button');
  const design = page.locator('#screen-boundary');
  await expect(dateInput(design, modern)).toHaveValue('28 Feb 2024');
  await expect(dateInput(design, legacy)).toHaveValue('2024-02-28');
  await expect(calendar(design, modern)).toHaveCSS('background-color', 'rgb(221, 238, 255)');
  await expect(calendar(design, legacy)).toHaveCount(0);

  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = page.locator('#preview-viewport');
  const field = dateInput(preview, modern), trigger = calendar(preview, modern);
  const day = value => preview.locator('[data-control-owner="' + modern + '"][data-control-role="CalendarDay"][data-control-part-key="' + value + '"] > button');
  await expect(trigger).toHaveAttribute('aria-label', 'Open calendar');
  await expect(trigger).toHaveAttribute('aria-haspopup', 'dialog');
  await expect(trigger).toHaveText('');
  await expect(field).toHaveValue('28 Feb 2024');
  await trigger.press('Space');
  await expect(trigger).toHaveAttribute('aria-expanded', 'true');
  await trigger.press('Enter');
  await expect(trigger).toHaveAttribute('aria-expanded', 'false');
  await expect(field).toHaveValue('28 Feb 2024');
  await trigger.click();
  await expect(trigger).toHaveAttribute('aria-expanded', 'true');
  await expect(day('2024-02-29')).toBeVisible();
  await day('2024-02-29').click();
  await expect(field).toHaveValue('29 Feb 2024');
  await expect(trigger).toHaveAttribute('aria-expanded', 'false');
  await field.fill('02 Mar 2024');
  await field.press('Enter');
  await expect(field).toHaveValue('02 Mar 2024');
  await trigger.click();
  await expect(day('2024-03-02')).toHaveAttribute('aria-selected', 'true');
  await trigger.click();
  await expect(day('2024-03-02')).toHaveCount(0);
  await expect(dateInput(preview, legacy)).toHaveValue('2024-02-28');

  const result = (await mcp.call('simulate_preview', { responseMode: 'Full', screenId, revision, events: [
    { nodeId: modern, role: 'Trigger', event: 'Click' },
    { nodeId: modern, role: 'CalendarDay', event: 'Click', partKey: '2024-02-29' },
    { nodeId: modern, role: 'InputEditor', event: 'Change', value: '03 Mar 2024' },
    { nodeId: modern, role: 'InputEditor', event: 'Submit' }
  ] })).structuredContent;
  expect(result.simulationStatus).toBe('Completed');
  expect(result.demoValues[modern]).toBe('2024-03-03');
  const saved = await request.get(base + '/nodes/' + modern + '?fields=properties', { headers });
  expect(saved.ok()).toBeTruthy();
  const persisted = await saved.json();
  expect(persisted.revision).toBe(revision);
  expect(persisted.items[0].properties.value).toEqual(s('2024-02-28'));
});
