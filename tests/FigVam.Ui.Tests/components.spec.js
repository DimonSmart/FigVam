const {pickAsset}=require('./image-library-helpers');
const { test, expect, bearer } = require('./fixtures');
const { show, openSize, closeSize} = require('./ui-panels');
const { randomUUID } = require('node:crypto');

test('catalog searches, pages and reads detail and usages at the editor revision', async ({ page }) => {
  const id = randomUUID(), headers = { Authorization: `Bearer ${bearer}` };
  expect((await page.request.post('/api/v1/documents', { headers, data: { documentId: id, name: 'Catalog' } })).ok()).toBeTruthy();
  const componentId = randomUUID(), revisions = [];
  const component = { id: componentId, name: 'Buttons / Primary', rootNodeId: randomUUID(), description: '<script>description</script>', parameters: [{ id: randomUUID(), name: 'Label', type: 0, defaultValue: { valueType: 'text', value: 'OK' } }], slots: [{ id: randomUUID(), name: 'Content', containerNodeId: 'container' }], variants: [{ id: randomUUID(), name: 'Hover', kind: 1 }] };
  const items = [component, ...Array.from({ length: 19 }, (_, i) => ({ id: randomUUID(), name: 'Items / Item ' + i })), { id: randomUUID(), name: 'Second page' }];
  await page.route('**/api/v1/documents/*/components**', async route => {
    const url = new URL(route.request().url()); revisions.push(url.searchParams.get('revision'));
    const offset = Number(url.searchParams.get('offset') || 0);
    if (url.pathname.endsWith('/visual')) return route.fulfill({ status: 400, json: { code: 'COMPONENT_VISUAL_UNAVAILABLE' } });
    if (url.pathname.endsWith('/references')) return route.fulfill({ json: { items: Array.from({ length: offset ? 1 : 20 }, (_, i) => ({ usageKey: `instance:${offset+i}`,definitionId:componentId,kind:'Instance',nodeId: `node-${offset + i}`,nodeName:`Экземпляр ${offset+i+1}`,pageId:'page',pageName:'Catalog',screenId:'screen',screenName:'Products',chain:[] })), total: 21,directTotal:21,indirectTotal:0,affectedScreenCount:1 } });
    if (url.pathname.endsWith(componentId)) return route.fulfill({ json: { component } });
    const search = url.searchParams.get('search');
    return route.fulfill({ json: { items: search === 'missing' ? [] : items.slice(offset, offset + Number(url.searchParams.get('limit') || 20)), total: search === 'missing' ? 0 : 21 } });
  });
  await page.goto(`/documents/${id}`); await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer); await page.getByRole('button', { name: 'Продолжить', exact: true }).click(); await show(page, 'components');
  await page.getByRole('button', { name: 'Buttons / Primary', exact: true }).click();
  await expect(page.locator('#component-description')).toHaveText('<script>description</script>');
  await expect(page.locator('#component-parameters')).toContainText('Label'); await expect(page.locator('#component-slots')).toContainText('Content'); await expect(page.locator('#component-variants')).toContainText('Hover');
  await page.getByRole('button', { name: 'Найти использования', exact: true }).click();
  await expect(page.locator('#component-usages')).toContainText('Экземпляр 1'); await expect(page.locator('#component-usages')).toContainText('Экземпляр 21');
  await expect(page.locator('#components-list')).toContainText('Second page');
  await page.getByRole('button', { name: 'Сетка компонентов' }).click();
  await expect(page.locator('.component-items-grid').first()).toBeVisible();
  await page.getByRole('button', { name: 'Список компонентов' }).click();
  await expect(page.locator('.component-items-list').first()).toBeVisible();
  await page.getByLabel('Поиск компонентов').fill('missing'); await expect(page.locator('#components-status')).toHaveText('Компоненты не найдены.');
  expect(revisions.length).toBeGreaterThan(3); expect(new Set(revisions).size).toBe(1); expect(revisions[0]).not.toBeNull();
});

test('catalog reports errors and can retry without blocking the editor', async ({ page }) => {
  const id = randomUUID(), headers = { Authorization: `Bearer ${bearer}` };
  expect((await page.request.post('/api/v1/documents', { headers, data: { documentId: id, name: 'Catalog errors' } })).ok()).toBeTruthy();
  let fail = true;
  await page.route('**/api/v1/documents/*/components**', route => fail ? route.fulfill({ status: 403, json: { code: 'FORBIDDEN' } }) : route.fulfill({ json: { items: [], total: 0 } }));
  await page.goto(`/documents/${id}`); await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer); await page.getByRole('button', { name: 'Продолжить', exact: true }).click(); await show(page, 'components');
  await expect(page.locator('#components-error')).toContainText('Нет доступа'); await expect(page.getByRole('heading', { name: 'Холст' })).toBeVisible();
  fail = false; await page.getByRole('button', { name: 'Повторить загрузку каталога' }).click(); await expect(page.locator('#components-status')).toHaveText('Компоненты не найдены.');
});

