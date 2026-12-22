const { openCreateDocument } = require('./home-dialogs');
const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');

async function open(page) {
  await page.goto('/');
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await openCreateDocument(page); await page.getByLabel('Имя нового документа').fill('Style editor');
  await page.getByRole('button', { name: 'Создать документ', exact: true }).click();
  await show(page, 'styles');
  await expect(page.getByRole('heading', { name: 'Стили оформления' })).toBeVisible();
}

async function explicitStyleProperty(page,label){
  await page.getByRole('button',{name:label+': источник',exact:true}).click();
  await page.getByRole('button',{name:'Явное значение',exact:true}).click();
}
test('independent typography and inherited text styles require explicit creation', async ({ page, request }) => {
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
  await page.getByRole('button',{name:'Размер шрифта: источник',exact:true}).click();
  await page.getByRole('button',{name:/Heading/}).click();
  await page.getByLabel('Цвет текста',{exact:true}).fill('#123456FF');
  await page.getByRole('button',{name:'Подчёркнутый',exact:true}).click();

  // Source selection and keyboard input are local drafts until Save.
  await page.locator('#styles-name').focus();
  await page.keyboard.press('End');
  const uncommitted = await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json();
  expect(uncommitted.total).toBe(0);
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('1');
  await expect(page.locator('#styles-preview [data-theme=Light] .style-text-sample')).toHaveCSS('font-size','24px');
  await expect(page.locator('#styles-preview [data-theme=Dark] .style-text-sample')).toHaveCSS('font-size','28px');

  await page.locator('#styles-list').selectOption('');
  await page.locator('#styles-name').fill('text.heading');
  await page.locator('#styles-based-on').selectOption({ label: 'text.base' });
  await page.getByRole('button',{name:'Курсив',exact:true}).click();
  await expect(page.getByRole('button',{name:'Подчёркнутый',exact:true})).toHaveAttribute('aria-pressed','true');
  await page.getByRole('button',{name:'Подчёркнутый',exact:true}).click();
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('2');
  const persisted = await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json();
  const base = persisted.items.find(item => item.name === 'text.base');
  const heading = persisted.items.find(item => item.name === 'text.heading');
  expect(base.fields.fontSize.type).toBe('token');
  expect(heading.fields.underline.value).toBe(false);
  expect(heading.basedOnStyleId).toBe(base.id);
  expect(heading.fields.fontStyle.value).toBe('Italic');

  await page.locator('#styles-list').selectOption(heading.id);
  await expect(page.locator('#styles-preview [data-theme=Light] .style-text-sample')).toHaveCSS('color','rgb(18, 52, 86)');
  await expect(page.locator('#styles-preview [data-theme=Light] .style-text-sample')).toHaveCSS('font-style','italic');
  await expect(page.locator('#styles-preview [data-theme=Light] .style-text-sample')).toHaveCSS('text-decoration-line','none');
  await page.getByRole('button',{name:'Подчёркнутый: источник',exact:true}).click();
  await page.getByRole('button',{name:/Наследовать/}).click();
  await expect(page.locator('#styles-preview [data-theme=Light] .style-text-sample')).toHaveCSS('text-decoration-line','underline');
  await expect.poll(async()=>{const r=await (await request.get(`/api/v1/documents/${id}/styles`,{headers})).json();return r.items.find(s=>s.id===heading.id).fields.underline;}).toBeUndefined();
});

test('border style editor supports partial fields and rejects invalid color without saving', async ({ page, request }) => {
  await open(page);
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.primary');
  await explicitStyleProperty(page,'Радиус углов');
  await page.locator('input[aria-label="Радиус углов: значение"]').fill('8');
  await explicitStyleProperty(page,'Цвет рамки');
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
  await explicitStyleProperty(page,'Толщина рамки');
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
  await explicitStyleProperty(page,'Толщина рамки');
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
  await page.getByRole('button',{name:'Шрифт: источник',exact:true}).click();
  await page.getByRole('button',{name:/type.body/}).click();
  await page.getByRole('button',{name:'Размер шрифта: источник',exact:true}).click();
  await page.getByRole('button',{name:/type.body/}).click();
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('1');
  await expect(page.locator('#styles-preview [data-theme=Light] .style-text-sample')).toHaveCSS('font-family','Arial, sans-serif');

  const styles = await (await request.get(`/api/v1/documents/${id}/styles`, { headers })).json();
  expect(styles.items[0].fields.fontSize.type).toBe('token');
  const typography = await (await request.get(`/api/v1/documents/${id}/tokens`, { headers })).json();
  expect(styles.items[0].fields.fontSize.tokenId)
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
  await page.getByRole('button',{name:'Размер шрифта: источник',exact:true}).click();
  await page.getByRole('button',{name:/Font Size/}).click();
  await page.getByRole('button', { name: 'Создать стиль' }).click();
  await expect(page.locator('#styles-total')).toContainText('1');
  const preview = page.locator('#styles-preview');
  await expect(preview.locator('[data-theme=Light] .style-text-sample')).toHaveCSS('font-size','18px');
  await expect(preview.locator('[data-theme=Dark] .style-text-sample')).toHaveCSS('font-size','22px');
});

