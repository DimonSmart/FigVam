const { test, expect, bearer } = require('./fixtures');
const { show } = require('./ui-panels');
const { randomUUID } = require('node:crypto');

const number = value => ({ type: 'number', value });
const option = value => ({ type: 'enum', value });
const geometry = (x, y, width, height) => ({ x: number(x), y: number(y), width: number(width), height: number(height) });
const visual = id => `[data-visual-node="${id}"]`;

async function openCanvas(page, request, extraNodes = 0, emptyVariant = false) {
  const documentId = randomUUID(), pageId = randomUUID(), screen = randomUUID();
  const base = `/api/v1/documents/${documentId}`, headers = { Authorization: `Bearer ${bearer}` };
  async function post(path, data) {
    const response = await request.post(path, { headers, data });
    expect(response.ok(), await response.text()).toBeTruthy();
  }
  const command = (name, data) => post(`${base}/commands/${name}`, { commandId: randomUUID(), ...data });
  async function node(parentId, kind, properties) {
    const nodeId = randomUUID();
    await command('add-node', { nodeId, parentId, kind, properties });
    return nodeId;
  }
  await post('/api/v1/documents', { documentId, name: 'Жесты на холсте' });
  await command('add-page', { pageId });
  await command('add-screen', { pageId, screenId: screen, dimensions: { width: 500, height: 350 } });
  const frame = await node(screen, 'Frame', {
    ...geometry(24, 25, 180, 140), paddingLeft: number(10), paddingTop: number(12), overflow: option('Clip')
  });
  const child = await node(frame, 'Button', geometry(20, 18, 82, 42));
  const cover = await node(frame, 'Text', geometry(20, 18, 16, 14));
  for (let i = 0; i < extraNodes; i++)
    await node(screen, 'Text', geometry(390 + (i % 8) * 12, 110 + Math.floor(i / 8) * 15, 9, 9));
  const stack = await node(screen, 'Frame', { ...geometry(250, 35, 110, 120), layout: option('Vertical') });
  const stackChild = await node(stack, 'Text', geometry(20, 18, 80, 30));
  const variantId = emptyVariant ? randomUUID() : null;
  if (variantId) await command('add-screen-variant', { screenId: screen, variantId, name: 'Empty variant' });
  const layout = async (variant = null) => {
    const response = await request.get(`${base}/screens/${screen}/layout${variant ? '?variantId=' + variant : ''}`, { headers });
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  };
  await page.setViewportSize({ width: 1800, height: 1100 });
  await page.goto(`/documents/${documentId}`);
  await page.getByLabel('Bearer-токен', { exact: true }).fill(bearer);
  await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
  await page.locator('#screens button.screen-select').click();
  await expect(page.locator(`#screen-boundary ${visual(child)}`)).toBeVisible();
  await page.locator('#actual-size').click();
  await expect(page.locator('#connection-status')).toContainText('Подключено', { timeout: 15000 });
  return { screen, frame, child, cover, stack, stackChild, variantId, layout, command, base, headers, path: '**/commands/set-node-properties' };
}

async function point(locator, fractionX = 0.5, fractionY = 0.5) {
  const box = await locator.boundingBox();
  return { x: box.x + box.width * fractionX, y: box.y + box.height * fractionY };
}

async function startDrag(page, locator, options = {}) {
  const { x, y } = await point(locator);
  await page.mouse.move(x, y);
  await page.mouse.down(options);
  return (dx, dy) => page.mouse.move(x + dx, y + dy, { steps: 4 });
}

const nodeBounds = (layout, id) => layout.boxes.find(box => box.objectId === id).bounds;

test('moves and resizes a nested layer with an atomic command per gesture after zooming', async ({ page, request }) => {
  const { frame, child, cover, layout, path } = await openCanvas(page, request);
  const node = page.locator(visual(child)), original = await layout();
  const commands = [];
  await page.route(path, async route => {
    commands.push(route.request().postDataJSON());
    await route.continue();
  });
  await page.locator('#zoom-in').click();
  await expect(page.locator('#zoom-level')).toHaveText('125%');
  const hit = await point(page.locator(visual(cover)));
  await page.mouse.click(hit.x, hit.y);
  await expect(page.locator(visual(cover))).toHaveAttribute('data-selected', 'true');
  const move = await startDrag(page, node);
  await move(25, 15);
  await expect(node).toHaveCSS('left', '50px');
  await expect(node).toHaveCSS('top', '42px');
  await expect(page.locator(`#layers [data-id="${child}"]`)).toHaveAttribute('aria-selected', 'true');
  expect(commands).toHaveLength(0);
  expect(await layout()).toEqual(original);
  await page.mouse.up();
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  expect(commands).toHaveLength(1);
  expect(commands[0]).toMatchObject({
    nodeId: child, expectedParentId: frame, expectedRevision: original.revision,
    properties: { x: number(40), y: number(30) }
  });
  const moved = await layout();
  expect(moved.revision).toBe(original.revision + 1);
  expect(nodeBounds(moved, child)).toEqual({ x: 74, y: 67, width: 82, height: 42 });

  const handle = page.locator('.canvas-resize-handle[data-resize-handle=SE]');
  await expect(handle).toBeVisible();
  const resize = await startDrag(page, handle);
  await resize(30, 25);
  await expect(node).toHaveCSS('width', '106px');
  await expect(node).toHaveCSS('height', '62px');
  expect(commands).toHaveLength(1);
  expect(await layout()).toEqual(moved);
  await page.mouse.up();
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  expect(commands).toHaveLength(2);
  expect(commands[1]).toMatchObject({
    nodeId: child, expectedParentId: frame, expectedRevision: moved.revision,
    properties: { width: number(106), height: number(62) }
  });
  const resized = await layout();
  expect(resized.revision).toBe(moved.revision + 1);
  expect(nodeBounds(resized, child)).toEqual({ x: 74, y: 67, width: 106, height: 62 });
});

test('clips the local preview and restores it on cancellation or a real server rejection', async ({ page, request }) => {
  const { child, frame, layout, command, path } = await openCanvas(page, request);
  const node = page.locator(visual(child)), original = await layout();
  let sent = 0;
  await page.route(path, async route => {
    sent++;
    await command('set-node-name', { nodeId: child, name: 'Параллельное изменение' });
    await route.continue();
  });
  const move = await startDrag(page, node);
  await move(110, 20);
  await expect(node).toHaveCSS('left', '140px');
  const hits = await page.locator(visual(frame)).evaluate((parent, child) => {
    const box = parent.getBoundingClientRect();
    return [-2, 2].map(dx => document.elementFromPoint(box.right + dx, box.top + 60)
      ?.closest('[data-visual-node]')?.dataset.visualNode === child);
  }, child);
  expect(hits).toEqual([true, false]);
  await page.keyboard.press('Escape');
  await page.mouse.up();
  await expect(node).toHaveCSS('left', '30px');
  expect(sent).toBe(0);

  const rejected = await startDrag(page, node);
  await rejected(30, 20);
  await expect(node).toHaveCSS('left', '60px');
  await page.mouse.up();
  await expect(page.locator('#canvas-edit-error')).toContainText(/revision|ревизи/i);
  await expect(node).toHaveCSS('left', '30px');
  expect(sent).toBe(1);
  const latest = await layout();
  expect(latest.revision).toBe(original.revision + 1);
  expect(nodeBounds(latest, child)).toEqual(nodeBounds(original, child));
});

