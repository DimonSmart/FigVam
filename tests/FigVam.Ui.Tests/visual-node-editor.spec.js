const { openCreateDocument } = require('./home-dialogs');
const {openImport,closeImport,pickAsset}=require('./image-library-helpers');
const { test, expect, bearer } = require('./fixtures');
const { show, openSize} = require('./ui-panels');
const { exposeFrontendModules, importFrontendModule } = require('./frontend-modules');
const { randomUUID } = require('node:crypto');

const headers = { Authorization: `Bearer ${bearer}` };
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGP4z8DA8J8BAAf/Af8Bf4mnAAAAAElFTkSuQmCC', 'base64');
const number = value => ({ type: 'number', value });
const color = (red, green, blue, alpha = 255) => ({ type: 'color', red, green, blue, alpha });

async function login(page) {
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
}

async function post(request, path, data) {
  const response = await request.post(path, { headers, data });
  expect(response.ok(), `${path}: ${await response.text()}`).toBeTruthy();
  return response.json();
}

async function seedText(request) {
  const documentId = randomUUID(), pageId = randomUUID(), screenId = randomUUID(), nodeId = randomUUID(), tokenId = randomUUID();
  const base = `/api/v1/documents/${documentId}`;
  const command = (name, data) => post(request, `${base}/commands/${name}`, { commandId: randomUUID(), ...data });
  await post(request, '/api/v1/documents', { documentId, name: 'Typed inspector' });
  await command('add-page', { pageId });
  await command('add-screen', { pageId, screenId, dimensions: { width: 800, height: 600 } });
  await command('add-node', { nodeId, parentId: screenId, kind: 'Text' });
  await command('add-token', { tokenId, name: 'Ink', type: 0, values: {
    Light: { expression: 'literal', value: color(20, 40, 60) },
    Dark: { expression: 'literal', value: color(220, 230, 240) }
  } });
  return { documentId, screenId, nodeId, tokenId, base };
}

async function addFromPalette(page, kind) {
  await show(page, 'layers');
  await show(page, 'palette'); await page.getByLabel('Вид элемента').selectOption(kind);
  const result = page.waitForResponse(response => response.url().endsWith('/commands/add-node'));
  await page.locator('#visual-add').press('Enter');
  const response = await result;
  expect(response.ok(), await response.text()).toBeTruthy();
  const { nodeId } = await response.json();
  const row = page.locator(`[role=treeitem][data-id="${nodeId}"]`);
  await expect(row).toHaveAttribute('aria-selected', 'true');
  return { nodeId, row, body: response.request().postDataJSON() };
}

async function readNodes(request, base, screenId) {
  const response = await request.get(`${base}/nodes?screenId=${screenId}&fields=kind,parentId,properties`, { headers });
  expect(response.ok(), await response.text()).toBeTruthy();
  return (await response.json()).items;
}

test('palette uploads an image, rejects invalid content, and creates the original kinds and lists new primitives', async ({ page, request }) => {
  await page.goto('/');
  await login(page);
  await openCreateDocument(page); await page.getByLabel('Имя нового документа').fill('Palette');
  await page.getByRole('button', { name: 'Создать документ', exact: true }).click();
  await expect(page).toHaveURL(/\/documents\/[a-f0-9-]+$/);
  const base = `/api/v1${new URL(page.url()).pathname}`;
  await page.getByRole('button', { name: 'Создать страницу' }).click();
  await show(page, 'screen'); await openSize(page,'#screen-create'); await page.getByLabel('Ширина экрана').fill('800');
  await page.getByLabel('Высота экрана').fill('600');
  await page.getByRole('button', { name: 'Создать экран' }).click();
  // Wait until the asynchronous screen creation has selected the new screen.
  // Otherwise the upload form correctly refuses submission without a screen.
  await expect(page.locator('#open-preview')).toBeEnabled();
  const upload=await openImport(page);
  await upload.setInputFiles({ name: 'invalid.png', mimeType: 'image/png', buffer: Buffer.from('invalid') });
  await expect(page.locator('.asset-import-dialog [data-upload-status="error"]')).toHaveCount(1);
  const uploadResponse = page.waitForResponse(response => response.request().method() === 'PUT' && response.url().includes('/assets/'));
  await upload.setInputFiles({ name: 'image.png', mimeType: 'image/png', buffer: png });
  const uploaded=await uploadResponse;
  expect(uploaded.ok(),await uploaded.text()).toBeTruthy();
  const assetId=new URL(uploaded.url()).pathname.split('/').pop();
  await expect(page.locator('.asset-import-dialog [data-upload-status="done"]')).toHaveCount(1);
  await closeImport(page);
  await show(page, 'palette');
  const kindPicker = page.getByLabel('Вид элемента');
  await expect.poll(() => kindPicker.locator('option').allTextContents()).toEqual(expect.arrayContaining([
    'Frame', 'Group', 'Text', 'Button', 'TextInput', 'Checkbox', 'RadioButton', 'Switch', 'Select', 'ComboBox',
    'Slider', 'NumericInput', 'ProgressBar', 'DatePicker', 'TimePicker', 'ColorPicker', 'Image', 'Ellipse', 'Line', 'Icon'
  ]));
  const search=page.getByLabel('Поиск по типу элемента');
  expect(await kindPicker.locator('optgroup').first().locator('option').allTextContents()).toEqual(['Frame','Text','Button','TextInput','Image','Checkbox']);
  await search.fill('slide');
  await expect(kindPicker.locator('option')).toHaveText(['Frame','Slider']);
  await search.press('Enter');
  await expect(kindPicker).toHaveValue('Frame');
  await search.fill('unknown');
  await expect(page.locator('#visual-palette').getByRole('status',{name:''}).filter({hasText:'Ничего не найдено'})).toBeVisible();
  await search.clear();
  await expect(page.locator('#visual-palette-status')).toContainText('240 × 160');
  const frame = await addFromPalette(page, 'Frame');
  const screenId = frame.body.parentId;
  const text = await addFromPalette(page, 'Text');
  expect(text.body.parentId).toBe(frame.nodeId);
  await expect(page.locator('#visual-add')).toBeDisabled();
  await expect(page.locator('#visual-palette-status')).toContainText('не допускает дочерние');
  await frame.row.press('Enter');
  const button = await addFromPalette(page, 'Button');
  await frame.row.press('Enter');
  const input = await addFromPalette(page, 'TextInput');
  await frame.row.press('Enter');
  await kindPicker.selectOption('Image');
  await expect(page.locator('#visual-add')).toBeEnabled();
  await pickAsset(page,page.locator('#visual-palette').getByRole('button',{name:'Ассет',exact:true}),assetId);
  const image = await addFromPalette(page, 'Image');
  expect(image.body.properties).toEqual({ asset: { type: 'asset', assetId } });
  await expect(page.locator('#visual-inspector').getByRole('button', { name: 'Ассет', exact: true })).toHaveAttribute('data-asset-id',assetId);
  const nodes = await readNodes(request, base, screenId);
  expect(nodes.map(node => [node.id, node.kind, node.parentId])).toEqual([
    [frame.nodeId, 'Frame', screenId], [text.nodeId, 'Text', frame.nodeId],
    [button.nodeId, 'Button', frame.nodeId], [input.nodeId, 'TextInput', frame.nodeId], [image.nodeId, 'Image', frame.nodeId]
  ]);
  await expect(page.locator(`[data-visual-node="${image.nodeId}"] img`)).toBeVisible();
  const inspector = page.locator('#visual-inspector');
  await inspector.getByRole('button', { name: 'Очистить Ассет', exact: true }).click();
  await expect(inspector.getByRole('button', { name: 'Ассет', exact: true })).toHaveAttribute('data-asset-id','');
  await expect.poll(async () => (await readNodes(request, base, screenId)).find(n => n.id === image.nodeId).properties.asset).toBeUndefined();
  await expect(page.locator(`[data-visual-node="${image.nodeId}"] img`)).toHaveCount(0);
  await frame.row.press('Enter');
  await show(page, 'palette');
  await kindPicker.selectOption('Image');
  await expect(page.locator('#visual-palette').getByRole('button',{name:'Ассет',exact:true})).toHaveAttribute('data-asset-id','');
  const empty = await addFromPalette(page, 'Image');
  expect(empty.body.properties).toEqual({});
  await expect(page.locator(`[data-visual-node="${empty.nodeId}"] img`)).toHaveCount(0);
});

test('numeric inspector prioritizes value and range and keeps sticky settings in Advanced', async ({ page, request }) => {
  const { documentId, screenId, base } = await seedText(request);
  const nodeId = randomUUID();
  await post(request, `${base}/commands/add-node`, { commandId: randomUUID(), nodeId, parentId: screenId, kind: 'NumericInput' });
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  const inspector = page.locator('#visual-inspector');
  const value = inspector.getByLabel('Демонстрационное значение', { exact: true });
  await expect(value).toHaveValue('0');
  const order = await inspector.locator('#visual-properties').evaluate(el =>
    [...el.querySelectorAll('input, select')].map(field => field.id));
  const width = order.indexOf('visual-property-width');
  for (const name of ['value','minimum','maximum','step']) {
    const position = order.indexOf('visual-property-' + name);
    expect(position).toBeGreaterThanOrEqual(0);
    expect(position).toBeLessThan(width);
  }
  await inspector.getByText('Фокус',{exact:true}).click();
  const focusColorId = await inspector.getByRole('textbox', { name: 'Цвет рамки при фокусе', exact: true }).getAttribute('id');
  expect(order.indexOf(focusColorId)).toBeGreaterThan(width);
  const advanced = inspector.locator('details').filter({ has: page.getByText('Дополнительное позиционирование', { exact: true }) });
  const sticky=advanced.locator('#visual-property-stickyVertical');
  await expect(sticky).toBeHidden();
  await advanced.getByText('Дополнительное позиционирование', { exact: true }).click();
  await expect(sticky).toBeVisible();
  const offset = advanced.getByLabel('Отступ закрепления по вертикали', { exact: true });
  await expect(offset).toHaveCount(0);
  await sticky.selectOption('Top');
  await expect(offset).toBeVisible();
  await expect(offset).toHaveValue('0');
  await sticky.selectOption('None');
  await expect(offset).toHaveCount(0);
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  await value.fill('12');
  await value.press('Enter');
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  expect((await readNodes(request, base, screenId)).find(node => node.id === nodeId).properties.value).toEqual(number(12));
});