test('catalog cancels a superseded search and preserves the current result', async ({ page }) => {
  const id = randomUUID(), headers = { Authorization: `Bearer ${bearer}` };
  expect((await page.request.post('/api/v1/documents', { headers, data: { documentId: id, name: 'Catalog race' } })).ok()).toBeTruthy();
  let releaseSlow, slowStarted;
  const slow = new Promise(resolve => { releaseSlow = resolve; });
  const started = new Promise(resolve => { slowStarted = resolve; });
  await page.route('**/api/v1/documents/*/components**', async route => {
    const url = new URL(route.request().url());
    if (!url.pathname.endsWith('/catalog')) return route.fulfill({ status: 400, json: { code: 'COMPONENT_VISUAL_UNAVAILABLE' } });
    const search = url.searchParams.get('search');
    if (search === 'slow') { slowStarted(); await slow; }
    const name = search === 'slow' ? 'Old result' : search === 'fast' ? 'Current result' : 'Initial result';
    try { await route.fulfill({ json: { items: [{ id: randomUUID(), name }], total: 1 } }); } catch (error) { if (search !== 'slow') throw error; }
  });
  await page.goto(`/documents/${id}`); await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer); await page.getByRole('button', { name: 'Продолжить', exact: true }).click(); await show(page, 'components');
  await expect(page.locator('#components-list')).toContainText('Initial result');
  await page.getByLabel('Поиск компонентов').fill('slow'); await started;
  const cancelled = page.waitForEvent('requestfailed', { predicate: req => new URL(req.url()).searchParams.get('search') === 'slow' });
  await page.getByLabel('Поиск компонентов').fill('fast');
  await expect(page.locator('#components-list')).toContainText('Current result');
  expect((await cancelled).failure()?.errorText).toMatch(/abort|cancel/i);
  releaseSlow();
  await expect(page.getByRole('button', { name: 'Current result', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Old result', exact: true })).toHaveCount(0);
});


test('authoring isolates source nodes, resolves variants and restores the former screen', async ({page,request}) => {
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),rootId=randomUUID(),outsideId=randomUUID(),childId=randomUUID(),definitionId=randomUUID(),parameterId=randomUUID(),variantId=randomUUID();
  const headers={Authorization:`Bearer ${bearer}`},base='/api/v1/documents/'+id;
  async function command(name,data){const res=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'Authoring'}})).ok()).toBeTruthy();
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
  await command('add-node',{nodeId:rootId,parentId:screenId,kind:'Frame',name:'Card'});
  await command('add-node',{nodeId:childId,parentId:rootId,kind:'Text',name:'Title',properties:{text:{type:'string',value:'Original'}}});
  await command('add-node',{nodeId:outsideId,parentId:screenId,kind:'Text',name:'Outside',properties:{text:{type:'string',value:'Outside'}}});
  await command('add-component-definition',{componentId:definitionId,rootNodeId:rootId,name:'Authoring / Card',description:''});
  await command('add-component-parameter',{definitionId,parameterId,nodeId:childId,property:'text',name:'Title',type:0,defaultValue:{valueType:'text',value:'Base title'}});
  await command('add-component-variant',{definitionId,variantId,name:'Hover',kind:1,baseVariantId:null,parameterChanges:{[parameterId]:{valueType:'text',value:'Hover title'}}});
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  const canvas=page.locator('#screen-boundary'),outside=canvas.locator('[data-visual-node="'+outsideId+'"]');
  await expect(outside).toBeVisible();
  await show(page,'components');
  await page.getByRole('button',{name:'Authoring / Card',exact:true}).dblclick();
  await expect(page.locator('.component-authoring-bar')).toBeVisible();
  await expect(canvas.locator('[data-visual-node="'+childId+'"]')).toContainText('Base title');
  await expect(outside).toHaveCount(0);
  await expect(page.locator('#layers [data-id="'+outsideId+'"]')).toHaveCount(0);
  await page.getByText('Варианты и дополнительные настройки', { exact: true }).click();
  const variants=page.locator('.component-authoring-variants');
  await variants.getByRole('button',{name:'Hover',exact:true}).click();
  await expect(canvas.locator('[data-visual-node="'+childId+'"]')).toContainText('Hover title');
  await page.locator('#layers [data-id="'+childId+'"]').click();
  await expect(page.locator('.component-authoring-bar')).toContainText('Hover');
  await expect(page.locator('#visual-properties').getByText('Параметр: Title',{exact:true})).toBeVisible();
  await variants.getByRole('button',{name:'Базовый',exact:true}).click();
  await expect(canvas.locator('[data-visual-node="'+childId+'"]')).toContainText('Base title');
  await page.getByRole('button',{name:'← Назад',exact:true}).click();
  await expect(page.locator('.component-authoring-bar')).toHaveCount(0);
  await expect(outside).toBeVisible();
  const definition=(await (await request.get(base+'/components/'+definitionId,{headers})).json()).component;
  expect(definition.rootNodeId).toBe(rootId);
  expect(definition.parameters[0].defaultValue.value).toBe('Base title');
});

// A real document: no catalog or visual endpoint is intercepted.
test('CV-01 CV-10 CV-13 CV-32 UX-007: library renders a readable authored variant without modifying the document', async ({page,request},testInfo)=>{
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),rootId=randomUUID(),childId=randomUUID(),definitionId=randomUUID(),parameterId=randomUUID(),variantId=randomUUID();
  const headers={Authorization:`Bearer ${bearer}`},base='/api/v1/documents/'+id;
  async function command(name,data){const res=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'Component Visualization Gallery'}})).ok()).toBeTruthy();
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
  await command('add-node',{nodeId:rootId,parentId:screenId,kind:'Frame',name:'Card'});
  await command('add-node',{nodeId:childId,parentId:rootId,kind:'Text',name:'Title',properties:{text:{type:'string',value:'Original'}}});
  await command('add-component-definition',{componentId:definitionId,rootNodeId:rootId,name:'Gallery / Card',description:'Variant changes title'});
  await command('add-component-parameter',{definitionId,parameterId,nodeId:childId,property:'text',name:'Title',type:0,defaultValue:{valueType:'text',value:'Base title'}});
  await command('add-component-variant',{definitionId,variantId,name:'Hover',kind:1,baseVariantId:null,parameterChanges:{[parameterId]:{valueType:'text',value:'Hover title'}}});
  const before=await (await request.get(base+'/components/'+definitionId,{headers})).json();
  await page.goto('/documents/'+id);await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'components');await page.getByRole('button',{name:'Gallery / Card',exact:true}).click();
  const preview=page.locator('#component-detail .component-visual-large');
  await expect(preview.locator('[data-visual-node]').filter({hasText:'Base title'}).first()).toBeVisible();
  await expect(page.locator('#components-list .component-visual-host [data-visual-node]').first()).toBeVisible();
  await test.step('UX-007: the default catalog sidebar shows the full variant label and selected value', async () => {
    const toolbar=page.locator('#component-detail .component-preview-toolbar');
    const picker=toolbar.getByRole('combobox',{name:'Вариант',exact:true});
    async function expectReadableSelection(text) {
      await expect(picker.locator('option:checked')).toHaveText(text);
      const measured=await picker.evaluate(select=>{
        const label=select.closest('label');
        const textNode=Array.from(label.childNodes).find(node=>node.nodeType===Node.TEXT_NODE&&node.textContent.trim());
        const range=document.createRange();
        range.selectNodeContents(textNode);
        const labelLines=range.getClientRects().length;
        const style=getComputedStyle(select);
        const textWidth=select.ownerDocument.createElement('canvas').getContext('2d');
        textWidth.font=style.font;
        const padding=(parseFloat(style.paddingLeft)||0)+(parseFloat(style.paddingRight)||0);
        const selectWidth=select.getBoundingClientRect().width;
        return {labelLines,textRoom:selectWidth-padding-24,
          selectedTextWidth:textWidth.measureText(select.selectedOptions[0].textContent).width,
          fitsToolbar:select.getBoundingClientRect().right<=select.closest('.component-preview-toolbar').getBoundingClientRect().right+1};
      });
      expect(measured.labelLines).toBe(1);
      expect(measured.textRoom).toBeGreaterThanOrEqual(measured.selectedTextWidth);
      expect(measured.fitsToolbar).toBeTruthy();
    }
    await expectReadableSelection('Базовый');
    await picker.selectOption({label:'Hover'});
    await expectReadableSelection('Hover');
    await toolbar.screenshot({path:testInfo.outputPath('component-catalog-variant-sidebar.png'),animations:'disabled'});
  });
  await expect(preview.locator('[data-visual-node]').filter({hasText:'Hover title'}).first()).toBeVisible();
  await expect(page.locator('#component-parameters')).toContainText('Hover title');
  await expect(page.locator('#component-parameters')).toContainText('Задано вариантом');
  await preview.screenshot({path:testInfo.outputPath('component-gallery-hover.png'),animations:'disabled'});
  const toolbar=page.locator('#component-detail .component-preview-toolbar');
  await toolbar.getByRole('button',{name:'Увеличить',exact:true}).click();await expect(preview).toHaveClass(/component-visual-expanded/);
  await toolbar.getByRole('button',{name:'100%',exact:true}).click();await expect(preview.locator('.component-visual-content')).toHaveCSS('transform','matrix(1, 0, 0, 1, 0, 0)');
  await toolbar.getByRole('button',{name:'Вместить',exact:true}).click();
  const after=await (await request.get(base+'/components/'+definitionId,{headers})).json();expect(after).toEqual(before);
});


