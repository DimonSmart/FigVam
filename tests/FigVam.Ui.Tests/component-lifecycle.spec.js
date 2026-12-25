const {pickAsset}=require('./image-library-helpers');
const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');

async function openMcp(request, baseURL, documentId) {
  const headers = { Authorization: `Bearer ${bearer}` };
  const root=`${baseURL}/api/v1/account/mcp-access`;
  expect((await request.put(root,{headers,data:{enabled:true}})).ok()).toBeTruthy();
  expect((await request.put(root+'/documents',{headers,data:{documentIds:[documentId]}})).ok()).toBeTruthy();
  const response = await request.post(root+'/tokens', { headers,data:{name:'UI test'} });
  expect(response.ok(), await response.text()).toBeTruthy();
  const grant = await response.json();
  const endpoint = new URL(grant.endpoint);
  expect(endpoint.origin).toBe(new URL(baseURL).origin);
  let id = 0, version, session;
  async function rpc(method, params, notification = false) {
    const requestId = notification ? undefined : ++id;
    const result = await fetch(endpoint, { method: 'POST', redirect: 'error', headers: {
      Authorization: `Bearer ${grant.token}`, Accept: 'application/json, text/event-stream', 'Content-Type': 'application/json',
      ...(version ? { 'MCP-Protocol-Version': version } : {}), ...(session ? { 'Mcp-Session-Id': session } : {})
    }, body: JSON.stringify({ jsonrpc: '2.0', ...(notification ? {} : { id: requestId }), method, params }) });
    session = result.headers.get('mcp-session-id') ?? session;
    const raw = await result.text();
    if (!result.ok) throw new Error(`MCP ${method}: HTTP ${result.status} ${raw}`);
    if (notification) return;
    const message = result.headers.get('content-type')?.startsWith('text/event-stream')
      ? raw.split(/\r?\n\r?\n/).flatMap(event => {
        const data = event.split(/\r?\n/).filter(line => line.startsWith('data:')).map(line => line.slice(5).trimStart());
        return data.length ? [JSON.parse(data.join('\n'))] : [];
      }).find(item => item.id === requestId)
      : JSON.parse(raw);
    if (message?.error || !message?.result || message.result.isError) {
      const details = message?.error ?? message?.result?.structuredContent ?? message?.result?.content?.map(item => item.text ?? item) ?? 'No error payload';
      throw new Error(`MCP ${method}: ${JSON.stringify(details)}`);
    }
    return message.result;
  }
  version = (await rpc('initialize', { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'FigVam component acceptance', version: '1' } })).protocolVersion;
  await rpc('notifications/initialized', {}, true);
  return async (name, args = {}) => (await rpc('tools/call', { name, arguments: args })).structuredContent;
}