test('inspector applies valid properties automatically, rejects invalid values and retries a rejected edit', async ({ page, request }) => {
  const { documentId, screenId, nodeId, tokenId, base } = await seedText(request);
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  const panel = page.locator('#visual-inspector');
  const width = panel.getByLabel('Ширина', { exact: true });
  const text = panel.getByLabel('Текст', { exact: true });
  const saved = () => expect(panel.getByRole('status')).toHaveText('Свойства сохранены.');
  const properties = async () => (await readNodes(request, base, screenId))[0].properties;
  const tokenLink = () => panel.locator('.node-property--token').filter({ hasText: 'Цвет текста' })
    .getByRole('button', { name: /Привязать токен|Изменить привязку токена/ });
  await expect(panel.getByRole('button', { name: 'Сохранить свойства', exact: true })).toHaveCount(0);
  await expect(width).toHaveValue('160');
  const bodies = [];
  let reject = true;
  await page.route(`**${base}/commands/set-node-properties`, route => {
    bodies.push(route.request().postDataJSON());
    if (!reject) return route.continue();
    reject = false;
    return route.fulfill({ status: 400, json: { code: 'INVALID_PROPERTY_VALUE', property: 'width', detail: 'Тестовый отказ сервера' } });
  });
  await width.fill('-1');
  await expect(width).toHaveAttribute('aria-invalid', 'true');
  await width.press('Enter');
  expect(bodies).toHaveLength(0);
  await width.fill('224.5');
  await width.press('Enter');
  await expect(panel.getByRole('alert')).toHaveText('Ширина · Тестовый отказ сервера');
  await expect(width).toHaveValue('224.5');
  expect(await properties()).toEqual({});
  await panel.getByRole('button', { name: 'Повторить сохранение свойств', exact: true }).click();
  await saved();
  expect(await properties()).toMatchObject({ width: number(224.5) });
  const acceptedCount = bodies.length;
  await width.fill('224.5');
  await width.press('Tab');
  await saved();
  expect(bodies).toHaveLength(acceptedCount);
  await panel.getByLabel('X', { exact: true }).fill('24');
  await panel.getByLabel('X', { exact: true }).press('Enter');
  await saved();
  await text.fill('Первая строка\nВторая строка');
  await saved();
  await panel.getByRole('button', { name: 'Жирный', exact: true }).click();
  await saved();
  await panel.getByRole('checkbox', { name: 'Перенос строк' }).uncheck();
  await saved();
  await tokenLink().click();
  await panel.getByRole('dialog', { name: 'Цвет текста — дизайн-токены' }).getByRole('button', { name: /Ink/ }).click();
  await saved();
  expect(await properties()).toEqual({
    width: number(224.5), x: number(24), text: { type: 'string', value: 'Первая строка\nВторая строка' },
    textColor: { type: 'token', tokenId }, fontWeight: { type: 'enum', value: 'Bold' },
    wrap: { type: 'boolean', value: false }
  });
  expect(bodies.find(body => body.properties.x)).toMatchObject({ nodeId, expectedParentId: screenId });
  await tokenLink().click();
  await panel.getByRole('dialog', { name: 'Цвет текста — дизайн-токены' })
    .getByRole('button', { name: 'Отвязать токен' }).click();
  await saved();
  await panel.getByLabel('Цвет текста', { exact: true }).fill('#336699');
  await panel.getByRole('button', { name: 'Изменить Alpha' }).click();
  await panel.getByLabel('Цвет текста — альфа', { exact: true }).fill('128');
  await saved();
  expect((await properties()).textColor).toEqual(color(51, 102, 153, 128));
  await expect(page.locator(`[data-visual-node="${nodeId}"] .visual-surface`)).toHaveCSS('color', 'rgba(51, 102, 153, 0.5)');
});

test('an invalid border HEX draft keeps the applied color in the picker and on canvas', async ({ page, request }) => {
  const { documentId, screenId, base } = await seedText(request);
  const frameId = randomUUID();
  await post(request, `${base}/commands/add-node`, {
    commandId: randomUUID(), nodeId: frameId, parentId: screenId, kind: 'Frame',
    properties: { width: number(200), height: number(100), borderWidth: number(1), borderColor: color(60, 118, 98) }
  });
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'layers');
  await page.locator(`[role=treeitem][data-id="${frameId}"]`).press('Enter');

  const inspector = page.locator('#visual-inspector');
  const picker = inspector.getByRole('button', { name: 'Цвет рамки — палитра', exact: true });
  const swatch = picker.locator('.editor-color-swatch');
  const hex = inspector.getByLabel('Цвет рамки', { exact: true });
  const surface = page.locator(`[data-visual-node="${frameId}"] > .visual-surface`);
  await expect(swatch).toHaveCSS('background-color', 'rgb(60, 118, 98)');

  const saved = page.waitForResponse(response => response.url().endsWith('/commands/set-node-properties')
    && response.request().postDataJSON().nodeId === frameId);
  await hex.fill('#112233');
  await hex.press('Enter');
  expect((await saved).ok()).toBeTruthy();
  await expect(inspector.getByRole('status')).toHaveText('Свойства сохранены.');
  await expect(surface).toHaveCSS('border-top-color', 'rgb(17, 34, 51)');

  for (const draft of ['#11', '#ZZZZZZ']) {
    await hex.fill(draft);
    await hex.press('Tab');
    await expect(hex).toHaveValue(draft);
    await expect(hex).toHaveAttribute('aria-invalid', 'true');
    await expect(inspector.getByText('Введите цвет в формате #RRGGBB.', { exact: true })).toBeVisible();
    await expect(swatch).toHaveCSS('background-color', 'rgb(17, 34, 51)');
    await expect(surface).toHaveCSS('border-top-color', 'rgb(17, 34, 51)');
  }
  expect((await readNodes(request, base, screenId)).find(node => node.id === frameId).properties.borderColor)
    .toEqual(color(17, 34, 51));
});

test('in-page palettes edit border and one gradient stop with the existing alpha and undo', async ({ page, request }) => {
  const { documentId, screenId, base } = await seedText(request);
  const frameId = randomUUID();
  await post(request, `${base}/commands/add-node`, {
    commandId: randomUUID(), nodeId: frameId, parentId: screenId, kind: 'Frame',
    properties: { width: number(200), height: number(100), borderWidth: number(2),
      borderColor: color(60, 118, 98, 128), backgroundColor: color(205, 238, 226),
      linearGradient: { type: 'linearGradient', angle: 90, stops: [
        { position: 0, color: { red: 38, green: 49, blue: 60, alpha: 160 } },
        { position: 1, color: { red: 218, green: 229, blue: 240, alpha: 255 } }
      ] } }
  });
  const errors = [];
  page.on('console', message => {
    if (message.type() === 'error' && /violates.*Content Security Policy|refused to apply inline style/i.test(message.text()))
      errors.push(message.text());
  });
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'layers');
  await page.locator(`[role=treeitem][data-id="${frameId}"]`).press('Enter');
  const inspector = page.locator('#visual-inspector');
  const surface = page.locator(`[data-visual-node="${frameId}"] > .visual-surface`);
  const properties = async () => (await readNodes(request, base, screenId)).find(node => node.id === frameId).properties;

  const border = 'Цвет рамки — палитра';
  const trigger = inspector.getByRole('button', { name: border, exact: true });
  await trigger.click();
  const palette = page.getByRole('dialog', { name: border, exact: true });
  await expect(palette).toBeVisible();
  await expect(palette.locator('.react-colorful')).toHaveCSS('display', 'flex');
  const hue = palette.getByRole('slider', { name: 'Hue', exact: true });
  await hue.focus();
  await hue.press('ArrowRight');
  await expect.poll(async () => (await properties()).borderColor).not.toEqual(color(60, 118, 98, 128));
  expect((await properties()).borderColor.alpha).toBe(128);
  await palette.getByRole('textbox', { name: 'HEX', exact: true }).press('Escape');
  await expect(palette).not.toBeVisible();
  await expect(trigger).toBeFocused();
  await page.locator('#undo').click();
  await expect.poll(async () => (await properties()).borderColor).toEqual(color(60, 118, 98, 128));

  const original = (await properties()).linearGradient;
  const gradient = 'Цвет точки 1';
  await inspector.getByRole('button', { name: gradient, exact: true }).click();
  const hex = page.getByRole('dialog', { name: gradient, exact: true }).getByRole('textbox', { name: 'HEX', exact: true });
  await hex.fill('#ff0000');
  await hex.press('Enter');
  await expect.poll(async () => (await properties()).linearGradient.stops[0].color)
    .toEqual({ red: 255, green: 0, blue: 0, alpha: 160 });
  const changed = await properties();
  expect(changed.linearGradient.stops[1]).toEqual(original.stops[1]);
  expect(changed.backgroundColor).toEqual(color(205, 238, 226));
  await expect(surface).toHaveCSS('background-image', /rgba\(255, 0, 0, 0\.6/);
  await page.locator('#undo').click();
  await expect.poll(async () => (await properties()).linearGradient).toEqual(original);
  expect(errors).toEqual([]);
});

test('inspector displays geometry in two compact rows without rounding stored values', async ({ page, request }) => {
  const { documentId, screenId, nodeId, base } = await seedText(request);
  const geometry = { x: 60.625, y: 61.943999999999974, width: 336.60699999999997, height: 91.35400000000001 };
  await post(request, `${base}/commands/set-node-properties`, {
    commandId: randomUUID(), nodeId,
    properties: Object.fromEntries(Object.entries(geometry).map(([name, value]) => [name, number(value)]))
  });
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  const panel = page.locator('#visual-inspector');
  const rows = panel.locator('[data-inspector-section="geometry"] .node-geometry-row');
  await expect(rows).toHaveCount(2);
  await expect(rows.nth(0).locator('input')).toHaveCount(2);
  await expect(rows.nth(1).locator('input[type="number"]')).toHaveCount(2);
  await expect(rows.nth(0).locator('input').first()).toHaveAttribute('id', 'visual-property-x');
  await expect(rows.nth(0).locator('input').last()).toHaveAttribute('id', 'visual-property-y');
  await expect(rows.nth(1).locator('input[type="number"]').first()).toHaveAttribute('id', 'visual-property-width');
  await expect(rows.nth(1).locator('input[type="number"]').last()).toHaveAttribute('id', 'visual-property-height');
  const x = panel.getByLabel('X', { exact: true });
  await x.evaluate(input => { input.dataset.geometryInstance = 'retained'; });
  await rows.nth(0).evaluate(row => { row.dataset.geometryInstance = 'retained'; });
  await expect(x).toHaveValue('60.63');
  await expect(panel.getByLabel('Y', { exact: true })).toHaveValue('61.94');
  await expect(panel.getByLabel('Ширина', { exact: true })).toHaveValue('336.61');
  await expect(panel.getByLabel('Высота', { exact: true })).toHaveValue('91.35');
  const dimensions = rows.nth(1);
  await expect(dimensions.locator('.token-value-label')).toHaveText(['W', 'H']);
  // Check actual layout at both desktop sidebar widths, not just DOM presence.
  for (const viewportWidth of [1280, 1150]) {
    await page.setViewportSize({ width: viewportWidth, height: 720 });
    for (const name of ['width', 'height']) {
      const input = panel.locator('#visual-property-' + name);
      const field = input.locator('xpath=ancestor::div[contains(@class,"node-property--geometry")]');
      const link = field.locator('.token-value-link');
      await expect(input).toBeVisible();
      await expect(link).toBeVisible();
      const bounds = await field.evaluate(row => {
        const rect = element => element.getBoundingClientRect().toJSON();
        const input = row.querySelector('input[type=number]');
        return { field: rect(row), label: rect(row.querySelector('.token-value-label')),
          input: rect(input), link: rect(row.querySelector('.token-value-link')) };
      });
      expect(bounds.input.width).toBeGreaterThanOrEqual(55);
      expect(bounds.input.left).toBeGreaterThanOrEqual(bounds.label.right - 1);
      expect(bounds.input.right).toBeLessThanOrEqual(bounds.link.left + 1);
      expect(bounds.link.right).toBeLessThanOrEqual(bounds.field.right + 1);
      await input.click();
      await expect(input).toBeFocused();
      await link.click();
      await expect(field.getByRole('dialog')).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(field.getByRole('dialog')).toBeHidden();
    }
  }
  await page.setViewportSize({ width: 1280, height: 720 });
  const xLabel = panel.locator('label:has(#visual-property-x)');
  expect((await xLabel.boundingBox()).height).toBeLessThanOrEqual(35);
  expect((await readNodes(request, base, screenId))[0].properties.x.value).toBe(geometry.x);
  await x.fill('70.126');
  await x.press('Tab');
  await expect(x).toHaveValue('70.13');
  await expect(panel.getByRole('status')).toHaveText('Свойства сохранены.');
  await expect(rows).toHaveCount(2);
  await expect(x).toHaveAttribute('data-geometry-instance', 'retained');
  await expect(rows.nth(0)).toHaveAttribute('data-geometry-instance', 'retained');
  const properties = (await readNodes(request, base, screenId))[0].properties;
  expect(properties.x).toEqual(number(70.13));
  expect(properties.y).toEqual(number(geometry.y));
  expect(properties.width).toEqual(number(geometry.width));
  expect(properties.height).toEqual(number(geometry.height));
  await panel.getByLabel('Ширина', { exact: true }).fill('240.5');
  await panel.getByLabel('Ширина', { exact: true }).press('Enter');
  await expect.poll(async () => (await readNodes(request, base, screenId))[0].properties.width).toEqual(number(240.5));
  await panel.getByLabel('Высота', { exact: true }).fill('105.25');
  await panel.getByLabel('Высота', { exact: true }).press('Enter');
  await expect.poll(async () => (await readNodes(request, base, screenId))[0].properties.height).toEqual(number(105.25));
});