// Real REST sessions and the common Preview renderer; no endpoint is mocked.
test('Playground edits component parameters and variants without changing the source', async ({page,request},testInfo)=>{
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),rootId=randomUUID(),childId=randomUUID(),definitionId=randomUUID(),parameterId=randomUUID(),variantId=randomUUID();
  const headers={Authorization:`Bearer ${bearer}`},base='/api/v1/documents/'+id;
  async function command(name,data){const res=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'Playground configuration'}})).ok()).toBeTruthy();
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
  await command('add-node',{nodeId:rootId,parentId:screenId,kind:'Frame',name:'Card'});
  await command('add-node',{nodeId:childId,parentId:rootId,kind:'Text',name:'Title',properties:{text:{type:'string',value:'Original'}}});
  await command('add-component-definition',{componentId:definitionId,rootNodeId:rootId,name:'Playground / Card',description:''});
  await command('add-component-parameter',{definitionId,parameterId,nodeId:childId,property:'text',name:'Title',type:0,defaultValue:{valueType:'text',value:'Base title'}});
  await command('add-component-variant',{definitionId,variantId,name:'Hover',kind:1,baseVariantId:null,parameterChanges:{[parameterId]:{valueType:'text',value:'Hover title'}}});
  const before=await (await request.get(base+'/components/'+definitionId,{headers})).json();
  await page.goto('/documents/'+id);await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'components');await page.getByRole('button',{name:'Playground / Card',exact:true}).click();
  await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  const panel=page.getByRole('complementary',{name:'Конфигурация Playground'}),viewport=page.locator('#preview-viewport');
  const quick=page.getByRole('group',{name:'Быстрые настройки Playground'});
  await expect(quick).toBeVisible();
  await expect(panel).toBeVisible();
  await expect(panel.locator('.playground-public-parameters')).toBeVisible();
  await expect(panel.getByRole('button',{name:/Размер контейнера:/})).toBeVisible();
  await expect(panel.getByLabel('Ширина Playground')).toBeHidden();
  await expect(panel.getByLabel('Инспектор Runtime')).toBeHidden();
  await expect(viewport).toContainText('Base title');
  const originalSession=await viewport.getAttribute('data-preview-session-id');
  await show(page,'playground-settings');
  const settingsClose=panel.getByRole('button',{name:'Дополнительно',exact:true});
  await expect(settingsClose).toBeFocused();
  await settingsClose.press('Escape');
  await expect(panel).toBeVisible();
  await expect(panel.getByLabel('Инспектор Runtime')).toBeHidden();
  await expect(settingsClose).toBeFocused();
  await expect(viewport).toHaveAttribute('data-preview-session-id',originalSession);
  await show(page,'playground-settings');
  await page.getByRole('group',{name:'Быстрые настройки Playground'}).getByLabel('Вариант',{exact:true}).selectOption(variantId);await expect(viewport).toContainText('Hover title');
  const runtimeInspector=panel.getByLabel('Инспектор Runtime',{exact:true});
  const titleTarget=runtimeInspector.locator('option').filter({hasText:'Title'}).first();
  await runtimeInspector.selectOption((await titleTarget.getAttribute('value'))??'');
  const effectiveProperties=panel.getByLabel('Действующие свойства',{exact:true});
  await expect(effectiveProperties).toContainText('Hover title');
  await expect(effectiveProperties).toContainText('Параметр компонента');
  await expect(effectiveProperties).toContainText(`variantId=${variantId}`);
  const aSession=await viewport.getAttribute('data-preview-session-id');
  await page.getByRole('button',{name:'Дублировать конфигурацию',exact:true}).click();
  const second=page.getByRole('region',{name:'Вторая конфигурация Playground'});
  await expect(second).toContainText('Hover title');
  const bSession=await second.getAttribute('data-preview-session-id');
  expect(aSession).not.toBe(bSession);
  await page.getByRole('button',{name:'Активировать B',exact:true}).click();
  await expect(viewport).toHaveAttribute('data-preview-session-id',bSession);
  await page.getByRole('group',{name:'Быстрые настройки Playground'}).getByLabel('Вариант',{exact:true}).selectOption('');
  await expect(viewport).toContainText('Base title');await expect(second).toContainText('Hover title');
  await page.locator('#editor-preview').screenshot({path:testInfo.outputPath('playground-ab-comparison.png'),animations:'disabled'});
  await page.getByRole('button',{name:'Активировать A',exact:true}).click();
  await expect(viewport).toHaveAttribute('data-preview-session-id',aSession);
  await expect(viewport).toContainText('Hover title');
  await page.getByRole('button',{name:'Закрыть B',exact:true}).click();
  await expect(second).not.toBeVisible();
  const input=panel.locator('.node-property input[type=text]');await input.fill('Temporary title');await expect(viewport).toContainText('Temporary title');
  await panel.getByRole('button',{name:'Наследовать',exact:true}).click();await expect(viewport).toContainText('Hover title');
  await panel.getByRole('button',{name:'Восстановить начальную конфигурацию',exact:true}).click();await expect(viewport).toContainText('Base title');
  await page.locator('#close-preview').click();await expect(panel).toHaveCount(0);await expect(page.locator('#component-detail')).toBeVisible();
  const after=await (await request.get(base+'/components/'+definitionId,{headers})).json();expect(after).toEqual(before);

  await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  await expect(viewport).toContainText('Base title');
  await show(page,'playground-settings');
  const pinned=await viewport.getAttribute('data-preview-session-id');
  const addedVariant=randomUUID();
  await command('add-component-variant',{definitionId,variantId:addedVariant,name:'New source variant',kind:4,baseVariantId:null,parameterChanges:{[parameterId]:{valueType:'text',value:'New revision title'}}});
  await expect(panel.getByRole('button',{name:'Обновить источник',exact:true})).toBeVisible();
  await expect(viewport).toHaveAttribute('data-preview-session-id',pinned);
  await panel.getByRole('button',{name:'Обновить источник',exact:true}).click();
  await panel.getByRole('button',{name:'Подтвердить обновление',exact:true}).click();
  await expect(page.getByRole('group',{name:'Быстрые настройки Playground'}).getByLabel('Вариант',{exact:true}).locator('option[value="'+addedVariant+'"]')).toHaveCount(1);
  await expect(viewport).not.toHaveAttribute('data-preview-session-id',pinned);
  await page.getByRole('group',{name:'Быстрые настройки Playground'}).getByLabel('Вариант',{exact:true}).selectOption(addedVariant);
  await expect(viewport).toContainText('New revision title');
  await page.locator('#close-preview').click();
});


