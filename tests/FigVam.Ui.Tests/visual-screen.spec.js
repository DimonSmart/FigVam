const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');

const text = value => ({ type: 'string', value });
const number = value => ({ type: 'number', value });
const flag = value => ({ type: 'boolean', value });
const option = value => ({ type: 'enum', value });
const rgba = (red, green, blue, alpha = 255) => ({ type: 'color', red, green, blue, alpha });
const geometry = (x, y, width, height) => ({ x: number(x), y: number(y), width: number(width), height: number(height) });
const visual = id => `[data-visual-node="${id}"]`;
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGP4z8DA8J8BAAf/Af8Bf4mnAAAAAElFTkSuQmCC', 'base64');
const plainText = '<strong>Обычный текст</strong>';

async function seed(request, minimal = false, dimensions = { width: 500, height: 360 }) {
  const documentId = randomUUID(), pageId = randomUUID(), screen = randomUUID(), other = randomUUID();
  const base = `/api/v1/documents/${documentId}`;
  const headers = { Authorization: `Bearer ${bearer}` };
  async function post(path, data) {
    const response = await request.post(path, { headers, data });
    expect(response.ok(), `${path}: ${await response.text()}`).toBeTruthy();
    return response.json();
  }
  const command = (name, data) => post(`${base}/commands/${name}`, { commandId: randomUUID(), ...data });
  async function node(parentId, kind, name, properties) {
    const nodeId = randomUUID();
    await command('add-node', { nodeId, parentId, kind, properties });
    if (name) await command('set-node-name', { nodeId, name });
    return nodeId;
  }
  async function read(path) {
    const response = await request.get(`${base}/${path}`, { headers });
    expect(response.ok(), `${path}: ${await response.text()}`).toBeTruthy();
    return response.json();
  }
  await post('/api/v1/documents', { documentId, name: 'Визуальные компоненты' });
  await command('add-page', { pageId });
  for (const screenId of [screen, other])
    await command('add-screen', { pageId, screenId, dimensions });
  const assetId = randomUUID();
  const uploaded = await request.put(`${base}/assets/${assetId}?commandId=${randomUUID()}`, {
    headers: { ...headers, 'Content-Type': 'image/png' }, data: png
  });
  expect(uploaded.ok(), await uploaded.text()).toBeTruthy();
  const image = await node(screen, 'Image', null, { ...geometry(272, 26, 116, 64),
    asset: { type: 'asset', assetId }, fit: option('Contain'), altText: text('Полосы')
  });
  const otherLabel = await node(other, 'Text', null, { text: text('Другой экран') });
  if (minimal) {
    const label = await node(screen, 'Text', null, { text: text(plainText) });
    return { base, documentId, screen, other, label, otherLabel, assetId, image, command, read };
  }
  const tokenId = randomUUID(), aliasId = randomUUID();
  await command('add-token', { tokenId, name: 'Panel', type: 0, values: {
    Light: { expression: 'literal', value: rgba(211, 239, 224) },
    Dark: { expression: 'literal', value: rgba(18, 60, 72) }
  } });
  const alias = { expression: 'alias', tokenId };
  await command('add-token', { tokenId: aliasId, name: 'Card', type: 0, values: { Light: alias, Dark: alias } });
  const frame = await node(screen, 'Frame', null, {
    ...geometry(24, 24, 206, 174), overflow: option('Clip'), borderWidth: number(3), borderColor: rgba(20, 40, 70),
    cornerRadius: number(9), backgroundColor: { type: 'token', tokenId: aliasId }
  });
  const stack = await node(frame, 'Frame', null, {
    ...geometry(12, 10, 190, 120), paddingLeft: number(4), paddingTop: number(3),
    gap: number(8), layout: option('Vertical')
  });
  const label = await node(stack, 'Text', null, {
    ...geometry(0, 0, 228, 22), text: text(plainText), textColor: rgba(37, 63, 104), fontWeight: option('Bold')
  });
  const input = await node(stack, 'TextInput', 'Поле', { ...geometry(0, 0, 150, 28), value: text('Пример'), placeholder: text('Введите текст') });
  const button = await node(stack, 'Button', null, { ...geometry(0, 0, 116, 32), text: text('Применить') });
  const textarea = await node(frame, 'TextInput', 'Комментарий', { ...geometry(18, 130, 160, 30), multiline: flag(true), placeholder: text('Комментарий') });
  const hidden = await node(screen, 'Text', null, { ...geometry(0, 0, 50, 20), visible: flag(false) });
  const disabled = await node(screen, 'Button', null, { ...geometry(280, 110, 116, 36), enabled: flag(false), text: text('Недоступно') });
  const cover = await node(screen, 'Button', null, { ...geometry(330, 160, 116, 40), text: text('Дальше') });
  const variantId = randomUUID();
  const baseData = randomUUID(), selectedData = randomUUID();
  for (const [datasetId, title] of [[baseData, plainText], [selectedData, '<em>Другой датасет</em>']])
    await command('add-dataset', { datasetId, name: datasetId, fixtureJson: JSON.stringify({ title }) });
  await command('bind-node-data', { nodeId: label, property: 'text', binding: {
    datasetId: baseData, binding: { path: [{ type: 'property', name: 'title' }], operation: 0, expectedType: 1 }
  } });
  await command('add-screen-variant', { screenId: screen, variantId, name: 'Активный' });
  await command('set-screen-variant-override', { screenId: screen, variantId, nodeId: frame, property: 'width', value: number(210) });
  await command('create-scenario', { scenario: { id: randomUUID(), screenId: screen, nodeId: button, event: 0, actions: [
    { type: 'setDemoValue', nodeId: input, value: 'Значение сценария' }, { type: 'showVariant', variantId },
    { type: 'selectDataset', datasetId: selectedData }
  ] } });
  await command('create-scenario', { scenario: { id: randomUUID(), screenId: screen, nodeId: cover, event: 0, actions: [
    { type: 'navigate', screenId: other }
  ] } });
  return { documentId, base, screen, other, frame, stack, label, input, button, textarea, hidden, image, assetId,
    disabled, cover, otherLabel, variantId, command, read };
}