test('retry after a lost acknowledgement reuses the identical atomic edit', async ({ page, request }) => {
  const { documentId, screenId, nodeId, base } = await seedText(request);
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  const panel = page.locator('#visual-inspector');
  const text = panel.getByLabel('Текст', { exact: true });
  const bodies = [], revisions = [];
  await page.route(`**${base}/commands/set-node-properties`, async route => {
    bodies.push(route.request().postDataJSON());
    const response = await route.fetch();
    expect(response.ok(), await response.text()).toBeTruthy();
    revisions.push((await response.json()).revision);
    if (bodies.length === 1) await route.abort();
    else await route.fulfill({ response });
  });
  await text.fill('Сохранить один раз');
  const retry = panel.getByRole('button', { name: 'Повторить сохранение свойств', exact: true });
  await expect(retry).toBeVisible();
  await page.getByRole('link',{name:'← Документы'}).click();
  const warning=page.getByRole('alertdialog');
  await expect(warning).toContainText('Сервер не подтвердил сохранение');
  await warning.getByRole('button',{name:'Остаться'}).click();
  expect(bodies).toHaveLength(1);
  await expect(text).toHaveValue('Сохранить один раз');
  await retry.click();
  await expect(panel.getByRole('status')).toHaveText('Свойства сохранены.');
  expect(bodies).toHaveLength(2);
  expect(bodies[1]).toEqual(bodies[0]);
  expect(revisions[1]).toBe(revisions[0]);
  expect((await readNodes(request, base, screenId))[0].properties.text).toEqual({ type: 'string', value: 'Сохранить один раз' });
});

test('Viewer sees profile properties with editing controls disabled and the palette hidden', async ({ page, request }) => {
  const { documentId, nodeId } = await seedText(request);
  await page.route('**/api/v1/documents?*', async route => {
    const response = await route.fetch(), json = await response.json();
    json.items = json.items.map(item => ({ ...item, role: 'Viewer' }));
    await route.fulfill({ response, json });
  });
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  await expect(page.locator('#visual-palette')).toBeHidden();
  const panel = page.locator('#visual-inspector');
  const text = panel.getByLabel('Текст', { exact: true });
  await expect(text).toHaveValue('Text');
  await expect(text).toBeDisabled();
  await expect(panel.getByRole('button', { name: 'Сохранить свойства', exact: true })).toBeHidden();
});

test('asset upload retries the same command after a lost acknowledgement', async ({ page, request }) => {
  const { documentId, base } = await seedText(request);
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  const attempts = [];
  await page.route(`**${base}/assets/*`, async route => {
    if (route.request().method() !== 'PUT') return route.continue();
    attempts.push(route.request().url());
    const response = await route.fetch();
    expect(response.ok(), await response.text()).toBeTruthy();
    if (attempts.length === 1) await route.abort();
    else await route.fulfill({ response });
  });
  await (await openImport(page)).setInputFiles({name:'image.png',mimeType:'image/png',buffer:png});
  const retry = page.getByRole('button', { name: 'Повторить неподтверждённые операции', exact: true });
  await expect(retry).toBeVisible();
  await retry.press('Enter');
  await expect(page.locator('.asset-import-dialog [data-upload-status="done"]')).toHaveCount(1);
  await closeImport(page);
  expect(attempts).toHaveLength(2);
  expect(attempts[1]).toBe(attempts[0]);
  const assetId = new URL(attempts[0]).pathname.split('/').pop();
  await show(page, 'palette'); await show(page, 'palette'); await page.getByLabel('Вид элемента').selectOption('Image');
  await page.locator('#visual-palette').getByRole('button',{name:'Ассет',exact:true}).click();
  await expect(page.locator('.asset-picker-dialog[open] [data-asset-id="'+assetId+'"]')).toHaveCount(1);
});

test('switching documents keeps an in-flight upload isolated', async ({ page, request }) => {
  const first = await seedText(request), second = await seedText(request);
  await page.goto(`/documents/${first.documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  let release;
  const hold = new Promise(resolve => { release = resolve; });
  let accepted;
  const received = new Promise(resolve => { accepted = resolve; });
  await page.route(`**${first.base}/assets/*`, async route => {
    if (route.request().method() !== 'PUT') return route.continue();
    const response = await route.fetch();
    expect(response.ok(), await response.text()).toBeTruthy();
    accepted();
    await hold;
    await route.fulfill({ response });
  });
  await (await openImport(page)).setInputFiles({name:'image.png',mimeType:'image/png',buffer:png});
  await received;
  await page.evaluate(id => { history.pushState(null, '', `/documents/${id}`); dispatchEvent(new PopStateEvent('popstate')); }, second.documentId);
  await show(page, 'layers');
  await page.locator('#screens button.screen-select').first().click();
  release();
  await page.locator('#document-mode-library').click();
  await page.locator('#library-images').click();
  await expect(page.locator('#image-workspace .asset-gallery .asset-empty')).toContainText('В документе ещё нет изображений');
  await page.locator('#document-mode-editor').click();
  await show(page, 'palette'); await show(page, 'palette'); await page.getByLabel('Вид элемента').selectOption('Image');
  await expect(page.locator('#visual-palette').getByRole('button', { name: 'Ассет', exact: true })).toHaveAttribute('data-asset-id','');
});


test('compact numeric control binds, switches and unlinks aliases with automatic application', async ({ page, request }) => {
  const { documentId, screenId, base } = await seedText(request);
  const frameId = randomUUID(), spacingId = randomUUID(), aliasId = randomUUID(), alternateId = randomUUID();
  const command = (name, data) => post(request, base + '/commands/' + name, {
    commandId: randomUUID(), ...data
  });
  const spacing = value => ({ expression: 'literal', value: { type: 'spacing', value } });
  await command('add-node', { nodeId: frameId, parentId: screenId, kind: 'Frame',
    properties: { layout: { type: 'enum', value: 'Horizontal' } } });
  await command('add-token', { tokenId: spacingId, name: 'space.base', type: 1,
    values: { Light: spacing(12), Dark: spacing(24) } });
  await command('add-token', { tokenId: aliasId, name: 'space.alias', type: 1,
    values: { Light: { expression: 'alias', tokenId: spacingId },
      Dark: { expression: 'alias', tokenId: spacingId } } });
  await command('add-token', { tokenId: alternateId, name: 'space.small', type: 1,
    values: { Light: spacing(4), Dark: spacing(6) } });
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('[role=treeitem][data-id="' + frameId + '"]').press('Enter');

  const panel = page.locator('#visual-inspector');
  const savedStatus = panel.locator('#visual-inspector-status');
  const row = panel.locator('.node-property--token').filter({
    has: page.locator('.token-value-label', { hasText: 'Между элементами' })
  });
  const direct = row.getByRole('spinbutton', { name: 'Между элементами' });
  await expect(row.getByText('Источник')).toHaveCount(0);
  await direct.fill('7.5');
  await expect(savedStatus).toHaveText('Свойства сохранены.');
  expect((await readNodes(request, base, screenId)).find(node => node.id === frameId).properties.gap)
    .toEqual(number(7.5));

  await row.getByRole('button', { name: 'Привязать токен' }).click();
  const menu = row.getByRole('dialog', { name: 'Между элементами — дизайн-токены' });
  await menu.getByRole('searchbox', { name: 'Поиск токена' }).fill('space.alias');
  await menu.getByRole('button', { name: /space.alias/ }).click();
  await expect(row.locator('.token-value-name')).toHaveText('space.alias');
  await expect(row.locator('.token-value-resolved')).toContainText('12 px · Light');
  await expect(row.getByRole('button', { name: 'Изменить привязку токена' }))
    .toHaveAttribute('aria-pressed', 'true');
  await expect(savedStatus).toHaveText('Свойства сохранены.');
  expect((await readNodes(request, base, screenId)).find(node => node.id === frameId).properties.gap)
    .toEqual({ type: 'token', tokenId: aliasId });

  await row.getByRole('button', { name: 'Изменить привязку токена' }).click();
  await menu.getByRole('button', { name: /space.small/ }).click();
  await expect(savedStatus).toHaveText('Свойства сохранены.');
  expect((await readNodes(request, base, screenId)).find(node => node.id === frameId).properties.gap)
    .toEqual({ type: 'token', tokenId: alternateId });

  await row.getByRole('button', { name: 'Изменить привязку токена' }).click();
  await menu.getByRole('button', { name: 'Отвязать токен' }).click();
  await expect(direct).toHaveValue('4');
  await expect(savedStatus).toHaveText('Свойства сохранены.');
  expect((await readNodes(request, base, screenId)).find(node => node.id === frameId).properties.gap)
    .toEqual(number(4));
});

test('token popover supports keyboard search, Escape and preserves a read-only inspector', async ({ page, request }) => {
  const { documentId, nodeId, tokenId, base } = await seedText(request);
  await post(request, base + '/commands/set-node-properties', {
    commandId: randomUUID(), nodeId,
    properties: { textColor: { type: 'token', tokenId } }
  });
  await page.route('**/api/v1/documents?*', async route => {
    const response = await route.fetch(), json = await response.json();
    json.items = json.items.map(item => ({ ...item, role: 'Viewer' }));
    await route.fulfill({ response, json });
  });
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('[role=treeitem][data-id="' + nodeId + '"]').press('Enter');
  const row = page.locator('#visual-inspector .node-property--token').filter({
    has: page.locator('.token-value-label', { hasText: 'Цвет текста' })
  });
  const link = row.getByRole('button', { name: 'Просмотреть дизайн-токен' });
  await expect(link).toBeEnabled();
  await expect(row.locator('.token-value-name')).toHaveText('Ink');
  await link.focus();
  await link.press('Enter');
  const menu = row.getByRole('dialog', { name: 'Цвет текста — дизайн-токены' });
  await expect(menu).toBeVisible();
  await expect(menu.getByRole('button', { name: /Ink/ })).toBeDisabled();
  await expect(menu.getByRole('button', { name: 'Отвязать токен' })).toBeHidden();
  await menu.getByRole('searchbox').press('Escape');
  await expect(menu).toBeHidden();
  await expect(link).toBeFocused();
  await expect(page.locator('#visual-save')).toBeHidden();
});