test('pans separately, blocks direct stack geometry edits and supports keyboard geometry', async ({ page, request }) => {
  const { child, stackChild, layout, path } = await openCanvas(page, request);
  const node = page.locator(visual(child)), stackNode = page.locator(visual(stackChild));
  const boundary = page.locator('#screen-boundary'), viewport = page.locator('#viewport');
  const transform = () => boundary.evaluate(item => item.style.transform);
  const original = await layout();
  const commands = [];
  await page.route(path, async route => {
    commands.push(route.request().postDataJSON());
    await route.continue();
  });
  await node.locator('.visual-surface').click();
  const beforePan = await transform();
  await page.keyboard.down('Alt');
  const pan = await startDrag(page, node);
  await pan(28, 20);
  await page.mouse.up();
  await page.keyboard.up('Alt');
  expect(await transform()).not.toBe(beforePan);
  const afterAlt = await transform();
  const middlePan = await startDrag(page, node, { button: 'middle' });
  await middlePan(-15, -10);
  await page.mouse.up({ button: 'middle' });
  expect(await transform()).not.toBe(afterAlt);
  await expect(node).toHaveAttribute('data-selected', 'true');
  await page.locator('#zoom-out').click();
  expect(await layout()).toEqual(original);

  const beforeStackDrag = await transform();
  const stackDrag = await startDrag(page, stackNode);
  await stackDrag(36, 24);
  await page.mouse.up();
  await expect(stackNode).toHaveAttribute('data-selected', 'true');
  await expect(page.locator('.canvas-resize-handle')).toHaveCount(8);
  await expect(page.locator('#canvas-edit-hint')).toContainText('задаёт стек');
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('Shift+ArrowDown');
  expect(await transform()).toBe(beforeStackDrag);
  expect(commands).toHaveLength(0);
  expect(await layout()).toEqual(original);

  await node.locator('.visual-surface').click();
  await expect(viewport).toBeFocused();
  await page.keyboard.press('ArrowLeft');
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  await expect(node).toHaveCSS('left', '29px');
  const updated = await layout();
  expect(commands[0].properties).toEqual({ x: number(19) });
  expect(nodeBounds(updated, child).x).toBe(nodeBounds(original, child).x - 1);
  await expect(page.locator('.canvas-resize-handle[data-resize-handle=SE]')).toBeVisible();
  await page.keyboard.press('Shift+ArrowDown');
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  await expect(node).toHaveCSS('height', '43px');
  expect(commands[1].properties).toEqual({ height: number(43) });
  await page.keyboard.press('Alt+ArrowDown');
  expect(await transform()).not.toBe(beforeStackDrag);
  expect((await layout()).revision).toBe(original.revision + 2);

  await page.keyboard.press('Delete');
  await page.getByRole('alertdialog').getByRole('button',{name:'Удалить',exact:true}).click();
  await expect(node).toHaveCount(0);
  expect((await layout()).revision).toBe(original.revision + 3);
});

test('keeps canvas nodes, layers and inspector fields alive after an automatic edit and local move', async ({ page, request }) => {
  const { child, cover, path } = await openCanvas(page, request);
  const node = page.locator(visual(child));
  await node.locator('.visual-surface').click();
  const draft = page.locator('#visual-property-text');
  await expect(draft).toBeVisible();
  await draft.fill('Изменённый текст');
  await expect(page.locator('#visual-inspector-status')).toHaveText('Свойства сохранены.');
  await page.evaluate(({ child, cover }) => {
    window.__stableEditor = {
      moved: document.querySelector(`[data-visual-node="${child}"]`),
      neighbor: document.querySelector(`[data-visual-node="${cover}"]`),
      layer: document.querySelector(`#layers [data-id="${child}"]`),
      width: document.querySelector('#visual-property-width'),
      text: document.querySelector('#visual-property-text'),
      boundary: document.querySelector('#screen-boundary')
    };
  }, { child, cover });
  const calls = [];
  await page.route(path, route => { calls.push(route.request().postDataJSON()); return route.continue(); });
  const move = await startDrag(page, node);
  await move(30, 20);
  expect(calls).toHaveLength(0);
  await page.mouse.up();
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  expect(calls).toHaveLength(1);
  expect(await page.evaluate(() => {
    const stable = window.__stableEditor;
    return {
      moved: stable.moved.isConnected && stable.moved === document.querySelector(`[data-visual-node="${stable.moved.dataset.visualNode}"]`),
      neighbor: stable.neighbor.isConnected,
      layer: stable.layer.isConnected && stable.layer === document.querySelector(`#layers [data-id="${stable.layer.dataset.id}"]`),
      width: stable.width === document.querySelector('#visual-property-width'),
      text: stable.text === document.querySelector('#visual-property-text'),
      draft: stable.text.value,
      boundary: stable.boundary === document.querySelector('#screen-boundary')
    };
  })).toEqual({
    moved: true, neighbor: true, layer: true, width: true, text: true,
    draft: 'Изменённый текст', boundary: true
  });
});

test('reconciles a remote property change without destroying the active inspector draft', async ({ page, request }) => {
  const { child, cover, command } = await openCanvas(page, request);
  const node = page.locator(visual(child));
  await node.locator('.visual-surface').click();
  const draft = page.locator('#visual-property-text');
  await expect(draft).toBeVisible();
  await draft.fill('Локальное изменение');
  await expect(page.locator('#visual-inspector-status')).toHaveText('Свойства сохранены.');
  await page.evaluate(({ child, cover }) => {
    window.__remoteStable = {
      selected: document.querySelector(`[data-visual-node="${child}"]`),
      neighbor: document.querySelector(`[data-visual-node="${cover}"]`),
      layer: document.querySelector(`#layers [data-id="${child}"]`),
      field: document.querySelector('#visual-property-text'),
      width: document.querySelector('#visual-property-width')
    };
  }, { child, cover });
  const previousRevision = Number((await page.locator('#revision').textContent()).match(/\d+$/)[0]);
  await command('set-node-properties', { nodeId: child, properties: { width: number(95) } });
  await expect(page.locator('#revision')).toContainText(`ревизия ${previousRevision + 1}`);
  await expect(node).toHaveCSS('width', '95px', { timeout: 15000 });
  await expect(page.locator('#visual-property-width')).toHaveValue('95');
  expect(await page.evaluate(() => {
    const stable = window.__remoteStable;
    return {
      selected: stable.selected.isConnected && stable.selected === document.querySelector(`[data-visual-node="${stable.selected.dataset.visualNode}"]`),
      neighbor: stable.neighbor.isConnected,
      layer: stable.layer.isConnected && stable.layer === document.querySelector(`#layers [data-id="${stable.layer.dataset.id}"]`),
      field: stable.field === document.querySelector('#visual-property-text'),
      width: stable.width === document.querySelector('#visual-property-width'),
      draft: stable.field.value
    };
  })).toEqual({
    selected: true, neighbor: true, layer: true, field: true, width: true,
    draft: 'Локальное изменение'
  });
});

test('moving one layer in a populated screen never recreates unrelated nodes', async ({ page, request }) => {
  const { child } = await openCanvas(page, request, 36);
  const node = page.locator(visual(child));
  await node.locator('.visual-surface').click();
  await page.evaluate(() => {
    window.__crowded = [...document.querySelectorAll('#screen-boundary [data-visual-node]')];
  });
  const move = await startDrag(page, node);
  await move(20, 10);
  await page.mouse.up();
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  expect(await page.evaluate(() => {
    const elements = window.__crowded;
    return {
      count: elements.length,
      detached: elements.filter(el => !el.isConnected || document.querySelector(
        `#screen-boundary [data-visual-node="${el.dataset.visualNode}"]`) !== el).length
    };
  })).toEqual({ count: 41, detached: 0 });
});

test('atomic node edit batch moves two nodes, rolls back on failure, and supports undo and redo', async ({ page, request }) => {
  const { frame, child, cover, layout, command, base, headers } = await openCanvas(page, request);
  const original = await layout();
  const edits = [
    { action: 'set', nodeId: child, expectedParentId: frame, properties: { x: number(35) } },
    { action: 'set', nodeId: cover, expectedParentId: frame, properties: { x: number(45) } }
  ];
  await command('edit-nodes', { expectedRevision: original.revision, operations: edits });
  const moved = await layout();
  expect(moved.revision).toBe(original.revision + 1);
  expect(nodeBounds(moved, child).x).toBe(nodeBounds(original, child).x + 15);
  expect(nodeBounds(moved, cover).x).toBe(nodeBounds(original, cover).x + 25);
  const rejected = await request.post(base + '/commands/edit-nodes', { headers, data: {
    commandId: randomUUID(), expectedRevision: moved.revision, operations: [
      { ...edits[0], properties: { x: number(99) } },
      { ...edits[1], nodeId: randomUUID() }
    ]
  }});
  expect(rejected.ok()).toBeFalsy();
  expect(await layout()).toEqual(moved);
  await command('undo', {});
  const undone = await layout();
  expect(nodeBounds(undone, child)).toEqual(nodeBounds(original, child));
  expect(nodeBounds(undone, cover)).toEqual(nodeBounds(original, cover));
  await command('redo', {});
  const redone = await layout();
  expect(nodeBounds(redone, child)).toEqual(nodeBounds(moved, child));
  expect(nodeBounds(redone, cover)).toEqual(nodeBounds(moved, cover));
});