// Real document and real session, including an empty slot and a temporary node.
test('Playground slot content is temporary and can be cleared', async ({page,request},testInfo)=>{
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),rootId=randomUUID(),definitionId=randomUUID(),slotId=randomUUID();
  const headers={Authorization:`Bearer ${bearer}`},base='/api/v1/documents/'+id;
  async function command(name,data){const res=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'Playground slots'}})).ok()).toBeTruthy();
  await command('add-page',{pageId});await command('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
  await command('add-node',{nodeId:rootId,parentId:screenId,kind:'Frame',name:'Card'});
  await command('add-component-definition',{componentId:definitionId,rootNodeId:rootId,name:'Playground / Slotted card',description:''});
  await command('add-component-slot',{definitionId,slotId,containerNodeId:rootId,name:'Content'});
  const before=await (await request.get(base+'/components/'+definitionId,{headers})).json();
  await page.goto('/documents/'+id);await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'components');await page.getByRole('button',{name:'Playground / Slotted card',exact:true}).click();
  await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  const panel=page.getByRole('complementary',{name:'Конфигурация Playground'}),viewport=page.locator('#preview-viewport');
  await show(page,'playground-settings');
  await expect(panel.getByText('Пустой слот',{exact:true})).toBeVisible();await expect(viewport.locator('.preview-screen')).toBeVisible();
  await panel.getByRole('button',{name:'Показать область Content',exact:true}).click();
  await expect(viewport.locator('.playground-slot-highlight')).toHaveCount(1);
  await panel.getByRole('button',{name:'Добавить в Content',exact:true}).click();await expect(viewport).toContainText('Sample text');
  await panel.getByLabel('Текст',{exact:true}).fill('Transient slot text');await expect(viewport).toContainText('Transient slot text');
  await page.locator('#editor-preview').screenshot({path:testInfo.outputPath('playground-filled-slot.png'),animations:'disabled'});
  await panel.getByRole('button',{name:'Очистить слот',exact:true}).click();await expect(viewport).not.toContainText('Transient slot text');
  await expect(panel.getByText('Пустой слот',{exact:true})).toBeVisible();
  await expect(viewport.locator('.playground-slot-highlight')).toHaveCount(1);
  await page.locator('#editor-preview').screenshot({path:testInfo.outputPath('playground-empty-slot.png'),animations:'disabled'});
  // Resize by keyboard on the same accessible resize handle used by pointer drag.
  const resize=page.getByRole('button',{name:'Изменить размер контейнера перетаскиванием'});
  await resize.focus();await resize.press('ArrowRight');
  await expect(panel.getByRole('button',{name:/Размер контейнера: 650 ×/})).toBeVisible();
  await expect(viewport).toHaveCSS('width','650px');
  await page.locator('#close-preview').click();
  expect(await (await request.get(base+'/components/'+definitionId,{headers})).json()).toEqual(before);
});