test('an unresolvable token never silently becomes a default literal on unlink', async ({ page }) => {
  await page.goto('/');
  await exposeFrontendModules(page, 'property-controls');
  const result = await page.evaluate(async () => {
    const { createTestField, mountFields, commit } = await import('/__figvam-test/property-controls.js');
    const definition = {
      type: 'Number', tokenType: 'Spacing',
      defaultValue: { type: 'number', value: 99 }, minimum: 0, maximum: 100
    };
    const field = createTestField('gap', definition, {
      tokens: new Map(), assets: new Map()
    }, { type: 'token', tokenId: 'deleted' }, 'test');
    const mounted = mountFields([field]);
    const errorBefore = field.validate().error;
    const link = mounted.host.querySelector('.token-value-link');
    commit(() => link.click());
    commit(() => mounted.host.querySelector('.token-value-unlink').click());
    const after = field.validate();
    const input = mounted.host.querySelector('input[type=number]');
    const result = {
      errorBefore, errorAfter: after.error, valueAfter: input.value,
      modeAfter: field.read()[0]
    };
    mounted.dispose();
    return result;
  });
  expect(result.errorBefore).toContain('отсутствует');
  expect(result.errorAfter).toContain('Введите число');
  expect(result.modeAfter).toBe('number');
  expect(result.valueAfter).toBe('');
});


test('the creation palette accepts an optional token reference without saving unrelated defaults', async ({ page, request }) => {
  const { documentId, screenId, tokenId, base } = await seedText(request);
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'palette');
  const palette = page.locator('#visual-palette');
  await palette.getByLabel('Вид элемента').selectOption('Button');
  const details = palette.locator('#visual-optional-details');
  await expect(details).toBeVisible();
  await details.locator('summary').click();
  const row = palette.locator('#visual-optional-properties .node-property--token').filter({
    has: page.locator('.token-value-label', { hasText: 'Цвет фона' })
  });
  await row.getByRole('button', { name: 'Привязать токен' }).click();
  await row.getByRole('dialog', { name: 'Цвет фона — дизайн-токены' })
    .getByRole('button', { name: /Ink/ }).click();
  await expect(row.locator('.token-value-name')).toHaveText('Ink');
  const responsePromise = page.waitForResponse(response =>
    response.url().endsWith('/commands/add-node') && response.request().method() === 'POST');
  await palette.locator('#visual-add').click();
  const response = await responsePromise;
  expect(response.ok(), await response.text()).toBeTruthy();
  const body = response.request().postDataJSON();
  expect(body.properties).toEqual({ backgroundColor: { type: 'token', tokenId } });
  const { nodeId } = await response.json();
  await expect.poll(async () =>
    (await readNodes(request, base, screenId)).find(node => node.id === nodeId)?.properties.backgroundColor
  ).toEqual({ type: 'token', tokenId });
});

test('letter spacing exposes a local style override reset and restores inherited value', async ({ page, request }) => {
  const { documentId, screenId, nodeId, base } = await seedText(request);
  const typographyId = randomUUID(), styleId = randomUUID();
  const typography = { expression: 'literal', value: {
    type: 'typography', fontFamily: 'Arial', fontSize: 16, fontWeight: 400,
    lineHeight: 1.25, letterSpacing: 2
  } };
  await post(request, base + '/commands/add-token', {
    commandId: randomUUID(), tokenId: typographyId, name: 'Body typography', type: 2,
    values: { Light: typography, Dark: typography }
  });
  await post(request, base + '/commands/upsert-style', {
    commandId: randomUUID(), expectedRevision: 5,
    style: { id: styleId, name: 'Text base', type: 0,
      fields: { typography: { type: 'token', tokenId: typographyId } } }
  });
  await post(request, base + '/commands/set-node-properties', {
    commandId: randomUUID(), nodeId, properties: {
      textStyle: { type: 'style', styleId }, letterSpacing: number(5)
    }
  });
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('[role=treeitem][data-id="' + nodeId + '"]').press('Enter');
  const inspector = page.locator('#visual-inspector');
  const reset = inspector.getByRole('button', { name: 'Сбросить к стилю: Межбуквенный интервал' });
  await expect(reset).toBeVisible();
  const typographyPanel=inspector.locator('.typography-editor');
  await expect(typographyPanel.getByLabel('Межбуквенный интервал',{exact:true})).toHaveValue('5');
  await expect(typographyPanel.getByLabel('Размер шрифта',{exact:true})).toHaveValue('16');
  await expect(inspector.locator('.node-property').filter({
    has: page.getByRole('button', { name: 'Сбросить к стилю: Межбуквенный интервал' })
  })).toHaveAttribute('data-style-override', 'true');
  const removed = page.waitForResponse(response => response.url().endsWith('/commands/remove-node-properties') &&
    response.request().method() === 'POST');
  await reset.click();
  const response = await removed;
  expect(response.ok(), await response.text()).toBeTruthy();
  await expect.poll(async () => (await readNodes(request, base, screenId))[0].properties)
    .toEqual({ textStyle: { type: 'style', styleId } });
  await expect(reset).toBeHidden();
  await expect(typographyPanel.getByLabel('Межбуквенный интервал',{exact:true})).toHaveValue('2');
  await expect(page.locator('[data-visual-node="' + nodeId + '"] .visual-surface'))
    .toHaveCSS('letter-spacing', '2px');
});


test('Effects is optional, edits one typed shadow, resets variants and removes without losing other drafts', async ({ page, request }) => {
  const { documentId, screenId, nodeId, base } = await seedText(request);
  const frameId = randomUUID(), variantId = randomUUID();
  await post(request, base + '/commands/add-node', { commandId: randomUUID(), nodeId: frameId, parentId: screenId, kind: 'Frame' });
  await post(request, base + '/commands/add-screen-variant', { commandId: randomUUID(), screenId, variantId, name: 'Alternate' });
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'design');
  const panel = page.locator('#visual-inspector');
  const effects = panel.locator('.shadow-effects[data-effect-kind="shadow"]');
  const select = id => page.locator('[role=treeitem][data-id="' + id + '"]').press('Enter');
  await select(nodeId);
  await expect(effects).toHaveCount(0);
  await select(frameId);
  await expect(effects).toBeVisible();
  const add = effects.getByRole('button', { name: 'Добавить тень', exact: true });
  const remove = effects.getByRole('button', { name: 'Удалить тень', exact: true });
  const field = label => effects.getByLabel('Тень: ' + ({Blur:'Размытие',Spread:'Расширение'}[label] ?? label), { exact: true });
  const saved = () => expect(panel.getByRole('status')).toHaveText('Свойства сохранены.');
  const properties = async () => (await readNodes(request, base, screenId)).find(node => node.id === frameId).properties;
  const typedShadow = { type: 'shadow', offsetX: -4, offsetY: 12, blurRadius: 24, spreadRadius: -3,
    color: { red: 17, green: 34, blue: 51, alpha: 100 } };
  await add.click();
  for (const [label, value] of [['X', '0'], ['Y', '4'], ['Blur', '8'], ['Spread', '0']])
    await expect(field(label)).toHaveValue(value);
  await expect(effects.getByLabel('Тень', { exact: true })).toHaveValue('#000000');
  await effects.getByRole('button', { name: 'Изменить Alpha' }).click();
  await expect(effects.getByLabel('Тень — альфа', { exact: true })).toHaveValue('38');
  await saved();
  expect((await properties()).shadow).toBeDefined();
  await field('Blur').fill('-1');
  await expect(field('Blur')).toHaveAttribute('aria-invalid', 'true');
  for (const [label, value] of [['X', -4], ['Y', 12], ['Blur', 24], ['Spread', -3]])
    await field(label).fill(String(value));
  await effects.getByLabel('Тень', { exact: true }).fill('#112233');
  await effects.getByLabel('Тень — альфа', { exact: true }).fill('100');
  await saved();
  expect((await properties()).shadow).toEqual(typedShadow);
  await select(nodeId);
  await select(frameId);
  await expect(field('Blur')).toHaveValue('24');

  await show(page, 'variants');
  await page.locator('#screen-variants-list [data-variant-id="' + variantId + '"]').click();
  await show(page, 'design');
  await expect(field('Blur')).toHaveValue('24');
  await field('Blur').fill('48');
  await saved();
  await expect(effects.getByRole('button', { name: 'Сбросить переопределение' })).toBeVisible();
  expect((await properties()).shadow).toEqual(typedShadow);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await expect(page.locator('#preview-viewport [data-visual-node="' + frameId + '"]'))
    .toHaveCSS('box-shadow', /-4px 12px 48px -3px/);
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await show(page, 'design');
  await effects.getByRole('button', { name: 'Сбросить переопределение' }).click();
  await expect(field('Blur')).toHaveValue('24');
  await show(page, 'variants');
  await page.locator('#screen-variants-list [data-variant-id=""]').click();
  await show(page, 'design');
  const width = panel.getByLabel('Ширина', { exact: true });
  await width.fill('321');
  await saved();
  await remove.click();
  await expect(add).toBeVisible();
  await expect(width).toHaveValue('321');
  await expect.poll(async () => (await properties()).shadow).toBeUndefined();
  await saved();
  expect((await properties()).width).toEqual(number(321));
});