async function openScreen(page, documentId) {
  await page.goto(`/documents/${documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await show(page,'layers');
  await page.locator('#screens button.screen-select').first().click();
}

async function expectLayout(page, selector, layout) {
  const actual = await page.locator(selector).evaluate(root => {
    const base = root.getBoundingClientRect();
    const scale = base.width / parseFloat(root.style.width);
    return Object.fromEntries([...root.querySelectorAll('[data-visual-node]')].map(node => {
      const box = node.getBoundingClientRect();
      return [node.dataset.visualNode, [(box.x - base.x) / scale, (box.y - base.y) / scale, box.width / scale, box.height / scale]];
    }));
  });
  const expected = layout.boxes.slice(1);
  expect(Object.keys(actual)).toEqual(expected.map(box => box.objectId));
  for (const box of expected) {
    const { x, y, width, height } = box.bounds;
    for (const [index, value] of [x, y, width, height].entries())
      expect(actual[box.objectId][index]).toBeCloseTo(value, 1);
  }
}

async function seedThemedSpacing(request, bind = false) {
  const source = await seed(request);
  const { command, stack } = source;
  const tokenId = randomUUID(), aliasId = randomUUID();
  const spacing = value => ({ expression: 'literal', value: { type: 'spacing', value } });
  const alias = { expression: 'alias', tokenId };
  await command('add-token', { tokenId, name: 'Spacing scale', type: 1, values: { Light: spacing(14), Dark: spacing(28) } });
  await command('add-token', { tokenId: aliasId, name: 'Field spacing', type: 1, values: { Light: alias, Dark: alias } });
  const savedToken = { type: 'token', tokenId: aliasId };
  if (bind) await command('set-node-properties', { nodeId: stack, properties: { gap: savedToken } });
  return { ...source, savedToken };
}

function themedEditor(page, { documentId, frame, stack, input }) {
  const design = page.locator('#screen-boundary');
  const inspector = page.locator('#visual-inspector');
  const gap = inspector.locator('.node-property--token').filter({
    has: page.locator('.token-value-label', { hasText: 'Между элементами' })
  });
  async function selectStack() {
    // Descendants may legitimately cover the container on the canvas.
    await page.locator(`#layers [data-id="${frame}"] > .layer-label`).click();
    await page.locator(`#layers [data-id="${stack}"] > .layer-label`).click();
  }
  async function checkDesignTheme(theme, change = false) {
    await show(page,'canvas-view');
    const control=page.locator('#design-theme').locator('[data-theme="'+theme+'"]');
    if(change) await control.click();
    await expect(control).toHaveAttribute('aria-pressed','true');
    await page.keyboard.press('Escape');
  }
  async function setAppTheme(theme) {
    await show(page,'settings');
    await page.locator('#application-theme-settings').locator('[data-theme="'+theme+'"]').click();
    await page.locator('#home-documents').click();
    await page.locator('#document-list a[href="/documents/'+documentId+'"]').click();
    await expect(page.locator('#editor-view')).toBeVisible();
    await page.locator('#screens button.screen-select').first().click();
    await selectStack();
    await expect(page.locator('#screen-boundary').locator(visual(input))).toBeVisible();
  }
  return { design, inspector, gap, selectStack, checkDesignTheme, setAppTheme };
}

test('the inspector and Design share themed spacing across application themes and version history', async ({ page, request }) => {
  const source = await seedThemedSpacing(request);
  const { documentId, screen, stack, input, read, savedToken } = source;
  const { design, inspector, gap, selectStack, checkDesignTheme, setAppTheme } = themedEditor(page, source);
  const layoutPath = `screens/${screen}/layout`;
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  await expect(design.locator(visual(input))).toHaveCSS('top', '33px');
  await selectStack();
  await expect(gap.getByRole('spinbutton', { name: 'Между элементами' })).toHaveValue('8');
  await expect(gap.getByText('Источник')).toHaveCount(0);
  await gap.getByRole('button', { name: 'Привязать токен' }).click();
  const menu = gap.getByRole('dialog', { name: 'Между элементами — дизайн-токены' });
  await expect(menu.getByRole('button', { name: /Panel/ })).toHaveCount(0);
  await menu.getByRole('button', { name: /Field spacing/ }).click();
  await expect(gap.locator('.token-value-name')).toHaveText('Field spacing');
  await expect(gap.locator('.token-value-resolved')).toContainText('14 px · Light');
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  await expect(design.locator(visual(input))).toHaveCSS('top', '39px');
  await expectLayout(page, '#screen-boundary', await read(layoutPath));

  const before = await read('document.json');
  expect(before.document.nodes.find(node => node.id === stack).properties.gap).toEqual(savedToken);
  await checkDesignTheme('Light');
  const inputSurface = design.locator(visual(input) + ' > .visual-surface');
  const designColors = () => inputSurface.evaluate(element => {
    const style = getComputedStyle(element);
    return [style.color, style.backgroundColor, style.borderColor, style.colorScheme];
  });
  await setAppTheme('Light');
  const lightDocumentColors = await designColors();
  await setAppTheme('Dark');
  expect(await designColors()).toEqual(lightDocumentColors);
  await checkDesignTheme('Light');
  await expect(design.locator(visual(input))).toHaveCSS('top', '39px');
  await checkDesignTheme('Dark',true);
  await expect(design.locator(visual(input))).toHaveCSS('top', '53px');
  await expect(gap.locator('.token-value-resolved')).toContainText('28 px · Dark');
  await expectLayout(page, '#screen-boundary', await read(`${layoutPath}?theme=Dark`));
  const darkDocumentColors = await designColors();
  await setAppTheme('Light');
  expect(await designColors()).toEqual(darkDocumentColors);
  await checkDesignTheme('Dark');
  expect(await read('document.json')).toEqual(before);
  await checkDesignTheme('Light', true);
  await expect(design.locator(visual(input))).toHaveCSS('top', '39px');
  await expect(gap.locator('.token-value-resolved')).toContainText('14 px · Light');
  await show(page, 'version');
  await page.getByLabel('Имя версии (необязательно)').fill('Spacing reference');
  const saving = page.waitForResponse(response => response.url().endsWith('/commands/save'));
  await page.getByRole('button', { name: 'Создать версию', exact: true }).click();
  const response = await saving;
  expect(response.ok(), await response.text()).toBeTruthy();
  const { versionId } = await response.json();
  const snapshot = await read(`document.json?versionId=${versionId}`);
  expect(snapshot.document.nodes.find(node => node.id === stack).properties.gap).toEqual(savedToken);

  await openScreen(page, documentId);
  await expect(design.locator(visual(input))).toHaveCSS('top', '39px');
  await design.locator(`${visual(stack)} > .visual-surface`).click({ position: { x: 174, y: 113 } });
  await expect(gap.getByRole('button', { name: 'Изменить привязку токена' })).toHaveAttribute('aria-pressed', 'true');
  await expect(gap.locator('.token-value-name')).toHaveText('Field spacing');
  await expect(gap.locator('.token-value-resolved')).toContainText('14 px · Light');
});