// The published generator must execute on an isolated real server, not a mock.
test('Component Playground Gallery generator creates eight usable demo screens', async ({server,request,page},testInfo)=>{
  test.setTimeout(180000);
  page.setDefaultTimeout(10000);
  const {createComponentPlaygroundGallery}=await import('../../docs/examples/create-component-playground-gallery.mjs');
  const gallery=await createComponentPlaygroundGallery(server.url,bearer);
  expect(Object.keys(gallery.screens)).toHaveLength(8);
  const headers={Authorization:`Bearer ${bearer}`},base='/api/v1/documents/'+gallery.documentId;
  const instructions={
    library:'seven typed parameters',responsive:'viewport, Light/Dark, and zoom',ordinary:'Content slot',
    basic:'each full template',numeric:'Increment/Decrement role',controls:'Interactive and Inspect State',
    collection:'row occurrences, groups and the empty view',diagnostic:'Duplicate A to B'
  };
  for(const [name,screenId] of Object.entries(gallery.screens)){
    const response=await request.get(`${base}/screens/${screenId}/layout?revision=${gallery.revision}&previewWidth=900&previewHeight=620`,{headers});
    expect(response.ok(),`${name}: ${await response.text()}`).toBeTruthy();
    const layout=await response.json();
    expect(layout.renderNodes.length,`${name} has rendered nodes`).toBeGreaterThan(0);
    const text=layout.renderNodes.filter(node=>node.kind==='Text').map(node=>node.properties?.text?.value??'').join('\n');
    expect(text,`${name} instructions are present in the rendered screen`).toContain(instructions[name]);
  }
  const result=await request.get(base+'/components/'+gallery.source,{headers});
  expect(result.ok(),await result.text()).toBeTruthy();
  const component=await result.json();
  expect(component.component.parameters).toHaveLength(7);
  expect(component.component.variants.map(v=>v.name)).toContain('Sale');
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+gallery.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'components');

  // Open every generated demo screen in the real editor canvas. The API
  // assertions above cover each rendered layout and its instructions; these
  // browser checks also confirm the editor can select and display each one.
  await show(page,'layers');
  await expect(page.locator('#screens')).toBeVisible();
  for(const [name,screenId] of Object.entries(gallery.screens)){
    const screen=page.locator(`#screens .screen-select[data-screen-id="${screenId}"]`);
    await screen.scrollIntoViewIfNeeded();
    await screen.click();
    await expect(screen).toHaveAttribute('aria-pressed','true');
    await expect(page.locator('#canvas-empty')).toBeHidden();
    await page.locator('#editor-view').screenshot({path:testInfo.outputPath(`playground-gallery-${name}.png`),animations:'disabled'});
  }

  // Verify direct entry from a saved instance and from the actual control and
  // TabControl inspectors as well as the component catalog entry below.
  const selectLayer=async(screenId,nodeId,parentName)=>{
    await page.locator(`#screens .screen-select[data-screen-id="${screenId}"]`).click();
    if(parentName){
      const parent=page.getByRole('treeitem',{name:new RegExp('^'+parentName+', Frame')});
      await parent.focus();
      await page.keyboard.press('ArrowRight');
    }
    const node=page.locator(`#layers [role="treeitem"][data-id="${nodeId}"]`);
    await expect(node).toBeVisible();
    await node.locator('.layer-label').click();
  };
  await selectLayer(gallery.screens.ordinary,gallery.first,'Cards');
  const instanceInspector=page.getByRole('region',{name:'Экземпляр компонента'});
  await expect(instanceInspector).toBeVisible();
  await instanceInspector.getByRole('button',{name:'Открыть Playground',exact:true}).click();
  await expect(page.locator('#preview-title')).toContainText('Gallery / Card');
  await page.locator('#close-preview').click();
  await show(page,'layers');
  await instanceInspector.getByRole('button',{name:'Перейти к исходному компоненту',exact:true}).click();
  // Wait for source authoring rather than clicking the outgoing instance inspector.
  const sourceInspector=page.getByRole('region',{name:'Свойства компонента'});
  await expect(sourceInspector.getByRole('heading',{name:'Gallery / Card',exact:true})).toBeVisible();
  await page.getByText('Варианты и дополнительные настройки',{exact:true}).click();
  await page.locator('#visual-inspector').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  await expect(page.locator('#preview-title')).toContainText('Gallery / Card');
  await page.locator('#close-preview').click();
  await show(page,'layers');

  await selectLayer(gallery.screens.numeric,gallery.controls.numericId);
  await page.locator('#visual-inspector').getByRole('button',{name:'Открыть Playground: Increment',exact:true}).first().click();
  await expect(page.locator('#preview-title')).toContainText('Gallery / Increment part');
  await page.locator('#close-preview').click();
  await show(page,'layers');

  await selectLayer(gallery.screens.controls,gallery.controls.tabsId);
  await page.getByRole('button',{name:'Открыть Playground: общий заголовок',exact:true}).click();
  await expect(page.locator('#preview-title')).toContainText('Playground');
  await page.locator('#close-preview').click();
  await show(page,'components');

  // A stock Content-sized header must also work outside an assigned TabControl.
  await page.getByLabel('Поиск компонентов',{exact:true}).fill('Tab Header');
  await page.getByRole('button',{name:'Tab Header',exact:true}).click();
  await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  const detachedTabs=page.locator('#preview-viewport').getByRole('tab');
  await expect(detachedTabs).toHaveCount(3);
  const tabCount=page.getByLabel('Количество вкладок Playground',{exact:true});
  await show(page,'playground-settings');
  await tabCount.fill('4');
  await expect(detachedTabs).toHaveCount(4);
  await page.locator('#close-preview').click();
  await show(page,'components');

  // Change each public parameter type in a real Playground session. The
  // confirmed session version must advance for every edit, including resources.
  await page.getByLabel('Поиск компонентов',{exact:true}).fill('Gallery / Card');
  await page.getByRole('button',{name:'Gallery / Card',exact:true}).click();
  await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  const cardPanel=page.getByRole('complementary',{name:'Конфигурация Playground'}),cardViewport=page.locator('#preview-viewport');
  await expect(cardViewport).toContainText('Product card');
  async function updateCard(action){
    const version=Number(await cardViewport.getAttribute('data-preview-session-version'));
    await action();
    await expect.poll(async()=>Number(await cardViewport.getAttribute('data-preview-session-version'))).toBe(version+1);
  }
  const variant=page.getByRole('group',{name:'Быстрые настройки Playground'}).getByLabel('Вариант',{exact:true});
  await updateCard(()=>variant.selectOption(gallery.saleId));
  await expect(cardViewport).toContainText('Long product title — Espresso Pro special edition');
  await updateCard(()=>variant.selectOption(''));
  await show(page,'playground-settings');
  const parameterGroup=cardPanel.getByRole('group',{name:'Параметры (7)',exact:true});
  await expect(parameterGroup).toBeVisible();
  const parameter=name=>parameterGroup.locator('.node-property').filter({hasText:new RegExp('^'+name+'\\s')}).first();
  const title=parameter('Title').locator('input[type="text"]');
  await updateCard(()=>title.fill('Acceptance espresso'));
  await expect(cardViewport).toContainText('Acceptance espresso');
  await updateCard(()=>variant.selectOption(gallery.saleId));
  await expect(cardViewport).toContainText('Acceptance espresso');
  await updateCard(()=>variant.selectOption(''));
  await expect(cardViewport).toContainText('Acceptance espresso');
  const priceSize=parameter('Price size').locator('input[type="number"]');
  await updateCard(()=>priceSize.fill('18'));
  await expect(priceSize).toHaveValue('18');
  const showImage=parameter('Show image').getByRole('checkbox');
  await updateCard(()=>showImage.uncheck());
  await expect(showImage).not.toBeChecked();
  await updateCard(()=>pickAsset(page,parameter('Image').locator('.image-picker > button').first(),gallery.alternateAssetId));
  await expect(parameter('Image').locator('.image-picker > button').first()).toHaveAttribute('data-asset-id',gallery.alternateAssetId);
  await updateCard(()=>parameter('Image fit').locator('select').selectOption('Cover'));
  await expect(parameter('Image fit').locator('select')).toHaveValue('Cover');
  await updateCard(()=>parameter('Surface').locator('select').selectOption(gallery.alternateTokenId));
  await expect(parameter('Surface').locator('select')).toHaveValue(gallery.alternateTokenId);
  await updateCard(()=>parameter('Price style').locator('select').selectOption(gallery.alternateStyleId));
  await expect(parameter('Price style').locator('select')).toHaveValue(gallery.alternateStyleId);
  await page.locator('#close-preview').click();
  await expect(cardPanel).toHaveCount(0);
  expect(await (await request.get(base+'/components/'+gallery.source,{headers})).json()).toEqual(component);

  // Exercise the theme controls against the generated token-backed layout in
  // the real Playground session.
  await page.getByLabel('Поиск компонентов',{exact:true}).fill('Gallery / Responsive card');
  await page.getByRole('button',{name:'Gallery / Responsive card',exact:true}).click();
  await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  const responsivePanel=page.getByRole('complementary',{name:'Конфигурация Playground'}),responsiveViewport=page.locator('#preview-viewport');
  await expect(responsiveViewport).toContainText('Fixed');
  await expect(responsiveViewport).toContainText('Grid A');
  const responsiveSession=await responsiveViewport.getAttribute('data-preview-session-id');
  const responsiveTheme=page.locator('#preview-theme');
  const darkTheme=responsiveTheme.getByRole('button',{name:'Тёмная тема',exact:true});
  await darkTheme.click();
  await expect(darkTheme).toHaveAttribute('aria-pressed','true');
  await expect(responsiveViewport).toBeVisible();
  await responsiveTheme.getByRole('button',{name:'Светлая тема',exact:true}).click();
  await expect(responsiveTheme.getByRole('button',{name:'Светлая тема',exact:true})).toHaveAttribute('aria-pressed','true');
  const containerSize=responsivePanel.getByRole('group',{name:'Размер контейнера',exact:true});
  await openSize(page,containerSize);
  await containerSize.locator('[data-preset="320×240"]').click();
  await expect(responsivePanel.getByLabel('Ширина Playground')).toHaveValue('320');
  await expect(responsivePanel.getByLabel('Высота Playground')).toHaveValue('240');
  await closeSize(page,containerSize);
  await show(page,'playground-settings');
  const zoom=responsivePanel.getByLabel('Масштаб Playground');
  await zoom.selectOption('100');
  await expect(zoom).toHaveValue('100');
  const background=responsivePanel.getByLabel('Фон Playground');
  await background.selectOption('Checker');
  await expect(background).toHaveValue('Checker');
  await expect(responsiveViewport).toHaveCSS('background-image', /conic-gradient/);
  await expect(responsiveViewport.locator(':scope > .preview-screen[data-preview-instance=""]')).toHaveCSS('background-color', 'rgba(0, 0, 0, 0)');
  await expect(responsiveViewport).toHaveAttribute('data-preview-session-id',responsiveSession);
  await page.locator('#close-preview').click();

  // Exercise an actual part template from the generated document, not a mock.
  await page.getByLabel('Поиск компонентов',{exact:true}).fill('Gallery / Increment part');
  await page.getByRole('button',{name:'Gallery / Increment part',exact:true}).click();
  await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  const panel=page.getByRole('complementary',{name:'Конфигурация Playground'}),viewport=page.locator('#preview-viewport');
  const field=viewport.getByRole('spinbutton'),increment=viewport.getByRole('button',{name:'Increment',exact:true});
  await expect(field).toBeVisible();
  const decrement=viewport.getByRole('button',{name:'Decrement',exact:true});
  await expect(decrement).toBeVisible();
  const initial=Number(await field.inputValue()),interactionStart=performance.now();
  await increment.click();
  await expect.poll(async()=>Number(await field.inputValue())).toBeGreaterThan(initial);
  // Alternate real increment/decrement actions so this short smoke exercises
  // 15 state transitions without driving the configured range to its limit.
  for(let index=0;index<14;index++)await (index%2===0?decrement:increment).click();
  await expect(field).toHaveValue(String(initial+1));
  const changed=await field.inputValue();
  console.info(`Component Playground smoke: 15 runtime interactions in ${(performance.now()-interactionStart).toFixed(1)} ms`);
  await page.locator('#editor-preview').screenshot({path:testInfo.outputPath('playground-specialized-control.png'),animations:'disabled'});
  await show(page,'playground-settings');
  await panel.getByLabel('Режим Playground',{exact:true}).selectOption('Inspect State');
  await expect(viewport).toHaveAttribute('data-playground-inspect','');
  const targets=panel.getByLabel('Функциональная часть Playground',{exact:true});
  const option=targets.locator('option').filter({hasText:'Increment'}).first();
  await expect(option).toBeAttached();
  await targets.selectOption(await option.getAttribute('value'));
  // Checked is derived from the confirmed session, not an optimistic local input.
  const hover=panel.getByRole('checkbox',{name:'Hover',exact:true});
  await hover.click();
  await expect(hover).toBeChecked();
  await page.locator('#editor-preview').screenshot({path:testInfo.outputPath('playground-inspect-state.png'),animations:'disabled'});
  await panel.getByLabel('Режим Playground',{exact:true}).selectOption('Interactive');
  await expect(viewport).not.toHaveAttribute('data-playground-inspect','');
  await expect(field).toHaveValue(changed);
  const firstSessionId=await viewport.getAttribute('data-preview-session-id');
  await page.locator('#close-preview').click();
  await expect(page.getByRole('region',{name:/^Playground компонента/})).toHaveCount(0);
  expect((await request.get(base+'/preview/sessions/'+firstSessionId,{headers})).status()).toBe(404);
  const after=await request.get(base+'/components/'+gallery.source,{headers});
  expect(await after.json()).toEqual(component);
  const cycleStart=performance.now();
  for(let cycle=0;cycle<3;cycle++){
    await expect(page.locator('#component-detail')).toBeVisible();
    await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
    const cycleViewport=page.locator('#preview-viewport');
    await expect(page.getByRole('region',{name:/^Playground компонента/})).toBeVisible();
    await expect(cycleViewport).toHaveAttribute('data-preview-session-id',/.+/);
    await expect(panel).toBeVisible();
    await expect(panel.getByLabel('Инспектор Runtime')).toBeHidden();
    const cycleId=await cycleViewport.getAttribute('data-preview-session-id');
    await page.locator('#close-preview').click();
    await expect(page.getByRole('region',{name:/^Playground компонента/})).toHaveCount(0);
    expect((await request.get(base+'/preview/sessions/'+cycleId,{headers})).status()).toBe(404);
  }
  console.info(`Component Playground smoke: 3 open/close cycles in ${(performance.now()-cycleStart).toFixed(1)} ms; every closed session returned 404`);
});