test('modifier selection on canvas is mirrored in the layer tree', async ({ page, request }) => {
  const { child, cover } = await openCanvas(page, request);
  const a = await point(page.locator(visual(child)), 0.75, 0.75);
  const b = await point(page.locator(visual(cover)));
  await page.mouse.click(a.x, a.y);
  await page.keyboard.down('Control');
  await page.mouse.click(b.x, b.y);
  await page.keyboard.up('Control');
  for (const id of [child, cover]) {
    await expect(page.locator(visual(id))).toHaveAttribute('data-selected', 'true');
    await expect(page.locator('#layers [data-id="' + id + '"]')).toHaveAttribute('aria-selected', 'true');
  }
});

test('a background click clears canvas, layer tree and inspector selection without editing the document', async ({ page, request }) => {
  const { child, layout } = await openCanvas(page, request);
  const node = page.locator(visual(child));
  const row = page.locator('#layers [data-id="' + child + '"]');
  const outline = page.locator('[data-selection-for="' + child + '"] .canvas-selection-outline');
  const inspector = page.locator('#visual-inspector');
  const boundary = page.locator('#screen-boundary');
  const revision = (await layout()).revision;
  await node.locator('.visual-surface').click({ position: { x: 50, y: 25 } });
  await expect(outline).toBeVisible();
  await expect(row).toHaveAttribute('aria-selected', 'true');
  await expect(inspector).toBeVisible();

  const before = await boundary.evaluate(element => element.style.transform);
  const blank = await point(boundary, 0.85, 0.85);
  await page.mouse.move(blank.x, blank.y);
  await page.mouse.down();
  await page.mouse.move(blank.x + 24, blank.y + 16, { steps: 4 });
  await page.mouse.up();
  expect(await boundary.evaluate(element => element.style.transform)).not.toBe(before);
  await expect(row).toHaveAttribute('aria-selected', 'true');
  await expect(outline).toBeVisible();

  const background = await point(boundary, 0.85, 0.85);
  await page.mouse.click(background.x, background.y);
  await expect(outline).toBeHidden();
  await expect(page.locator('#layers [aria-selected="true"]')).toHaveCount(0);
  await expect(inspector).toBeHidden();
  expect((await layout()).revision).toBe(revision);
});

test('ordinary Frames convert through the context menu without a compatibility checkbox', async ({page,request})=>{
  const {screen,frame:styled,command,layout,base,headers}=await openCanvas(page,request);
  const frame=randomUUID(), child=randomUUID();
  await command('add-node',{nodeId:frame,parentId:screen,kind:'Frame',name:'Neutral',properties:geometry(215,180,120,100)});
  await command('add-node',{nodeId:child,parentId:frame,kind:'Frame',properties:geometry(5,7,50,45)});
  const selector=id=>'#screen-boundary '+visual(id)+' > .visual-surface';
  const inspect=page.locator('#visual-inspector');
  const menu=page.getByRole('menuitem',{name:'Преобразовать в группу',exact:true});
  const kind=async(id)=>{
    const get=await request.get(base+'/nodes/'+id,{headers});
    expect(get.ok()).toBeTruthy();
    return (await get.json()).items[0].kind;
  };
  await expect(page.locator(selector(frame))).toBeVisible();
  await page.locator(selector(frame)).click({position:{x:85,y:65},button:'right'});
  await expect(menu).toBeVisible();
  await expect(inspect.locator('#visual-property-editorGroup')).toHaveCount(0);
  const before=await layout();
  await menu.click();
  await expect.poll(()=>kind(frame)).toBe('Group');
  const after=await layout();
  expect(after.revision).toBe(before.revision+1);
  expect(nodeBounds(after,child)).toEqual(nodeBounds(before,child));
  await page.locator('#undo').click();
  await expect.poll(()=>kind(frame)).toBe('Frame');

  await page.locator(selector(styled)).click({position:{x:125,y:105},button:'right'});
  await expect(menu).toBeVisible();
  const original=await layout();
  await menu.click();
  await expect(page.getByRole('alert').filter({hasText:'Фрейм нельзя преобразовать'})).toBeVisible();
  expect(await kind(styled)).toBe('Frame');
  expect((await layout()).revision).toBe(original.revision);
});

test('grouping with an empty saved variant preserves base and inherited geometry in one revision', async ({ page, request }) => {
  const { child, cover, variantId, layout, command } = await openCanvas(page, request, 0, true);
  const before = await layout(), variantBefore = await layout(variantId);
  const a = await point(page.locator(visual(child)), 0.75, 0.75);
  const b = await point(page.locator(visual(cover)));
  await page.mouse.click(a.x, a.y);
  await page.keyboard.down('Control');
  await page.mouse.click(b.x, b.y);
  await page.keyboard.up('Control');
  await page.getByRole('button', { name: 'Действия с выделением' }).click();
  const group = page.getByRole('menu', { name: 'Действия с выделением' }).getByRole('menuitem', { name: 'Сгруппировать', exact: true });
  await expect(group).toBeEnabled();
  await group.click();
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  const grouped = await layout(), variantGrouped = await layout(variantId);
  expect(grouped.revision).toBe(before.revision + 1);
  expect(grouped.boxes).toHaveLength(before.boxes.length + 1);
  for (const id of [child, cover]) {
    expect(nodeBounds(grouped, id)).toEqual(nodeBounds(before, id));
    expect(nodeBounds(variantGrouped, id)).toEqual(nodeBounds(variantBefore, id));
  }
  await command('undo', {});
  expect((await layout()).boxes).toEqual(before.boxes);
  expect((await layout(variantId)).boxes).toEqual(variantBefore.boxes);
});

test('group shortcuts require active editor focus and preserve selection across tabs',async ({page,request})=>{
  const {child,cover,layout}=await openCanvas(page,request);
  const a=await point(page.locator(visual(child)),0.75,0.75),b=await point(page.locator(visual(cover)));
  await page.mouse.click(a.x,a.y);
  await page.keyboard.down('Control');await page.mouse.click(b.x,b.y);await page.keyboard.up('Control');
  await page.locator('#viewport').focus();
  await page.keyboard.press('Control+g');
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  const before=await layout(),writes=[];
  page.on('request',r=>{if(r.url().endsWith('/commands/edit-nodes')||r.url().endsWith('/commands/copy-nodes'))writes.push(r.postDataJSON());});
  await page.locator('#document-mode-library').click();
  await page.locator('#library-tokens').click();
  for(const key of ['Control+d','Control+g','Control+c','Control+v'])await page.keyboard.press(key);
  await page.locator('#document-mode-editor').click();
  await page.locator('#open-preview').click();
  await expect(page.locator('#preview-viewport')).toBeVisible();
  await page.keyboard.press('Control+d');
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  expect(writes).toHaveLength(0);
  await page.locator('#viewport').focus();
  await page.keyboard.press('Control+d');
  await expect.poll(async()=>(await layout()).revision).toBe(before.revision+1);
  expect(writes).toHaveLength(1);
  expect(writes[0].nodeIds).toHaveLength(1);
  expect(writes[0].newNodeIds).toHaveLength(1);
});