test('Preview shares themed spacing with Design without changing the document', async ({ page, request }) => {
  // Start with a bound token; the separate inspector scenario verifies authoring.
  const source = await seedThemedSpacing(request, true);
  const { documentId, screen, input, hidden, read } = source;
  const { design, gap, selectStack, checkDesignTheme, setAppTheme } = themedEditor(page, source);
  const layoutPath = `screens/${screen}/layout`;
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  await selectStack();
  await checkDesignTheme('Dark', true);
  await expect(design.locator(visual(input))).toHaveCSS('top', '53px');
  await setAppTheme('Dark');
  const before = await read('document.json');
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = `#preview-viewport [data-preview-screen="${screen}"]`;
  await expect(page.locator(preview).locator(visual(input))).toHaveCSS('top', '53px');
  await expect(page.locator(preview).locator(visual(hidden))).toHaveCount(0);
  const darkPreviewLayout = await read(`${layoutPath}?theme=Dark&previewWidth=500&previewHeight=360`);
  expect(darkPreviewLayout.boxes.map(box => box.objectId)).toEqual(
    (await read(`${layoutPath}?theme=Dark`)).boxes.filter(box => box.objectId !== hidden).map(box => box.objectId));
  await expectLayout(page, preview, darkPreviewLayout);
  await expect(page.locator('#editor-preview').getByLabel('Тема приложения')).toHaveCount(0);
  await expect(page.locator('html')).toHaveCSS('color-scheme', 'dark');
  const previewInput = page.locator(preview).locator(visual(input) + ' > .visual-surface');
  const previewColors = () => previewInput.evaluate(element => {
    const style = getComputedStyle(element);
    return [style.color, style.backgroundColor, style.borderColor, style.colorScheme];
  });
  const previewDarkDocumentColors = await previewColors();
  async function reopenWithAppTheme(theme,expectedTop){
    await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
    await setAppTheme(theme);
    await page.getByRole('button',{name:'Preview',exact:true}).click();
    await expect(page.locator(preview).locator(visual(input))).toHaveCSS('top',expectedTop);
    await expect(page.locator('html')).toHaveCSS('color-scheme',theme.toLowerCase());
  }
  await reopenWithAppTheme('Light','53px');
  expect(await previewColors()).toEqual(previewDarkDocumentColors);
  const themes = page.getByRole('group', { name: 'Тема документа', exact: true });
  const light = themes.getByRole('button', { name: 'Светлая тема', exact: true });
  const dark = themes.getByRole('button', { name: 'Тёмная тема', exact: true });
  await expect(light).toHaveAttribute('aria-pressed', 'false');
  await expect(dark).toHaveAttribute('aria-pressed', 'true');
  await light.click();
  await expect(page.locator(preview).locator(visual(input))).toHaveCSS('top', '39px');
  const previewLightDocumentColors = await previewColors();
  await expect(page.locator('html')).toHaveCSS('color-scheme','light');
  await reopenWithAppTheme('Dark','39px');
  expect(await previewColors()).toEqual(previewLightDocumentColors);
  await dark.click();
  await expect(dark).toHaveAttribute('aria-pressed', 'true');
  await expect(light).toHaveAttribute('aria-pressed', 'false');
  await expect(page.locator(preview).locator(visual(input))).toHaveCSS('top', '53px');
  await expectLayout(page, preview, darkPreviewLayout);
  await light.focus();
  await page.keyboard.press('Space');
  await expect(light).toHaveAttribute('aria-pressed', 'true');
  await expect(dark).toHaveAttribute('aria-pressed', 'false');
  await expect(page.locator(preview).locator(visual(input))).toHaveCSS('top', '39px');
  expect(await read('document.json')).toEqual(before);

  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await checkDesignTheme('Light');
  await expect(design.locator(visual(input))).toHaveCSS('top', '39px');
  await expect(gap.locator('.token-value-resolved')).toContainText('14 px · Light');
  expect(await read('document.json')).toEqual(before);
});

test('Design and Preview use the server bounds, clipping, typed styling and local controls', async ({ page, request }) => {
  const model = await seed(request);
  const { documentId, screen, frame, stack, label, input, button, textarea, image, hidden, cover, variantId, command, read } = model;
  const saved = await command('save', { name: 'Перед Preview' });
  const designLayout = await read(`screens/${screen}/layout`);
  const before = await read('document.json');
  const savedSnapshot = await read(`document.json?versionId=${saved.versionId}`);
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  const design = page.locator('#screen-boundary');
  const layer = id => page.locator(`#layers [data-id="${id}"]`);
  const canvasLabel = design.locator(visual(label));
  await expect(canvasLabel).toHaveText(plainText);
  await expect(design.locator('strong')).toHaveCount(0);
  await expect(design.locator(visual(hidden))).toBeHidden();
  await expectLayout(page, '#screen-boundary', designLayout);
  await expect(design.locator(`${visual(frame)} > .visual-surface`)).toHaveCSS('background-color', 'rgb(211, 239, 224)');
  await expect(design.locator(`${visual(frame)} > .visual-surface`)).toHaveCSS('border-radius', '9px');
  await expect(design.locator(`${visual(label)} > .visual-surface`)).toHaveCSS('font-weight', '700');
  await expect.poll(() => design.locator(`${visual(image)} img`).evaluate(img => img.naturalWidth)).toBe(2);
  await expect(design.locator(`${visual(image)} img`)).toHaveCSS('object-fit', 'contain');
  await expect(layer(label)).toHaveCount(0);
  await canvasLabel.locator('.visual-surface').click({ position: { x: 20, y: 8 } });
  await expect(layer(label)).toHaveAttribute('aria-selected', 'true');
  await expect(layer(stack).locator(`[data-id="${label}"]`)).toHaveCount(1);
  await layer(input).locator('.layer-label').click();
  await expect(design.locator(visual(input))).toHaveAttribute('data-selected', 'true');

  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = page.locator('#preview-viewport');
  const screenRoot = `[data-preview-screen="${screen}"]`;
  await expect(preview.getByRole('textbox', { name: 'Поле' })).toHaveValue('Пример');
  await expect(page.locator('#viewport')).toBeHidden();
  await expect(page.locator('#layers')).toBeHidden();
  await expect(preview.locator('[data-selected]')).toHaveCount(0);
  await expect(preview.getByRole('button', { name: 'Недоступно' })).toBeDisabled();
  const clip = designLayout.boxes.find(box => box.objectId === label).clip;
  const hits = await preview.locator(screenRoot).evaluate((root, clip) => {
    const box = root.getBoundingClientRect();
    return [-1, 1].map(delta => document.elementFromPoint(box.left + clip.x + clip.width + delta, box.top + clip.y + 16)
      ?.closest('[data-visual-node]')?.dataset.visualNode);
  }, clip);
  expect(hits).toEqual([label, undefined]);
  await expect(preview.locator(visual(hidden))).toHaveCount(0);
  const previewLayout = await read(`screens/${screen}/layout?previewWidth=500&previewHeight=360`);
  expect(previewLayout.boxes.map(box => box.objectId)).toEqual(
    designLayout.boxes.filter(box => box.objectId !== hidden).map(box => box.objectId));
  await expectLayout(page, `#preview-viewport ${screenRoot}`, previewLayout);
  const themes = page.getByRole('group', { name: 'Тема документа', exact: true });
  const light = themes.getByRole('button', { name: 'Светлая тема', exact: true });
  const dark = themes.getByRole('button', { name: 'Тёмная тема', exact: true });
  await dark.focus();
  await page.keyboard.press('Enter');
  await expect(dark).toHaveAttribute('aria-pressed', 'true');
  await expect(preview.locator(`${visual(frame)} > .visual-surface`)).toHaveCSS('background-color', 'rgb(18, 60, 72)');
  const field = preview.getByRole('textbox', { name: 'Поле' });
  await field.focus();
  await page.keyboard.type(' local');
  await expect(field).toHaveValue(/local/);
  await page.keyboard.press('Tab');
  await expect(preview.getByRole('button', { name: 'Применить' })).toBeFocused();
  const playbackRequest = page.waitForRequest(req => req.method() === 'POST' && req.url().endsWith('/interact') && req.postDataJSON().interactions?.some(e=>e.nodeId===button&&e.event==='Click'));
  await page.keyboard.press('Enter');
  const action = (await playbackRequest).postDataJSON();
  expect(action.interactions).toHaveLength(1);
  expect(action.expectedVersion).toBeGreaterThanOrEqual(0);
  expect(action.triggers).toBeUndefined();
  await expect(field).toHaveValue('Значение сценария');
  await expect(preview.locator(visual(label))).toHaveText('<em>Другой датасет</em>');
  await expect(preview.locator('em')).toHaveCount(0);
  await expect(preview.locator(visual(frame))).toHaveCSS('width', '210px');
  const replayLight = page.waitForRequest(req => req.method() === 'POST' && req.url().endsWith('/interact') && req.postDataJSON().operation===4 && req.postDataJSON().presentation.theme===0);
  await light.click();
  expect((await replayLight).postDataJSON().presentation.theme).toBe(0);
  await expect(preview.locator(`${visual(frame)} > .visual-surface`)).toHaveCSS('background-color', 'rgb(211, 239, 224)');
  await expect(preview.locator(visual(label))).toHaveText('<em>Другой датасет</em>');
  const replayDark = page.waitForRequest(req => req.method() === 'POST' && req.url().endsWith('/interact') && req.postDataJSON().operation===4 && req.postDataJSON().presentation.theme===1);
  await dark.click();
  expect((await replayDark).postDataJSON().presentation.theme).toBe(1);
  await expect(preview.locator(`${visual(frame)} > .visual-surface`)).toHaveCSS('background-color', 'rgb(18, 60, 72)');
  await preview.getByRole('textbox', { name: 'Комментарий' }).fill('Строка 1\nСтрока 2');
  const originalRoot = await preview.locator(screenRoot).elementHandle();
  const originalInput = await preview.locator(`${visual(textarea)} textarea`).elementHandle();
  // A concurrent Preview session update can make the first resize request stale
  // (409). Wait for the successful request that uses the latest confirmed version.
  await page.getByLabel('Режим Preview').selectOption('responsive');
  await expect(preview.locator(screenRoot)).toHaveCSS('width', '1400px');
  const resized = page.waitForResponse(response => response.status() === 200 &&
    response.url().includes('/layout?') && new URL(response.url()).searchParams.get('previewWidth') === '302');
  await page.setViewportSize({ width: 302, height: 900 });
  const resizedLayout = await (await resized).json();
  expect(new URL((await resized).url()).searchParams.get('variantId')).toBe(variantId);
  await expect(preview.locator(screenRoot)).toHaveCSS('width', '302px');
  expect(await originalRoot.evaluate(el => el.isConnected)).toBe(true);
  expect(await originalInput.evaluate(el => el.isConnected)).toBe(true);
  await originalRoot.dispose();
  await originalInput.dispose();
  await expectLayout(page, `#preview-viewport ${screenRoot}`, resizedLayout);
  await expect(preview.locator(`${visual(textarea)} textarea`)).toHaveValue('Строка 1\nСтрока 2');
  await expect(preview.locator(visual(cover))).toHaveCSS('clip-path', 'inset(-160px 144px -160px -330px)');
  await page.setViewportSize({ width: 1400, height: 900 });
  await preview.getByRole('button', { name: 'Дальше' }).click();
  await expect(preview).toContainText('Другой экран');
  await page.getByRole('button',{name:'Назад',exact:true}).click();
  await expect(preview.locator(visual(button))).toBeVisible();
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await expect(design.locator(visual(input))).toHaveAttribute('data-selected', 'true');
  await expect(design.locator(`${visual(frame)} > .visual-surface`)).toHaveCSS('background-color', 'rgb(18, 60, 72)');
  await page.locator(`#screens .screen-select[data-screen-id="${model.other}"]`).click();
  await expect(design.locator(visual(model.otherLabel))).toBeVisible();
  await page.locator(`#screens .screen-select[data-screen-id="${screen}"]`).click();
  await expect(design.locator(`${visual(frame)} > .visual-surface`)).toHaveCSS('background-color', 'rgb(18, 60, 72)');
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expect(field).toHaveValue('Пример');
  await expect(light).toHaveAttribute('aria-pressed', 'false');
  await expect(dark).toHaveAttribute('aria-pressed', 'true');
  expect(await read('document.json')).toEqual(before);
  expect(await read(`document.json?versionId=${saved.versionId}`)).toEqual(savedSnapshot);
  expect((await read('pages')).revision).toBe(saved.revision);
});