test('Viewer can inspect saved shadow but cannot add, edit or remove it', async ({ page, request }) => {
  const { documentId, screenId, base } = await seedText(request);
  const frameId = randomUUID();
  await post(request, base + '/commands/add-node', { commandId: randomUUID(), nodeId: frameId, parentId: screenId, kind: 'Frame',
    properties: { shadow: { type: 'shadow', offsetX: 0, offsetY: 4, blurRadius: 8, spreadRadius: 0,
      color: { red: 0, green: 0, blue: 0, alpha: 38 } } } });
  await page.route('**/api/v1/documents?*', async route => {
    const response = await route.fetch(), json = await response.json();
    json.items = json.items.map(item => ({ ...item, role: 'Viewer' }));
    await route.fulfill({ response, json });
  });
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('[role=treeitem][data-id="' + frameId + '"]').press('Enter');
  const effects = page.locator('#visual-inspector .shadow-effects[data-effect-kind="shadow"]');
  await expect(effects.getByLabel('Тень: Размытие', { exact: true })).toHaveValue('8');
  await expect(effects.getByLabel('Тень: Размытие', { exact: true })).toBeDisabled();
  await expect(effects.getByRole('button', { name: 'Удалить тень' })).toBeHidden();
});


test('padding editor retains individual controls, tokens, drafts, history and variant overrides', async ({ page, request }) => {
  test.setTimeout(90_000);
  const { documentId, screenId, nodeId, base } = await seedText(request);
  const frameId = randomUUID(), tokenId = randomUUID(), variantId = randomUUID();
  const command = (name, data) => post(request, base + '/commands/' + name, {
    commandId: randomUUID(), ...data
  });
  await command('add-node', { nodeId: frameId, parentId: screenId, kind: 'Frame', properties:{layout:{type:'enum',value:'Horizontal'}} });
  const spacing = value => ({ expression: 'literal', value: { type: 'spacing', value } });
  const tokenName = 'spacing.extremely-long-name-for-a-narrow-inspector';
  await command('add-token', { tokenId, name: tokenName, type: 1,
    values: { Light: spacing(32), Dark: spacing(40) } });
  await command('add-screen-variant', { screenId, variantId, name: 'Alternate' });
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'design');
  const select = id => page.locator('[role=treeitem][data-id="' + id + '"]').press('Enter');
  const panel = page.locator('#visual-inspector');
  const editor = panel.locator('.padding-editor');
  const gap = panel.locator('.padding-gap-row');
  const saved = () => expect(panel.getByRole('status')).toHaveText('Свойства сохранены.');
  const sides = [['top', 'Top', 24], ['right', 'Right', 32], ['bottom', 'Bottom', 16], ['left', 'Left', 32]];
  const input = side => panel.locator('#visual-property-padding' + side);
  const slot = side => editor.locator('.padding-editor-field[data-side="' + side + '"]');
  const properties = async () => (await readNodes(request, base, screenId)).find(node => node.id === frameId).properties;
  await select(nodeId);
  await expect(editor).toHaveCount(0);
  await select(frameId);
  await expect(editor).toHaveCount(1);
  await expect(gap).toBeVisible();
  for (const [side, name] of sides) {
    await expect(input(name)).toHaveCount(1);
    await expect(slot(side).locator('input[type=number]')).toHaveAttribute('id', 'visual-property-padding' + name);
    await expect(input(name)).toHaveValue('0');
    const target = editor.locator('.padding-editor-side[data-side="' + side + '"]');
    await input(name).hover();
    await expect(target).toHaveCSS('box-shadow', /inset/);
    await target.click();
    await expect(input(name)).toBeFocused();
    await expect(target).toHaveCSS('box-shadow', /inset/);
  }
  const bounds = await Promise.all(sides.map(([side]) => slot(side).boundingBox()));
  const [top, right, bottom, left] = bounds;
  expect(Math.abs(top.x - bottom.x)).toBeLessThan(1);
  expect(Math.abs(left.y - right.y)).toBeLessThan(1);
  expect(left.x).toBeLessThan(top.x);
  expect(right.x).toBeGreaterThan(top.x);
  expect(top.y).toBeLessThan(left.y);
  expect(bottom.y).toBeGreaterThan(left.y);
  await input('Top').fill('-1');
  await expect(input('Top')).toHaveAttribute('aria-invalid', 'true');
  await expect(input('Right')).not.toHaveAttribute('aria-invalid', 'true');
  for (const [, name, value] of sides) await input(name).fill(String(value));
  await gap.getByRole('spinbutton', { name: 'Между элементами' }).fill('12');
  await input('Top').focus();
  await input('Top').evaluate(el => el.dataset.instance = 'retained');
  // An unrelated remote property update must not replace a live padding draft.
  await command('set-node-properties', { nodeId: frameId, properties: { width: number(320) } });
  await expect(panel.getByLabel('Ширина', { exact: true })).toHaveValue('320');
  await expect(input('Top')).toBeFocused();
  await expect(input('Top')).toHaveAttribute('data-instance', 'retained');
  await expect(input('Top')).toHaveValue('24');
  await saved();
  for (const [, name, value] of sides)
    expect((await properties())['padding' + name]).toEqual(number(value));
  expect((await properties()).gap).toEqual(number(12));

  const rightSlot = slot('right');
  await rightSlot.getByRole('button', { name: 'Привязать токен' }).click();
  await rightSlot.getByRole('dialog').getByRole('button', { name: new RegExp(tokenName) }).click();
  await expect(rightSlot.locator('.token-value-name')).toHaveText(tokenName);
  await expect(rightSlot.locator('.token-value-reference')).toHaveAttribute('title', /32/);
  expect(await editor.evaluate(el => el.scrollWidth <= el.clientWidth + 1)).toBe(true);
  await saved();
  expect((await properties()).paddingRight).toEqual({ type: 'token', tokenId });
  await page.getByRole('button', { name: 'Отменить действие', exact: true }).click();
  await expect(input('Right')).toHaveValue('32');
  await page.getByRole('button', { name: 'Повторить действие', exact: true }).click();
  await expect(rightSlot.locator('.token-value-reference')).toBeVisible();
  await expect(rightSlot.locator('.token-value-name')).toHaveText(tokenName);
  await expect.poll(async () => (await properties()).paddingRight).toEqual({ type: 'token', tokenId });
  await editor.locator('.padding-editor-side[data-side=right]').click();
  await expect(rightSlot.getByRole('button', { name: 'Изменить привязку токена' })).toBeFocused();
  await rightSlot.getByRole('button', { name: 'Изменить привязку токена' }).click();
  await rightSlot.getByRole('button', { name: 'Отвязать токен' }).click();
  await expect(input('Right')).toHaveValue('32');
  await saved();

  await show(page, 'variants');
  await page.locator('#screen-variants-list [data-variant-id="' + variantId + '"]').click();
  await show(page, 'design');
  await input('Bottom').fill('20');
  await saved();
  await expect(slot('bottom').locator('.node-property')).toHaveAttribute('data-variant-override', 'true');
  expect((await properties()).paddingBottom).toEqual(number(16));
  await slot('bottom').getByRole('button', { name: 'Сбросить переопределение' }).click();
  await expect(input('Bottom')).toHaveValue('16');
  await show(page, 'variants');
  await page.locator('#screen-variants-list [data-variant-id=""]').click();
  await show(page, 'design');
  await select(nodeId);
  await select(frameId);
  for (const [, name, value] of sides) await expect(input(name)).toHaveValue(String(value));
  await expect(gap.getByRole('spinbutton')).toHaveValue('12');
  await panel.locator('#visual-property-layout').selectOption('Vertical');
  await saved();
  await expect(gap.locator('.padding-gap-icon')).toHaveCSS('flex-direction', 'column');
  await panel.locator('#visual-property-layout').selectOption('Horizontal');
  await expect(gap.locator('.padding-gap-icon')).toHaveCSS('flex-direction', 'row');
});

test('padding editor preserves missing token feedback and read-only controls', async ({ page }) => {
  await page.goto('/');
  await exposeFrontendModules(page, 'property-controls');
  const result = await page.evaluate(async () => {
    const { createTestField, mountPadding, paddingProperties, commit } = await import('/__figvam-test/property-controls.js');
    const definition = { type: 'Number', tokenType: 'Spacing', defaultValue: { type: 'number', value: 0 }, minimum: 0 };
    const model = { tokens: new Map(), assets: new Map() };
    const fields = new Map(paddingProperties.map(name => [name, createTestField(name, definition, model,
      name === 'paddingTop' ? { type: 'token', tokenId: 'missing' } : undefined, 'test-padding')]));
    const mounted = mountPadding(fields);
    commit(() => { for (const field of fields.values()) field.setDisabled(true); });
    const root = mounted.host;
    const result = { invalid: Boolean(fields.get('paddingTop').validate().error),
      invalidLink: root.querySelector('#test-padding-paddingTop-1').getAttribute('aria-invalid'),
      disabled: [...root.querySelectorAll('input[type=number]')].every(input => input.disabled),
      linkEnabled: !root.querySelector('#test-padding-paddingTop-1').disabled };
    mounted.dispose();
    return result;
  });
  expect(result).toEqual({ invalid: true, invalidLink: 'true', disabled: true, linkEnabled: true });
});

async function openInspector(page, documentId, nodeId) {
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('#layers [data-id="' + nodeId + '"]').press('Enter');
  await expect(page.locator('#visual-property-width')).toBeEditable();
}

async function holdFirstAck(page, path) {
  let release, entered;
  const gate = new Promise(resolve => { release = resolve; });
  const held = new Promise(resolve => { entered = resolve; });
  const bodies = [];
  await page.route('**' + path, async route => {
    bodies.push(route.request().postDataJSON());
    if (bodies.length !== 1) return route.continue();
    const response = await route.fetch();
    entered();
    await gate;
    await route.fulfill({ response });
  });
  return { held, release, bodies };
}

for (const back of [false, true]) test('inspector drains newer input on ' + (back ? 'Back' : 'close'), async ({page,request}) => {
  const {documentId,screenId,nodeId,base}=await seedText(request);
  await openInspector(page,documentId,nodeId);
  if(back)await page.evaluate(()=>{const path=location.pathname;history.replaceState(null,'','/');history.pushState(null,'',path);});
  const field=page.locator('#visual-property-text');
  const {held,release,bodies}=await holdFirstAck(page,base+'/commands/set-node-properties');
  try {
    await field.fill('First');
    await held;
    await field.fill('Second');
    expect(await page.evaluate(()=>!window.dispatchEvent(new Event('beforeunload',{cancelable:true})))).toBe(true);
    if(back)await page.evaluate(()=>new Promise(resolve=>{
      window.addEventListener('popstate',()=>resolve(),{once:true});
      history.back();
    }));
    else {await page.getByRole('link',{name:'← Документы'}).click();}
    await expect(page.locator('#editor-view')).toBeVisible();
    release();
    await expect(page).toHaveURL(/\/$/);
    await expect(page.locator('#editor-view')).toBeHidden();
    expect(bodies.map(b=>b.properties.text.value)).toEqual(['First','Second']);
    expect((await readNodes(request,base,screenId)).find(n=>n.id===nodeId).properties.text.value).toBe('Second');
  } finally {release();}
});