test('scroll containers expose overflow in Design and keep nested native scrolling local to Preview', async ({ page, request }) => {
  const { frame, child, layout, command, base, headers } = await openCanvas(page, request);
  const vertical = randomUUID(), far = randomUUID(), horizontal = randomUUID(), right = randomUUID();
  const add = (nodeId, parentId, kind, properties) => command('add-node', {nodeId, parentId, kind, properties});
  await command('set-node-properties', { nodeId: frame, properties: {overflow: option('ScrollBoth'), scrollbarVisibility: option('Auto')} });
  await add(vertical, frame, 'Frame', {...geometry(20, 75, 100, 50), overflow: option('ScrollVertical'), scrollbarVisibility: option('Hidden')});
  await add(far, vertical, 'Button', geometry(0, 125, 80, 30));
  await add(horizontal, frame, 'Frame', {...geometry(20, 240, 100, 60), overflow: option('ScrollHorizontal'), scrollbarVisibility: option('Always')});
  await add(right, horizontal, 'Button', geometry(220, 100, 80, 30));
  await command('set-node-properties', {nodeId: child, properties: {x: number(260), y: number(240)}});
  const original = await layout();
  const document = async () => {
    const response = await request.get(base + '/document.json', {headers});
    expect(response.ok(), await response.text()).toBeTruthy();
    return response.json();
  };
  const before = await document();
  const design = page.locator('#screen-boundary');
  await expect(design.locator(visual(frame) + ' > .visual-children')).toHaveCSS('overflow', 'visible');
  // Selecting the off-viewport layer must not require entering Preview.
  await page.locator(`#layers [data-id="${frame}"] > .layer-label`).click();
  await expect(page.locator('#visual-inspector').getByLabel('Переполнение', {exact:true})).toHaveValue('ScrollBoth');
  await expect(page.locator('#visual-inspector').getByLabel('Полосы прокрутки', {exact:true})).toHaveValue('Auto');
  await expect(design.locator(visual(far))).toBeVisible();
  // The layer tree is collapsed independently of canvas visibility. Open both
  // ancestors using the tree's real keyboard interaction before selecting a leaf.
  for (const id of [frame, vertical]) {
    const row = page.locator(`#layers [data-id="${id}"]`);
    await expect(row).toBeVisible();
    if (await row.getAttribute('aria-expanded') === 'false')
      await row.press('ArrowRight');
    await expect(row).toHaveAttribute('aria-expanded', 'true');
  }
  await page.locator(`#layers [data-id="${far}"] > .layer-label`).click();
  await expect(design.locator(visual(far))).toHaveAttribute('data-selected','true');

  await page.getByRole('button', { name: 'Preview', exact: true }).click();
  const preview = page.locator('#preview-viewport');
  const host = id => preview.locator(visual(id) + ' > .visual-children');
  const outer = host(frame), inner = host(vertical), bottom = host(horizontal);
  await expect(outer).toHaveCSS('overflow-x', 'auto');
  await expect(inner).toHaveCSS('overflow-y', 'auto');
  await expect(inner).toHaveCSS('overflow-x', 'hidden');
  await expect(inner).toHaveCSS('scrollbar-width', 'none');
  await expect(bottom).toHaveCSS('overflow-x', 'scroll');
  await expect(bottom).toHaveCSS('overflow-y', 'hidden');
  await expect(outer).toHaveJSProperty('scrollTop', 0);
  await expect(inner).toHaveJSProperty('scrollTop', 0);
  // Use genuine wheel input on the inner area, including a blank part.
  const p = await inner.boundingBox();
  await page.mouse.move(p.x + 10, p.y + 10);
  await page.mouse.wheel(0, 65);
  await expect.poll(() => inner.evaluate(el => el.scrollTop)).toBeGreaterThan(0);
  await expect(outer).toHaveJSProperty('scrollTop', 0);
  await expect.poll(() => inner.evaluate(el => Math.abs(Number(el.dataset.scrollOffsetY) -
    (el.scrollTop - Number(el.dataset.scrollOriginY ?? 0)))), {timeout:20_000}).toBeLessThan(1);
  await page.mouse.wheel(0, 400);
  await expect.poll(() => inner.evaluate(el => el.scrollHeight - el.clientHeight - el.scrollTop)).toBeLessThan(1);
  // Wait for the authoritative nested offset, not just the transient native value.
  await expect.poll(() => inner.evaluate(el => Math.abs(Number(el.dataset.scrollOffsetY) -
    (el.scrollTop - Number(el.dataset.scrollOriginY ?? 0)))), {timeout:20_000}).toBeLessThan(1);
  const innerIdentity = await inner.elementHandle();
  // Move off the inner host so Chromium's wheel-gesture latching cannot make
  // independent outer scrolling depend on its scroll-chain timing.
  const outerBox = await outer.boundingBox();
  await page.mouse.move(outerBox.x + outerBox.width - 35, outerBox.y + 15);
  await page.waitForTimeout(250);
  await page.mouse.wheel(0, 400);
  await expect.poll(() => outer.evaluate(el => el.scrollTop)).toBeGreaterThan(0);
  await expect.poll(() => outer.evaluate(el => Math.abs(Number(el.dataset.scrollOffsetY) -
    (el.scrollTop - Number(el.dataset.scrollOriginY ?? 0)))), {timeout:20_000}).toBeLessThan(1);
  expect(await innerIdentity.evaluate(el => el.isConnected)).toBe(true);
  await expect.poll(() => inner.evaluate(el => el.scrollHeight - el.clientHeight - el.scrollTop)).toBeLessThan(1);
  await bottom.evaluate(el => { el.scrollIntoView({block:'nearest',inline:'nearest'}); });
  const q = await bottom.boundingBox();
  await page.mouse.move(q.x + 10, q.y + 10);
  await page.mouse.wheel(120, 0);
  await expect.poll(() => bottom.evaluate(el => el.scrollLeft)).toBeGreaterThan(0);
  await expect(bottom).toHaveJSProperty('scrollTop', 0);
  const attemptedScrollTop = await bottom.evaluate(el => {
    el.scrollTop = 20;
    return el.scrollTop;
  });
  expect(attemptedScrollTop).toBeGreaterThan(0);
  await expect(bottom).toHaveJSProperty('scrollTop', 0);
  await expect(preview.locator(visual(right) + ' > .visual-surface')).not.toHaveAttribute('inert', '');
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  expect(await document()).toEqual(before);
  expect(await layout()).toEqual(original);
  await page.getByRole('button', {name:'Preview', exact:true}).click();
  await expect(host(frame)).toHaveJSProperty('scrollTop', 0);
  await expect(host(horizontal)).toHaveJSProperty('scrollLeft', 0);
});


test('repeater rows extend the scroll range without materializing document nodes', async ({page, request}) => {
  const {stack, stackChild, layout, command, base, headers} = await openCanvas(page, request);
  const datasetId = randomUUID(), empty = randomUUID();
  const str = value => ({type:'string',value});
  await command('set-node-properties', {nodeId:stack,properties:{height:number(70),overflow:option('ScrollVertical'),scrollbarVisibility:option('Hidden')}});
  await command('add-node', {nodeId:empty,parentId:stack,kind:'Text',properties:{...geometry(0,0,80,30),text:str('Empty list')}});
  await command('add-dataset', {datasetId,name:'Rows',fixtureJson:JSON.stringify(['Row 1','Row 2','Row 3','Row 4','Row 5','Row 6'])});
  await command('set-node-repeater', {nodeId:stack,expectedRevision:(await layout()).revision,repeater:{
    datasetId, templateNodeId:stackChild, emptyViewNodeId:empty,
    items:{path:[],expectedType:5}, bindings:[{nodeId:stackChild,property:'text',binding:{path:[],expectedType:1}}]
  }});
  const before = await layout();
  // Inspect the source template, rather than the default data-expanded Design view.
  await show(page,'canvas-view');
  const dataPreview=page.locator('#show-data-preview');
  if(await dataPreview.getAttribute('aria-pressed')==='true')await dataPreview.click();
  await expect(dataPreview).toHaveAttribute('aria-pressed','false');
  await page.keyboard.press('Escape');
  await expect(page.locator('#screen-boundary '+visual(empty))).toBeVisible();
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const host = page.locator('#preview-viewport '+visual(stack)+' > .visual-children');
  await expect(host.locator(':scope > [data-visual-node]')).toHaveCount(6);
  await expect(host.getByText('Row 6',{exact:true})).toHaveCount(1);
  await expect(host.getByText('Empty list',{exact:true})).toHaveCount(0);
  const p = await host.boundingBox();
  await page.mouse.move(p.x+10,p.y+10);
  await page.mouse.wheel(0,500);
  await expect.poll(()=>host.evaluate(el=>el.scrollHeight-el.clientHeight-el.scrollTop)).toBeLessThan(1);
  await expect.poll(()=>host.evaluate(el=>el.scrollTop)).toBeGreaterThan(0);
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  expect(await layout()).toEqual(before);
  const response=await request.get(base+'/document.json',{headers});
  expect(response.ok()).toBeTruthy();
  await expect(page.locator('#screen-boundary '+visual(empty))).toBeVisible();
});


test('negative computed child coordinates can be reached without changing the initial logical origin', async ({page,request}) => {
  const {frame,child,layout,command}=await openCanvas(page,request);
  await command('set-node-properties',{nodeId:frame,properties:{overflow:option('ScrollBoth'),scrollbarVisibility:option('Hidden')}});
  await command('set-node-properties',{nodeId:child,properties:{x:number(-70),y:number(-65)}});
  const before=await layout();
  await expect(page.locator('#screen-boundary '+visual(child))).toHaveCSS('left','-60px');
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const host=page.locator('#preview-viewport '+visual(frame)+' > .visual-children');
  await expect(host).toHaveJSProperty('scrollLeft',60);
  await expect(host).toHaveJSProperty('scrollTop',53);
  const p=await host.boundingBox();
  await page.mouse.move(p.x+10,p.y+10);
  await page.mouse.wheel(-500,-500);
  await expect(host).toHaveJSProperty('scrollLeft',0);
  await expect(host).toHaveJSProperty('scrollTop',0);
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  expect(await layout()).toEqual(before);
});