test('paginates both snapshots, discards a delayed screen, and reports a failed asset read', async ({ page, request }) => {
  const { base, documentId, screen, label, otherLabel, assetId, command, read } = await seed(request, true);
  const additionalNodes = Array.from({ length: 100 }, () => randomUUID());
  await command('edit-nodes', {
    expectedRevision: (await read('pages')).revision,
    operations: additionalNodes.map(nodeId => ({
      action: 'add', nodeId, parentId: screen, kind: 'Text', properties: { visible: flag(false) }
    }))
  });
  let release, entered;
  const gate = new Promise(resolve => { release = resolve; });
  const delayed = new Promise(resolve => { entered = resolve; });
  const offsets = { nodes: [], layout: [] };
  let delay = true;
  await page.route(`**${base}/**`, async route => {
    const url = new URL(route.request().url());
    if (url.pathname.endsWith(`/assets/${assetId}`)) return route.fulfill({ status: 500, json: { code: 'ASSET_CONTENT_UNAVAILABLE' } });
    const resource = url.pathname.split('/').at(-1);
    if (!offsets[resource] || !url.searchParams.has('offset')) return route.continue();
    offsets[resource].push(Number(url.searchParams.get('offset')));
    if (delay && resource === 'layout' && url.pathname.endsWith(`/${screen}/layout`)) {
      delay = false;
      entered();
      await gate;
    }
    await route.continue().catch(() => {});
  });
  await openScreen(page, documentId);
  await delayed;
  await page.locator('#screens button.screen-select').nth(1).click();
  const canvas = page.locator('#screen-boundary');
  await expect(canvas.locator(visual(otherLabel))).toHaveText('Другой экран');
  release();
  await expect(canvas.locator(visual(label))).toHaveCount(0);
  await page.locator('#screens button.screen-select').first().click();
  await expect(canvas.locator(visual(label))).toHaveText(plainText);
  expect(offsets.nodes.some(offset => offset > 0)).toBe(true);
  expect(offsets.layout.some(offset => offset > 0)).toBe(true);
  await expect(canvas.locator(visual(additionalNodes.at(-1)))).toBeAttached();
  await expect(page.locator('#diagnostics-trigger')).toHaveAccessibleName(/Ошибки экрана:/);
  await page.locator('#diagnostics-trigger').click();
  await expect(page.locator('#design-render-diagnostics')).toContainText('Не удалось загрузить изображение');
  await page.keyboard.press('Escape');
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const liveText = page.locator(`#preview-viewport ${visual(label)}`);
  await expect(liveText).toHaveText(plainText);
  await command('set-node-property', { nodeId: label, property: 'text', value: text('Изменено в общей ревизии') });
  await expect(liveText).toHaveText('Изменено в общей ревизии');
});


const shadow = (offsetX, offsetY, blurRadius, spreadRadius, red, green, blue, alpha = 255) =>
  ({ type: 'shadow', offsetX, offsetY, blurRadius, spreadRadius, color: { red, green, blue, alpha } });