// The renderer already reads the complete paged layout. Inspection must not
// make the 201st live occurrence unreachable or execute a user action.
test('Playground inspectors page live occurrences beyond their former cutoffs',async({page,request},testInfo)=>{
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),rootId=randomUUID(),definitionId=randomUUID();
  const headers={Authorization:`Bearer ${bearer}`},base='/api/v1/documents/'+id;
  let revision=0;
  async function command(name,data){const res=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});expect(res.ok(),await res.text()).toBeTruthy();const result=await res.json();revision=result.revision;return result;}
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'Inspector paging'}})).ok()).toBeTruthy();
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
  const n=value=>({type:'number',value});
  await command('add-node',{nodeId:rootId,parentId:screenId,kind:'Frame',name:'Inspector root',properties:{width:n(620),height:n(460)}});
  for(let offset=0;offset<205;offset+=40){
    const operations=Array.from({length:Math.min(40,205-offset)},(_,index)=>{
      const i=offset+index;
      return {action:'add',nodeId:randomUUID(),parentId:rootId,kind:i<129?'Button':'Text',name:'Entry '+i,properties:{
        x:n(i%16*38),y:n(Math.floor(i/16)*30),width:n(36),height:n(28),text:{type:'string',value:'Entry '+i}
      }};
    });
    await command('edit-nodes',{expectedRevision:revision,operations});
  }
  await command('add-component-definition',{componentId:definitionId,rootNodeId:rootId,name:'Inspector paging',description:''});
  const pinned=revision;
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+id);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'components');
  await page.getByRole('button',{name:'Inspector paging',exact:true}).click();
  await page.locator('#component-detail').getByRole('button',{name:'Открыть Playground',exact:true}).click();
  const panel=page.getByRole('complementary',{name:'Конфигурация Playground'}),viewport=page.locator('#preview-viewport');
  await show(page,'playground-settings');
  const select=panel.getByLabel('Инспектор Runtime',{exact:true});
  await expect(select.locator('option')).toHaveCount(101);
  const sessionId=await viewport.getAttribute('data-preview-session-id'),version=await viewport.getAttribute('data-preview-session-version');
  expect(sessionId).toBeTruthy();expect(version).not.toBeNull();
  const next=panel.getByRole('button',{name:'Следующие вхождения',exact:true});
  await next.click();await next.click();
  await expect(panel.getByRole('status').filter({hasText:/201–\d+ \/ \d+/})).toBeVisible();
  expect(await select.locator('option').count()).toBeGreaterThan(1);
  const option=select.locator('option').last();
  const label=await option.textContent(),target=await option.getAttribute('value');
  expect(target).toBeTruthy();expect(label).toMatch(/^Entry \d+ · /);
  await select.selectOption(target);
  await expect(viewport.locator('.playground-inspection-highlight')).toHaveCount(1);
  await expect(panel.locator('dd').filter({hasText:new RegExp('^'+label.split(' · ')[0]+'$')}).first()).toBeVisible();
  await expect(viewport).toHaveAttribute('data-preview-session-id',sessionId);
  await expect(viewport).toHaveAttribute('data-preview-session-version',version);
  await page.locator('#editor-preview').screenshot({path:testInfo.outputPath('playground-runtime-inspector.png'),animations:'disabled'});
  await panel.getByRole('button',{name:'Предыдущие вхождения',exact:true}).click();
  await expect(select).toHaveValue(target);
  await show(page,'playground-settings');
  await panel.getByLabel('Режим Playground',{exact:true}).selectOption('Inspect State');
  await expect(viewport).toHaveAttribute('data-playground-inspect','');
  const stateSelect=panel.getByLabel('Функциональная часть Playground',{exact:true});
  await expect(stateSelect.locator('option')).toHaveCount(100);
  await panel.getByRole('button',{name:'Следующие части',exact:true}).click();
  await expect(panel.getByRole('status').filter({hasText:'101–129 / 129'})).toBeVisible();
  const last=stateSelect.locator('option').last();
  await expect(last).toHaveText(/Entry 128/);
  const lastTarget=await last.getAttribute('value');
  await stateSelect.selectOption(lastTarget);
  const hover=panel.getByRole('checkbox',{name:'Hover',exact:true});
  await hover.click();
  await expect(hover).toBeChecked();
  await panel.getByRole('button',{name:'Предыдущие части',exact:true}).click();
  await expect(stateSelect).toHaveValue(lastTarget);
  await expect(hover).toBeChecked();
  await panel.getByLabel('Режим Playground',{exact:true}).selectOption('Interactive');
  await expect(viewport).not.toHaveAttribute('data-playground-inspect','');
  await page.locator('#close-preview').click();
  const response=await request.get(base+'/components/'+definitionId,{headers});
  expect(response.ok(),await response.text()).toBeTruthy();expect((await response.json()).revision).toBe(pinned);
});