test('manual guides snap independently, are preferred over grid, and do not snap when hidden', async ({page,request})=>{
  const {screen,child,layout,command}=await openCanvas(page,request);
  const id=randomUUID();
  await command('edit-screen-guides',{screenId:screen,expectedRevision:(await layout()).revision,action:'create',guides:[{id,axis:'x',position:79}]});
  const line=page.locator('[data-guide-id="'+id+'"]'),node=page.locator(visual(child));
  await expect(line).toBeVisible();
  await show(page,'canvas-view');
  const group=page.getByRole('group',{name:'Привязка',exact:true});
  const objects=page.getByRole('button',{name:'Привязка к объектам',exact:true});
  const grid=page.getByRole('button',{name:'Привязка к сетке',exact:true});
  const guides=group.getByRole('button',{name:'Привязка к направляющим',exact:true});
  const visibility=page.getByRole('button',{name:'Показать направляющие',exact:true});
  await expect(group).toBeVisible();
  for(const control of [objects,grid,guides,visibility]){
    await expect(control.locator('svg')).toBeVisible();
    await expect(control).toHaveAttribute('title',await control.getAttribute('aria-label'));
  }
  await expect(guides).toHaveAttribute('aria-pressed','true');
  await expect(objects).toHaveAttribute('aria-pressed','false');
  await expect(grid).toHaveAttribute('aria-pressed','false');
  await expect(visibility).toHaveAttribute('aria-pressed','true');
  await page.keyboard.press('Escape');
  await objects.click();
  await show(page,'canvas-view');
  await expect(objects).toHaveAttribute('aria-pressed','true');
  await expect(guides).toHaveAttribute('aria-pressed','true');
  await expect(grid).toHaveAttribute('aria-pressed','false');
  await objects.click();
  await show(page,'canvas-view');
  await guides.focus();
  await guides.press('Space');
  await expect(guides).toHaveAttribute('aria-pressed','false');
  await guides.press('Space');
  await expect(guides).toHaveAttribute('aria-pressed','true');
  await expect(visibility).toHaveAttribute('aria-pressed','true');
  // Initial left edge is 54; a raw displacement of 26 would land on grid x=80.
  await page.locator('#snap-grid').click();
  await page.keyboard.press('Escape');
  const move=await startDrag(page,node);
  await move(26,0);
  await expect(node).toHaveCSS('left','55px');
  await page.mouse.up();
  await expect.poll(async()=>nodeBounds(await layout(),child).x).toBe(79);
  await show(page,'canvas-view');
  await visibility.click();
  await expect(visibility).toHaveAttribute('aria-pressed','false');
  await expect(guides).toHaveAttribute('aria-pressed','true');
  await expect(line).toBeHidden();
  await page.locator('#snap-grid').click();
  await page.keyboard.press('Escape');
  const moveAgain=await startDrag(page,node);
  await moveAgain(4,0);
  await expect(node).toHaveCSS('left','59px'); // raw displacement, hidden guide ignored
  await page.keyboard.press('Escape');
  await page.mouse.up();
});

test('manual guide retains its drag preview and only updates one of 128 lines per frame',async({page,request})=>{
  const {screen,layout,command}=await openCanvas(page,request);
  const guides=Array.from({length:128},(_,i)=>({id:randomUUID(),axis:'x',position:i===0?250:i+1}));
  await command('edit-screen-guides',{screenId:screen,expectedRevision:(await layout()).revision,action:'import',guides});
  const lines=page.locator('.canvas-manual-guide'),line=page.locator('[data-guide-id="'+guides[0].id+'"]');
  await expect(lines).toHaveCount(128);
  for(const zoom of ['#zoom-out','#actual-size','#zoom-in']){
    await page.locator(zoom).click();
    const sizes=await line.evaluate(el=>{
      const scale=Number(getComputedStyle(el).getPropertyValue('--canvas-scale'));
      return {hit:el.getBoundingClientRect().width,ink:parseFloat(getComputedStyle(el,'::after').width)*scale};
    });
    expect(sizes.hit).toBeCloseTo(7,0);expect(sizes.ink).toBeCloseTo(1,1);
  }
  await page.locator('#actual-size').click();
  const client=await page.context().newCDPSession(page);
  await client.send('Performance.enable');
  const metric=async name=>(await client.send('Performance.getMetrics')).metrics.find(m=>m.name===name).value;
  const p=await point(line);
  await line.evaluate(el=>el.addEventListener('pointerdown',event=>el.dataset.testPointer=String(event.pointerId),{once:true}));
  await page.mouse.move(p.x+2,p.y);await page.mouse.down();
  const startLayout=await metric('LayoutCount');
  const result=await line.evaluate(async el=>{
    const rect=el.getBoundingClientRect(),pointer=Number(el.dataset.testPointer);
    let otherWrites=0, ownWrites=0;
    const observer=new MutationObserver(records=>{for(const record of records)if(record.target===el)ownWrites++;else otherWrites++;});
    observer.observe(el.parentElement,{attributes:true,attributeFilter:['style'],subtree:true});
    for(let i=0;i<100;i++)el.dispatchEvent(new PointerEvent('pointermove',{bubbles:true,isPrimary:true,pointerId:pointer,clientX:rect.x+5.5+i/10,clientY:rect.y+20}));
    await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)));
    observer.disconnect();
    return {otherWrites,ownWrites,left:parseFloat(el.style.left)};
  });
  expect(result.otherWrites).toBe(0);
  expect(result.ownWrites).toBe(1);
  expect(result.left).toBeCloseTo(259.9,0);
  const endLayout=await metric('LayoutCount');
  expect(endLayout-startLayout).toBeLessThan(10);
  console.log('128-guide profile: layouts='+ (endLayout-startLayout)+', mutations='+JSON.stringify(result));
  await page.keyboard.press('Escape');await page.mouse.up();
  await expect(line).toHaveCSS('left','250px');
  let release;
  const gate=new Promise(resolve=>{release=resolve;});
  let sent=0;
  await page.route('**/commands/edit-screen-guides',async route=>{sent++;await gate;await route.continue();});
  try{
    await page.mouse.move(p.x+2,p.y);await page.mouse.down();
    await page.mouse.move(p.x+32,p.y);await page.mouse.up();
    await expect.poll(()=>sent).toBe(1);
    await expect(line).toHaveCSS('left','280px');
  }finally{release();}
  await show(page,'canvas-view');
  await expect(page.locator('#guide-vertical')).toBeEnabled();
  await expect(line).toHaveCSS('left','280px');
  await client.detach();
});


test('manual guide snaps resize edges and supports the temporary modifier',async({page,request})=>{
  const {screen,child,layout,command}=await openCanvas(page,request);
  const id=randomUUID(),node=page.locator(visual(child));
  await command('edit-screen-guides',{screenId:screen,expectedRevision:(await layout()).revision,action:'create',guides:[{id,axis:'x',position:160}]});
  await expect(page.locator('[data-guide-id="'+id+'"]')).toBeVisible();
  await node.locator('.visual-surface').click({position:{x:50,y:25}});
  const handle=page.locator('.canvas-resize-handle[data-resize-handle=SE]');
  await expect(handle).toBeVisible();
  const resize=await startDrag(page,handle);
  await resize(20,0); // right edge 136 -> 156 -> 160
  await expect(node).toHaveCSS('width','106px');
  await page.keyboard.down('Control');
  await resize(20,0);
  await expect(node).toHaveCSS('width','102px');
  await page.keyboard.up('Control');
  await resize(20,0);
  await page.mouse.up();
  await expect.poll(async()=>nodeBounds(await layout(),child).width).toBe(106);
});

test('manual guide snaps the moving bounds of a multi-selection',async({page,request})=>{
  const {screen,child,cover,layout,command}=await openCanvas(page,request);
  const id=randomUUID();
  await command('edit-screen-guides',{screenId:screen,expectedRevision:(await layout()).revision,action:'create',guides:[{id,axis:'x',position:160}]});
  await expect(page.locator('[data-guide-id="'+id+'"]')).toBeVisible();
  const node=page.locator(visual(child)),small=page.locator(visual(cover));
  const a=await point(small),b=await point(node,0.75,0.75);
  await page.mouse.click(a.x,a.y);
  await page.keyboard.down('Control');await page.mouse.click(b.x,b.y);await page.keyboard.up('Control');
  await expect(page.locator('#layers [data-id="'+cover+'"]')).toHaveAttribute('aria-selected','true');
  await expect(page.locator('#layers [data-id="'+child+'"]')).toHaveAttribute('aria-selected','true');
  const move=await startDrag(page,node);
  await move(20,0);
  await expect(node).toHaveCSS('left','54px');await expect(small).toHaveCSS('left','54px');
  await page.mouse.up();
  await expect.poll(async()=>nodeBounds(await layout(),child).x).toBe(78);
  expect(nodeBounds(await layout(),cover).x).toBe(78);
});