test('shadow is shared by Design and Preview, uses effective corner radius and does not change bounds or hit area', async ({ page, request }) => {
  const { documentId, screen, other, image, command, read } = await seed(request, true);
  const button = randomUUID();
  await command('add-node', { nodeId: button, parentId: screen, kind: 'Button',
    properties: { ...geometry(60, 100, 100, 40), cornerRadius: number(12), text: text('Next') } });
  await command('create-scenario', { scenario: { id: randomUUID(), screenId: screen, nodeId: button, event: 0,
    actions: [{ type: 'navigate', screenId: other }] } });
  const before = await read('screens/' + screen + '/layout');
  const effect = shadow(0, 10, 8, 4, 15, 23, 42);
  await command('set-node-property', { nodeId: button, property: 'shadow', value: effect });
  await command('set-node-property', { nodeId: image, property: 'shadow', value: effect });
  const after = await read('screens/' + screen + '/layout');
  expect(after.boxes).toEqual(before.boxes);
  expect(after.diagnostics).toEqual(before.diagnostics);
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  const design = page.locator('#screen-boundary');
  const designButton = design.locator(visual(button));
  const expected = 'rgb(15, 23, 42) 0px 10px 8px 4px';
  await expect(designButton).toHaveCSS('box-shadow', expected);
  await expect(designButton).toHaveCSS('border-radius', '12px');
  await expect(design.locator(visual(image))).toHaveCSS('border-radius', '0px');
  await expect(design.locator(visual(image))).toHaveCSS('box-shadow', expected);
  await expectLayout(page, '#screen-boundary', after);
  await page.locator('#zoom-in').click();
  await expect(designButton).toHaveCSS('box-shadow', expected);
  const current = await read('document.json');
  expect(current.document.nodes.find(node => node.id === button).properties.shadow).toEqual(effect);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const root = page.locator('[data-preview-screen="' + screen + '"]');
  const previewButton = root.locator(visual(button));
  await expect(previewButton).toHaveCSS('box-shadow', expected);
  await expect(previewButton).toHaveCSS('border-radius', '12px');
  const box = await previewButton.boundingBox();
  const outside = { x: box.x + box.width / 2, y: box.y + box.height + 5 };
  expect(await page.evaluate(({ x, y }) => document.elementFromPoint(x, y)?.closest('[data-visual-node]')?.dataset.visualNode, outside)).not.toBe(button);
  await page.mouse.click(outside.x, outside.y);
  await expect(root).toBeVisible();
  await root.getByRole('button', { name: 'Next' }).click();
  await expect(page.locator('[data-preview-screen="' + other + '"]')).toBeVisible();
});

// Read pixels from a deterministic screenshot without modifying the rendered document.
async function assertPixels(page, root, name, samples) {
  const png = await root.screenshot({ animations: 'disabled', scale: 'css' });
  await test.info().attach(name, { body: png, contentType: 'image/png' });
  const colors = await page.evaluate(async ({ bytes, samples }) => {
    const bitmap = await createImageBitmap(new Blob([Uint8Array.from(bytes)], { type: 'image/png' }));
    const canvas = new OffscreenCanvas(bitmap.width, bitmap.height);
    const context = canvas.getContext('2d');
    context.drawImage(bitmap, 0, 0);
    return samples.map(([x, y]) => [...context.getImageData(x, y, 1, 1).data]);
  }, { bytes: [...png], samples: samples.map(([x, y]) => [x, y]) });
  expect(colors).toEqual(samples.map(([, , color]) => color));
}

test('own Overflow.Clip does not clip its own shadow', async ({ page, request }) => {
  const { documentId, screen, command } = await seed(request, true);
  const frame = randomUUID();
  await command('add-node', { nodeId: frame, parentId: screen, kind: 'Frame',
    properties: { ...geometry(50, 80, 100, 80), overflow: option('Clip'), backgroundColor: rgba(255, 255, 255),
      cornerRadius: number(8), shadow: shadow(0, 0, 0, 12, 0, 0, 0) } });
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  await expect(page.locator('#screen-boundary ' + visual(frame))).toHaveCSS('box-shadow', 'rgb(0, 0, 0) 0px 0px 0px 12px');
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const root = page.locator('[data-preview-screen="' + screen + '"]');
  await expect(root.locator(visual(frame) + ' > .visual-children')).toHaveCSS('overflow', 'clip');
  await assertPixels(page, root, 'Own Clip and own shadow', [
    [44, 120, [0, 0, 0, 255]], [30, 120, [255, 255, 255, 255]]
  ]);
});

test('ancestor Overflow.Clip clips child shadow while Visible lets it paint outside', async ({ page, request }) => {
  const { documentId, screen, command } = await seed(request, true);
  const parent = randomUUID(), child = randomUUID();
  await command('add-node', { nodeId: parent, parentId: screen, kind: 'Frame',
    properties: { ...geometry(50, 80, 100, 80), overflow: option('Clip'), backgroundColor: rgba(255, 255, 255) } });
  await command('add-node', { nodeId: child, parentId: parent, kind: 'Button',
    properties: { ...geometry(80, 20, 40, 40), shadow: shadow(0, 0, 0, 12, 255, 0, 0) } });
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const root = page.locator('[data-preview-screen="' + screen + '"]');
  await expect(root.locator(visual(child))).toHaveCSS('box-shadow', 'rgb(255, 0, 0) 0px 0px 0px 12px');
  await assertPixels(page, root, 'Parent Clip and child shadow', [
    [145, 94, [255, 0, 0, 255]], [155, 94, [255, 255, 255, 255]]
  ]);
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await command('set-node-property', { nodeId: parent, property: 'overflow', value: option('Visible') });
  await expect(page.locator('#screen-boundary ' + visual(parent) + ' > .visual-children')).toHaveCSS('overflow', 'visible');
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expect(root.locator(visual(parent))).toHaveCSS('overflow', 'visible');
  await assertPixels(page, root, 'Parent Visible and child shadow', [
    [145, 94, [255, 0, 0, 255]], [155, 94, [255, 0, 0, 255]]
  ]);
});


test('basic graphics use the same visual surface in Design and Preview', async ({ page, request }) => {
  const { documentId, screen, image, command } = await seed(request, true);
  const ellipse = randomUUID(), line = randomUUID(), icon = randomUUID();
  await command('add-node', { nodeId: ellipse, parentId: screen, kind: 'Ellipse', properties: {
    ...geometry(40, 90, 100, 60), rotation: number(25), borderWidth: number(3),
    borderPattern: option('Dashed'), borderColor: rgba(0, 0, 0),
    linearGradient: { type: 'linearGradient', angle: 90, stops: [
      { position: 0, color: { red: 255, green: 0, blue: 0, alpha: 255 } },
      { position: 1, color: { red: 0, green: 0, blue: 255, alpha: 128 } }
    ] }
  } });
  await command('add-node', { nodeId: line, parentId: screen, kind: 'Line', properties: {
    ...geometry(160, 130, 100, 20), endArrow: option('Filled'), startArrow: option('Open'),
    borderPattern: option('Dotted')
  } });
  await command('add-node', { nodeId: icon, parentId: screen, kind: 'Icon', properties: {
    ...geometry(280, 140, 32, 32), iconName: text('circle')
  } });
  await command('set-node-property', { nodeId: image, property: 'imageClip', value: option('Ellipse') });
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  async function check(root) {
    await expect(root.locator(visual(ellipse))).toHaveCSS('transform', /matrix/);
    await expect(root.locator(visual(line)).locator('svg')).toBeVisible();
    await expect(root.locator(visual(icon)).locator('svg')).toBeVisible();
  }
  await check(page.locator('#screen-boundary'));
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await check(page.locator(`#preview-viewport [data-preview-screen="${screen}"]`));
});