// A real cross-document package, with no mocked catalog, import or renderer.
test('Component Packages Coffee UI Kit: import, independent identity, authoring and Playground', async ({server,request,page,context},testInfo)=>{
  test.setTimeout(180000);
  page.setDefaultTimeout(15000);
  const {createCoffeeUiKit}=await import('../../docs/examples/create-coffee-ui-kit.mjs');
  const kit=await createCoffeeUiKit(server.url,bearer);
  const headers={Authorization:`Bearer ${bearer}`},source='/api/v1/documents/'+kit.documentId;
  const metadata={formatVersion:1,name:'Coffee UI Kit',rootComponentIds:[kit.productCard,kit.numericTemplate]};
  const exportUrl=source+'/component-packages/export?revision='+kit.revision;
  const exported=await request.post(exportUrl,{headers,data:metadata});
  expect(exported.ok(),await exported.text()).toBeTruthy();
  const bytes=await exported.body();
  const repeat=await request.post(exportUrl,{headers,data:metadata});
  expect(await repeat.body()).toEqual(bytes);
  const targetId=randomUUID(),target='/api/v1/documents/'+targetId;
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:targetId,name:'Coffee catalog'}})).ok()).toBeTruthy();
  const zipHeaders={...headers,'Content-Type':'application/zip'};
  const analyze=await request.post(target+'/component-packages/analyze-import',{headers:zipHeaders,data:bytes});
  expect(analyze.ok(),await analyze.text()).toBeTruthy();
  const analysis=await analyze.json();
  expect(analysis.code,JSON.stringify(analysis.diagnostics)).toBe('OK');
  expect(analysis.revision).toBe(0);
  expect(analysis.entries.filter(e=>e.category==='component').map(e=>e.id)).toEqual(expect.arrayContaining([kit.productCard,kit.numericTemplate,kit.rating,kit.price,kit.primaryButton,kit.favorite]));
  for(const id of [kit.assetId,kit.baseToken,kit.surfaceToken,kit.baseStyle,kit.priceStyle,kit.variableId])expect(analysis.entries.filter(e=>e.id===id)).toHaveLength(1);
  // Import selected root only, then use the real editor UI for the complete package.
  const subset=await request.post(target+'/component-packages/analyze-import?selectedRoots='+kit.productCard,{headers:zipHeaders,data:bytes});
  const selection=await subset.json();
  expect(selection.code,JSON.stringify(selection.diagnostics)).toBe('OK');
  expect(selection.entries.some(e=>e.id===kit.numericTemplate)).toBeFalsy();
  const catalogPage=randomUUID(),catalogScreen=randomUUID();
  async function command(name,data){
    const res=await request.post(target+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});
    expect(res.ok(),await res.text()).toBeTruthy();return res.json();
  }
  await command('add-page',{pageId:catalogPage});
  await command('add-screen',{pageId:catalogPage,screenId:catalogScreen,dimensions:{width:800,height:600}});
  const second=await context.newPage();
  await second.goto('/documents/'+targetId);
  await second.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await second.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(second,'components');
  await expect(second.locator('#connection-status')).toContainText('Подключено');
  await page.setViewportSize({width:1500,height:1000});
  await page.goto('/documents/'+targetId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'components');
  await page.locator('#component-catalog-menu').click();
  await page.getByRole('menuitem',{name:'Импорт пакета…',exact:true}).click();
  const panel=page.getByRole('region',{name:'Импорт пакета',exact:true});
  await panel.getByLabel('Файл .figvamlib').setInputFiles({name:'Coffee.figvamlib',mimeType:'application/zip',buffer:bytes});
  await panel.getByRole('button',{name:'Анализировать',exact:true}).click();
  await expect(panel.getByText('Coffee UI Kit',{exact:true})).toBeVisible();
  await expect(panel.getByRole('button',{name:'Импортировать копии',exact:true})).toBeEnabled();
  await panel.getByRole('button',{name:'Импортировать копии',exact:true}).click();
  await expect(panel.getByText('Компоненты импортированы.',{exact:true})).toBeVisible();
  await panel.getByRole('button',{name:'Закрыть',exact:true}).click();
  const card=page.getByRole('button',{name:'ProductCard',exact:true});
  await expect(card).toBeVisible();
  await expect(second.getByRole('button',{name:'ProductCard',exact:true})).toBeVisible();
  await second.close();
  const response=await request.get(target+'/components/catalog?offset=0&limit=100',{headers});
  const catalog=await response.json();
  const imported=catalog.items.find(item=>item.name==='ProductCard');
  expect(imported.id).not.toBe(kit.productCard);
  // Exercise the real export UI and validate the browser-downloaded archive.
  await page.locator('#component-catalog-menu').click();
  await page.getByRole('menuitem',{name:'Экспорт пакета…',exact:true}).click();
  const exportPanel=page.getByRole('region',{name:'Экспорт пакета',exact:true});
  await exportPanel.getByLabel('Имя пакета').fill('Coffee re-export');
  await exportPanel.getByRole('checkbox',{name:'ProductCard',exact:true}).check();
  await exportPanel.getByRole('button',{name:'Анализировать',exact:true}).click();
  const downloadButton=exportPanel.getByRole('button',{name:'Скачать пакет',exact:true});
  await expect(downloadButton).toBeEnabled();
  const [download]=await Promise.all([page.waitForEvent('download'),downloadButton.click()]);
  expect(download.suggestedFilename()).toBe('Coffee re-export.figvamlib');
  const downloaded=await require('node:fs/promises').readFile(await download.path());
  const validated=await request.post(target+'/component-packages/validate',{headers:zipHeaders,data:downloaded});
  expect((await validated.json()).code).toBe('OK');
  await exportPanel.getByRole('button',{name:'Закрыть',exact:true}).click();
  await card.click();
  const detail=page.locator('#component-detail'),visual=detail.locator('.component-visual-large');
  await expect(visual).toContainText('Espresso beans');
  await visual.screenshot({path:testInfo.outputPath('playground-coffee-package-thumbnail.png'),animations:'disabled'});
  await card.dblclick();
  await expect(page.locator('.component-authoring-bar')).toBeVisible();
  await expect(page.locator('#screen-boundary')).toContainText('Espresso beans');
  await page.locator('#screen-boundary').screenshot({path:testInfo.outputPath('playground-coffee-package-design.png'),animations:'disabled'});
  await page.getByRole('button',{name:'← Назад',exact:true}).click();
  await expect(page.locator('.component-authoring-bar')).toHaveCount(0);
  await show(page,'components');
  await card.click();
  await detail.getByRole('button',{name:'Открыть Playground',exact:true}).click();
  const config=page.getByRole('complementary',{name:'Конфигурация Playground'}),viewport=page.locator('#preview-viewport');
  await expect(config).toBeVisible();await expect(viewport).toContainText('Espresso beans');
  await page.locator('#playground-panel-toggle').click();
  await expect(config).toHaveCount(0);
  await expect(viewport).toContainText('Espresso beans');
  const definition=(await (await request.get(target+'/components/'+imported.id,{headers})).json()).component;
  expect(definition.parameters[0].id).not.toBe(kit.parameterId);
  expect(definition.slots[0].id).not.toBe(kit.slotId);
  await page.getByRole('group',{name:'Быстрые настройки Playground'}).getByLabel('Вариант',{exact:true}).selectOption(definition.variants.find(v=>v.name==='Featured').id);
  await expect(viewport).toContainText('Featured espresso');
  await viewport.screenshot({path:testInfo.outputPath('playground-coffee-package-preview.png'),animations:'disabled'});
  const reexport=await request.post(target+'/component-packages/export',{headers,data:{...metadata,rootComponentIds:[imported.id]}});
  expect(reexport.ok(),await reexport.text()).toBeTruthy();
  await page.locator('#close-preview').click();
  const first=randomUUID(),secondInstance=randomUUID(),n=value=>({type:'number',value});
  await command('insert-component-instance',{nodeId:first,definitionId:imported.id,parentId:catalogScreen,position:0,placement:{x:n(20),y:n(20)}});
  await command('insert-component-instance',{nodeId:secondInstance,definitionId:imported.id,parentId:catalogScreen,position:1,placement:{x:n(380),y:n(20)}});
  const edited=await command('set-component-parameter-override',{nodeId:secondInstance,parameterId:definition.parameters[0].id,value:{valueType:'text',value:'Decaf beans'}});
  const importedSnapshot=(await (await request.get(target+'/document.json',{headers})).json()).document;
  const numericTemplate=importedSnapshot.componentDefinitions.find(d=>d.controlTemplate?.controlKind==='NumericInput');
  expect(numericTemplate).toBeTruthy();
  expect(numericTemplate.id).not.toBe(kit.numericTemplate);
  const numeric=randomUUID();
  await command('edit-nodes',{expectedRevision:edited.revision,operations:[
    {action:'add',nodeId:numeric,parentId:catalogScreen,kind:'NumericInput',name:'Imported quantity',properties:{x:n(20),y:n(520),width:n(240),height:n(48),minimum:n(0),maximum:n(20),step:n(1),value:n(1)}},
    {action:'set-control-template',nodeId:numeric,controlTemplate:{full:{assignment:{definitionId:numericTemplate.id,contextBindings:{},stateVariants:[]},parameterOverrides:{}},partTemplates:{}}}
  ]});
  const {connection}=await import('../../docs/examples/create-collections-gallery.mjs');
  const targetMcp=await connection(server.url,bearer,targetId,'Coffee catalog',false);
  const inspected=(await targetMcp.call('get_component_instance',{nodeId:secondInstance,includeDetails:true})).structuredContent;
  expect(inspected.componentId).toBe(imported.id);
  expect(inspected.parameterOverrides[definition.parameters[0].id]).toEqual({valueType:'text',value:'Decaf beans'});
  const persisted=await request.get(target+'/document.json',{headers});
  expect(persisted.ok(),await persisted.text()).toBeTruthy();
  const snapshot=(await persisted.json()).document;
  expect(snapshot.nodes.map(n=>n.id)).toEqual(expect.arrayContaining([first,secondInstance]));
  // Check the saved catalog after a fresh editor load, independently of the
  // collaboration check above and of the preceding Playground session.
  await page.reload();
  const token=page.getByLabel('Bearer-токен',{exact:true});
  if(await token.isVisible()){
    await token.fill(bearer);
    await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  }
  await show(page,'layers');
  const catalogScreenButton=page.locator(`#screens .screen-select[data-screen-id="${catalogScreen}"]`);
  if(await catalogScreenButton.getAttribute('aria-pressed')!=='true')await catalogScreenButton.click();
  await expect(catalogScreenButton).toHaveAttribute('aria-pressed','true');
  const canvas=page.locator('#screen-boundary');
  // Design preserves the saved instance anchors; expanded instance visuals
  // are rendered in the instance inspector and in ordinary runtime Preview.
  // Validate both anchors and their independent effective visuals.
  const inspector=page.locator('.component-instance-inspector');
  await show(page,'design');
  for(const [id,title] of [[first,'Espresso beans'],[secondInstance,'Decaf beans']]){
    const anchor=canvas.locator(`[data-visual-node="${id}"]`);
    await expect(anchor).toBeVisible();
    await anchor.click();
    await expect(inspector).toBeVisible();
    await expect(inspector.locator('.component-visual-large')).toContainText(title);
    await page.screenshot({path:testInfo.outputPath('coffee-catalog-design-'+(id===first?'base':'override')+'.png'),animations:'disabled'});
  }
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  await expect(viewport).toContainText('Espresso beans');
  await expect(viewport).toContainText('Decaf beans');
  const quantity=viewport.locator(`[data-visual-node="${numeric}"]`);
  await expect(quantity.getByRole('spinbutton')).toHaveValue('1');
  await quantity.getByRole('button',{name:'Increment',exact:true}).click();
  await expect(quantity.getByRole('spinbutton')).toHaveValue('2');
  await viewport.screenshot({path:testInfo.outputPath('coffee-catalog-preview.png'),animations:'disabled'});
  await page.locator('#close-preview').click();
});