test('a rejected guide move restores the latest confirmed position',async({page,request})=>{
  const {screen,layout,command}=await openCanvas(page,request);
  const id=randomUUID(),guide=position=>({id,axis:'x',position});
  await command('edit-screen-guides',{screenId:screen,expectedRevision:(await layout()).revision,action:'create',guides:[guide(250)]});
  const line=page.locator('[data-guide-id="'+id+'"]');await expect(line).toBeVisible();
  let sent=0;
  await page.route('**/commands/edit-screen-guides',async route=>{
    sent++;
    await command('edit-screen-guides',{screenId:screen,expectedRevision:(await layout()).revision,action:'move',guides:[guide(270)]});
    await route.continue();
  });
  const drag=await startDrag(page,line);await drag(50,0);
  await expect(line).toHaveCSS('left','300px');
  await page.mouse.up();
  await expect(line).toHaveCSS('left','270px');
  expect(sent).toBe(1);
});


test('absolute and parent constraints preserve bounds and respond to parent resizing', async ({page,request}) => {
  const {stack,stackChild,layout,command}=await openCanvas(page,request);
  const original=nodeBounds(await layout(),stackChild);
  const layer=page.locator(visual(stackChild));
  await layer.click();
  await page.locator('#visual-properties summary').filter({hasText:'Привязки к родителю'}).click();
  const absolute=page.getByRole('button',{name:'Absolute',exact:true});
  await absolute.click();
  await expect(absolute).toHaveAttribute('aria-pressed','true');
  await expect.poll(async()=>nodeBounds(await layout(),stackChild)).toEqual(original);
  const horizontal=page.getByLabel('Горизонталь',{exact:true});
  await horizontal.selectOption('End');
  await expect(horizontal).toHaveValue('End');
  await expect.poll(async()=>nodeBounds(await layout(),stackChild)).toEqual(original);
  await command('set-node-properties',{nodeId:stack,properties:{width:number(160)}});
  await expect.poll(async()=>nodeBounds(await layout(),stackChild)).toEqual({...original,x:original.x+50});
  await expect(layer).toHaveCSS('left','50px');
  await horizontal.selectOption('Stretch');
  await expect(horizontal).toHaveValue('Stretch');
  await expect.poll(async()=>nodeBounds(await layout(),stackChild)).toEqual({...original,x:original.x+50});
  await command('set-node-properties',{nodeId:stack,properties:{width:number(180)}});
  await expect.poll(async()=>nodeBounds(await layout(),stackChild)).toEqual({...original,x:original.x+50,width:original.width+20});
  const before=await layout(), bounds=nodeBounds(before,stackChild);
  await expect(page.locator('#revision')).toHaveText('Общий черновик · ревизия '+before.revision);
  const west=page.locator('[data-selection-for="'+stackChild+'"] .canvas-resize-handle[data-resize-handle=W]');
  await expect(west).toBeVisible();
  const resize=await startDrag(page,west);await resize(10,0);await page.mouse.up();
  const changed={...bounds,x:bounds.x+10,width:bounds.width-10};
  await expect.poll(async()=>nodeBounds(await layout(),stackChild)).toEqual(changed);
  expect((await layout()).revision).toBe(before.revision+1);
  await expect(horizontal).toHaveValue('Stretch');
  await command('undo',{});
  await expect.poll(async()=>nodeBounds(await layout(),stackChild)).toEqual(bounds);
  await command('redo',{});
  await expect.poll(async()=>nodeBounds(await layout(),stackChild)).toEqual(changed);
  await expect(horizontal).toHaveValue('Stretch');
});

test('nested splitters resize atomically in Design and independently in Preview', async ({page,request}) => {
  const {screen,frame,layout,command} = await openCanvas(page,request);
  // Reuse an existing empty location on the screen, not an existing container.
  await command('set-node-properties',{nodeId:frame,properties:{x:number(0),y:number(0),width:number(1),height:number(1),overflow:option('Clip')}});
  const outer=randomUUID(),left=randomUUID(),right=randomUUID(),top=randomUUID(),bottom=randomUUID(),label=randomUUID();
  const add= (nodeId,parentId,kind,properties) => command('add-node',{nodeId,parentId,kind,properties});
  await add(outer,screen,'Frame',{...geometry(20,170,400,160),layout:option('Split'),splitRatio:number(0.5)});
  await add(left,outer,'Frame',{minWidth:number(50),layout:option('Vertical')});
  await add(right,outer,'Frame',{minWidth:number(100),layout:option('Split'),splitOrientation:option('Vertical')});
  await add(top,right,'Frame',{minHeight:number(30),layout:option('Vertical')});
  await add(bottom,right,'Frame',{minHeight:number(30)});
  await add(label,left,'Text',{widthMode:option('Fill'),height:number(20)});
  const design=page.locator('#screen-boundary'), handle=(scope,id)=>scope.locator('[data-splitter="'+id+'"]');
  const first=handle(design,outer);
  const before=await layout();
  // The first splitter already exists in earlier live revisions. Wait for the
  // final fixture node and its authoritative geometry before starting a gesture.
  // A concurrent revision must cancel a gesture rather than overwrite newer work.
  await expect(page.locator('#revision')).toHaveText('Общий черновик · ревизия '+before.revision);
  await expect(design.locator(visual(label))).toBeVisible();
  await expect(design.locator(visual(label))).toHaveCSS('width','197px');
  await expect(handle(design,right)).toBeVisible();
  await expect(first).toBeVisible();
  const move=await startDrag(page,first);
  await move(40,0);
  await expect(design.locator(visual(left))).toHaveCSS('width','237px');
  expect((await layout()).revision).toBe(before.revision);
  await page.mouse.up();
  await expect.poll(async()=>nodeBounds(await layout(),left).width).toBeCloseTo(237,0);
  const committed=await layout();
  expect(committed.revision).toBe(before.revision+1);
  expect(nodeBounds(committed,label).width).toBe(237);
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  await expect(design.locator(visual(label))).toHaveCSS('width','237px');
  await command('undo',{});
  await expect(design.locator(visual(left))).toHaveCSS('width','197px');
  await command('redo',{});
  await expect(design.locator(visual(left))).toHaveCSS('width','237px');
  const saved=await layout();
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport');
  const outerHandle=handle(preview,outer),innerHandle=handle(preview,right);
  await expect(outerHandle).toBeVisible();
  const originalHeight=await preview.locator(visual(top)).evaluate(el=>el.offsetHeight);
  await outerHandle.focus();
  await outerHandle.press('ArrowLeft');
  await expect(preview.locator(visual(left))).toHaveCSS('width','227px');
  await expect(preview.locator(visual(top))).toHaveCSS('height',originalHeight+'px');
  const innerMove=await startDrag(page,innerHandle);
  await innerMove(0,-20);
  await page.mouse.up();
  await expect(preview.locator(visual(top))).toHaveCSS('height',(originalHeight-20)+'px');
  expect(await layout()).toEqual(saved);
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  await expect(preview.locator(visual(left))).toHaveCSS('width','237px');
  await expect(preview.locator(visual(top))).toHaveCSS('height',originalHeight+'px');
});


test('selection overlay is independent of sizing modes and handles use screen pixels',async({page,request})=>{
  const {child,layout,command}=await openCanvas(page,request);
  const node=page.locator(visual(child)), outline=page.locator('[data-selection-for="'+child+'"] .canvas-selection-outline');
  const handles=page.locator('[data-selection-for="'+child+'"] .canvas-resize-handle');
  await node.locator('.visual-surface').click({position:{x:50,y:25}});
  for(const widthMode of ['Fixed','Content','Fill'])for(const heightMode of ['Fixed','Content','Fill']){
    await command('set-node-properties',{nodeId:child,properties:{widthMode:option(widthMode),heightMode:option(heightMode)}});
    const expected=widthMode==='Fixed'&&heightMode==='Fixed'?8:widthMode==='Fixed'||heightMode==='Fixed'?2:0;
    const revision=(await layout()).revision;
    await expect(page.locator('#revision')).toHaveText('Общий черновик · ревизия '+revision);
    const directions=expected===8?['E','N','NE','NW','S','SE','SW','W']:expected===2?(widthMode==='Fixed'?['E','W']:['N','S']):[];
    await expect.poll(()=>handles.evaluateAll(items=>items.map(e=>e.dataset.resizeHandle).sort())).toEqual(directions);
    await expect(outline).toBeVisible();
  }
  await command('set-node-properties',{nodeId:child,properties:{widthMode:option('Fixed'),heightMode:option('Fixed')}});
  await expect(handles).toHaveCount(8);
  const marker=page.locator('[data-selection-for="'+child+'"] .canvas-resize-handle[data-resize-handle=SE]');
  const center=await point(node);
  await page.mouse.move(center.x,center.y);
  let scale=1;
  for(const next of [.25,.5,1,2,4]){
    await page.mouse.wheel(0,Math.log(scale/next)*1000);
    await expect(page.locator('#zoom-level')).toHaveText(Math.round(next*100)+'%');
    await expect.poll(async()=> (await marker.boundingBox())?.width).toBeCloseTo(12,1);
    await expect(outline).toBeVisible();
    scale=next;
  }
  expect((await layout()).boxes.some(b=>b.objectId===child)).toBeTruthy();
});