test('space distribution is editable on the main axis and shared by Design and Preview', async ({ page, request }) => {
  const { base, documentId, screen, command, read } = await seed(request, true);
  const frame = randomUUID(), children = [randomUUID(), randomUUID(), randomUUID()];
  await command('add-node', { nodeId: frame, parentId: screen, kind: 'Frame', properties: {
    ...geometry(24, 24, 220, 220), layout: option('Horizontal'), mainAlignment: option('Start'), crossAlignment: option('Start'),
    paddingLeft: number(10), paddingRight: number(10), paddingTop: number(10), paddingBottom: number(10), gap: number(10)
  } });
  for (const nodeId of children)
    await command('add-node', { nodeId, parentId: frame, kind: 'Frame', properties: geometry(0, 0, 20, 20) });
  const denied = await request.post(base + '/commands/set-node-property', {
    headers: { Authorization: `Bearer ${bearer}` },
    data: { commandId: randomUUID(), nodeId: frame, property: 'crossAlignment', value: option('SpaceBetween') }
  });
  expect(denied.status()).toBe(400);
  await command('set-node-property', { nodeId: frame, property: 'mainAlignment', value: option('SpaceEvenly') });
  const apiLayout = await read(`screens/${screen}/layout`);
  expect(children.map(id => apiLayout.boxes.find(box => box.objectId === id).bounds.x)).toEqual([64, 124, 184]);
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  const design = page.locator('#screen-boundary');
  await page.locator(`#layers [data-id="${frame}"] > .layer-label`).click();
  const inspector = page.locator('#visual-inspector');
  const main = inspector.getByRole('combobox', { name: 'Выравнивание вдоль оси', exact: true });
  const cross = inspector.getByRole('combobox', { name: 'Выравнивание поперёк оси', exact: true });
  await expect(main.locator('option')).toHaveText(['Start', 'Center', 'End', 'SpaceBetween', 'SpaceAround', 'SpaceEvenly']);
  await expect(cross.locator('option')).toHaveText(['Start', 'Center', 'End']);
  const layoutPath = `screens/${screen}/layout`;
  for (const [mode, offsets] of [['SpaceBetween', [10, 100, 190]], ['SpaceAround', [30, 100, 170]], ['SpaceEvenly', [40, 100, 160]]]) {
    await main.selectOption(mode);
    await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
    for (const [i, id] of children.entries())
      await expect(design.locator(visual(id))).toHaveCSS('left', offsets[i] + 'px');
    const layout = await read(layoutPath);
    expect(children.map(id => layout.boxes.find(box => box.objectId === id).bounds.x)).toEqual(offsets.map(x => x + 24));
    await expectLayout(page, '#screen-boundary', layout);
  }
  await inspector.getByRole('combobox', { name: 'Компоновка', exact: true }).selectOption('Vertical');
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  await expect(design.locator(visual(children[0]))).toHaveCSS('top', '40px');
  const layout = await read(layoutPath);
  expect(children.map(id => layout.boxes.find(box => box.objectId === id).bounds.y)).toEqual([64, 124, 184]);
  await expectLayout(page, '#screen-boundary', layout);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = `#preview-viewport [data-preview-screen="${screen}"]`;
  await expect(page.locator(preview).locator(visual(children[0]))).toHaveCSS('top', '40px');
  await expectLayout(page, preview, layout);
});


test('wrap layout settings persist and Design and Preview use the same rows', async ({ page, request }) => {
  const { documentId, screen, command, read } = await seed(request, true);
  const frame = randomUUID(), children = [randomUUID(), randomUUID(), randomUUID()];
  await command('add-node', { nodeId: frame, parentId: screen, kind: 'Frame', properties: {
    ...geometry(24, 24, 110, 150), layout: option('Horizontal'), gap: number(10),
    paddingLeft: number(5), paddingRight: number(5), paddingTop: number(5)
  } });
  for (const nodeId of children)
    await command('add-node', { nodeId, parentId: frame, kind: 'Frame', properties: geometry(0, 0, 45, 20) });
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  await page.locator(`#layers [data-id="${frame}"] > .layer-label`).click();
  const inspector = page.locator('#visual-inspector');
  const wrap = inspector.getByRole('checkbox', { name: 'Перенос элементов', exact: true });
  await expect(wrap).not.toBeChecked();
  await wrap.check();
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  const gap = inspector.getByRole('spinbutton', { name: 'Между рядами', exact: true });
  await gap.fill('7');
  await gap.press('Tab');
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  const layout = await read(`screens/${screen}/layout`);
  expect(children.map(id => layout.boxes.find(box => box.objectId === id).bounds.y)).toEqual([29, 29, 56]);
  const snapshot = await read('document.json');
  const properties = snapshot.document.nodes.find(node => node.id === frame).properties;
  expect(properties.layoutWrap).toEqual(flag(true));
  expect(properties.lineGap).toEqual(number(7));
  expect(properties.width).toEqual(number(110));
  await expectLayout(page, '#screen-boundary', layout);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expectLayout(page, `#preview-viewport [data-preview-screen="${screen}"]`, layout);
});

test('Grid track settings and explicit placement persist and match Preview', async ({ page, request }) => {
  const { documentId, screen, command, read } = await seed(request, true);
  const frame = randomUUID(), children = [randomUUID(), randomUUID(), randomUUID()];
  await command('add-node', { nodeId: frame, parentId: screen, kind: 'Frame', properties: {
    ...geometry(24, 24, 200, 150), layout: option('Grid'), gridColumns: text('Fixed:60, Fill:1'),
    gridRows: text('Fixed:30'), gridColumnGap: number(10), gridRowGap: number(5)
  } });
  for (const nodeId of children)
    await command('add-node', { nodeId, parentId: frame, kind: 'Frame', properties: geometry(0, 0, 20, 20) });
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  await page.locator(`#layers [data-id="${frame}"] > .layer-label`).click();
  const inspector = page.locator('#visual-inspector');
  const columns = inspector.getByRole('spinbutton', { name: 'Столбцы Grid 1 размер/вес', exact: true });
  await expect(columns).toHaveValue('60');
  await columns.fill('80');
  await columns.press('Tab');
  await expect.poll(async()=> (await read('document.json')).document.nodes.find(n=>n.id===frame).properties.gridColumns.value).toBe('Fixed:80, Fill:1');
  await expect(page.locator(`#screen-boundary ${visual(frame)} .canvas-grid-track`)).toHaveCount(4);
  await page.locator(`#layers [data-id="${children[1]}"] > .layer-label`).click();
  const row = inspector.getByRole('spinbutton', { name: 'Строка (0 — авто)', exact: true });
  await row.fill('1');
  await row.press('Tab');
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  const column = inspector.getByRole('spinbutton', { name: 'Столбец (0 — авто)', exact: true });
  await column.fill('1');
  await column.press('Tab');
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  const layout = await read(`screens/${screen}/layout`);
  expect(children.map(id => layout.boxes.find(box => box.objectId === id).bounds.x)).toEqual([114, 24, 24]);
  expect(children.map(id => layout.boxes.find(box => box.objectId === id).bounds.y)).toEqual([24, 24, 59]);
  const snapshot = await read('document.json');
  expect(snapshot.document.nodes.find(node => node.id === frame).properties.gridColumns).toEqual(text('Fixed:80, Fill:1'));
  expect(snapshot.document.nodes.find(node => node.id === children[1]).properties.gridRow).toEqual(number(1));
  expect(snapshot.document.nodes.find(node => node.id === children[1]).properties.gridColumn).toEqual(number(1));
  await expectLayout(page, '#screen-boundary', layout);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expectLayout(page, `#preview-viewport [data-preview-screen="${screen}"]`, layout);
});