test('component MatchTable editor binds a value to an image and saves the typed case', async ({page,request})=>{
  test.setTimeout(60_000);
  const id=randomUUID(),pageId=randomUUID(),screenId=randomUUID(),rootId=randomUUID(),labelId=randomUUID(),imageId=randomUUID(),definitionId=randomUUID(),parameterId=randomUUID(),imageAssetId=randomUUID();
  const headers={Authorization:`Bearer ${bearer}`},base='/api/v1/documents/'+id;
  async function command(name,data){const res=await request.post(base+'/commands/'+name,{headers,data:{commandId:randomUUID(),...data}});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  expect((await request.post('/api/v1/documents',{headers,data:{documentId:id,name:'MatchTable UI'}})).ok()).toBeTruthy();
  await command('add-page',{pageId});
  await command('add-screen',{pageId,screenId,dimensions:{width:800,height:600}});
  await command('add-node',{nodeId:rootId,parentId:screenId,kind:'Frame',name:'Card'});
  await command('add-node',{nodeId:labelId,parentId:rootId,kind:'Text',name:'Rank',properties:{text:{type:'string',value:'Q'}}});
  await command('add-node',{nodeId:imageId,parentId:rootId,kind:'Image',name:'Portrait'});
  const upload=await request.put(base+'/assets/'+imageAssetId+'?commandId='+randomUUID()+'&name=Queen',{headers:{...headers,'Content-Type':'image/svg+xml'},data:'<svg xmlns="http://www.w3.org/2000/svg" width="40" height="40"><rect width="40" height="40" fill="red"/></svg>'});
  expect(upload.ok(),await upload.text()).toBeTruthy();
  await command('add-component-definition',{componentId:definitionId,rootNodeId:rootId,name:'MatchTable / Card',description:''});
  await command('add-component-parameter',{definitionId,parameterId,nodeId:labelId,property:'text',name:'Value',type:0,defaultValue:{valueType:'text',value:'Q'}});
  await page.goto('/documents/'+id);await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await show(page,'components');await page.getByRole('button',{name:'MatchTable / Card',exact:true}).dblclick();
  await expect(page.locator('.component-authoring-bar')).toBeVisible();
  await page.locator('#layers [data-id="'+imageId+'"]').click();
  await page.getByText('Варианты и дополнительные настройки',{exact:true}).click();
  await page.getByText('Привязка с преобразованием',{exact:true}).click();
  await page.getByRole('combobox',{name:'Свойство преобразования',exact:true}).selectOption('asset');
  const editor=page.locator('.binding-dsl-editor').last();
  await editor.getByLabel('Параметр привязки',{exact:true}).selectOption(parameterId);
  await editor.getByLabel('Преобразование привязки',{exact:true}).selectOption('match');
  await editor.getByLabel('Ключ 1',{exact:true}).fill('"Q"');
  await pickAsset(page,editor.getByRole('button',{name:'Результат 1',exact:true}),imageAssetId);
  await editor.getByRole('button',{name:'Сохранить привязку',exact:true}).click();
  await expect.poll(async()=>{const d=(await (await request.get(base+'/components/'+definitionId,{headers})).json()).component;return d.bindings.find(b=>b.nodeId===imageId&&b.property==='asset')?.match?.cases?.[0]?.value?.assetId;}).toBe(imageAssetId);
});