test('west and north handles preserve opposite edges; Alt is centered and Escape cancels',async({page,request})=>{
  const {child,layout,path}=await openCanvas(page,request);
  const node=page.locator(visual(child)), original=await layout(),before=nodeBounds(original,child);
  let count=0;await page.route(path,async route=>{count++;await route.continue();});
  await node.locator('.visual-surface').click({position:{x:50,y:25}});
  const west=page.locator('.canvas-resize-handle[data-resize-handle=W]');
  const drag=await startDrag(page,west);await drag(12,0);
  await expect(node).toHaveCSS('width','70px');
  await page.mouse.up();
  await expect.poll(async()=>nodeBounds(await layout(),child)).toEqual({...before,x:before.x+12,width:before.width-12});
  expect(count).toBe(1);
  await expect(page.locator('#canvas-edit-status')).toHaveText('Геометрия сохранена.');
  const north=page.locator('.canvas-resize-handle[data-resize-handle=N]');
  await expect(north).toBeVisible();
  await page.keyboard.down('Alt');
  const centered=await startDrag(page,north);await centered(0,-5);
  await expect(node).toHaveCSS('height','52px');
  await page.keyboard.press('Escape');
  await page.keyboard.up('Alt');await page.mouse.up();
  await expect(node).toHaveCSS('height','42px');
  expect(count).toBe(1);
});

test('fixed size flow child resizes and the reference preview moves its sibling before commit',async({page,request})=>{
  const {stack,stackChild,layout,command}=await openCanvas(page,request);
  const sibling=randomUUID();
  await command('add-node',{nodeId:sibling,parentId:stack,kind:'Text',properties:geometry(0,0,80,20)});
  const node=page.locator(visual(stackChild)),next=page.locator(visual(sibling));
  await expect(next).toBeVisible();
  const original=await layout(),oldTop=parseFloat(await next.evaluate(e=>e.style.top));
  await node.locator('.visual-surface').click();
  const south=page.locator('.canvas-resize-handle[data-resize-handle=S]');
  const drag=await startDrag(page,south);await drag(0,10);
  await expect.poll(async()=>parseFloat(await next.evaluate(e=>e.style.top))).toBe(oldTop+10);
  expect(await layout()).toEqual(original);
  await page.mouse.up();
  await expect.poll(async()=>nodeBounds(await layout(),stackChild).height).toBe(40);
  expect(nodeBounds(await layout(),sibling).y).toBe(nodeBounds(original,sibling).y+10);
});

test('Content button label with arrow remains single-line and has the same selection overlay as Fixed',async({page,request})=>{
  const {child,frame,cover,command,layout}=await openCanvas(page,request);
  const previous=randomUUID();
  await command('add-node',{nodeId:previous,parentId:frame,kind:'Button',properties:{...geometry(0,78,140,42),text:{type:'string',value:'← Previous'}}});
  await command('set-node-properties',{nodeId:child,properties:{text:{type:'string',value:'Next →'},widthMode:option('Content'),heightMode:option('Content'),fontSize:number(14)}});
  await command('set-node-properties',{nodeId:cover,properties:{visible:{type:'boolean',value:false}}});
  const node=page.locator(visual(child));
  await expect(node.locator('button')).toHaveText('Next →');
  await expect.poll(()=>node.locator('button').evaluate(e=>{
    const range=document.createRange();range.selectNodeContents(e);
    return new Set([...range.getClientRects()].map(r=>Math.round(r.top*10))).size;
  })).toBe(1);
  await page.locator(visual(previous)+' button').click();
  await expect(page.locator('[data-selection-for="'+previous+'"] .canvas-selection-outline')).toBeVisible();
  await node.locator('button').click();
  await expect(page.locator('[data-selection-for="'+child+'"] .canvas-selection-outline')).toBeVisible();
  await expect(page.locator('.canvas-resize-handle')).toHaveCount(0);
  const saved=await layout();
  const bounds=nodeBounds(saved,child);
  expect(bounds.width).toBeGreaterThan(0);
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport '+visual(child));
  await expect(preview.locator('button')).toHaveText('Next →');
  await expect.poll(()=>preview.evaluate(e=>parseFloat(getComputedStyle(e).width))).toBeCloseTo(bounds.width,1);
  await expect.poll(()=>preview.evaluate(e=>parseFloat(getComputedStyle(e).height))).toBeCloseTo(bounds.height,1);
  await expect(page.locator('#preview-viewport .canvas-selection-overlay')).toHaveCount(0);
  expect(await layout()).toEqual(saved);
});

test('all eight resize targets snap to manual guides and modifier gestures remain atomic',async({page,request})=>{
  const {screen,frame,child,cover,command,layout}=await openCanvas(page,request);
  const node=page.locator(visual(child));
  await command('set-node-properties',{nodeId:cover,properties:{visible:{type:'boolean',value:false}}});
  const first=await layout(),bounds=nodeBounds(first,child);
  const guides=[['x',bounds.x-20],['x',bounds.x+bounds.width+20],['y',bounds.y-20],['y',bounds.y+bounds.height+20]].map(([axis,position])=>({id:randomUUID(),axis,position}));
  await command('edit-screen-guides',{screenId:screen,expectedRevision:first.revision,action:'import',guides});
  const saved=await layout();
  await expect(page.locator('#revision')).toHaveText('Общий черновик · ревизия '+saved.revision);
  // The revision label can update before the canvas has processed remote guide edits.
  await expect(page.locator('.canvas-manual-guide')).toHaveCount(guides.length);
  const parent=page.locator('#layers [data-id="'+frame+'"]');
  if(await parent.getAttribute('aria-expanded')!=='true')await parent.press('ArrowRight');
  await page.locator('#layers [data-id="'+child+'"] > .layer-label').click();
  const marker=direction=>page.locator('[data-selection-for="'+child+'"] .canvas-resize-handle[data-resize-handle='+direction+']');
  await expect(marker('NW')).toBeVisible();
  const readStyle=()=>node.evaluate(e=>['left','top','width','height'].map(k=>parseFloat(e.style[k])));
  const start=await readStyle();
  for(const direction of ['NW','N','NE','W','E','SW','S','SE']){
    const x=direction.includes('W')?-1:direction.includes('E')?1:0;
    const y=direction.includes('N')?-1:direction.includes('S')?1:0;
    const drag=await startDrag(page,marker(direction));
    await drag(16*x,16*y);
    await expect.poll(readStyle).toEqual([start[0]+Math.min(0,x)*20,start[1]+Math.min(0,y)*20,start[2]+Math.abs(x)*20,start[3]+Math.abs(y)*20]);
    await page.keyboard.press('Escape');await page.mouse.up();
    await expect.poll(readStyle).toEqual(start);
    expect((await layout()).revision).toBe(saved.revision);
  }
  await page.keyboard.down('Control');await page.keyboard.down('Shift');
  const ratio=await startDrag(page,marker('SE'));await ratio(41,21);
  await expect.poll(readStyle).toEqual([start[0],start[1],123,63]);
  await page.keyboard.press('Escape');await page.mouse.up();
  await page.keyboard.down('Alt');
  const centered=await startDrag(page,marker('SE'));await centered(41,21);
  await expect.poll(readStyle).toEqual([start[0]-41,start[1]-21,164,84]);
  await page.keyboard.press('Escape');await page.mouse.up();
  await page.keyboard.up('Alt');await page.keyboard.up('Shift');await page.keyboard.up('Control');
  await expect.poll(readStyle).toEqual(start);
  expect(await layout()).toEqual(saved);
});