test('inspector invalid draft requires explicit discard on close',async ({page,request})=>{
  const {documentId,nodeId}=await seedText(request);
  await openInspector(page,documentId,nodeId);
  await page.locator('#visual-property-width').fill('-1');
  for(const name of ['Остаться','Выйти без сохранения']){
    await page.getByRole('link',{name:'← Документы'}).click();
    await page.getByRole('alertdialog').getByRole('button',{name}).click();
    if(name==='Остаться')await expect(page.locator('#visual-property-width')).toHaveValue('-1');
  }
  await expect(page.locator('#editor-view')).toBeHidden();
});

test('common inspector keeps both edits on original targets across delayed ACK and selection change',async ({page,request})=>{
  const {documentId,screenId,nodeId,base}=await seedText(request);
  const other=randomUUID(),third=randomUUID();
  for(const id of [other,third])await post(request,base+'/commands/add-node',{commandId:randomUUID(),nodeId:id,parentId:screenId,kind:'Text'});
  await openInspector(page,documentId,nodeId);
  await page.locator('#layers [data-id="'+other+'"] > .layer-label').click({modifiers:['ControlOrMeta']});
  const panel=page.locator('#common-properties');
  await expect(panel).toBeVisible();
  await expect(panel.getByRole('button',{name:'Применить',exact:true})).toHaveCount(0);
  const {held,release,bodies}=await holdFirstAck(page,base+'/commands/edit-nodes');
  try{
    await page.locator('#visual-common-opacity').fill('0.4');
    await page.locator('#visual-common-y').focus();
    await held;
    await page.locator('#visual-common-y').fill('35');
    await page.locator('#layers [data-id="'+third+'"]').press('Enter');
    release();
    await expect.poll(async()=> (await readNodes(request,base,screenId)).filter(n=>n.id!==third).map(n=>[n.properties.opacity?.value,n.properties.y?.value])).toEqual([[0.4,35],[0.4,35]]);
    expect(bodies.map(b=>b.operations.map(op=>op.nodeId).sort())).toEqual([[nodeId,other].sort(),[nodeId,other].sort()]);
  }finally{release();}
});

test('common inspector leaves mixed values intact on blur and cancels an unsubmitted edit',async ({page,request})=>{
  const {documentId,screenId,nodeId,base}=await seedText(request),other=randomUUID();
  await post(request,base+'/commands/add-node',{commandId:randomUUID(),nodeId:other,parentId:screenId,kind:'Text',properties:{opacity:number(0.7)}});
  await openInspector(page,documentId,nodeId);
  const writes=[];
  page.on('request',r=>{if(r.url().endsWith('/commands/edit-nodes'))writes.push(r.postDataJSON());});
  await page.locator('#layers [data-id="'+other+'"] > .layer-label').click({modifiers:['ControlOrMeta']});
  const mixed=page.locator('#common-properties .node-property').filter({hasText:'Разные'});
  await mixed.getByRole('button',{name:'Изменить'}).click();
  const opacity=page.locator('#visual-common-opacity');
  await opacity.focus();
  await opacity.press('Tab');
  await opacity.fill('0.2');
  await opacity.press('Escape');
  await expect(mixed).toHaveCount(1);
  const y=page.locator('#visual-common-y');
  await y.fill('23');
  await y.press('Enter');
  await expect(page.locator('#visual-inspector-status')).toHaveText('Свойства сохранены.');
  expect(writes).toHaveLength(1);
  expect(writes[0].operations.map(op=>op.properties)).toEqual([{y:number(23)},{y:number(23)}]);
  expect((await readNodes(request,base,screenId)).find(n=>n.id===other).properties.opacity.value).toBe(0.7);
});

test('linked size Escape restores both dimensions and typing keeps a single template inspector',async ({page,request})=>{
  const {documentId,screenId,base}=await seedText(request),nodeId=randomUUID();
  await post(request,base+'/commands/add-node',{nodeId,parentId:screenId,kind:'Button',commandId:randomUUID(),properties:{
    width:number(120),height:number(40),aspectRatioLocked:{type:'boolean',value:true}
  }});
  await openInspector(page,documentId,nodeId);
  const panel=page.locator('#visual-inspector');
  const template=panel.locator('select[aria-label="Шаблон контрола"]');
  await expect(template).toHaveCount(1);
  const saved=[],profileReads=[];
  page.on('request',r=>{
    if(r.url().endsWith('/commands/set-node-properties'))saved.push(r.postDataJSON());
    if(!saved.length&&r.url().includes('/profile?revision='))profileReads.push(r.url());
  });
  for(const [name,value] of [['width','240'],['height','80']]){
    const field=page.locator('#visual-property-'+name);
    await field.fill(value);
    await expect(page.locator('#visual-property-'+(name==='width'?'height':'width'))).toHaveValue(name==='width'?'80':'240');
    await field.press('Escape');
    await expect(page.locator('#visual-property-width')).toHaveValue('120');
    await expect(page.locator('#visual-property-height')).toHaveValue('40');
  }
  await panel.getByLabel('Текст',{exact:true}).fill('');
  await panel.getByLabel('Текст',{exact:true}).pressSequentially('a'.repeat(50));
  await panel.getByLabel('Текст',{exact:true}).press('Tab');
  await expect(page.locator('#visual-inspector-status')).toHaveText('Свойства сохранены.');
  await expect(template).toHaveCount(1);
  expect(profileReads).toHaveLength(0);
  expect(saved.length).toBeGreaterThan(0);
  for(const body of saved)expect(Object.keys(body.properties)).toEqual(['text']);
  const width=page.locator('#visual-property-width');
  await width.fill('240');
  await width.press('Enter');
  await expect.poll(()=>saved.at(-1).properties).toEqual({width:number(240),height:number(80)});
  await expect(page.locator('#visual-inspector-status')).toHaveText('Свойства сохранены.');
  await expect(template).toHaveCount(1);
});

test('active screen variant protects base structure and saves visibility only in that variant',async ({page,request})=>{
  const {documentId,screenId,nodeId,base}=await seedText(request),variantId=randomUUID();
  await post(request,base+'/commands/add-screen-variant',{commandId:randomUUID(),screenId,variantId,name:'Ошибка'});
  await openInspector(page,documentId,nodeId);
  await show(page,'variants');
  await page.locator('#screen-variants-list [data-variant-id="'+variantId+'"]').click();
  await show(page,'layers');
  await expect(page.locator('#screen-variants-trigger')).toContainText('Ошибка');
  const writes=[];
  page.on('request',r=>{if(r.url().includes('/commands/')&&r.method()==='POST')writes.push(r.postDataJSON());});
  await expect(page.locator('#visual-add')).toBeDisabled();
  const layer=page.locator('#layers [data-id="'+nodeId+'"]');
  await layer.press('Delete');
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  await expect(layer.locator('.layer-action').first()).toBeDisabled();
  const actions=page.getByRole('button',{name:'Действия с выделением'});
  await expect(page.locator('#visual-inspector-status')).not.toContainText('Загрузка');
  await actions.click();
  const menu=page.getByRole('menu',{name:'Действия с выделением'});
  await expect(menu.getByRole('menuitem',{name:'Удалить'})).toHaveCount(0);
  await menu.getByRole('menuitem',{name:'Скрыть в этом варианте'}).click();
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  expect(writes).toHaveLength(1);
  expect(writes[0].operations).toEqual([expect.objectContaining({nodeId,variantId,screenId,properties:{visible:{type:'boolean',value:false}}})]);
  await show(page,'variants');
  await page.locator('#screen-variants-list [data-variant-id=""]').click();
  await expect(layer.locator('.layer-action').first()).toBeEnabled();
  expect((await readNodes(request,base,screenId)).find(n=>n.id===nodeId).properties.visible?.value).not.toBe(false);
});

test('duplicate image can reuse existing file by keyboard inside import dialog',async ({page,request})=>{
  const {documentId,nodeId}=await seedText(request);
  await openInspector(page,documentId,nodeId);
  const puts=[];
  page.on('request',r=>{if(r.method()==='PUT'&&r.url().includes('/assets/'))puts.push(r.url());});
  const input=await openImport(page);
  await input.setInputFiles(['one.png','two.png'].map(name=>({name,mimeType:'image/png',buffer:png})));
  const dialog=page.locator('.asset-import-dialog[open]').getByRole('alertdialog');
  const reuse=dialog.getByRole('button',{name:'Использовать существующее'});
  await expect(reuse).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(dialog).toBeHidden();
  await expect(page.locator('.asset-import-dialog [data-upload-status="done"]')).toHaveCount(1);
  expect(puts).toHaveLength(1);
  await closeImport(page);
});

test('automatic inspector preserves a newer edit during a delayed acknowledgement and applies it to the original node', async ({ page, request }) => {
  const { documentId, screenId, nodeId, base } = await seedText(request);
  const other = randomUUID();
  await post(request, base + '/commands/add-node', { commandId: randomUUID(), nodeId: other, parentId: screenId, kind: 'Text' });
  await page.goto('/documents/' + documentId);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('[role=treeitem][data-id="' + nodeId + '"]').press('Enter');
  const panel = page.locator('#visual-inspector');
  const field = panel.getByLabel('Текст', { exact: true });
  const {held,release,bodies}=await holdFirstAck(page,base+'/commands/set-node-properties');
  try {
    await field.fill('First');
    await expect(page.locator('[data-visual-node="' + nodeId + '"] .visual-surface')).toHaveText('First');
    await held;
    await expect(field).toBeEditable();
    await field.fill('Second');
    await page.locator('[role=treeitem][data-id="' + other + '"]').press('Enter');
    release();
    await expect.poll(async () => (await readNodes(request, base, screenId)).find(node => node.id === nodeId).properties.text?.value).toBe('Second');
    expect(bodies.map(body => body.nodeId)).toEqual([nodeId, nodeId]);
    expect((await readNodes(request, base, screenId)).find(node => node.id === other).properties.text).toBeUndefined();
  } finally { release(); }
});


