const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');

async function open(page) {
  await page.goto('/');
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.getByLabel('Имя нового документа').fill('Style editor');
  await page.getByRole('button', { name: 'Создать документ', exact: true }).click();
  await show(page, 'styles');
  await expect(page.getByRole('heading', { name: 'Стили оформления' })).toBeVisible();
}

test('new composite typography and inherited text styles require explicit creation', async ({ page, request }) => {
  await open(page);
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  await show(page, 'tokens');
  await page.locator('#token-menu-open').click(); await page.locator('#new-token-open').click();
  await page.locator('#new-token-name').fill('Heading');
  await page.locator('#new-token-type').selectOption('Typography');
  await expect(page.locator('#new-token-light-typography')).toBeVisible();
  await page.locator('#new-token-light-fontSize-value').fill('24');
  await page.locator('#new-token-dark-fontSize-value').fill('28');
  await page.getByRole('button', { name: 'Создать токен' }).click();
  await expect(page.locator('#token-detail-title')).toHaveText('Heading');

  await show(page, 'styles');
  await page.locator('#styles-name').fill('text.base');
  await page.locator('input[aria-label="Типографика: переопределить"]').check();
  await page.locator('select[aria-label="Типографика: источник"]').selectOption('alias');
  await page.locator('select[aria-label="Типографика: ссылка на токен"]').selectOption({ label: 'Heading' });
  await page.locator('input[aria-label="Цвет текста: переопределить"]').check();

  // Source selection and keyboard input are local drafts until Save.
  await page.locator('#styles-name').focus();
  await page.keyboard.press('End');
  const uncommitted = await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json();
  expect(uncommitted.total).toBe(0);
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('1');
  await expect(page.locator('#styles-preview')).toContainText('Light:');

  await page.locator('#styles-list').selectOption('');
  await page.locator('#styles-name').fill('text.heading');
  await page.locator('#styles-based-on').selectOption({ label: 'text.base' });
  await page.locator('input[aria-label="Начертание: переопределить"]').check();
  await page.locator('select[aria-label="Начертание"]').selectOption('Italic');
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('2');
  const persisted = await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json();
  const base = persisted.items.find(item => item.name === 'text.base');
  const heading = persisted.items.find(item => item.name === 'text.heading');
  expect(base.fields.typography.type).toBe('token');
  expect(heading.basedOnStyleId).toBe(base.id);
  expect(heading.fields.fontStyle.value).toBe('Italic');

  await page.locator('#styles-list').selectOption(heading.id);
  await expect(page.locator('#styles-preview')).toContainText('textColor');
});

test('border style editor supports partial fields and rejects invalid color without saving', async ({ page, request }) => {
  await open(page);
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.primary');
  await page.locator('input[aria-label="Радиус углов: переопределить"]').check();
  await page.locator('input[aria-label="Радиус углов: значение"]').fill('8');
  await page.locator('input[aria-label="Цвет рамки: переопределить"]').check();
  await page.locator('input[aria-label="Цвет рамки: значение"]').fill('bad');
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-error')).toContainText('#RRGGBB');
  expect((await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json()).total).toBe(0);
  await page.locator('input[aria-label="Цвет рамки: значение"]').fill('#123456');
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('1');
  const persisted = await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json();
  expect(persisted.items[0].type).toBe(1);
  expect(persisted.items[0].fields.cornerRadius.value).toBe(8);
});