test('rotation from the inspector keeps the center and preserves a saved legacy rotation on undo', async ({page,request})=>{
  const {frame,layout,command}=await openCanvas(page,request);
  await command('set-node-properties',{nodeId:frame,properties:{width:number(200),height:number(100)}});
  const node=page.locator(visual(frame));
  await expect(node).toHaveCSS('width','200px');
  await page.locator('#layers [data-id="'+frame+'"] .layer-name').first().click();
  const field=page.locator('#visual-property-rotation');
  const outline=page.locator('[data-selection-for="'+frame+'"] .canvas-selection-outline');
  const read=()=>node.evaluate((element,id)=>{
    const rect=x=>{if(!x)return null;const b=x.getBoundingClientRect();return [b.x,b.y,b.width,b.height];};
    return {box:rect(element),outline:rect(document.querySelector('[data-selection-for="'+id+'"] .canvas-selection-outline'))};
  },frame);
  await expect(field).toHaveValue('0');
  await expect(outline).toBeVisible();
  const original=await layout(), before=(await read()).box;
  await field.fill('90');
  await field.press('Enter');
  await expect.poll(async()=> (await layout()).revision).toBeGreaterThan(original.revision);
  const turned=[before[0]+50,before[1]-50,100,200];
  await expect.poll(read).toEqual({box:turned,outline:turned});
  expect(nodeBounds(await layout(),frame)).toEqual(nodeBounds(original,frame));
  await expect(page.locator('#visual-property-rotationOrigin')).toHaveCount(0);
  const designTransform=await node.evaluate(el=>getComputedStyle(el).transform);
  await page.locator('#open-preview').click();
  await expect(page.locator('#preview-viewport '+visual(frame))).toHaveCSS('transform',designTransform);
  await page.locator('#close-preview').click();
  await expect(outline).toBeVisible();

  // The old pivot remains valid for pre-existing geometry and survives replay.
  await command('set-node-properties',{nodeId:frame,properties:{rotation:number(90),rotationOrigin:option('LayoutOrigin')}});
  const old=[before[0]-100,before[1],100,200];
  await expect.poll(read).toEqual({box:old,outline:old});
  const saved=await layout();
  await field.fill('-90');
  await field.press('Enter');
  await expect.poll(async()=> (await layout()).revision).toBeGreaterThan(saved.revision);
  await expect.poll(read).toEqual({box:turned,outline:turned});
  await page.locator('#undo').click();
  await expect.poll(read).toEqual({box:old,outline:old});
});

test('a rotated node uses local resize axes and a locked node keeps its independent outline',async({page,request})=>{
  const {child,cover,layout,command}=await openCanvas(page,request);
  const node=page.locator(visual(child)), outline=page.locator('[data-selection-for="'+child+'"] .canvas-selection-outline');
  await node.locator('.visual-surface').click({position:{x:50,y:25}});
  await command('set-node-properties',{nodeId:child,properties:{rotation:number(90)}});
  const original=await layout(),before=nodeBounds(original,child);
  await expect(page.locator('#revision')).toHaveText('Общий черновик · ревизия '+original.revision);
  const west=page.locator('[data-selection-for="'+child+'"] .canvas-resize-handle[data-resize-handle=W]');
  await expect(west).toBeVisible();
  await expect(west).toHaveCSS('cursor','ns-resize');
  const drag=await startDrag(page,west);await drag(0,10);await page.mouse.up();
  await expect.poll(async()=>nodeBounds(await layout(),child)).toEqual({...before,x:before.x+5,y:before.y+5,width:before.width-10});
  await command('set-node-properties',{nodeId:child,properties:{editorLocked:{type:'boolean',value:true}}});
  await expect(node).toHaveAttribute('data-editor-locked','');
  await expect(outline).toBeVisible();
  await expect(page.locator('[data-selection-for="'+child+'"] .canvas-resize-handle')).toHaveCount(0);
});

test('application CSS cannot change document control geometry or presentation', async ({page,request})=>{
  const {screen,frame,child,command,layout}=await openCanvas(page,request);
  const tiny=randomUUID(),input=randomUUID();
  await command('set-node-properties',{nodeId:child,properties:{
    text:{type:'string',value:'Next →'},fontSize:number(14),widthMode:option('Content'),heightMode:option('Content')
  }});
  await command('add-node',{nodeId:tiny,parentId:screen,kind:'Button',properties:{
    ...geometry(270,200,60,19),text:{type:'string',value:'▲'},fontSize:number(12)
  }});
  await command('add-node',{nodeId:input,parentId:screen,kind:'TextInput',properties:geometry(270,230,110,24)});
  const design=page.locator('#screen-boundary');
  const scopeRules=await page.evaluate(()=>[...document.styleSheets].filter(s=>/\/(editor|editor-shell|home)\.css$/.test(s.href||'')).map(s=>({file:s.href.split('/').pop(),rules:[...s.cssRules].map(r=>({type:r.constructor.name,start:r.start,end:r.end}))})));
  expect(scopeRules.map(s=>s.file).sort()).toEqual(['editor-shell.css','editor.css','home.css']);
  for(const sheet of scopeRules)expect(sheet.rules).toEqual([{type:'CSSScopeRule',start:':root',end:'[data-visual-node]'}]);
  const current=await layout();
  await expect(page.locator('#revision')).toHaveText('Общий черновик · ревизия '+current.revision);
  await expect(design.locator(visual(input))).toBeVisible();
  const parent=page.locator('#layers [data-id="'+frame+'"]');
  if(await parent.getAttribute('aria-expanded')!=='true')await parent.press('ArrowRight');
  await page.locator('#layers [data-id="'+child+'"] > .layer-label').click();
  const outline=page.locator('[data-selection-for="'+child+'"] .canvas-selection-outline');
  await expect(outline).toBeVisible();
  await expect(page.locator('[data-selection-for="'+child+'"] .canvas-resize-handle')).toHaveCount(0);
  const read=async(scope,id)=>scope.locator(visual(id)).evaluate(el=>{
    const surface=el.querySelector(':scope > .visual-surface'),s=getComputedStyle(surface);
    const a=el.getBoundingClientRect(),b=surface.getBoundingClientRect();
    return {delta:[b.left-a.left,b.top-a.top,b.width-a.width,b.height-a.height],
      css:[s.minHeight,s.maxWidth,s.fontFamily,s.fontSize,s.lineHeight,s.padding,s.color,s.backgroundColor,s.borderRadius]};
  });
  const ids=[child,tiny,input],designStyles=[];
  for(const id of ids){
    const value=await read(design,id);
    for(const delta of value.delta)expect(Math.abs(delta)).toBeLessThan(.05);
    expect(value.css[0]).toBe('0px');
    expect(value.css[1]).toBe('none');
    designStyles.push(value.css);
  }
  const surface=await design.locator(visual(child)+' > .visual-surface').boundingBox();
  // Compare the polygon itself. The browser's painted bounds also include the stroke.
  const rect=await outline.evaluate(polygon=>{
    const transform=polygon.getScreenCTM();
    const [a,,b]=Array.from(polygon.points,point=>point.matrixTransform(transform));
    return {x:a.x,y:a.y,width:b.x-a.x,height:b.y-a.y};
  });
  for(const key of ['x','y','width','height'])expect(Math.abs(surface[key]-rect[key])).toBeLessThan(.05);
  await expect(design.locator(visual(child)+' > .visual-surface')).toHaveCSS('white-space','nowrap');
  const shell=page.getByRole('tab',{name:'Редактор',exact:true});
  await expect(shell).toHaveAttribute('aria-selected','true');
  // Mutating the application token must not influence the authored control.
  await page.evaluate(()=>document.documentElement.style.setProperty('--ui-accent','rgb(1, 2, 3)'));
  try{
    await expect(shell).toHaveCSS('color','rgb(1, 2, 3)');
    for(let i=0;i<ids.length;i++)expect((await read(design,ids[i])).css).toEqual(designStyles[i]);
  }finally{await page.evaluate(()=>document.documentElement.style.removeProperty('--ui-accent'));}
  await page.getByRole('button',{name:'Preview',exact:true}).click();
  const preview=page.locator('#preview-viewport');
  await expect(preview.locator(visual(input))).toBeVisible();
  for(let i=0;i<ids.length;i++){
    const value=await read(preview,ids[i]);
    for(const delta of value.delta)expect(Math.abs(delta)).toBeLessThan(.05);
    expect(value.css).toEqual(designStyles[i]);
  }
  expect(await layout()).toEqual(current);
});