test('shadow token can be created, edited, bound, resolved by theme, persisted and detached in the UI', async ({ page, request }) => {
  test.setTimeout(90_000);
  const { documentId, screenId, base } = await seedText(request);
  const frameId = randomUUID();
  await post(request, base + '/commands/add-node', { commandId: randomUUID(), nodeId: frameId, parentId: screenId, kind: 'Frame' });
  await page.goto('/documents/' + documentId);
  await login(page);
  await show(page, 'tokens');
  await page.locator('#new-token-open').click();
  await page.locator('#new-token-name').fill('Elevation');
  await page.locator('#new-token-type').selectOption('Shadow');
  const field = (host, theme) => page.locator(host + ' [data-theme="' + theme + '"]').getByLabel('Тень: Размытие', { exact: true });
  await field('#new-token-values', 'Light').fill('16');
  await field('#new-token-values', 'Dark').fill('32');
  await page.getByRole('button', { name: 'Создать токен' }).click();
  await expect(page.locator('#token-detail-title')).toHaveText('Elevation');
  await expect(field('#token-values', 'Light')).toHaveValue('16');
  await expect(field('#token-values', 'Dark')).toHaveValue('32');
  await field('#token-values', 'Light').fill('20');
  await field('#token-values', 'Light').press('Tab');
  await expect(page.locator('#tokens-list')).toContainText('20 px');
  await page.locator('#document-mode-editor').click();
  await show(page, 'design');
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('[role=treeitem][data-id="' + frameId + '"]').press('Enter');
  const effects = page.locator('#visual-inspector .shadow-effects[data-effect-kind="shadow"]');
  await effects.getByRole('button', { name: 'Добавить тень' }).click();
  await expect(page.locator('#visual-inspector').getByRole('status')).toHaveText('Свойства сохранены.');
  await expect(effects.getByRole('button', { name: 'Привязать токен' })).toBeVisible();
  await effects.getByRole('button', { name: 'Привязать токен' }).click();
  await effects.getByRole('button', { name: /Elevation/ }).click();
  await expect(effects.locator('.token-value-name')).toHaveText('Elevation');
  const node = () => page.locator('#screen-boundary [data-visual-node="' + frameId + '"]');
  await expect(node()).toHaveCSS('box-shadow', /0px 4px 20px 0px/);
  const properties = async () => (await readNodes(request, base, screenId)).find(n => n.id === frameId).properties;
  await expect.poll(async () => (await properties()).shadow?.type).toBe('token');
  const reference = (await properties()).shadow;
  await page.reload();
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'design');
  await page.locator('[role=treeitem][data-id="' + frameId + '"]').press('Enter');
  await expect(effects.locator('.token-value-name')).toHaveText('Elevation');
  expect((await properties()).shadow).toEqual(reference);
  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  await page.locator('#preview-theme button[data-theme=Dark]').click();
  await expect(page.locator('#preview-viewport [data-visual-node="' + frameId + '"]')).toHaveCSS('box-shadow', /0px 4px 32px 0px/);
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await show(page, 'design');
  await effects.getByRole('button', { name: 'Изменить привязку токена' }).click();
  await effects.getByRole('button', { name: 'Отвязать токен' }).click();
  // Design and Preview share the selected theme, so detaching after switching
  // Preview to Dark preserves the currently resolved Dark value.
  await expect(effects.getByLabel('Тень: Размытие', { exact: true })).toHaveValue('32');
  await expect.poll(async () => (await properties()).shadow?.type).toBe('shadow');
  expect((await properties()).shadow.blurRadius).toBe(32);
});


test('independent size modes update committed geometry without overwriting fixed dimensions', async ({ page, request }) => {
  const { documentId, screenId, nodeId, base } = await seedText(request);
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  const panel = page.locator('#visual-inspector');
  const width = panel.getByRole('spinbutton', { name: 'Ширина', exact: true });
  const mode = panel.getByRole('combobox', { name: 'Режим ширины', exact: true });
  const heightMode = panel.getByRole('combobox', { name: 'Режим высоты', exact: true });
  const maxWidth = panel.getByRole('spinbutton', { name: 'Макс. ширина', exact: true });
  const layer = page.locator(`#screen-boundary [data-visual-node="${nodeId}"]`);
  const properties = async () => (await readNodes(request, base, screenId)).find(node => node.id === nodeId).properties;
  const committed = async (name, value) => {
    await expect.poll(async () => (await properties())[name]).toEqual(value);
  };
  const geometry = async () => {
    const response = await request.get(`${base}/screens/${screenId}/layout`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    const layout = await response.json();
    expect(layout.diagnostics).toEqual([]);
    return layout.boxes.find(box => box.objectId === nodeId).bounds;
  };
  await expect(mode).toHaveValue('Fixed');
  await width.fill('123');
  await width.press('Enter');
  await committed('width', number(123));
  await expect(layer).toHaveCSS('width', '123px');
  await mode.selectOption('Fill');
  await committed('widthMode', {type:'enum',value:'Fill'});
  await expect(layer).toHaveCSS('width', '800px');
  await expect(width).toBeDisabled();
  await expect(panel.getByRole('spinbutton', { name: 'Вес ширины', exact: true })).toBeVisible();
  await panel.getByRole('region', { name: 'Режим ширины', exact: true })
    .getByText('Ограничения ширины', { exact: true }).click();
  await maxWidth.fill('200');
  await maxWidth.press('Enter');
  await committed('maxWidth', number(200));
  await expect(layer).toHaveCSS('width', '200px');
  const fixedHeight = (await geometry()).height;
  await heightMode.selectOption('Content');
  await committed('heightMode', {type:'enum',value:'Content'});
  // Content metrics are covered by domain tests. Here verify recalculation and
  // agreement between the committed layout and the browser, not a font-specific height.
  const contentHeight = (await geometry()).height;
  expect(contentHeight).toBeGreaterThan(0);
  expect(contentHeight).not.toBe(fixedHeight);
  await expect.poll(async () => parseFloat(await layer.evaluate(el => getComputedStyle(el).height)))
    .toBeCloseTo(contentHeight, 1);
  expect((await properties()).width).toEqual(number(123));
  await mode.selectOption('Fixed');
  await committed('widthMode', {type:'enum',value:'Fixed'});
  await expect(layer).toHaveCSS('width', '123px');
  await expect(width).toBeEnabled();
  await expect(width).toHaveValue('123');
});


test('inspector boolean properties use compact right-aligned native checkboxes', async ({ page, request }) => {
  const { documentId, nodeId } = await seedText(request);
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  const panel = page.locator('#visual-inspector');
  const wrap = panel.getByRole('checkbox', { name: 'Перенос строк' });
  await expect(wrap).toBeVisible();
  const metrics = await wrap.evaluate(input => {
    const label = input.closest('label');
    const caption = label.querySelector('span');
    const box = input.getBoundingClientRect(), row = label.getBoundingClientRect(), text = caption.getBoundingClientRect();
    return { width: box.width, height: box.height, rowHeight: row.height, rightGap: row.right - box.right,
      centerDelta: Math.abs((box.top + box.bottom - text.top - text.bottom) / 2), textBefore: text.right <= box.left };
  });
  expect(metrics.width).toBe(16);
  expect(metrics.height).toBe(16);
  expect(metrics.rowHeight).toBeLessThanOrEqual(32);
  expect(Math.abs(metrics.rightGap)).toBeLessThanOrEqual(1);
  expect(metrics.centerDelta).toBeLessThanOrEqual(1);
  expect(metrics.textBefore).toBe(true);
  await expect(wrap).toBeChecked();
  await wrap.locator('..').locator('span').click();
  await expect(wrap).not.toBeChecked();
  await expect(panel.getByRole('status')).toHaveText('Свойства сохранены.');
  await wrap.focus();
  await wrap.press('Space');
  await expect(wrap).toBeChecked();
  await expect(panel.getByRole('status')).toHaveText('Свойства сохранены.');
});

test('parent constraints diagram and selectors stay synchronized', async ({ page, request }) => {
  const { documentId, screenId, nodeId, base } = await seedText(request);
  await page.goto(`/documents/${documentId}`);
  await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  await page.locator('#visual-properties summary').filter({hasText:'Привязки к родителю'}).click();
  const constraints = page.locator('#visual-inspector .parent-constraints');
  const horizontal = constraints.getByRole('combobox', { name: 'Горизонталь', exact: true });
  const vertical = constraints.getByRole('combobox', { name: 'Вертикаль', exact: true });
  const diagram = constraints.getByRole('group', { name: 'Схема привязок к родителю' });
  const left = diagram.getByRole('button', { name: 'Слева', exact: true });
  const right = diagram.getByRole('button', { name: 'Справа', exact: true });
  const top = diagram.getByRole('button', { name: 'Сверху', exact: true });
  const bottom = diagram.getByRole('button', { name: 'Снизу', exact: true });
  const properties = async () => (await readNodes(request, base, screenId)).find(node => node.id === nodeId).properties;

  await page.setViewportSize({width:1200,height:900});
  await expect(page.locator('.properties-sidebar')).toHaveCSS('width','283px');
  await expect(constraints).toBeVisible();
  expect(await constraints.evaluate(element=>element.scrollWidth<=element.clientWidth)).toBe(true);
  // Check actual hit targets, not the sidebar scrollWidth: absolute buttons can
  // overflow or cover their neighbors without changing the layout's width.
  const geometry = await diagram.evaluate(element => {
    const rect = node => { const {left,top,right,bottom,width,height} = node.getBoundingClientRect(); return {left,top,right,bottom,width,height}; };
    return {diagram:rect(element), edges:[...element.querySelectorAll('button.constraint-edge')].map(rect)};
  });
  expect(geometry.edges).toHaveLength(4);
  for (const edge of geometry.edges) {
    expect(edge.left).toBeGreaterThanOrEqual(geometry.diagram.left);
    expect(edge.right).toBeLessThanOrEqual(geometry.diagram.right);
    expect(edge.top).toBeGreaterThanOrEqual(geometry.diagram.top);
    expect(edge.bottom).toBeLessThanOrEqual(geometry.diagram.bottom);
    expect(Math.min(edge.width,edge.height)).toBe(24);
  }
  for (let i=0;i<geometry.edges.length;i++) for (let j=i+1;j<geometry.edges.length;j++) {
    const a=geometry.edges[i], b=geometry.edges[j];
    expect(Math.min(a.right,b.right)>Math.max(a.left,b.left) && Math.min(a.bottom,b.bottom)>Math.max(a.top,b.top)).toBe(false);
  }
  for (const edge of [left,right,top,bottom]) {
    await edge.hover();
    expect(await edge.evaluate(el => {
      const r=el.getBoundingClientRect();
      return el.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2));
    })).toBe(true);
  }
  await expect(constraints.getByRole('group', { name: 'Режим позиционирования' })).toHaveCount(0);
  await expect(horizontal).toHaveValue('Start');
  await expect(vertical).toHaveValue('Start');
  await expect(left).toHaveAttribute('aria-pressed', 'true');
  await expect(right).toHaveAttribute('aria-pressed', 'false');
  await expect(top).toHaveAttribute('aria-pressed', 'true');
  await expect(bottom).toHaveAttribute('aria-pressed', 'false');

  await right.click();
  await expect(horizontal).toHaveValue('Stretch');
  await expect(constraints.locator('.constraint-tie--h-start')).toHaveCount(1);
  await expect(constraints.locator('.constraint-tie--h-end')).toHaveCount(1);
  await expect.poll(async () => (await properties()).horizontalConstraint).toEqual({ type: 'enum', value: 'Stretch' });

  await expect(left).toHaveAttribute('aria-pressed', 'true');
  await expect(right).toHaveAttribute('aria-pressed', 'true');
  await left.click();
  await expect(horizontal).toHaveValue('End');
  await expect(left).toHaveAttribute('aria-pressed', 'false');
  await expect.poll(async () => (await properties()).horizontalConstraint).toEqual({ type: 'enum', value: 'End' });
  await right.focus();
  await right.press('Space');
  await expect(horizontal).toHaveValue('Center');
  await expect(right).toHaveAttribute('aria-pressed', 'false');
  await expect(constraints.locator('.constraint-tie--h-center')).toHaveCount(1);
  await expect.poll(async () => (await properties()).horizontalConstraint).toEqual({ type: 'enum', value: 'Center' });

  await vertical.selectOption('End');
  await expect(bottom).toHaveAttribute('aria-pressed', 'true');
  await expect(top).toHaveAttribute('aria-pressed', 'false');
  await expect(horizontal).toHaveValue('Center');
  await expect(constraints.locator('.constraint-tie--v-end')).toHaveCount(1);
  await expect.poll(async () => (await properties()).verticalConstraint).toEqual({ type: 'enum', value: 'End' });
});