async function openFrameInspector(page, request) {
  const { randomUUID } = require('node:crypto');
  const documentId = randomUUID(), pageId = randomUUID(), screenId = randomUUID(), nodeId = randomUUID();
  const base = `/api/v1/documents/${documentId}`;
  const headers = { Authorization: `Bearer ${bearer}` };
  const post = async (path, data) => {
    const response = await request.post(path, { headers, data });
    expect(response.ok(), await response.text()).toBeTruthy();
  };
  await post('/api/v1/documents', { documentId, name: 'Style choice refresh' });
  await post(`${base}/commands/add-page`, { commandId: randomUUID(), pageId });
  await post(`${base}/commands/add-screen`, { commandId: randomUUID(), pageId, screenId, dimensions: { width: 800, height: 600 } });
  const localBorder = { type: 'color', red: 12, green: 34, blue: 56, alpha: 255 };
  await post(`${base}/commands/add-node`, {
    commandId: randomUUID(), nodeId, parentId: screenId, kind: 'Frame',
    properties: { borderColor: localBorder }
  });
  await page.goto(`/documents/${documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens button.screen-select').first().click();
  await show(page, 'layers');
  const frame = page.locator(`[role=treeitem][data-id="${nodeId}"]`);
  await frame.press('Enter');
  return { base, headers, screenId, nodeId, frame, localBorder, dropdown: page.locator('#visual-property-borderStyle') };
}

test('border style choices stay current while the same frame is selected', async ({ page, request }) => {
  const { frame, dropdown } = await openFrameInspector(page, request);
  await expect(dropdown).toContainText('Нет стилей данного типа');

  await show(page, 'styles');
  await page.locator('#styles-type').selectOption('BorderStyle');
  const name = page.locator('#styles-name');
  await name.fill('border.original');
  await page.getByLabel('Толщина рамки: переопределить').check();
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-list')).toContainText('border.original');
  await expect(dropdown).toContainText('border.original');

  await name.fill('border.renamed');
  await name.press('Enter');
  await expect(page.locator('#styles-list')).toContainText('border.renamed');
  await expect(dropdown).toContainText('border.renamed');
  await expect(dropdown).not.toContainText('border.original');

  await page.locator('#undo').click();
  await expect(page.locator('#styles-list')).toContainText('border.original');
  await expect(dropdown).toContainText('border.original');
  await expect(dropdown).not.toContainText('border.renamed');
  await page.locator('#undo').click();
  await expect(page.locator('#styles-list')).not.toContainText('border.original');
  await expect(dropdown).toContainText('Нет стилей данного типа');
  await expect(frame).toHaveAttribute('aria-selected', 'true');
});

test('choosing no border style removes only the frame reference and can be undone', async ({ page, request }) => {
  const { base, headers, screenId, nodeId, localBorder, dropdown } = await openFrameInspector(page, request);
  const surface = page.locator(`[data-visual-node="${nodeId}"] > .visual-surface`);
  const read = async path => {
    const response = await request.get(path, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  };
  const properties = async () => (await read(`${base}/nodes?screenId=${screenId}&fields=properties`))
    .items.find(node => node.id === nodeId).properties;

  await show(page, 'styles');
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.detachable');
  await page.getByLabel('Толщина рамки: переопределить').check();
  await page.getByLabel('Толщина рамки: значение').fill('4');
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(dropdown).toContainText('border.detachable');
  const [{ id: styleId }] = (await read(`${base}/styles`)).items;

  await show(page, 'design');
  await dropdown.selectOption({ label: 'border.detachable' });
  await expect.poll(async () => (await properties()).borderStyle).toEqual({ type: 'style', styleId });
  await expect(surface).toHaveCSS('border-top-width', '4px');
  await dropdown.locator('..').locator('..').getByRole('button',{name:'Управление стилями'}).click();
  await expect(page.locator('#styles-list')).toBeVisible();
  await expect(page.locator('#styles-list')).toHaveValue(styleId);
  await expect(page.locator('#styles-usages')).toContainText('borderStyle');
  await show(page, 'design');
  await dropdown.selectOption({ label: 'Без стиля' });
  await expect.poll(async () => (await properties()).borderStyle).toBeUndefined();
  await expect(dropdown).toHaveValue('');
  await expect(surface).toHaveCSS('border-top-width', '0px');
  expect((await properties()).borderColor).toEqual(localBorder);
  expect((await read(`${base}/styles`)).items).toEqual(expect.arrayContaining([expect.objectContaining({ id: styleId })]));

  await page.locator('#undo').click();
  await expect(dropdown).toHaveValue(styleId);
  await expect(surface).toHaveCSS('border-top-width', '4px');
});

test('DTCG import is visible and imported typography can be applied to a reusable text style', async ({ page, request }) => {
  await open(page);
  const { randomUUID } = require('node:crypto');
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  const makeTheme = size => ({
    font: { size: { body: {
      $type: 'dimension',
      $value: { value: size, unit: 'px' },
      $extensions: { 'org.figvam': { type: 'Dimension', category: 'FontSize' } }
    } } },
    type: { body: { $type: 'typography',
      $value: {
        fontFamily: 'Arial', fontSize: '{font.size.body}',
        fontWeight: 400, letterSpacing: { value: -0.5, unit: 'px' }, lineHeight: 1.25
      }
    } }
  });
  const imported = await request.post(`/api/v1/documents/${id}/commands/import-design-tokens`, {
    headers,
    data: {
      commandId: randomUUID(), expectedRevision: 0,
      lightJson: JSON.stringify(makeTheme(16)),
      darkJson: JSON.stringify(makeTheme(19)),
      dimensionTypes: {}
    }
  });
  expect(imported.ok(), await imported.text()).toBeTruthy();
  await show(page, 'tokens');
  await expect(page.locator('#tokens-list')).toContainText('type.body');
  await show(page, 'styles');

  await page.locator('#styles-name').fill('text.imported');
  await page.locator('input[aria-label="Типографика: переопределить"]').check();
  await page.locator('select[aria-label="Типографика: источник"]').selectOption('alias');
  await page.locator('select[aria-label="Типографика: ссылка на токен"]').selectOption({ label: 'type.body' });
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('1');
  await expect(page.locator('#styles-preview')).toContainText('Arial');

  const styles = await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json();
  expect(styles.items[0].fields.typography.type).toBe('token');
  const typography = await (await request.get(`/api/v1/documents/${id}/tokens`, { headers })).json();
  expect(styles.items[0].fields.typography.tokenId)
    .toBe(typography.items.find(t => t.name === 'type.body').id);
});

test('inline typography preview resolves nested font-size aliases independently for Light and Dark', async ({ page }) => {
  await open(page);
  await show(page, 'tokens');
  await page.locator('#token-menu-open').click(); await page.locator('#new-token-open').click();
  await page.getByLabel('Имя токена', { exact: true }).fill('Font Size');
  await page.locator('#new-token-type').selectOption('Dimension');
  await page.locator('#new-token-category').selectOption('FontSize');
  await page.getByLabel('Light', { exact: true }).fill('18');
  await page.getByLabel('Dark', { exact: true }).fill('22');
  await page.getByRole('button', { name: 'Создать токен' }).click();
  await expect(page.locator('#token-detail-title')).toHaveText('Font Size');

  await show(page, 'styles');
  await page.locator('#styles-name').fill('text.inline');
  await page.locator('input[aria-label="Типографика: переопределить"]').check();
  await page.locator('select[aria-label="Размер: источник"]').selectOption('alias');
  await page.locator('select[aria-label="Размер: токен"]').selectOption({ label: 'Font Size' });
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('1');
  const preview = page.locator('#styles-preview');
  await expect(preview).toContainText('Light: typography = Arial · 18 px');
  await expect(preview).toContainText('Dark: typography = Arial · 22 px');
  await expect(preview).not.toContainText('typography = —');
});

test('existing styles apply valid changes automatically and reject invalid intermediate input', async ({ page, request }) => {
  await open(page);
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.auto');
  await page.getByLabel('Радиус углов: переопределить').check();
  await page.getByLabel('Радиус углов: значение').fill('8');
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('1');
  await expect(page.locator('#styles-save')).toBeHidden();
  const read = async () => (await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json()).items[0];
  const radius = page.getByLabel('Радиус углов: значение');
  await radius.fill('bad'); await radius.press('Enter');
  await expect(page.locator('#styles-error')).toContainText('Введите число');
  expect((await read()).fields.cornerRadius.value).toBe(8);
  await radius.fill('12'); await radius.press('Tab');
  await expect.poll(async () => (await read()).fields.cornerRadius.value).toBe(12);
  await expect(page.locator('#styles-status')).toHaveText('Стиль сохранён.');
  await page.locator('#styles-name').fill('border.renamed');
  await page.locator('#styles-name').press('Enter');
  await expect.poll(async () => (await read()).name).toBe('border.renamed');
  await expect(page.locator('#styles-status')).toHaveText('Стиль сохранён.');
  await page.getByLabel('Радиус углов: переопределить').uncheck();
  await expect.poll(async () => (await read()).fields.cornerRadius).toBeUndefined();
});

test('automatic style edits queue newer input during an acknowledgement without replacing another field', async ({ page, request }) => {
  await open(page);
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.queue');
  await page.getByLabel('Радиус углов: переопределить').check();
  await page.getByLabel('Толщина рамки: переопределить').check();
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-save')).toBeHidden();
  await expect(page.locator('#styles-status')).toHaveText('Стиль сохранён.');
  let release, count = 0;
  const gate = new Promise(resolve => { release = resolve; });
  await page.route('**/commands/upsert-style', async route => {
    if (++count === 1) await gate;
    await route.continue();
  });
  const radius = page.getByLabel('Радиус углов: значение');
  const width = page.getByLabel('Толщина рамки: значение');
  await radius.fill('12'); await radius.press('Enter');
  await expect.poll(() => count).toBe(1);
  await radius.fill('16'); await radius.press('Enter');
  await width.fill('3'); await width.press('Enter');
  release();
  const read = async () => (await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json()).items[0];
  await expect.poll(async () => [(await read()).fields.cornerRadius.value, (await read()).fields.borderWidth.value]).toEqual([16, 3]);
  await expect(page.locator('#styles-status')).toHaveText('Стиль сохранён.');
  await expect(radius).toHaveValue('16');
  await expect(width).toHaveValue('3');
  expect(count).toBe(2);
});

test('a conflicting automatic style edit does not overwrite a collaborator on blur', async ({ page, request }) => {
  await open(page);
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.conflict');
  await page.getByLabel('Радиус углов: переопределить').check();
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-status')).toHaveText('Стиль сохранён.');
  const read = async () => (await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json());
  let release, count = 0;
  const gate = new Promise(resolve => { release = resolve; });
  await page.route('**/commands/upsert-style', async route => {
    if (++count === 1) await gate;
    await route.continue();
  });
  const radius = page.getByLabel('Радиус углов: значение');
  await radius.fill('12'); await radius.press('Enter');
  await expect.poll(() => count).toBe(1);
  const before = await read(), style = before.items[0];
  const remote = await request.post(`/api/v1/documents/${id}/commands/upsert-style`, {
    headers, data: { commandId: require('node:crypto').randomUUID(), expectedRevision: before.revision,
      style: { ...style, fields: { ...style.fields, cornerRadius: { type: 'number', value: 25 } } } }
  });
  expect(remote.ok()).toBeTruthy();
  release();
  await expect(page.locator('#styles-error')).toContainText('Документ изменился');
  await expect(page.locator('#revision')).toContainText(String(before.revision + 1));
  await radius.press('Tab');
  await expect(radius).toHaveValue('12');
  expect((await read()).items[0].fields.cornerRadius.value).toBe(25);
  expect(count).toBe(1);
  await radius.fill('18'); await radius.press('Enter');
  await expect.poll(async () => (await read()).items[0].fields.cornerRadius.value).toBe(18);
});

test('a later edit back to the original value survives an in-flight save and style selection change', async ({page,request}) => {
  await open(page);
  const id=page.url().split('/').pop(), headers={Authorization:`Bearer ${bearer}`};
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.original');
  await page.getByLabel('Радиус углов: переопределить').check();
  await page.getByLabel('Радиус углов: значение').fill('8');
  await page.locator('#styles-save').click();
  await expect(page.locator('#styles-status')).toHaveText('Стиль сохранён.');
  let release,count=0;
  const gate=new Promise(resolve=>{release=resolve;});
  await page.route('**/commands/upsert-style',async route=>{
    if(++count===1)await gate;
    await route.continue();
  });
  const radius=page.getByLabel('Радиус углов: значение');
  await radius.fill('12');await radius.press('Enter');
  await expect.poll(()=>count).toBe(1);
  await radius.fill('8');await radius.press('Enter');
  await page.locator('#styles-list').selectOption('');
  release();
  const read=async()=> (await (await request.get(`/api/v1/documents/${id}/styles`,{headers})).json()).items[0];
  await expect.poll(()=>count).toBe(2);
  await expect.poll(async()=> (await read()).fields.cornerRadius.value).toBe(8);
  await expect(page.locator('#styles-status')).toHaveText('Стиль сохранён.');
  await expect(page.locator('#styles-list')).toHaveValue('');
  await page.locator('#styles-list').selectOption({label:'border.original'});
  await expect(radius).toHaveValue('8');
});