test('Grid Advanced drags spanning cells, rejects an occupied area and resizes Fixed tracks', async ({page,request})=>{
  const {documentId,screen,command,read}=await seed(request,true);
  const frame=randomUUID(),wide=randomUUID(),blocker=randomUUID();
  await command('add-node',{nodeId:frame,parentId:screen,kind:'Frame',properties:{
    ...geometry(24,100,180,120),layout:option('Grid'),gridColumns:text('Fixed:60, Fixed:60, Fixed:60'),gridRows:text('Fixed:40, Fixed:40')
  }});
  await command('add-node',{nodeId:wide,parentId:frame,kind:'Frame',properties:{
    ...geometry(0,0,20,20),gridRow:number(1),gridColumn:number(1),gridColumnSpan:number(2)
  }});
  await command('add-node',{nodeId:blocker,parentId:frame,kind:'Frame',properties:{
    ...geometry(0,0,20,20),gridRow:number(2),gridColumn:number(1)
  }});
  await page.setViewportSize({width:1400,height:900});
  await openScreen(page,documentId);
  const layer=id=>page.locator(`#layers [data-id="${id}"] > .layer-label`);
  const canvas=id=>page.locator(`#screen-boundary ${visual(id)}`);
  const frameRow=page.locator(`#layers [data-id="${frame}"]`);
  await expect(frameRow).toBeVisible();
  if(await frameRow.getAttribute('aria-expanded')==='false')await frameRow.press('ArrowRight');
  await expect(frameRow).toHaveAttribute('aria-expanded','true');
  await layer(wide).click();
  await expect(canvas(wide)).toHaveAttribute('data-selected','true');
  const property=async(id,name)=>(await read('document.json')).document.nodes.find(n=>n.id===id).properties[name]?.value;
  const parentRect=await canvas(frame).boundingBox();
  const scale=parentRect.width/180;
  const drag=async(row,column,valid)=>{
    const source=await canvas(wide).boundingBox();
    await page.mouse.move(source.x+source.width/2,source.y+source.height/2);
    await page.mouse.down();
    await page.mouse.move(parentRect.x+(column-.5)*60*scale,parentRect.y+(row-.5)*40*scale,{steps:10});
    await expect(page.locator('.canvas-grid-drop')).toHaveAttribute('data-valid',String(valid));
    await page.mouse.up();
  };
  await drag(2,2,true);
  await expect.poll(()=>property(wide,'gridRow')).toBe(2);
  await expect.poll(()=>property(wide,'gridColumn')).toBe(2);
  await expect.poll(()=>property(wide,'gridColumnSpan')).toBe(2);
  await expect(page.locator('#visual-inspector').getByRole('spinbutton',{name:'Столбец (0 — авто)',exact:true})).toHaveValue('2');
  await drag(2,1,false);
  expect(await property(wide,'gridColumn')).toBe(2);
  await layer(frame).click();
  const handle=canvas(frame).locator('[data-grid-axis="column"][data-grid-index="0"]');
  await expect(handle).toBeVisible();
  const h=await handle.boundingBox();
  await page.mouse.move(h.x+h.width/2,h.y+h.height/4);
  await page.mouse.down();
  await page.mouse.move(h.x+h.width/2+10*scale,h.y+h.height/4,{steps:10});
  await page.mouse.up();
  await expect.poll(async()=>Number((await property(frame,'gridColumns')).split(',')[0].split(':')[1])).toBeCloseTo(70,0);
  const layout=await read(`screens/${screen}/layout`);
  await expectLayout(page,'#screen-boundary',layout);
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  await expectLayout(page,`#preview-viewport [data-preview-screen="${screen}"]`,layout);
});


test('Preview fits an oversized screen without clipping and Actual size scrolls without changing runtime state', async ({ page, request }) => {
  const { documentId, screen, command, read } = await seed(request, true, { width: 1440, height: 1080 });
  const frame = randomUUID(), field = randomUUID();
  await command('add-node', { nodeId: frame, parentId: screen, kind: 'Frame', properties: geometry(0, 0, 1440, 1080) });
  await command('add-node', { nodeId: field, parentId: frame, kind: 'TextInput', properties: {
    ...geometry(1180, 1012, 200, 36), value: text('Initial'), placeholder: text('Bottom field')
  } });
  const revision = (await read('pages')).revision;
  await page.setViewportSize({ width: 1000, height: 800 });
  await openScreen(page, documentId);
  const presentations = [];
  page.on('request', req => {
    if (req.method() === 'POST' && req.url().endsWith('/interact') && req.postDataJSON().operation === 4)
      presentations.push(req.postDataJSON().presentation);
  });
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const mode = page.getByLabel('Режим Preview'), host = page.locator('#preview-presentation');
  const viewport = page.locator('#preview-viewport'), root = viewport.locator('[data-preview-screen]');
  const bottom = viewport.locator(visual(field)).getByRole('textbox');
  // Fractional fit scales introduce rounding in IntersectionObserver's area ratio.
  const fullyVisible={ratio:1-1e-5};
  await expect(mode).toHaveValue('fit');
  await expect(root).toHaveCSS('height', '1080px');
  await expect(root).toHaveCSS('width', '1440px');
  await expect(bottom).toBeInViewport(fullyVisible);
  const sessionId = await viewport.getAttribute('data-preview-session-id');
  expect(sessionId).toBeTruthy();
  await bottom.fill('Preserved');
  await mode.focus();
  await page.setViewportSize({ width: 900, height: 700 });
  await expect.poll(async () => host.evaluate(el => {
    const screen = el.querySelector('.preview-screen').getBoundingClientRect(), available = el.getBoundingClientRect();
    return screen.width <= available.width + 1 && screen.height <= available.height + 1 &&
      screen.height < 1080 && screen.width < 1440;
  })).toBe(true);
  await expect(bottom).toBeInViewport(fullyVisible);
  await mode.selectOption('actual');
  await expect(root).toHaveCSS('height', '1080px');
  await expect.poll(async () => host.evaluate(el => [el.scrollWidth > el.clientWidth, el.scrollHeight > el.clientHeight])).toEqual([true, true]);
  await bottom.scrollIntoViewIfNeeded();
  await expect(bottom).toBeInViewport(fullyVisible);
  await expect(bottom).toHaveValue('Preserved');
  expect(presentations).toHaveLength(0);
  await mode.selectOption('responsive');
  await expect.poll(async () => root.evaluate(el => el.getBoundingClientRect().height)).toBeLessThan(1080);
  await expect(root).toHaveCSS('width', '900px');
  await expect.poll(async () => host.evaluate(el => el.scrollHeight <= el.clientHeight + 1)).toBe(true);
  const width = page.getByLabel('Ширина Responsive');
  const handle = page.getByRole('slider', {name:'Изменить ширину Preview'});
  await expect(width).toHaveValue('auto');
  await width.selectOption('390');
  await expect(root).toHaveCSS('width', '390px');
  await page.setViewportSize({width:1000,height:700});
  await expect(root).toHaveCSS('width', '390px');
  await expect.poll(async()=>host.evaluate(el=>{
    const a=el.getBoundingClientRect(),b=el.querySelector('#preview-display').getBoundingClientRect();
    return Math.abs((a.left+a.right)-(b.left+b.right))<=2;
  })).toBe(true);
  const grip=await handle.boundingBox();
  await page.mouse.move(grip.x+grip.width/2,grip.y+grip.height/2);
  await page.mouse.down();
  await page.mouse.move(grip.x+grip.width/2+40,grip.y+grip.height/2,{steps:8});
  await page.mouse.up();
  await expect(root).toHaveCSS('width', '470px');
  await expect(width).toHaveValue('470');
  await handle.focus();
  await page.keyboard.press('ArrowRight');
  await expect(root).toHaveCSS('width', '480px');
  await width.selectOption('1920');
  await expect(root).toHaveCSS('width', '1920px');
  await width.selectOption('auto');
  await expect(root).toHaveCSS('width', '1000px');
  await mode.selectOption('fit');
  await expect(width).toHaveCount(0);
  await expect(handle).toHaveCount(0);
  await expect(root).toHaveCSS('height', '1080px');
  await expect(bottom).toBeInViewport(fullyVisible);
  await expect(bottom).toHaveValue('Preserved');
  await expect(viewport).toHaveAttribute('data-preview-session-id', sessionId);
  expect((await read('pages')).revision).toBe(revision);
});