test('existing styles apply valid changes automatically and reject invalid intermediate input', async ({ page, request }) => {
  await open(page);
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.auto');
  await explicitStyleProperty(page,'Радиус углов');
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
  await page.getByRole('button',{name:'Радиус углов: источник',exact:true}).click();
  await page.getByRole('button',{name:'По умолчанию',exact:true}).click();
  await expect.poll(async () => (await read()).fields.cornerRadius).toBeUndefined();
});

test('automatic style edits queue newer input during an acknowledgement without replacing another field', async ({ page, request }) => {
  await open(page);
  const id = page.url().split('/').pop();
  const headers = { Authorization: `Bearer ${bearer}` };
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('border.queue');
  await explicitStyleProperty(page,'Радиус углов');
  await explicitStyleProperty(page,'Толщина рамки');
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
  try {
    await radius.fill('12'); await radius.press('Enter');
    await expect.poll(() => count).toBe(1);
    await radius.fill('16'); await radius.press('Enter');
    await width.fill('3'); await width.press('Enter');
  } finally { release(); }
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
  await explicitStyleProperty(page,'Радиус углов');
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
  await explicitStyleProperty(page,'Радиус углов');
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

test('legacy composite style is editable by independent property without losing live token references', async ({page,request},testInfo)=>{
  await open(page);
  const {randomUUID}=require('node:crypto');
  const id=page.url().split('/').pop(),base='/api/v1/documents/'+id,headers={Authorization:'Bearer '+bearer};
  const tokenId=randomUUID(),colorId=randomUUID(),parentId=randomUUID(),childId=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),nodeId=randomUUID();
  let rev=0;
  const post=async(command,data)=>{
    const response=await request.post(base+'/commands/'+command,{headers,data:{commandId:randomUUID(),...data}});
    expect(response.ok(),await response.text()).toBeTruthy(); const body=await response.json();rev=body.revision;return body;
  };
  const themed=(size,weight)=>({expression:'literal',value:{type:'typography',fontFamily:'Arial',fontSize:size,fontWeight:weight,lineHeight:1.4,letterSpacing:0}});
  await post('add-token',{tokenId,name:'typography.body',type:2,values:{Light:themed(18,400),Dark:themed(20,700)}});
  const color=(red,green,blue)=>({expression:'literal',value:{type:'color',red,green,blue,alpha:255}});
  await post('add-token',{tokenId:colorId,name:'text.color',type:0,values:{Light:color(18,24,40),Dark:color(250,250,250)}});
  await post('upsert-style',{expectedRevision:rev,style:{id:parentId,name:'Основной текст',type:0,fields:{fontSize:{type:'number',value:24},underline:{type:'boolean',value:true},textColor:{type:'token',tokenId:colorId}}}});
  await post('upsert-style',{expectedRevision:rev,style:{id:childId,name:'Подзаголовок',type:0,basedOnStyleId:parentId,fields:{typography:{type:'token',tokenId},fontWeight:{type:'number',value:700},fontStyle:{type:'enum',value:'Normal'}}}});
  await post('add-page',{pageId});
  await post('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
  await post('add-node',{nodeId,parentId:screenId,kind:'Text',properties:{text:{type:'string',value:'Утренний кофе'},textStyle:{type:'style',styleId:childId}}});
  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'styles');
  await page.locator('#styles-list').selectOption(childId);
  const sample=page.locator('#styles-preview [data-theme=Light] .style-text-sample');
  await expect(sample).toHaveCSS('font-size','18px');
  await expect(sample).toHaveCSS('font-weight','700');
  await expect(sample).toHaveCSS('text-decoration-line','underline');
  await page.getByRole('button',{name:'Размер шрифта: источник',exact:true}).click();
  await page.getByRole('button',{name:/Наследовать/}).click();
  await expect(sample).toHaveCSS('font-size','24px');
  const saved=async()=>{const r=await (await request.get(base+'/styles',{headers})).json();return r.items.find(s=>s.id===childId);};
  await expect.poll(async()=> (await saved()).fields.typography).toBeUndefined();
  expect((await saved()).fields.fontSize).toBeUndefined();
  expect((await saved()).fields.fontFamily.tokenId).toBe(tokenId);
  expect((await saved()).fields.lineHeight.tokenId).toBe(tokenId);
  expect((await saved()).fields.fontWeight.value).toBe(700);
  await page.getByRole('button',{name:'Шрифт: источник',exact:true}).click();
  await page.screenshot({path:testInfo.outputPath('typography.png')});
  await page.keyboard.press('Escape');
  await page.screenshot({path:testInfo.outputPath('typography-closed.png')});
  await show(page,'layers');
  await page.locator('#screens button.screen-select').first().click();
  const surface=page.locator(`[data-visual-node="${nodeId}"] > .visual-surface`);
  await expect(surface).toHaveCSS('font-size','24px');
  await expect(surface).toHaveCSS('font-weight','700');
  await expect(surface).toHaveCSS('text-decoration-line','underline');
});

test('visual border control edits independent corners, preserves presence and works in inspector', async ({page,request},testInfo)=>{
  const {base,headers,screenId,nodeId,dropdown}=await openFrameInspector(page,request);
  const surface=page.locator(`[data-visual-node="${nodeId}"] > .visual-surface`);
  const read=async path=>(await (await request.get(base+path,{headers})).json());
  const properties=async()=> (await read('/nodes?screenId='+screenId+'&fields=properties')).items.find(n=>n.id===nodeId).properties;
  await show(page,'tokens');
  await page.locator('#token-menu-open').click(); await page.locator('#new-token-open').click();
  await page.getByLabel('Имя токена',{exact:true}).fill('corner.large');
  await page.locator('#new-token-type').selectOption('Dimension');
  await page.locator('#new-token-category').selectOption('Radius');
  await page.getByLabel('Light',{exact:true}).fill('24'); await page.getByLabel('Dark',{exact:true}).fill('28');
  await page.getByRole('button',{name:'Создать токен'}).click();
  await expect(page.locator('#token-detail-title')).toHaveText('corner.large');
  const tokenId=(await read('/tokens')).items.find(t=>t.name==='corner.large').id;
  await show(page,'styles');
  await page.locator('#styles-type').selectOption('BorderStyle');
  await page.locator('#styles-name').fill('Граница карточки');
  await page.getByLabel('Радиус углов: значение',{exact:true}).fill('8');
  await page.getByLabel('Цвет рамки: значение',{exact:true}).fill('#83A7FFFF');
  await page.getByLabel('Толщина рамки: значение',{exact:true}).fill('2');
  const border=page.locator('#styles-fields .border-editor');
  const toggle=border.getByRole('button',{name:'Отдельные радиусы углов'});
  await expect(toggle).toHaveAttribute('aria-expanded','false');
  await toggle.click();
  await expect(border.getByLabel('Верхний левый угол: значение',{exact:true})).toHaveValue('8');
  await border.getByRole('button',{name:'Верхний правый угол: источник',exact:true}).click();
  await page.getByRole('button',{name:/corner.large/}).click();
  await border.getByLabel('Нижний левый угол: значение',{exact:true}).fill('12');
  await border.getByLabel('Нижний правый угол: значение',{exact:true}).fill('0');
  await border.getByRole('button',{name:'Перейти к полю: Нижний левый угол',exact:true}).click();
  await expect(border.getByLabel('Нижний левый угол: значение',{exact:true})).toBeFocused();
  await expect(border.locator('.border-mini-corner--bl')).toHaveAttribute('data-active','true');
  await expect(border.locator('.border-mini-shape')).toHaveCSS('border-top-right-radius','24px');
  await expect(border.locator('.border-mini-shape')).toHaveCSS('border-bottom-right-radius','0px');
  await expect(page.locator('#styles-preview [data-theme=Dark] .style-border-sample')).toHaveCSS('border-top-right-radius','28px');
  await page.locator('#styles-save').click();
  await expect(page.locator('#styles-status')).toHaveText('Стиль сохранён.');
  const saved=(await read('/styles')).items[0];
  expect(saved.fields.radiusTopLeft).toBeUndefined();
  expect(saved.fields.radiusTopRight).toEqual({type:'token',tokenId});
  expect(saved.fields.radiusBottomRight).toEqual({type:'number',value:0});
  const rev=(await read('/styles')).revision;
  await toggle.click(); await toggle.click();
  expect((await read('/styles')).revision).toBe(rev);
  await page.screenshot({path:testInfo.outputPath('border-style.png')});

  await show(page,'design');
  await dropdown.selectOption({label:'Граница карточки'});
  await expect.poll(async()=> (await properties()).borderStyle).toEqual({type:'style',styleId:saved.id});
  const inspector=page.locator('#visual-inspector .border-editor');
  await expect(inspector.getByRole('button',{name:'Отдельные радиусы углов'})).toHaveAttribute('aria-expanded','true');
  await expect(inspector.locator('#visual-property-radiusTopRight')).toHaveValue('24');
  await expect(inspector.locator('.border-mini-shape')).toHaveCSS('border-top-right-radius','24px');
  await expect(surface).toHaveCSS('border-top-right-radius','24px');
  const initial=await properties();
  expect(initial.radiusTopRight).toBeUndefined();
  await inspector.locator('#visual-property-radiusTopRight').fill('6');
  await inspector.locator('#visual-property-radiusTopRight').press('Enter');
  await expect.poll(async()=> (await properties()).radiusTopRight).toEqual({type:'number',value:6});
  await expect(surface).toHaveCSS('border-top-right-radius','6px');
  await inspector.getByRole('button',{name:'Сбросить к стилю: Верхний правый радиус'}).click();
  await expect.poll(async()=> (await properties()).radiusTopRight).toBeUndefined();
  await expect(surface).toHaveCSS('border-top-right-radius','24px');
  await expect(inspector.locator('.border-mini-shape')).toHaveCSS('border-top-right-radius','24px');
  await page.screenshot({path:testInfo.outputPath('border-inspector.png')});
});

test('border inspector reflects the variant style instead of a masked base radius', async ({page,request})=>{
  const {randomUUID}=require('node:crypto');
  const {base,headers,screenId,nodeId}=await openFrameInspector(page,request);
  const read=async path=>(await (await request.get(base+path,{headers})).json());
  const post=async(command,data)=>{
    const response=await request.post(base+'/commands/'+command,{headers,data:{commandId:randomUUID(),...data}});
    expect(response.ok(),await response.text()).toBeTruthy();return response.json();
  };
  const styleId=randomUUID(),variantId=randomUUID(),num=value=>({type:'number',value});
  await post('set-node-properties',{nodeId,properties:{cornerRadius:num(8),radiusTopRight:num(15),borderWidth:num(2)}});
  await post('upsert-style',{expectedRevision:(await read('/styles')).revision,style:{id:styleId,name:'Variant border',type:1,fields:{radiusTopRight:num(24)}}});
  await post('add-screen-variant',{screenId,variantId,name:'Alternate'});
  await post('set-screen-variant-override',{screenId,variantId,nodeId,property:'borderStyle',value:{type:'style',styleId}});
  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens button.screen-select').first().click();
  await page.locator(`[role=treeitem][data-id="${nodeId}"]`).press('Enter');
  const surface=page.locator(`[data-visual-node="${nodeId}"] > .visual-surface`);
  const inspector=page.locator('#visual-inspector .border-editor');
  await expect(surface).toHaveCSS('border-top-right-radius','15px');
  await expect(inspector.locator('#visual-property-radiusTopRight')).toHaveValue('15');
  await page.locator('#screen-variants-trigger').click();
  await page.locator('#screen-variants-list [data-variant-id="'+variantId+'"]').click();
  await expect(surface).toHaveCSS('border-top-right-radius','24px');
  await expect(inspector.locator('#visual-property-radiusTopRight')).toHaveValue('24');
  await expect(inspector.locator('.border-mini-shape')).toHaveCSS('border-top-right-radius','24px');
});