test('shared typography ribbon edits a Button without materializing inherited properties', async ({page,request},testInfo)=>{
  const {documentId,screenId,base,tokenId}=await seedText(request);
  const nodeId=randomUUID(),styleId=randomUUID(),weightId=randomUUID();
  await post(request,base+'/commands/add-token',{commandId:randomUUID(),tokenId:weightId,name:'Heavy',type:7,values:{Light:{expression:'literal',value:{type:'fontWeight',value:800}},Dark:{expression:'literal',value:{type:'fontWeight',value:800}}}});
  await post(request,base+'/commands/upsert-style',{commandId:randomUUID(),expectedRevision:(await (await request.get(base+'/styles',{headers})).json()).revision,style:{id:styleId,name:'Button text',type:0,fields:{
    fontFamily:{type:'string',value:'Arial'},fontSize:number(18),fontWeight:number(700),fontStyle:{type:'enum',value:'Italic'},underline:{type:'boolean',value:true},textColor:{type:'token',tokenId}
  }}});
  await post(request,base+'/commands/add-node',{commandId:randomUUID(),nodeId,parentId:screenId,kind:'Button',properties:{text:{type:'string',value:'Button'},textStyle:{type:'style',styleId}}});
  await page.goto('/documents/'+documentId);await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('[role=treeitem][data-id="'+nodeId+'"]').press('Enter');
  const panel=page.locator('#visual-inspector'),ribbon=panel.locator('.typography-editor');
  const bold=ribbon.getByRole('button',{name:'Жирный',exact:true}),italic=ribbon.getByRole('button',{name:'Курсив',exact:true});
  const props=async()=> (await readNodes(request,base,screenId)).find(n=>n.id===nodeId).properties;
  await expect(bold).toHaveAttribute('aria-pressed','true');
  await expect(italic).toHaveAttribute('aria-pressed','true');
  await expect(ribbon.getByRole('button',{name:'Подчёркнутый',exact:true})).toHaveAttribute('aria-pressed','true');
  await expect(ribbon.getByLabel('Размер шрифта',{exact:true})).toHaveValue('18');
  expect(await props()).toEqual({text:{type:'string',value:'Button'},textStyle:{type:'style',styleId}});
  await bold.click();
  await expect.poll(async()=> (await props()).fontWeight).toEqual({type:'enum',value:'Normal'});
  await ribbon.getByRole('button',{name:'Сбросить к стилю: Толщина шрифта'}).click();
  await expect.poll(async()=> (await props()).fontWeight).toBeUndefined();
  await expect(bold).toHaveAttribute('aria-pressed','true');
  await italic.click();
  await expect.poll(async()=> (await props()).fontStyle).toEqual({type:'enum',value:'Normal'});
  await ribbon.getByRole('button',{name:'Толщина шрифта — параметры'}).click();
  await page.getByRole('dialog',{name:'Толщина шрифта — параметры'}).getByRole('combobox',{name:'Толщина шрифта — пресет'}).selectOption('Medium');
  await expect.poll(async()=> (await props()).fontWeight).toEqual({type:'enum',value:'Medium'});
  const weightDialog=page.getByRole('dialog',{name:'Толщина шрифта — параметры'});
  await weightDialog.getByRole('button',{name:'Привязать токен'}).click();
  await weightDialog.getByRole('button',{name:/Heavy/}).click();
  await expect.poll(async()=> (await props()).fontWeight).toEqual({type:'token',tokenId:weightId});
  await expect(bold).toHaveAttribute('aria-pressed','true');
  await page.keyboard.press('Escape');
  await ribbon.scrollIntoViewIfNeeded();
  await page.screenshot({path:testInfo.outputPath('inspector-typography.png')});
});

test('typography shows variant style values before masked base properties', async ({page,request})=>{
  const {documentId,screenId,nodeId,base}=await seedText(request);
  const styleId=randomUUID(),variantId=randomUUID();
  await post(request,base+'/commands/upsert-style',{commandId:randomUUID(),expectedRevision:(await (await request.get(base+'/styles',{headers})).json()).revision,style:{id:styleId,name:'Variant text',type:0,fields:{fontSize:number(24),fontWeight:number(700)}}});
  await post(request,base+'/commands/set-node-properties',{commandId:randomUUID(),nodeId,properties:{fontSize:number(16),fontWeight:number(400),letterSpacing:number(3)}});
  await post(request,base+'/commands/add-screen-variant',{commandId:randomUUID(),screenId,variantId,name:'Alternate'});
  await post(request,base+'/commands/set-screen-variant-override',{commandId:randomUUID(),screenId,variantId,nodeId,property:'textStyle',value:{type:'style',styleId}});
  await page.goto('/documents/'+documentId);await login(page);
  await page.locator('#screens button.screen-select').first().click();
  await page.locator('[role=treeitem][data-id="'+nodeId+'"]').press('Enter');
  const panel=page.locator('#visual-inspector .typography-editor'),size=panel.getByLabel('Размер шрифта',{exact:true}),bold=panel.getByRole('button',{name:'Жирный',exact:true});
  await expect(size).toHaveValue('16');await expect(bold).toHaveAttribute('aria-pressed','false');
  await page.locator('#screen-variants-trigger').click();
  await page.locator('#screen-variants-list [data-variant-id="'+variantId+'"]').click();
  await expect(size).toHaveValue('24');await expect(bold).toHaveAttribute('aria-pressed','true');
  await expect(panel.getByLabel('Межбуквенный интервал',{exact:true})).toHaveValue('3');
  await expect(page.locator('[data-visual-node="'+nodeId+'"] .visual-surface')).toHaveCSS('font-size','24px');
});

test('every profile property has one explicit inspector presentation', async ({request})=>{
  const {base}=await seedText(request);
  const response=await request.get(base+'/profile',{headers});
  expect(response.ok(),await response.text()).toBeTruthy();
  const profile=await response.json();
  const {inspectorCoverage,inspectorSections,internalInspectorFields}=await importFrontendModule('inspector-schema');
  const names=[...new Set(profile.kinds.flatMap(kind=>Object.keys(kind.properties)))];
  expect(inspectorCoverage(names)).toEqual({missing:[],duplicate:[]});
  expect(inspectorSections.flatMap(s=>s.groups.flatMap(g=>g.fields)).concat(internalInspectorFields).filter(n=>!names.includes(n))).toEqual([]);
});

test('inspector prioritizes common properties for the selected kind and reveals relevant layout controls',async({page,request},testInfo)=>{
  const {documentId,screenId,nodeId,base}=await seedText(request);
  const button=randomUUID(),frame=randomUUID();
  await post(request,base+'/commands/add-node',{commandId:randomUUID(),nodeId:button,parentId:screenId,kind:'Button',properties:{x:number(200),text:{type:'string',value:'Continue'}}});
  await post(request,base+'/commands/add-node',{commandId:randomUUID(),nodeId:frame,parentId:screenId,kind:'Frame',properties:{x:number(370),width:number(300)}});
  await page.goto('/documents/'+documentId);await login(page);
  await page.locator('#screens button.screen-select').first().click();
  const panel=page.locator('#visual-inspector');
  const select=async id=>page.locator('[role=treeitem][data-id="'+id+'"]').press('Enter');
  const sections=()=>panel.locator('[data-inspector-section]').evaluateAll(els=>els.map(e=>e.dataset.inspectorSection));
  await select(button);
  await expect.poll(sections).toEqual(['content','text','fill','border','states','geometry','effects']);
  await page.setViewportSize({width:1440,height:900});
  await page.locator('#shell-design').evaluate(el=>el.scrollTop=0);
  await page.screenshot({path:testInfo.outputPath('button-common-properties.png')});
  await expect(panel.locator('.typography-editor')).toBeVisible();
  await expect(panel.locator('.border-editor')).toBeVisible();
  await expect(panel.locator('#visual-property-layout')).toHaveCount(0);
  await expect(panel.getByLabel('Цвет рамки при фокусе',{exact:true})).toBeHidden();
  await panel.getByText('Фокус',{exact:true}).click();
  await expect(panel.getByLabel('Цвет рамки при фокусе',{exact:true})).toBeVisible();
  await panel.getByText('Фокус',{exact:true}).click();
  await page.setViewportSize({width:1440,height:1550});
  await panel.screenshot({path:testInfo.outputPath('button-structured-inspector.png')});
  await page.setViewportSize({width:1440,height:950});
  const scroll=page.locator('#shell-design');
  await scroll.evaluate(el=>el.scrollTop=el.scrollHeight);
  await expect.poll(()=>scroll.evaluate(el=>el.scrollTop)).toBeGreaterThan(0);
  await select(nodeId);
  await expect.poll(sections).toEqual(['content','text','geometry','effects']);
  await expect.poll(()=>scroll.evaluate(el=>el.scrollTop)).toBe(0);
  const advancedText=panel.locator('[data-inspector-section=text] > details.inspector-group-details');
  await expect(advancedText).toHaveCount(1);
  await expect(advancedText.locator('summary')).toBeVisible();
  await expect(advancedText.locator('#visual-property-digitWidth')).toBeHidden();
  await advancedText.locator('summary').click();
  await expect(advancedText.locator('#visual-property-digitWidth')).toBeVisible();
  await select(frame);
  await expect.poll(sections).toEqual(['fill','border','layout','geometry','effects']);
  await expect(panel.getByLabel('Полосы прокрутки',{exact:true})).toHaveCount(0);
  await expect(panel.getByLabel('Между элементами',{exact:true})).toHaveCount(0);
  await panel.getByLabel('Переполнение',{exact:true}).selectOption('ScrollVertical');
  await expect(panel.getByLabel('Полосы прокрутки',{exact:true})).toBeVisible();
  await panel.getByLabel('Компоновка',{exact:true}).selectOption('Horizontal');
  await expect(panel.getByLabel('Между элементами',{exact:true})).toBeVisible();
  await panel.getByLabel('Компоновка',{exact:true}).selectOption('Grid');
  await expect(panel.getByLabel('Между элементами',{exact:true})).toHaveCount(0);
  await expect(panel.getByLabel('Столбцы Grid 1 режим',{exact:true})).toBeVisible();
  await panel.getByLabel('Переполнение',{exact:true}).selectOption('Clip');
  await expect(panel.getByLabel('Полосы прокрутки',{exact:true})).toHaveCount(0);
});