test('empty virtual component slots are highlighted on the main canvas and inspector preview', async ({ page, baseURL }, testInfo) => {
  test.setTimeout(180_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  await page.goto(`/documents/${gallery.documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.getByRole('button', { name: '02 — Instance overrides and slots · 900 × 620', exact: true }).click();

  const canvas = page.locator('#screen-boundary');
  const inherited = canvas.locator(`[data-visual-node="${gallery.inherited}"]`);
  await expect(inherited).toBeVisible();
  await inherited.click();
  const inspector = page.locator('.component-instance-inspector');
  await expect(inspector).toBeVisible();
  const extras=inspector.locator('.component-instance-extra');
  await extras.locator('summary').first().click();
  await inspector.getByRole('button', { name: 'Показать область Content', exact: true }).click();

  const marker = inherited.locator(':scope > .component-slot-virtual-highlight');
  await expect(marker).toHaveCount(1);
  await expect(marker).toHaveAttribute('data-slot-name', 'Content');
  const bounds = await marker.evaluate(element => {
    const rect = element.getBoundingClientRect();
    return { width: rect.width, height: rect.height, border: getComputedStyle(element).borderTopStyle };
  });
  expect(bounds.width).toBeGreaterThan(0);
  expect(bounds.height).toBeGreaterThan(0);
  expect(bounds.border).toBe('dashed');
  const previewSlot = inspector.locator('.component-visual-large .component-visual-host [data-component-slot-highlight]');
  await expect(previewSlot).toHaveCount(1);
  const previewBounds = await previewSlot.evaluate(element => {
    const rect = element.getBoundingClientRect();
    return { width: rect.width, height: rect.height };
  });
  expect(previewBounds.width).toBeGreaterThan(0);
  expect(previewBounds.height).toBeGreaterThan(0);
  const screenshot = testInfo.outputPath('empty-component-slot-highlight.png');
  await page.screenshot({ path: screenshot });
  await testInfo.attach('empty virtual slot on canvas', { path: screenshot, contentType: 'image/png' });

  await inspector.getByRole('button', { name: 'Показать область Content', exact: true }).click();
  await expect(marker).toHaveCount(0);

  const first = canvas.locator(`[data-visual-node="${gallery.first}"]`);
  await first.click({ position: { x: 10, y: 10 } });
  await expect(inspector).toBeVisible();
  if(!await extras.evaluate(section=>section.open))await extras.locator('summary').first().click();
  await inspector.getByRole('button', { name: 'Показать область Content', exact: true }).click();
  const assignedChild = canvas.locator(`[data-visual-node="${gallery.child}"]`);
  await expect(assignedChild).toHaveAttribute('data-component-binding-highlight', '');
  await expect(assignedChild).toHaveAttribute('data-component-slot', 'Content');
  await expect(first.locator(':scope > .component-slot-virtual-highlight')).toHaveCount(1);
});

test('instance inspector edits all seven typed component parameter values', async ({ page, request, baseURL }, testInfo) => {
  test.setTimeout(180_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const headers = { Authorization: `Bearer ${bearer}` }, root = `/api/v1/documents/${gallery.documentId}`;
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  const current = async () => (await mcp('get_document')).revision;
  const resetInstance = async revision => {
    const response = await request.get(`${root}/components/instances/${gallery.first}?revision=${revision}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  };
  const styleIds = [randomUUID(), randomUUID()];
  let revision = await current();
  for (const [index, styleId] of styleIds.entries()) {
    const saved = await request.post(`${root}/commands/upsert-style`, { headers, data: {
      commandId: randomUUID(), expectedRevision: revision,
      style: { id: styleId, name: `Lifecycle Text ${index + 1}`, type: 0,
        fields: index ? { fontStyle: { type: 'enum', value: 'Italic' } } : {} }
    } });
    expect(saved.ok(), await saved.text()).toBeTruthy();
    revision = (await saved.json()).revision;
  }
  const assets = [];
  for (const color of ['#2563EB', '#B91C1C']) {
    const upload = await mcp('upload_asset', { svg: `<svg xmlns="http://www.w3.org/2000/svg" width="18" height="18"><circle cx="9" cy="9" r="8" fill="${color}"/></svg>` });
    assets.push(upload.assetId);
  }
  revision = await current();
  const componentRead = await request.get(`${root}/components/${gallery.source}?revision=${revision}`, { headers });
  expect(componentRead.ok(), await componentRead.text()).toBeTruthy();
  const definition = (await componentRead.json()).component;
  const childrenRead = await request.get(`${root}/children/${definition.rootNodeId}?revision=${revision}&limit=100`, { headers });
  expect(childrenRead.ok(), await childrenRead.text()).toBeTruthy();
  const titleNode = (await childrenRead.json()).items.find(node => node.name === 'Title');
  expect(titleNode).toBeTruthy();
  const tokenIds = [randomUUID(), randomUUID()];
  const tokenBatch = await mcp('execute_batch', { expectedRevision: revision, operations: tokenIds.map((tokenId, i) => ({
    id: `token${i}`, command: 'create_token', arguments: { tokenId, name: `Lifecycle color ${i + 1}`, type: 'Color', light: i ? '#B91C1C' : '#2563EB', dark: i ? '#FCA5A5' : '#93C5FD' }
  })) });
  expect(tokenBatch.revision).toBe(revision + 1);
  revision = tokenBatch.revision;
  const parameterIds = Object.fromEntries(['enabled', 'size', 'weight', 'image', 'color', 'style'].map(name => [name, randomUUID()]));
  const imageNodeId = randomUUID();
  const operations = [
    { id: 'image-node', command: 'create_node', arguments: { parentId: definition.rootNodeId, nodeId: imageNodeId, kind: 'Image', name: 'Parameter image', properties: { x: 0, y: 0, width: 18, height: 18, asset: { assetId: assets[0] } } } },
    { id: 'enabled', command: 'add_component_parameter', arguments: { definitionId: gallery.source, parameterId: parameterIds.enabled, name: 'Enabled title', type: 'Bool', defaultValue: { valueType: 'bool', value: true }, nodeId: titleNode.id, property: 'wrap' } },
    { id: 'size', command: 'add_component_parameter', arguments: { definitionId: gallery.source, parameterId: parameterIds.size, name: 'Title size', type: 'Number', defaultValue: { valueType: 'number', value: 15 }, nodeId: titleNode.id, property: 'fontSize' } },
    { id: 'weight', command: 'add_component_parameter', arguments: { definitionId: gallery.source, parameterId: parameterIds.weight, name: 'Title weight', type: 'Enum', enumValues: ['Normal', 'Bold'], defaultValue: { valueType: 'enum', value: 'Normal' }, nodeId: titleNode.id, property: 'fontWeight' } },
    { id: 'image', command: 'add_component_parameter', arguments: { definitionId: gallery.source, parameterId: parameterIds.image, name: 'Cover image', type: 'Asset', defaultValue: { valueType: 'asset', assetId: assets[0] }, nodeId: imageNodeId, property: 'asset' } },
    { id: 'color', command: 'add_component_parameter', arguments: { definitionId: gallery.source, parameterId: parameterIds.color, name: 'Title color', type: 'TokenReference', tokenType: 'Color', defaultValue: { valueType: 'token', tokenId: tokenIds[0] }, nodeId: titleNode.id, property: 'textColor' } },
    { id: 'style', command: 'add_component_parameter', arguments: { definitionId: gallery.source, parameterId: parameterIds.style, name: 'Title style', type: 'StyleReference', styleType: 'TextStyle', defaultValue: { valueType: 'style', styleId: styleIds[0] }, nodeId: titleNode.id, property: 'textStyle' } }
  ];
  const parameterBatch = await mcp('execute_batch', { expectedRevision: revision, operations });
  expect(parameterBatch.revision).toBe(revision + 1);
  const childVariantId = randomUUID();
  const variantBatch = await mcp('execute_batch', { expectedRevision: parameterBatch.revision, operations: [
    { id: 'child-variant', command: 'add_component_variant', arguments: {
      definitionId: gallery.source, variantId: childVariantId, name: 'Lifecycle child', kind: 'Custom',
      baseVariantId: gallery.variantId, parameterChanges: {}
    } }
  ] });
  expect(variantBatch.revision).toBe(parameterBatch.revision + 1);

  await page.goto(`/documents/${gallery.documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.getByRole('button', { name: '02 — Instance overrides and slots · 900 × 620', exact: true }).click();
  await page.locator('#screen-boundary').locator(`[data-visual-node="${gallery.first}"]`).click({ position: { x: 10, y: 10 } });
  const inspector = page.locator('.component-instance-inspector');
  await expect(inspector).toBeVisible();
  const values = [
    { name: 'Title', kind: 'text', value: 'Lifecycle edited title' },
    { name: 'Enabled title', kind: 'check' , value: false },
    { name: 'Title size', kind: 'number', value: '19' },
    { name: 'Title weight', kind: 'select', value: 'Bold' },
    { name: 'Cover image', kind: 'select', value: assets[1] },
    { name: 'Title color', kind: 'select', value: tokenIds[1] },
    { name: 'Title style', kind: 'select', value: styleIds[1] }
  ];
  const parameterIdByName = { Title: gallery.parameterId, 'Enabled title': parameterIds.enabled, 'Title size': parameterIds.size,
    'Title weight': parameterIds.weight, 'Cover image': parameterIds.image, 'Title color': parameterIds.color, 'Title style': parameterIds.style };
  for (const item of values) {
    const before = await current();
    const row = inspector.locator('.node-property').filter({ hasText: item.name }).first();
    if (item.kind === 'text' || item.kind === 'number') await row.locator('input').fill(String(item.value));
    else if (item.kind === 'check') await row.locator('input[type="checkbox"]').setChecked(item.value);
    else if(item.name==='Cover image') await pickAsset(page,row.locator('.image-picker > button').first(),item.value);
    else await row.locator('select').selectOption(item.value);
    await row.getByRole('button', { name: 'Применить', exact: true }).click();
    await expect.poll(current).toBeGreaterThan(before);
    const latest = await current();
    const inspectionResponse = await request.get(`${root}/components/instances/${gallery.first}?revision=${latest}`, { headers });
    expect(inspectionResponse.ok(), await inspectionResponse.text()).toBeTruthy();
    const effective = (await inspectionResponse.json()).effectiveParameters[parameterIdByName[item.name]].value;
    if (item.kind === 'text') expect(effective).toEqual({ valueType: 'text', value: item.value });
    if (item.kind === 'check') expect(effective).toEqual({ valueType: 'bool', value: item.value });
    if (item.kind === 'number') expect(effective).toEqual({ valueType: 'number', value: Number(item.value) });
    if (item.kind === 'select') {
      const expectedType = item.name === 'Title weight' ? 'enum' : item.name === 'Cover image' ? 'asset' : item.name === 'Title color' ? 'token' : 'style';
      const member = expectedType === 'asset' ? 'assetId' : expectedType === 'token' ? 'tokenId' : expectedType === 'style' ? 'styleId' : 'value';
      expect(effective).toEqual({ valueType: expectedType, [member]: item.value });
    }
  }
  const beforeVariant = await current();
  await inspector.getByRole('combobox',{name:'Вариант экземпляра',exact:true}).selectOption(childVariantId);
  await expect.poll(current).toBeGreaterThan(beforeVariant);
  let latest = await current();
  const titleRow = inspector.locator('.node-property').filter({ hasText: /^Title/ }).first();
  const beforeSingleReset = latest;
  await titleRow.getByRole('button', { name: 'Наследовать', exact: true }).click();
  await expect.poll(current).toBeGreaterThan(beforeSingleReset);
  latest = await current();
  const inheritedByChild = await resetInstance(latest);
  expect(inheritedByChild.instance.variantId).toBe(childVariantId);
  expect(inheritedByChild.instance.parameterOverrides).not.toHaveProperty(gallery.parameterId);
  expect(inheritedByChild.effectiveParameters[gallery.parameterId].value).toEqual({ valueType: 'text', value: 'Featured product' });

  const parentRevision = latest;
  const parentChanged = await mcp('execute_batch', { expectedRevision: parentRevision, operations: [
    { id: 'edit-parent-variant', command: 'edit_component_contract', arguments: {
      action: 'set-value', definitionId: gallery.source, targetId: gallery.parameterId,
      variantId: gallery.variantId, value: { valueType: 'text', value: 'Parent revised' }
    } }
  ] });
  expect(parentChanged.revision).toBe(parentRevision + 1);
  latest = parentChanged.revision;
  const inheritedAfterEdit = await resetInstance(latest);
  expect(inheritedAfterEdit.effectiveParameters[gallery.parameterId].value).toEqual({ valueType: 'text', value: 'Parent revised' });
  const neighboring = await request.get(`${root}/components/instances/${gallery.inherited}?revision=${latest}`, { headers });
  expect(neighboring.ok(), await neighboring.text()).toBeTruthy();
  const neighborInspection = await neighboring.json();
  expect(neighborInspection.instance.variantId).toBeNull();
  expect(neighborInspection.effectiveParameters[gallery.parameterId].value).toEqual({ valueType: 'text', value: 'Product card' });

  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expect(page.locator('#preview-viewport')).toContainText('Parent revised');
  await testInfo.attach('seven typed instance parameters', { body: await page.screenshot(), contentType: 'image/png' });
  const resetBaseRevision = await current();
  const beforeReset = await resetInstance(resetBaseRevision);
  expect(Object.keys(beforeReset.instance.parameterOverrides)).toHaveLength(6);
  const resetAll = await mcp('execute_batch', { expectedRevision: resetBaseRevision, operations: [
    { id: 'reset-all-instance-values', command: 'edit_component_contract', arguments: {
      action: 'reset-instance-overrides', definitionId: gallery.source, nodeId: gallery.first
    } }
  ] });
  expect(resetAll.revision).toBe(resetBaseRevision + 1);
  let resetRevision = resetAll.revision;
  expect(Object.keys((await resetInstance(resetRevision)).instance.parameterOverrides)).toHaveLength(0);
  const undoResetAll = await request.post(`${root}/commands/undo`, { headers, data: { commandId: randomUUID() } });
  expect(undoResetAll.ok(), await undoResetAll.text()).toBeTruthy();
  resetRevision = (await undoResetAll.json()).revision;
  expect((await resetInstance(resetRevision)).instance.parameterOverrides).toEqual(beforeReset.instance.parameterOverrides);
  const redoResetAll = await request.post(`${root}/commands/redo`, { headers, data: { commandId: randomUUID() } });
  expect(redoResetAll.ok(), await redoResetAll.text()).toBeTruthy();
  resetRevision = (await redoResetAll.json()).revision;
  expect(Object.keys((await resetInstance(resetRevision)).instance.parameterOverrides)).toHaveLength(0);
});

test('all nine authored usage kinds navigate to their anchors and restore the prior screen', async ({ page, request, baseURL }) => {
  test.setTimeout(300_000);
  page.setDefaultTimeout(10_000);
  const expectUi = expect.configure({ timeout: 15_000 });
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  const headers = { Authorization: `Bearer ${bearer}` }, root = `/api/v1/documents/${gallery.documentId}`;
  async function references(componentId) {
    const response = await request.get(`${root}/components/${componentId}/references?revision=${gallery.revision}&mode=direct&limit=100`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).items;
  }
  async function componentName(componentId) {
    const response = await request.get(`${root}/components/${componentId}?revision=${gallery.revision}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).component.name;
  }
  const kinds = [
    { componentId: gallery.source, kind: 'Instance', pick: items => items.find(item => item.screenId === gallery.screens.ordinary) },
    { componentId: gallery.source, kind: 'NestedInstance' },
    { componentId: gallery.source, kind: 'CollectionItem' },
    { componentId: gallery.source, kind: 'CollectionEmptyView' },
    { componentId: gallery.source, kind: 'CollectionGroupHeader' },
    { componentId: gallery.controls.tabComponent, kind: 'TabHeaderTemplate' },
    { componentId: gallery.controls.tabComponent, kind: 'TabItemTemplate' },
    { componentId: gallery.controls.buttonComponent, kind: 'ControlFullTemplate' },
    { componentId: gallery.controls.partComponent, kind: 'ControlPartTemplate' }
  ];
  const byComponent = new Map();
  for (const item of kinds) {
    if (!byComponent.has(item.componentId)) byComponent.set(item.componentId, await references(item.componentId));
    const matches = byComponent.get(item.componentId).filter(usage => usage.kind === item.kind);
    item.usage = item.pick ? item.pick(matches) : matches[0];
    expect(item.usage, `Missing ${item.kind} authored reference`).toBeTruthy();
    expect(item.usage.pageId).toBeTruthy();
    expect(item.usage.screenId).toBeTruthy();
    if (item.kind === 'ControlPartTemplate') expect(item.usage.targetName).toBe('Increment');
  }
  await page.goto(`/documents/${gallery.documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  const originalScreen = page.locator(`#screens button.screen-select[data-screen-id="${gallery.screens.library}"]`);
  await expectUi(originalScreen).toHaveAttribute('aria-pressed', 'true');
  const beforeZoom = await page.locator('#screen-boundary').evaluate(element => element.style.transform);
  await page.locator('#zoom-in').click();
  const viewport = page.locator('#viewport');
  await viewport.focus();
  await viewport.press('ArrowRight');
  await viewport.press('ArrowDown');
  const priorViewport = await page.locator('#screen-boundary').evaluate(element => ({ transform: element.style.transform, zoom: document.querySelector('#zoom-level').textContent }));
  expect(priorViewport.transform).not.toBe(beforeZoom);
  const priorLayer = page.locator('#layers [role="treeitem"]').filter({ hasText: 'Instructions' }).first();
  await priorLayer.click();
  await expectUi(priorLayer).toHaveAttribute('aria-selected', 'true');
  const priorLayerId = await priorLayer.getAttribute('data-id');
  expect(priorLayerId).toBeTruthy();
  await show(page, 'components');
  let selected = '';
  const details = page.locator('#component-detail');
  for (const item of kinds) {
    if (selected !== item.componentId) {
      const name = await componentName(item.componentId);
      await page.locator('#components-list').getByRole('button', { name, exact: true }).click({ timeout: 10_000 });
      selected = item.componentId;
    }
    await details.getByRole('button', { name: 'Найти использования', exact: true }).click({ timeout: 10_000 });
    await page.getByRole('combobox', { name: 'Вид использования', exact: true }).selectOption(item.kind, { timeout: 10_000 });
    await page.locator('#component-usages').getByRole('button', { name: item.usage.nodeName, exact: true }).click({ timeout: 10_000 });
    const destination = page.locator(`#screens button.screen-select[data-screen-id="${item.usage.screenId}"]`);
    await expectUi(destination).toHaveAttribute('aria-pressed', 'true');
    const target = page.locator(`#layers [role="treeitem"][data-id="${item.usage.nodeId}"]`);
    await expectUi(target).toHaveAttribute('aria-selected', 'true');
    if (item.kind === 'NestedInstance') await expectUi(page.locator('.component-authoring-bar')).toBeVisible();
    if (item.kind === 'ControlPartTemplate') await expectUi(page.locator(`#screen-boundary [data-visual-node="${item.usage.nodeId}"]`)).toBeVisible();
    await page.getByRole('tab', { name: 'Компоненты', exact: true }).click();
    await details.getByRole('button', { name: 'Вернуться к предыдущему контексту', exact: true }).click();
    await expectUi(originalScreen).toHaveAttribute('aria-pressed', 'true');
    await expectUi.poll(() => page.locator('#screen-boundary').evaluate(element => element.style.transform)).toBe(priorViewport.transform);
    await expectUi(page.locator('#zoom-level')).toHaveText(priorViewport.zoom);
    await page.getByRole('tab', { name: 'Слои', exact: true }).click();
    await expectUi(page.locator(`#layers [role="treeitem"][data-id="${priorLayerId}"]`)).toHaveAttribute('aria-selected', 'true');
    await page.getByRole('tab', { name: 'Компоненты', exact: true }).click();
  }
  const disclosureUsages = await references(gallery.controls.disclosureComponent);
  const disclosureUsage = disclosureUsages.filter(usage => usage.kind === 'ControlFullTemplate');
  expect(disclosureUsage).toHaveLength(1);
  expect(disclosureUsage[0].nodeId).toBe(gallery.controls.disclosureId);
  const disclosureName = await componentName(gallery.controls.disclosureComponent);
  await page.locator('#components-list').getByRole('button', { name: disclosureName, exact: true }).click();
  await details.getByRole('button', { name: 'Найти использования', exact: true }).click();
  await page.getByRole('combobox', { name: 'Вид использования', exact: true }).selectOption('ControlFullTemplate');
  await page.locator('#component-usages').getByRole('button', { name: 'Disclosure selector', exact: true }).click();
  await expectUi(page.locator(`#screens button.screen-select[data-screen-id="${gallery.screens.controls}"]`)).toHaveAttribute('aria-pressed', 'true');
  await expectUi(page.locator(`#layers [role="treeitem"][data-id="${gallery.controls.disclosureId}"]`)).toHaveAttribute('aria-selected', 'true');
  await page.getByRole('tab', { name: 'Компоненты', exact: true }).click();
  await details.getByRole('button', { name: 'Вернуться к предыдущему контексту', exact: true }).click();
  await expectUi(originalScreen).toHaveAttribute('aria-pressed', 'true');

  const sourceName = await componentName(gallery.source);
  await page.locator('#components-list').getByRole('button', { name: sourceName, exact: true }).click();
  await details.getByRole('button', { name: 'Найти использования', exact: true }).click();
  await page.getByRole('combobox', { name: 'Вид использования', exact: true }).selectOption('Instance');
  await page.locator('#component-usages').getByRole('button', { name: 'Espresso Pro instance', exact: true }).click();
  await expectUi(page.locator(`#screens button.screen-select[data-screen-id="${gallery.screens.ordinary}"]`)).toHaveAttribute('aria-pressed', 'true');
  const state = await mcp('get_document');
  const removed = await mcp('execute_batch', { expectedRevision: state.revision, operations: [
    { id: 'remove-stale-return-selection', command: 'delete_node', arguments: { nodeId: priorLayerId } }
  ] });
  expect(removed.revision).toBe(state.revision + 1);
  await page.getByRole('tab', { name: 'Компоненты', exact: true }).click();
  await details.getByRole('button', { name: 'Вернуться к предыдущему контексту', exact: true }).click();
  await expectUi(originalScreen).toHaveAttribute('aria-pressed', 'true');
  await page.getByRole('tab', { name: 'Слои', exact: true }).click();
  await expect(page.locator(`#layers [role="treeitem"][data-id="${priorLayerId}"]`)).toHaveCount(0);
  await expect(page.locator('#screens')).toBeVisible();
});

test('usage navigation restores component source authoring, variant and selection', async ({ page, baseURL }) => {
  test.setTimeout(180_000);
  page.setDefaultTimeout(10_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  await page.goto(`/documents/${gallery.documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await show(page, 'components');
  await page.locator('#components-list').getByRole('button', { name: 'Gallery / Card', exact: true }).click();
  const details = page.locator('#component-detail');
  await details.getByRole('button', { name: 'Редактировать исходный компонент', exact: true }).click();
  await expect(page.locator('.component-authoring-bar')).toContainText('Gallery / Card');
  await page.getByText('Варианты и дополнительные настройки', { exact: true }).click();
  const variants = page.locator('.component-authoring-variants');
  await variants.getByRole('button', { name: 'Featured', exact: true }).click();
  await expect(page.locator('.component-authoring-bar')).toContainText('Featured');

  await page.getByRole('tab', { name: 'Компоненты', exact: true }).click();
  await details.getByRole('button', { name: 'Найти использования', exact: true }).click();
  await page.getByRole('combobox', { name: 'Вид использования', exact: true }).selectOption('Instance');
  await page.locator('#component-usages').getByRole('button', { name: 'Espresso Pro instance', exact: true }).click();
  const destination = page.locator(`#screens button.screen-select[data-screen-id="${gallery.screens.ordinary}"]`);
  await expect(destination).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('.component-authoring-bar')).toHaveCount(0);

  await page.getByRole('tab', { name: 'Компоненты', exact: true }).click();
  await details.getByRole('button', { name: 'Вернуться к предыдущему контексту', exact: true }).click();
  const priorScreen = page.locator(`#screens button.screen-select[data-screen-id="${gallery.screens.library}"]`);
  await expect(priorScreen).toHaveAttribute('aria-pressed', 'true');
  await expect(page.locator('.component-authoring-bar')).toContainText('Gallery / Card');
  await expect(page.locator('.component-authoring-bar')).toContainText('Featured');
  await page.getByRole('tab', { name: 'Слои', exact: true }).click();
  await expect(page.locator(`#layers [role="treeitem"][data-id="${gallery.rootNodeId}"]`)).toHaveAttribute('aria-selected', 'true');
});

test('REST, MCP and UI return the same component references and retain legacy usage shapes', async ({ page, request, baseURL }) => {
  test.setTimeout(180_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const root = `/api/v1/documents/${gallery.documentId}`, headers = { Authorization: `Bearer ${bearer}` };
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  const readReferences = async (componentId, mode, offset = 0, limit = 100) => {
    const response = await request.get(`${root}/components/${componentId}/references?revision=${gallery.revision}&mode=${encodeURIComponent(mode)}&offset=${offset}&limit=${limit}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  };
  const summary = await readReferences(gallery.source, 'summary');
  const mcpSummary = await mcp('get_component_usages', { componentId: gallery.source, revision: gallery.revision, mode: 'summary', offset: 0, limit: 100 });
  expect(mcpSummary.directTotal).toBe(summary.directTotal);
  expect(mcpSummary.indirectTotal).toBe(summary.indirectTotal);
  expect(mcpSummary.affectedScreenCount).toBe(summary.affectedScreenCount);

  const direct = await readReferences(gallery.source, 'direct');
  const mcpDirect = await mcp('get_component_usages', { componentId: gallery.source, revision: gallery.revision, mode: 'direct', offset: 0, limit: 100 });
  const referenceFields = ['usageKey', 'definitionId', 'kind', 'nodeId', 'nodeName', 'pageId', 'pageName', 'screenId', 'screenName',
    'ownerComponentId', 'ownerComponentName', 'variantId', 'variantName', 'targetKey', 'targetName', 'collectionId', 'collectionName', 'chain'];
  const comparableReferences = items => items.map(item => Object.fromEntries(referenceFields.map(field => [field, item[field] ?? null])));
  expect(direct.total).toBe(8);
  expect(new Set(direct.items.map(item => item.usageKey)).size).toBe(direct.total);
  expect(comparableReferences(mcpDirect.items)).toEqual(comparableReferences(direct.items));
  const impact = await readReferences(gallery.source, 'impact');
  const mcpImpact = await mcp('get_component_usages', { componentId: gallery.source, revision: gallery.revision, mode: 'impact', offset: 0, limit: 100 });
  expect(impact.total).toBe(summary.indirectTotal);
  expect(comparableReferences(mcpImpact.items)).toEqual(comparableReferences(impact.items));
  expect(new Set([...direct.items, ...impact.items].map(item => item.usageKey)).size).toBe(direct.total + impact.total);
  for (const offset of [0, 3, 6, 8]) {
    const restPage = await readReferences(gallery.source, 'direct', offset, 3);
    const mcpPage = await mcp('get_component_usages', { componentId: gallery.source, revision: gallery.revision, mode: 'direct', offset, limit: 3 });
    expect(comparableReferences(mcpPage.items)).toEqual(comparableReferences(restPage.items));
  }
  for (const [componentId, mode] of [
    [gallery.source, `parameter:${gallery.parameterId}`],
    [gallery.source, `variant:${gallery.variantId}`],
    [gallery.source, `slot:${gallery.slotId}`],
    [gallery.controls.partComponent, `role:${gallery.controls.partRootId}`]
  ]) {
    const restFiltered = await readReferences(componentId, mode);
    const mcpFiltered = await mcp('get_component_usages', { componentId, revision: gallery.revision, mode, offset: 0, limit: 100 });
    expect(comparableReferences(mcpFiltered.items)).toEqual(comparableReferences(restFiltered.items));
  }
  const legacyResponse = await request.get(`${root}/components/${gallery.source}/usages?revision=${gallery.revision}&offset=0&limit=100`, { headers });
  expect(legacyResponse.ok(), await legacyResponse.text()).toBeTruthy();
  const legacyRest = await legacyResponse.json();
  const legacyMcp = await mcp('get_component_usages', { componentId: gallery.source, revision: gallery.revision, offset: 0, limit: 100 });
  expect(legacyRest.items.every(item => !Object.hasOwn(item, 'kind'))).toBeTruthy();
  expect(legacyMcp.items.map(item => item.nodeId)).toEqual(legacyRest.items.map(item => item.nodeId));
  expect(legacyMcp.total).toBe(legacyRest.total);

  const restInstanceResponse = await request.get(`${root}/components/instances/${gallery.first}?revision=${gallery.revision}`, { headers });
  expect(restInstanceResponse.ok(), await restInstanceResponse.text()).toBeTruthy();
  const restInstance = await restInstanceResponse.json();
  const mcpInstance = await mcp('get_component_instance', { nodeId: gallery.first, revision: gallery.revision, includeDetails: true });
  expect(mcpInstance.nodeId).toBe(gallery.first);
  expect(mcpInstance.componentId).toBe(gallery.source);
  expect(mcpInstance.variantId).toBe(restInstance.instance.variantId);
  expect(mcpInstance.parameterOverrides).toEqual(restInstance.instance.parameterOverrides);
  const normalizeEffective = values => Object.fromEntries(Object.entries(values).map(([id, value]) => [id, { ...value, variantId: value.variantId ?? null }]));
  expect(normalizeEffective(mcpInstance.effectiveParameters)).toEqual(normalizeEffective(restInstance.effectiveParameters));
  expect(mcpInstance.slotContent).toEqual(restInstance.instance.slotContent);
  const mcpSummaryInstance = await mcp('get_component_instance', { nodeId: gallery.first, revision: gallery.revision, includeDetails: false });
  expect(mcpSummaryInstance.parameterCount).toBe(restInstance.component.parameters.length);
  expect(mcpSummaryInstance.slotCount).toBe(restInstance.component.slots.length);

  const lightVisual = await request.get(`${root}/components/${gallery.source}/visual?revision=${gallery.revision}&instanceId=${gallery.first}&theme=Light`, { headers });
  const darkVisual = await request.get(`${root}/components/${gallery.source}/visual?revision=${gallery.revision}&instanceId=${gallery.first}&theme=Dark`, { headers });
  expect(lightVisual.ok(), await lightVisual.text()).toBeTruthy();
  expect(darkVisual.ok(), await darkVisual.text()).toBeTruthy();
  expect((await lightVisual.json()).parameters[gallery.parameterId].value.value).toBe('Espresso Pro');
  const documentBefore = await mcp('get_document');
  const invalidInstance = await request.get(`${root}/components/${gallery.source}/visual?revision=${gallery.revision}&instanceId=${gallery.controls.tabsId}&theme=Light`, { headers });
  expect(invalidInstance.ok()).toBeFalsy();
  expect((await mcp('get_document')).revision).toBe(documentBefore.revision);

  await page.goto(`/documents/${gallery.documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await show(page, 'components');
  await page.locator('#components-list').getByRole('button', { name: 'Gallery / Card', exact: true }).click();
  await page.locator('#component-detail').getByRole('button', { name: 'Найти использования', exact: true }).click();
  await expect(page.locator('#component-detail')).toContainText(`Прямых ссылок: ${summary.directTotal} · Затронутых экранов: ${summary.affectedScreenCount}`);
  await expect(page.locator('#component-usages')).toContainText('Espresso Pro instance');
});

test('collection usage references stay authored once as fixtures grow and empty', async ({ page, request, baseURL }) => {
  test.setTimeout(180_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  let revision = gallery.revision;
  const referenceKeys = async () => {
    const response = await request.get(`${baseURL}/api/v1/documents/${gallery.documentId}/components/${gallery.source}/references?revision=${revision}&mode=direct&limit=100`, { headers: { Authorization: `Bearer ${bearer}` } });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).items.filter(item => ['CollectionItem', 'CollectionEmptyView', 'CollectionGroupHeader'].includes(item.kind)).map(item => item.usageKey).sort();
  };
  const readRepeater = async () => mcp('evaluate_repeater', { nodeId: gallery.collection.owner, revision, offset: 0, limit: 100 });
  const fixtureRowCount = async () => JSON.parse((await mcp('get_dataset_fixture', { datasetId: gallery.collection.datasetId, revision, full: true })).fixtureJson).rows.length;
  const initialKeys = await referenceKeys();
  expect(initialKeys).toHaveLength(3);
  expect(await fixtureRowCount()).toBe(3);
  expect((await readRepeater()).total).toBe(3);

  await page.goto(`/documents/${gallery.documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator(`#screens .screen-select[data-screen-id="${gallery.screens.collection}"]`).click();
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = page.locator('#preview-viewport');
  await expect(preview).toContainText('Espresso');
  await expect(preview).toContainText('Latte');
  await expect(preview).toContainText('Matcha');

  const largeRows = Array.from({ length: 100 }, (_, index) => ({ id: index + 1, name: `Fixture ${index + 1}`, group: index % 2 ? 'Coffee' : 'Tea' }));
  const largeUpdate = await mcp('replace_dataset_fixture', { datasetId: gallery.collection.datasetId, fixtureJson: JSON.stringify({ rows: largeRows }), expectedRevision: revision });
  revision = largeUpdate.revision;
  await expect.poll(async () => Number((await page.locator('#revision').textContent()).match(/(\d+)$/)?.[1])).toBe(revision);
  expect(await fixtureRowCount()).toBe(100);
  expect((await readRepeater()).total).toBe(10);
  await expect(await referenceKeys()).toEqual(initialKeys);
  await page.locator('#close-preview').click();
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expect(preview).toContainText('Fixture 1');

  const emptyUpdate = await mcp('replace_dataset_fixture', { datasetId: gallery.collection.datasetId, fixtureJson: JSON.stringify({ rows: [] }), expectedRevision: revision });
  revision = emptyUpdate.revision;
  await expect.poll(async () => Number((await page.locator('#revision').textContent()).match(/(\d+)$/)?.[1])).toBe(revision);
  expect(await fixtureRowCount()).toBe(0);
  expect((await readRepeater()).total).toBe(0);
  await expect(await referenceKeys()).toEqual(initialKeys);
  await page.locator('#close-preview').click();
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expect(preview).toContainText('No products');
});

test('tab item usage key remains tied to its content node after tab reorder', async ({ request, baseURL }) => {
  test.setTimeout(120_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const headers = { Authorization: `Bearer ${bearer}` }, root = `/api/v1/documents/${gallery.documentId}`;
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  const readTabs = async revision => {
    const response = await request.get(`${root}/nodes/${gallery.controls.tabsId}?fields=tabControl&revision=${revision}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).items[0].tabControl;
  };
  const getTabItemReference = async revision => {
    const response = await request.get(`${root}/components/${gallery.controls.tabComponent}/references?revision=${revision}&mode=direct&limit=100`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).items.find(item => item.kind === 'TabItemTemplate');
  };
  const beforeTabs = await readTabs(gallery.revision);
  expect(beforeTabs.tabs.map(tab => tab.contentNodeId)).toEqual(gallery.controls.tabContentIds);
  const beforeReference = await getTabItemReference(gallery.revision);
  expect(beforeReference).toBeTruthy();
  expect(beforeReference.targetKey).toBe(beforeTabs.tabs[0].contentNodeId);
  const placement = typeof beforeTabs.placement === 'number' ? ['Top', 'Bottom', 'Left', 'Right'][beforeTabs.placement] : beforeTabs.placement;
  const reordered = await mcp('execute_batch', { expectedRevision: gallery.revision, operations: [{
    id: 'reorder-tabs', command: 'set_tab_control', arguments: { nodeId: gallery.controls.tabsId, tabControl: { ...beforeTabs, placement, tabs: [...beforeTabs.tabs].reverse() } }
  }] });
  expect(reordered.revision).toBe(gallery.revision + 1);
  const afterTabs = await readTabs(reordered.revision);
  expect(afterTabs.tabs.map(tab => tab.contentNodeId)).toEqual([...gallery.controls.tabContentIds].reverse());
  const afterReference = await getTabItemReference(reordered.revision);
  expect(afterReference.usageKey).toBe(beforeReference.usageKey);
  expect(afterReference.targetKey).toBe(beforeReference.targetKey);
});

test('collection template replacement and detach preserve rows and saved bindings', async ({ request, baseURL }) => {
  test.setTimeout(180_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const root = `/api/v1/documents/${gallery.documentId}`, headers = { Authorization: `Bearer ${bearer}` };
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  let revision = gallery.revision;
  const readDefinition = async componentId => {
    const response = await request.get(`${root}/components/${componentId}?revision=${revision}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).component;
  };
  const readRefs = async componentId => {
    const response = await request.get(`${root}/components/${componentId}/references?revision=${revision}&mode=direct&limit=100`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).items;
  };
  const evaluate = async () => mcp('evaluate_repeater', { nodeId: gallery.collection.owner, revision, offset: 0, limit: 100 });
  const collectionKinds = ['CollectionItem', 'CollectionEmptyView', 'CollectionGroupHeader'];
  const originalRows = await evaluate();
  expect(originalRows.items).toHaveLength(3);
  expect(JSON.stringify(originalRows.items)).toContain('Espresso');
  expect(JSON.stringify(originalRows.items)).toContain('Latte');
  expect(JSON.stringify(originalRows.items)).toContain('Matcha');

  const source = await readDefinition(gallery.source), target = await readDefinition(gallery.replacement);
  const mapping = (members, targetMembers) => Object.fromEntries(members.map(member => {
    const match = targetMembers.find(candidate => candidate.name === member.name);
    expect(match, `Missing compatible ${member.name} replacement`).toBeTruthy();
    return [member.id, match.id];
  }));
  const replacement = {
    definitionId: gallery.replacement,
    parameterIds: mapping(source.parameters, target.parameters),
    variantIds: mapping(source.variants, target.variants),
    slotIds: mapping(source.slots, target.slots)
  };
  const authoredCollectionRefs = (await readRefs(gallery.source)).filter(item => collectionKinds.includes(item.kind));
  expect(authoredCollectionRefs.map(item => item.kind).sort()).toEqual([...collectionKinds].sort());
  expect(new Set(authoredCollectionRefs.map(item => item.usageKey)).size).toBe(3);
  const replaceEdit = { action: 'replace-usages', definitionId: gallery.source, replacement,
    usageKeys: authoredCollectionRefs.map(item => item.usageKey) };
  const restPreflightResponse = await request.post(`${root}/components/${gallery.source}/validate-lifecycle?revision=${revision}`, { headers, data: replaceEdit });
  expect(restPreflightResponse.ok(), await restPreflightResponse.text()).toBeTruthy();
  const restPreflight = await restPreflightResponse.json();
  const mcpPreflight = await mcp('validate_component_lifecycle', { componentId: gallery.source, revision, edit: replaceEdit });
  expect(restPreflight.compatible).toBe(true);
  expect(mcpPreflight.compatible).toBe(restPreflight.compatible);
  expect(mcpPreflight.usageCount).toBe(restPreflight.usageCount);

  const replaced = await mcp('execute_batch', { expectedRevision: revision, operations: [
    { id: 'replace-collection-templates', command: 'edit_component_contract', arguments: replaceEdit }
  ] });
  revision = replaced.revision;
  expect(revision).toBe(gallery.revision + 1);
  const afterReplaceRows = await evaluate();
  expect(JSON.stringify(afterReplaceRows.items)).toBe(JSON.stringify(originalRows.items));
  expect((await readRefs(gallery.source)).filter(item => collectionKinds.includes(item.kind))).toHaveLength(0);
  const targetCollectionRefs = (await readRefs(gallery.replacement)).filter(item => collectionKinds.includes(item.kind));
  expect(targetCollectionRefs.map(item => item.kind).sort()).toEqual([...collectionKinds].sort());
  const targetKeys = targetCollectionRefs.map(item => item.usageKey);
  expect(targetKeys.sort()).toEqual(authoredCollectionRefs.map(item => item.usageKey).sort());

  const detachEdit = { action: 'detach-usages', definitionId: gallery.replacement, usageKeys: targetKeys };
  const detachPreflight = await mcp('validate_component_lifecycle', { componentId: gallery.replacement, revision, edit: detachEdit });
  expect(detachPreflight.compatible).toBe(true);
  const detached = await mcp('execute_batch', { expectedRevision: revision, operations: [
    { id: 'detach-collection-templates', command: 'edit_component_contract', arguments: detachEdit }
  ] });
  revision = detached.revision;
  expect(revision).toBe(gallery.revision + 2);
  expect(JSON.stringify((await evaluate()).items)).toBe(JSON.stringify(originalRows.items));
  expect((await readRefs(gallery.replacement)).filter(item => collectionKinds.includes(item.kind))).toHaveLength(0);
  const undo = await request.post(`${root}/commands/undo`, { headers, data: { commandId: randomUUID() } });
  expect(undo.ok(), await undo.text()).toBeTruthy();
  revision = (await undo.json()).revision;
  expect((await readRefs(gallery.replacement)).filter(item => collectionKinds.includes(item.kind))).toHaveLength(3);
  expect(JSON.stringify((await evaluate()).items)).toBe(JSON.stringify(originalRows.items));
  const redo = await request.post(`${root}/commands/redo`, { headers, data: { commandId: randomUUID() } });
  expect(redo.ok(), await redo.text()).toBeTruthy();
  revision = (await redo.json()).revision;
  expect((await readRefs(gallery.replacement)).filter(item => collectionKinds.includes(item.kind))).toHaveLength(0);
  expect(JSON.stringify((await evaluate()).items)).toBe(JSON.stringify(originalRows.items));
  const fixture = await mcp('get_dataset_fixture', { datasetId: gallery.collection.datasetId, revision });
  expect(JSON.parse(fixture.fixtureJson).rows.map(row => row.name)).toEqual(['Espresso', 'Latte', 'Matcha']);
});

test('compatible lifecycle template replacements preserve Button, NumericInput, Select and TabControl behavior', async ({ page, request, baseURL }) => {
  test.setTimeout(240_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const root = `/api/v1/documents/${gallery.documentId}`, headers = { Authorization: `Bearer ${bearer}` };
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  const makeId = randomUUID;
  const targets = {
    button: { nodeId: makeId(), componentId: makeId(), kind: 'Button', name: 'Replacement Button', properties: { x: 2, y: 2, width: 120, height: 32, text: 'Replacement button' } },
    numeric: { nodeId: makeId(), componentId: makeId(), kind: 'NumericInput', name: 'Replacement Numeric', properties: { x: 2, y: 42, width: 120, height: 32, minimum: 0, maximum: 10, step: 1, value: 0 } },
    select: { nodeId: makeId(), componentId: makeId(), kind: 'Select', name: 'Replacement Select', properties: { x: 2, y: 82, width: 120, height: 32, options: 'coffee=Coffee\ntea=Tea', value: 'coffee', placeholder: 'Choose' } },
    tabs: { nodeId: makeId(), kind: 'TabControl', name: 'Replacement Tabs', properties: { x: 2, y: 122, width: 120, height: 32 } },
    part: { nodeId: makeId(), componentId: makeId(), kind: 'Frame', name: 'Replacement Increment', properties: { x: 2, y: 162, width: 36, height: 36, backgroundColor: '#D1FAE5' } }
  };
  let revision = gallery.revision;
  const targetScreenId = makeId();
  const targetOperations = [{ id: 'template-target-screen', command: 'create_screen', arguments: {
    pageId: gallery.pageId, screenId: targetScreenId, name: 'Lifecycle replacement targets', width: 900, height: 620
  } }];
  for (const key of ['button', 'numeric', 'select', 'tabs', 'part']) {
    const target = targets[key];
    targetOperations.push({ id: `target-${key}`, command: 'create_node', arguments: {
      parentId: targetScreenId, nodeId: target.nodeId, kind: target.kind, name: target.name, properties: target.properties
    } });
    if (target.componentId) {
      if (key === 'part') targetOperations.push(
        { id: 'target-part-definition', command: 'create_component', arguments: { componentId: target.componentId, rootNodeId: target.nodeId, name: target.name, description: 'Compatible NumericInput Increment role' } },
        { id: 'target-part-role', command: 'set_control_template_roles', arguments: { componentId: target.componentId, controlTemplateRoles: { controlKind: 'NumericInput', roles: { [target.nodeId]: 'Increment' } } } });
      else targetOperations.push({ id: `target-${key}-template`, command: 'create_default_control_template', arguments: { nodeId: target.nodeId, componentId: target.componentId } });
    }
  }
  const created = await mcp('execute_batch', { expectedRevision: revision, operations: targetOperations });
  revision = created.revision;

  const readDefinition = async componentId => {
    const response = await request.get(`${root}/components/${componentId}?revision=${revision}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).component;
  };
  const readReferences = async componentId => {
    const response = await request.get(`${root}/components/${componentId}/references?revision=${revision}&mode=direct&limit=100`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).items;
  };
  const readTabs = async (nodeId, atRevision) => {
    const response = await request.get(`${root}/nodes/${nodeId}?fields=tabControl&revision=${atRevision}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).items[0].tabControl;
  };
  const mappingFor = async (sourceId, targetId) => {
    const source = await readDefinition(sourceId), target = await readDefinition(targetId);
    const map = (members, other) => Object.fromEntries(members.map(member => {
      const match = other.find(candidate => candidate.name === member.name);
      expect(match, `No ${member.name} counterpart in compatible template`).toBeTruthy();
      return [member.id, match.id];
    }));
    return { definitionId: targetId, parameterIds: map(source.parameters, target.parameters),
      variantIds: map(source.variants, target.variants), slotIds: map(source.slots, target.slots) };
  };
  const initialTargetTabs = await readTabs(targets.tabs.nodeId, revision);
  const sharedHeader = (await readReferences(gallery.controls.tabComponent)).find(ref =>
    ref.kind === 'TabHeaderTemplate' && ref.nodeId === targets.tabs.nodeId);
  expect(sharedHeader).toBeTruthy();
  const resetTargetHeader = { action: 'reset-template-usages', definitionId: gallery.controls.tabComponent,
    usageKeys: [sharedHeader.usageKey] };
  const resetHeader = await mcp('execute_batch', { expectedRevision: revision, operations: [
    { id: 'prepare-independent-tab-header', command: 'edit_component_contract', arguments: resetTargetHeader }
  ] });
  revision = resetHeader.revision;
  const targetTabs = await readTabs(targets.tabs.nodeId, revision);
  expect(targetTabs.headerTemplate.definitionId).not.toBe(initialTargetTabs.headerTemplate.definitionId);
  expect(targetTabs.headerTemplate.definitionId).not.toBe(gallery.controls.tabComponent);
  const resetHeaderId = targetTabs.headerTemplate.definitionId;
  const undoReset = await request.post(`${root}/commands/undo`, { headers, data: { commandId: randomUUID() } });
  expect(undoReset.ok(), await undoReset.text()).toBeTruthy();
  revision = (await undoReset.json()).revision;
  expect((await readTabs(targets.tabs.nodeId, revision)).headerTemplate.definitionId).toBe(initialTargetTabs.headerTemplate.definitionId);
  const redoReset = await request.post(`${root}/commands/redo`, { headers, data: { commandId: randomUUID() } });
  expect(redoReset.ok(), await redoReset.text()).toBeTruthy();
  revision = (await redoReset.json()).revision;
  expect((await readTabs(targets.tabs.nodeId, revision)).headerTemplate.definitionId).toBe(resetHeaderId);
  const replacements = [
    { sourceId: gallery.controls.buttonComponent, targetId: targets.button.componentId, kind: 'ControlFullTemplate', nodeId: gallery.controls.buttonId },
    { sourceId: gallery.controls.numericComponent, targetId: targets.numeric.componentId, kind: 'ControlFullTemplate', nodeId: gallery.controls.numericId },
    { sourceId: gallery.controls.disclosureComponent, targetId: targets.select.componentId, kind: 'ControlFullTemplate', nodeId: gallery.controls.disclosureId },
    { sourceId: gallery.controls.tabComponent, targetId: targetTabs.headerTemplate.definitionId, kinds: ['TabHeaderTemplate', 'TabItemTemplate'], nodeId: gallery.controls.tabsId },
    { sourceId: gallery.controls.partComponent, targetId: targets.part.componentId, kind: 'ControlPartTemplate', nodeId: gallery.controls.numericId }
  ];
  const edits = [];
  for (const item of replacements) {
    const refs = await readReferences(item.sourceId);
    const selected = refs.filter(ref => item.kinds ? item.kinds.includes(ref.kind) : ref.kind === item.kind && ref.nodeId === item.nodeId);
    expect(selected.length, `Missing selected ${item.kind ?? item.kinds.join('/')} reference`).toBeGreaterThan(0);
    const edit = { action: 'replace-usages', definitionId: item.sourceId,
      replacement: await mappingFor(item.sourceId, item.targetId), usageKeys: selected.map(ref => ref.usageKey) };
    const preflight = await mcp('validate_component_lifecycle', { componentId: item.sourceId, revision, edit });
    expect(preflight.compatible, `Preflight rejected ${item.kind ?? item.kinds.join('/')} replacement: ${JSON.stringify(preflight.error)}`).toBe(true);
    const restPreflight = await request.post(`${root}/components/${item.sourceId}/validate-lifecycle?revision=${revision}`, { headers, data: edit });
    expect(restPreflight.ok(), await restPreflight.text()).toBeTruthy();
    expect((await restPreflight.json()).compatible).toBe(preflight.compatible);
    edits.push({ id: `replace-${edits.length}`, command: 'edit_component_contract', arguments: edit });
  }
  const oldTabs = await readTabs(gallery.controls.tabsId, revision);
  expect(oldTabs.tabs.map(tab => tab.contentNodeId)).toEqual(gallery.controls.tabContentIds);
  const replacementBaseRevision = revision;
  const replacementCommandId = randomUUID();
  const replacementsApplied = await mcp('execute_batch', { expectedRevision: revision, commandId: replacementCommandId, operations: edits });
  expect(replacementsApplied.revision).toBe(revision + 1);
  revision = replacementsApplied.revision;
  const retriedReplacement = await mcp('execute_batch', { expectedRevision: replacementBaseRevision, commandId: replacementCommandId, operations: edits });
  expect(retriedReplacement.revision).toBe(revision);
  expect((await mcp('get_document')).revision).toBe(revision);
  let staleFailure;
  try {
    await mcp('execute_batch', { expectedRevision: replacementBaseRevision, commandId: randomUUID(), operations: [
      { id: 'stale-template-target-rename', command: 'rename_node', arguments: { nodeId: targets.button.nodeId, name: 'Stale update' } }
    ] });
  } catch (error) { staleFailure = error; }
  expect(staleFailure?.message).toContain('REVISION_CONFLICT');
  expect((await mcp('get_document')).revision).toBe(revision);
  const updatedTabs = await readTabs(gallery.controls.tabsId, revision);
  expect(updatedTabs.tabs.map(tab => tab.contentNodeId)).toEqual(gallery.controls.tabContentIds);
  for (const item of replacements) {
    const sourceRefs = await readReferences(item.sourceId);
    const targetRefs = await readReferences(item.targetId);
    expect(sourceRefs.some(ref => item.kinds ? item.kinds.includes(ref.kind) : ref.nodeId === item.nodeId && ref.kind === item.kind)).toBe(false);
    expect(targetRefs.some(ref => item.kinds ? item.kinds.includes(ref.kind) && ref.nodeId === item.nodeId : ref.nodeId === item.nodeId && ref.kind === item.kind)).toBe(true);
  }

  await page.goto(`/documents/${gallery.documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator(`#screens .screen-select[data-screen-id="${gallery.screens.controls}"]`).click();
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = page.locator(`#preview-viewport [data-preview-screen="${gallery.screens.controls}"]`);
  const button = preview.locator(`[data-visual-node="${gallery.controls.buttonId}"]`).getByRole('button', { name: 'Buy now', exact: true });
  const buttonInteraction = page.waitForResponse(response => response.url().endsWith('/interact') && response.request().postDataJSON().interactions?.some(interaction => interaction.nodeId === gallery.controls.buttonId && interaction.event === 'Click'), { timeout: 15_000 });
  await button.click();
  expect((await buttonInteraction).ok()).toBe(true);
  const numeric = preview.locator(`[data-visual-node="${gallery.controls.numericId}"]`);
  const value = numeric.getByRole('spinbutton');
  await expect(value).toHaveValue('0');
  await numeric.getByRole('button', { name: 'Increment', exact: true }).click();
  await expect(value).toHaveValue('1');
  const select = preview.locator(`[data-visual-node="${gallery.controls.disclosureId}"]`);
  await select.locator('[data-control-role="Trigger"] > button').click();
  await page.locator(`#preview-viewport [data-control-owner="${gallery.controls.disclosureId}"][data-control-role="OptionItem"][data-control-part-key="tea"] > button`).click();
  await expect(select.locator('[data-control-role="Trigger"] > button')).toHaveAttribute('aria-label', 'Tea');
  const tabs = preview.locator(`[data-visual-node="${gallery.controls.tabsId}"]`);
  const firstTab = tabs.getByRole('tab', { name: /Overview/ });
  const secondTab = tabs.getByRole('tab', { name: /Details/ });
  await expect(firstTab).toHaveAttribute('aria-selected', 'true');
  await secondTab.click();
  await expect(secondTab).toHaveAttribute('aria-selected', 'true');
  await expect(tabs.locator(`[data-visual-node="${gallery.controls.tabContentIds[1]}"]`)).toHaveCount(1);
});

test('selected instance replacement retains its anchor, override, variant, slot and neighboring instances', async ({ request, baseURL }) => {
  test.setTimeout(120_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const root = `/api/v1/documents/${gallery.documentId}`, headers = { Authorization: `Bearer ${bearer}` };
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  let revision = gallery.revision;
  const getInstance = async nodeId => mcp('get_component_instance', { nodeId, revision, includeDetails: true });
  const firstBefore = await getInstance(gallery.first), neighborBefore = await getInstance(gallery.inherited);
  const readDefinition = async componentId => {
    const response = await request.get(`${root}/components/${componentId}?revision=${revision}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).component;
  };
  const source = await readDefinition(gallery.source), target = await readDefinition(gallery.replacement);
  const map = (members, other) => Object.fromEntries(members.map(member => {
    const match = other.find(candidate => candidate.name === member.name);
    expect(match).toBeTruthy();
    return [member.id, match.id];
  }));
  const replacement = { definitionId: gallery.replacement,
    parameterIds: map(source.parameters, target.parameters), variantIds: map(source.variants, target.variants), slotIds: map(source.slots, target.slots) };
  const references = await request.get(`${root}/components/${gallery.source}/references?revision=${revision}&mode=direct&limit=100`, { headers });
  expect(references.ok(), await references.text()).toBeTruthy();
  const selected = (await references.json()).items.find(item => item.kind === 'Instance' && item.nodeId === gallery.first);
  expect(selected).toBeTruthy();
  const edit = { action: 'replace-usages', definitionId: gallery.source, replacement, usageKeys: [selected.usageKey] };
  const validation = await mcp('validate_component_lifecycle', { componentId: gallery.source, revision, edit });
  expect(validation.compatible).toBe(true);
  const appliedResponse = await request.post(`${root}/commands/edit-nodes`, { headers, data: {
    commandId: randomUUID(), expectedRevision: revision,
    operations: [{ action: 'edit-component-contract', nodeId: gallery.source, componentEdit: edit }]
  } });
  expect(appliedResponse.ok(), await appliedResponse.text()).toBeTruthy();
  revision = (await appliedResponse.json()).revision;
  expect(revision).toBe(gallery.revision + 1);

  const firstAfter = await getInstance(gallery.first), neighborAfter = await getInstance(gallery.inherited);
  expect(firstAfter.nodeId).toBe(firstBefore.nodeId);
  expect(firstAfter.componentId).toBe(gallery.replacement);
  expect(firstAfter.parentId).toBe(firstBefore.parentId);
  expect(firstAfter.name).toBe(firstBefore.name);
  expect(firstAfter.variantId).toBe(replacement.variantIds[firstBefore.variantId]);
  expect(firstAfter.parameterOverrides[replacement.parameterIds[gallery.parameterId]]).toEqual(firstBefore.parameterOverrides[gallery.parameterId]);
  expect(firstAfter.slotContent[replacement.slotIds[gallery.slotId]]).toEqual([gallery.child]);
  expect(Object.values(firstAfter.effectiveParameters).find(value => value.value.value === 'Espresso Pro')).toBeTruthy();
  expect(neighborAfter.nodeId).toBe(neighborBefore.nodeId);
  expect(neighborAfter.componentId).toBe(gallery.source);
  expect(neighborAfter.parentId).toBe(neighborBefore.parentId);
  expect(neighborAfter.name).toBe(neighborBefore.name);
  const undo = await request.post(`${root}/commands/undo`, { headers, data: { commandId: randomUUID() } });
  expect(undo.ok(), await undo.text()).toBeTruthy();
  revision = (await undo.json()).revision;
  const firstUndone = await getInstance(gallery.first);
  expect(firstUndone.componentId).toBe(gallery.source);
  expect(firstUndone.variantId).toBe(gallery.variantId);
  expect(firstUndone.slotContent[gallery.slotId]).toEqual([gallery.child]);
  const redo = await request.post(`${root}/commands/redo`, { headers, data: { commandId: randomUUID() } });
  expect(redo.ok(), await redo.text()).toBeTruthy();
  revision = (await redo.json()).revision;
  expect((await getInstance(gallery.first)).componentId).toBe(gallery.replacement);
  expect((await getInstance(gallery.inherited)).componentId).toBe(gallery.source);
  const sourceAfter = await readDefinition(gallery.source);
  expect(sourceAfter.id).toBe(gallery.source);
});

test('invalid lifecycle mappings fail preflight and leave server state unchanged', async ({ request, baseURL }) => {
  test.setTimeout(120_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const root = `/api/v1/documents/${gallery.documentId}`, headers = { Authorization: `Bearer ${bearer}` };
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  const revision = gallery.revision;
  const refsResponse = await request.get(`${root}/components/${gallery.source}/references?revision=${revision}&mode=direct&limit=100`, { headers });
  expect(refsResponse.ok(), await refsResponse.text()).toBeTruthy();
  const beforeReferences = (await refsResponse.json()).items;
  const selected = beforeReferences.find(item => item.kind === 'Instance' && item.nodeId === gallery.first);
  const beforeInstance = await mcp('get_component_instance', { nodeId: gallery.first, revision, includeDetails: true });
  const beforeDocument = await mcp('get_document');
  const invalidEdit = { action: 'replace-usages', definitionId: gallery.source,
    replacement: { definitionId: gallery.replacement, parameterIds: {}, variantIds: {}, slotIds: {} }, usageKeys: [selected.usageKey] };
  const restPreflightResponse = await request.post(`${root}/components/${gallery.source}/validate-lifecycle?revision=${revision}`, { headers, data: invalidEdit });
  expect(restPreflightResponse.ok(), await restPreflightResponse.text()).toBeTruthy();
  expect((await restPreflightResponse.json()).compatible).toBe(false);
  const mcpPreflight = await mcp('validate_component_lifecycle', { componentId: gallery.source, revision, edit: invalidEdit });
  expect(mcpPreflight.compatible).toBe(false);
  let commandFailure;
  try {
    await mcp('execute_batch', { expectedRevision: revision, commandId: randomUUID(), operations: [
      { id: 'invalid-instance-replacement', command: 'edit_component_contract', arguments: invalidEdit }
    ] });
  } catch (error) { commandFailure = error; }
  expect(commandFailure).toBeTruthy();
  expect((await mcp('get_document')).revision).toBe(beforeDocument.revision);
  expect(await mcp('get_component_instance', { nodeId: gallery.first, revision, includeDetails: true })).toEqual(beforeInstance);
  const refsAfter = await request.get(`${root}/components/${gallery.source}/references?revision=${revision}&mode=direct&limit=100`, { headers });
  expect(refsAfter.ok(), await refsAfter.text()).toBeTruthy();
  expect((await refsAfter.json()).items.map(item => item.usageKey)).toEqual(beforeReferences.map(item => item.usageKey));
});

test('component rename, regroup and description preserve IDs and authored references through history', async ({ page, request, baseURL }) => {
  test.setTimeout(180_000);
  const { createComponentLifecycleGallery } = await import('../../docs/examples/create-component-lifecycle-gallery.mjs');
  const gallery = await createComponentLifecycleGallery(baseURL, bearer);
  const root = `/api/v1/documents/${gallery.documentId}`, headers = { Authorization: `Bearer ${bearer}` };
  const mcp = await openMcp(request, baseURL, gallery.documentId);
  let revision = gallery.revision;
  const readDefinition = async () => {
    const response = await request.get(`${root}/components/${gallery.source}?revision=${revision}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).component;
  };
  const readReferenceKeys = async () => {
    const response = await request.get(`${root}/components/${gallery.source}/references?revision=${revision}&mode=direct&limit=100`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return (await response.json()).items.map(item => item.usageKey);
  };
  const original = await readDefinition();
  const referenceKeys = await readReferenceKeys();
  await page.goto(`/documents/${gallery.documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await show(page, 'components');

  async function applyMetadataAction(componentName, action, field, value, expectedName, expectedDescription) {
    const row = page.locator('#components-list').getByRole('button', { name: componentName, exact: true });
    await expect(row).toBeVisible();
    await page.locator('#components-list').getByRole('button', { name: `Действия: ${componentName}`, exact: true }).click();
    await page.getByRole('button', { name: action, exact: true }).click();
    const panelName = action === 'Переименовать' ? 'Переименовать компонент' : action;
    const panel = page.getByRole('region', { name: panelName, exact: true });
    const input = field === 'Описание' ? panel.locator('textarea') : panel.locator('input');
    await expect(input).toBeVisible();
    await input.fill(value);
    const before = revision;
    await panel.getByRole('button', { name: 'Подтвердить', exact: true }).click();
    await expect.poll(async () => (await mcp('get_document')).revision).toBe(before + 1);
    revision = before + 1;
    const updated = await readDefinition();
    expect(updated.id).toBe(original.id);
    expect(updated.name).toBe(expectedName);
    expect(updated.description).toBe(expectedDescription);
    expect(await readReferenceKeys()).toEqual(referenceKeys);
    await expect(page.locator('#component-description')).toHaveText(expectedDescription);
  }
  async function verifyHistory(beforeName, beforeDescription, expectedName, expectedDescription) {
    for (const [direction, name, description] of [
      ['undo', beforeName, beforeDescription],
      ['redo', expectedName, expectedDescription]
    ]) {
      const response = await request.post(`${root}/commands/${direction}`, { headers, data: { commandId: randomUUID() } });
      expect(response.ok(), await response.text()).toBeTruthy();
      revision = (await response.json()).revision;
      const current = await readDefinition();
      expect(current.id).toBe(original.id);
      expect(current.name).toBe(name);
      expect(current.description).toBe(description);
      expect(await readReferenceKeys()).toEqual(referenceKeys);
    }
  }

  const renamed = 'Gallery / Lifecycle Card';
  await applyMetadataAction(original.name, 'Переименовать', 'Название', renamed, renamed, original.description);
  await verifyHistory(original.name, original.description, renamed, original.description);

  const regrouped = 'Lifecycle / Archive / Lifecycle Card';
  await applyMetadataAction(renamed, 'Переместить в группу', 'Путь группы', 'Lifecycle / Archive', regrouped, original.description);
  await verifyHistory(renamed, original.description, regrouped, original.description);

  const description = 'Updated lifecycle acceptance description';
  await applyMetadataAction(regrouped, 'Изменить описание', 'Описание', description, regrouped, description);
  await verifyHistory(regrouped, original.description, regrouped, description);
});