test('plain Text typography, line limits and logical direction persist and render in both modes', async ({ page, request }) => {
  const { documentId, label, command, read } = await seed(request, true);
  const content = 'السعر 111\nSecond line\nThird line';
  await command('set-node-properties', { nodeId: label, properties: {
    text: text(content), width: number(220), height: number(80),
    textDirection: option('Auto'), digitWidth: option('Tabular'),
    wrap: flag(true), breakLongWords: flag(false), maxLines: number(2),
    textOverflow: option('Ellipsis')
  }});
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  const design = page.locator('#screen-boundary').locator(visual(label)).locator('.visual-surface');
  const assertAppearance = async surface => {
    await expect(surface).toHaveAttribute('dir', 'auto');
    await expect(surface).toHaveCSS('direction', 'rtl');
    await expect(surface).toHaveCSS('font-variant-numeric', 'tabular-nums');
    await expect(surface).toHaveCSS('overflow-wrap', 'normal');
    await expect(surface).toHaveCSS('-webkit-line-clamp', '2');
    await expect(surface).toHaveCSS('max-height', '40px');
    // Clamping is presentation only, never a rewrite of the document string.
    expect(await surface.textContent()).toBe(content);
  };
  await assertAppearance(design);
  await page.locator('#layers [data-id="'+label+'"] > .layer-label').click();
  const inspector = page.locator('#visual-inspector');
  await inspector.locator('[data-inspector-section=text] > details.inspector-group-details > summary').click();
  const digits = inspector.getByRole('combobox', { name: 'Ширина цифр', exact: true });
  await expect(digits).toHaveValue('Tabular');
  await digits.selectOption('Proportional');
  await expect(design).toHaveCSS('font-variant-numeric', 'proportional-nums');
  await digits.selectOption('Tabular');
  await assertAppearance(design);
  const stored = await read('document.json');
  const properties = stored.document.nodes.find(node => node.id === label).properties;
  expect(properties.text).toEqual(text(content));
  expect(properties.maxLines).toEqual(number(2));
  expect(properties.digitWidth).toEqual(option('Tabular'));
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await assertAppearance(page.locator('#preview-viewport').locator(visual(label)).locator('.visual-surface'));
});

test('native graphic effects preserve layout and shared preview rendering', async ({ page, request }) => {
  const { documentId, screen, image, command, read } = await seed(request, true);
  const frame = randomUUID(), child = randomUUID(), ellipse = randomUUID();
  await command('add-node', { nodeId: randomUUID(), parentId: screen, kind: 'Frame',
    properties: { ...geometry(20, 100, 140, 130), backgroundColor: rgba(0,0,0) } });
  await command('add-node', { nodeId: frame, parentId: screen, kind: 'Frame',
    properties: { ...geometry(80, 120, 160, 80), cornerRadius: number(12), backgroundColor: rgba(255,255,255,64) } });
  await command('add-node', { nodeId: child, parentId: frame, kind: 'Text',
    properties: { ...geometry(16, 20, 120, 30), text: text('Sharp label') } });
  await command('add-node', { nodeId: ellipse, parentId: screen, kind: 'Ellipse',
    properties: { ...geometry(260, 140, 80, 80), backgroundColor: rgba(160,0,0) } });
  const before = await read('screens/' + screen + '/layout');
  const inner = shadow(0, 2, 4, 0, 0, 0, 0, 128);
  await command('set-node-properties', { nodeId: frame, properties: {
    backgroundBlur: number(12), innerShadow: inner } });
  await command('set-node-properties', { nodeId: ellipse, properties: {
    layerBlur: number(4), blendMode: option('Multiply') } });
  await command('set-node-properties', { nodeId: image, properties: {
    fit: option('Cover'), focalX: number(.75), focalY: number(.25) } });
  expect((await read('screens/' + screen + '/layout')).boxes).toEqual(before.boxes);
  await page.setViewportSize({ width: 1400, height: 900 });
  await openScreen(page, documentId);
  async function check(root) {
    await expect(root.locator(visual(frame))).toHaveCSS('backdrop-filter', 'blur(12px)');
    await expect(root.locator(visual(frame))).toHaveCSS('border-radius', '12px');
    await expect(root.locator(visual(frame) + ' > .visual-surface')).toHaveCSS('box-shadow', /rgba\(0, 0, 0, 0\.5[0-9]*\) 0px 2px 4px 0px inset/);
    await expect(root.locator(visual(child))).toHaveCSS('filter', 'none');
    await expect(root.locator(visual(ellipse))).toHaveCSS('filter', 'blur(4px)');
    await expect(root.locator(visual(ellipse))).toHaveCSS('mix-blend-mode', 'multiply');
    await expect(root.locator(visual(image) + ' > img')).toHaveCSS('object-position', '75% 25%');
  }
  await check(page.locator('#screen-boundary'));
  await page.locator('#layers [data-id="'+frame+'"] > .layer-label').click();
  const inspector = page.locator('#visual-inspector');
  await inspector.locator('[data-inspector-section=effects] > details.inspector-group-details > summary').click();
  await expect(inspector.getByRole('spinbutton',{name:'Размытие фона',exact:true})).toHaveValue('12');
  await expect(inspector.locator('[data-effect-kind="innerShadow"]').getByRole('spinbutton',{name:'Внутренняя тень: X',exact:true})).toHaveValue('0');
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = page.locator('[data-preview-screen="' + screen + '"]');
  await check(preview);
  const bytes = [...await preview.screenshot({ animations: 'disabled', scale: 'css' })];
  const [outside, nearEdge, farInside] = await page.evaluate(async bytes => {
    const bitmap = await createImageBitmap(new Blob([Uint8Array.from(bytes)], {type:'image/png'}));
    const canvas = new OffscreenCanvas(bitmap.width, bitmap.height);
    const ctx = canvas.getContext('2d'); ctx.drawImage(bitmap, 0, 0);
    return [[155,110],[159,185],[110,185]].map(([x,y])=>ctx.getImageData(x,y,1,1).data[0]);
  },bytes);
  expect(outside).toBe(0);
  expect(farInside).toBeLessThan(110);
  expect(nearEdge).toBeGreaterThan(farInside+25);
  expect(nearEdge).toBeLessThan(230);
});
