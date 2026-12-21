const {test, expect, bearer} = require('./fixtures');
const { show } = require('./ui-panels');
const {randomUUID} = require('node:crypto');

test('Repeater inspector restores saved configuration and applies edits without losing fields', async ({server, page}) => {
  test.setTimeout(120_000);
  const {connection} = await import('../../docs/examples/create-collections-gallery.mjs');
  const documentId = randomUUID();
  const mcp = await connection(server.url, bearer, documentId, 'Repeater inspector regression');
  const call = async (name, args) => (await mcp.call(name, args)).structuredContent;
  const pageId = randomUUID(), screenId = randomUUID(), datasetId = randomUUID();
  const operations = [];
  const op = (command, args) => operations.push({id: 'step'+operations.length, command, arguments: args});
  const node = (parentId, kind, name, properties) => {
    const nodeId = randomUUID();
    op('create_node', {parentId, nodeId, kind, name, properties});
    return nodeId;
  };
  const path = name => [{type:'property', name}];
  const field = (name, expectedType) => ({path:path(name), operation:'Value', expectedType});
  const rows = Array.from({length:6}, (_, i) => ({id:'r'+i, title:'Row '+i, children:[{title:'Child '+i}]}));
  op('create_page', {pageId, name:'Regression'});
  op('create_screen', {pageId, screenId, name:'Collections', width:900, height:600});
  op('create_dataset', {datasetId, name:'Saved rows', fixtureJson:JSON.stringify({rows})});
  const collection = (parent, name, x) => node(parent, 'Frame', name, {x,y:20,width:260,height:300,layout:'Vertical',gap:4});
  const text = (parent, name) => node(parent, 'Text', name, {x:0,y:0,width:220,height:30,text:name});
  const owner = collection(screenId, 'Saved repeater', 10);
  const template = text(owner, 'Row template'), empty = text(owner, 'Empty view');
  const config = {
    datasetId, items:field('rows','Array'), templateNodeId:template, emptyViewNodeId:empty, itemKey:'id',
    bindings:[{nodeId:template,property:'text',binding:field('title','String')}],
    view:{searchText:null, searchFields:[field('title','String')], sort:[{binding:field('title','String'),descending:false}],
      pageIndex:1,pageSize:3,selection:'Single'}
  };
  op('set_repeater', {nodeId:owner, repeater:config});
  const outer = collection(screenId, 'Outer repeater', 300);
  const outerTemplate = node(outer, 'Frame', 'Outer template', {width:240,height:100,layout:'Vertical'});
  const nested = node(outerTemplate, 'Frame', 'Nested repeater', {width:230,height:80,layout:'Vertical'});
  const nestedTemplate = text(nested, 'Child template'), nestedEmpty = text(nested, 'No children');
  op('set_repeater', {nodeId:nested, repeater:{
    datasetId, items:field('children','Array'), templateNodeId:nestedTemplate, emptyViewNodeId:nestedEmpty,
    useParentItem:true, bindings:[{nodeId:nestedTemplate,property:'text',binding:field('title','String')}]
  }});
  op('set_repeater', {nodeId:outer, repeater:{
    datasetId, items:field('rows','Array'), templateNodeId:outerTemplate, emptyViewNodeId:text(outer,'No rows'), bindings:[]
  }});
  const blank = collection(screenId, 'Unconfigured frame', 600);
  const blankTemplate = text(blank, 'New template'), blankEmpty = text(blank, 'New empty');
  const before = await call('get_document');
  const saved = await call('execute_batch', {expectedRevision:before.revision, operations});
  const persisted = id => call('get_repeater', {nodeId:id});
  const original = await persisted(owner);
  expect(original.revision).toBe(saved.revision);
  expect(original.repeater).toMatchObject(config);

  await page.setViewportSize({width:1550,height:1000});
  const enter = async () => {
    await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
    await page.getByRole('button',{name:'Продолжить',exact:true}).click();
    await expect(page.locator('#screen-boundary')).toBeVisible();
  };
  await page.goto('/documents/'+documentId);
  await enter();
  const layer = id => page.locator(`#layers [data-id="${id}"]`);
  const select = async id => {
    await layer(id).locator(':scope > .layer-label').click();
    await expect(layer(id)).toHaveAttribute('aria-selected','true');
  };
  const inspector = page.locator('#visual-inspector');
  const summary = inspector.getByText('Collection / Repeater',{exact:true});
  const section = summary.locator('..');
  const label = name => inspector.getByRole(
    ['Dataset','Template','Empty view','Group header template','Selection'].includes(name) ? 'combobox' :
    ['Collection view','Read array from parent record'].includes(name) ? 'checkbox' :
    ['Initial page','Page size'].includes(name) ? 'spinbutton' : 'textbox',
    {name,exact:true});
  const apply = inspector.getByRole('button',{name:'Apply collection',exact:true});
  const openDataset = inspector.getByRole('button',{name:'Open dataset',exact:true});
  const open = async () => {
    await expect(summary).toBeVisible();
    if(await section.getAttribute('open')===null) await summary.click();
    await expect(apply).toBeEnabled();
  };
  const checkSaved = async (search='') => {
    await open();
    await expect(label('Dataset')).toHaveValue(datasetId);
    await expect(label('Array path')).toHaveValue(JSON.stringify(path('rows')));
    await expect(label('Template')).toHaveValue(template);
    await expect(label('Empty view')).toHaveValue(empty);
    await expect(label('Group header template')).toHaveValue('');
    await expect(label('Stable key field')).toHaveValue('id');
    await expect(label('Read array from parent record')).not.toBeChecked();
    await expect(label('Collection view')).toBeChecked();
    await expect(label('Page size')).toHaveValue('3');
    await expect(label('Initial page')).toHaveValue('2');
    await expect(label('Search')).toHaveValue(search);
    await expect(label('Selection')).toHaveValue('1');
    expect(JSON.parse(await label('Search fields (typed bindings)').inputValue())).toMatchObject([{path:path('title')}]);
    const viewOptions = inspector.getByText('Filter, sort and group',{exact:true});
    if(await viewOptions.locator('..').getAttribute('open')===null) await viewOptions.click();
    expect(JSON.parse(await label('Sort descriptors').inputValue())).toMatchObject([{binding:{path:path('title')},descending:false}]);
    await expect(label('Boolean expression')).toHaveValue('null');
    await expect(label('Group binding')).toHaveValue('null');
    await expect(openDataset).toBeEnabled();
    const itemBindings = inspector.getByText('Item bindings',{exact:true});
    if(await itemBindings.locator('..').getAttribute('open')===null) await itemBindings.click();
    expect(JSON.parse(await label('Typed bindings JSON').inputValue())).toMatchObject([
      {nodeId:template,property:'text',binding:{path:path('title')}}
    ]);
  };
  const submit = async () => {
    const response = page.waitForResponse(r => r.request().method()==='POST' && r.url().endsWith('/commands/edit-nodes'));
    await apply.click();
    const result = await response;
    expect(result.ok(),await result.text()).toBeTruthy();
    const {revision} = await result.json();
    await expect(page.locator('#revision')).toContainText('ревизия '+revision);
    // A confirmed new source snapshot remounts the draft, even if the node remains selected.
    await expect(section).not.toHaveAttribute('open','');
    return revision;
  };

  await show(page,'canvas-view');
  const dataPreview = page.locator('#show-data-preview');
  if(await dataPreview.getAttribute('aria-pressed')==='false') await dataPreview.click();
  await page.keyboard.press('Escape');
  await select(owner);
  await checkSaved();
  const projection = page.locator(`#screen-boundary [data-visual-node="${owner}"]`);
  await expect(projection.locator('[data-design-occurrence-root]')).toHaveCount(3);
  await summary.click();
  await checkSaved();
  await openDataset.click();
  await expect(page.locator('#dataset-title')).toHaveText('Saved rows');
  await page.locator('#document-mode-editor').click();
  await checkSaved();
  expect(await persisted(owner)).toEqual(original);

  await select(blank);
  await open();
  await expect(label('Dataset')).toHaveValue('');
  await expect(label('Array path')).toHaveValue('[]');
  await expect(label('Read array from parent record')).not.toBeChecked();
  await expect(openDataset).toBeDisabled();
  await expect(label('Template')).toHaveValue(blankTemplate);
  await expect(label('Empty view')).toHaveValue(blankEmpty);
  await label('Dataset').selectOption(datasetId);
  await label('Array path').fill(JSON.stringify(path('rows')));
  await submit();
  expect((await persisted(blank)).repeater).toMatchObject({datasetId,items:field('rows','Array'),templateNodeId:blankTemplate,emptyViewNodeId:blankEmpty});
  await open();
  await expect(label('Dataset')).toHaveValue(datasetId);
  await expect(label('Array path')).toHaveValue(JSON.stringify(path('rows')));

  await select(owner);
  await checkSaved();
  await submit();
  expect((await persisted(owner)).repeater).toEqual(original.repeater);
  await checkSaved();
  await label('Search').fill('Row');
  await submit();
  const edited = await persisted(owner);
  expect(edited.repeater).toEqual({...original.repeater,view:{...original.repeater.view,searchText:'Row'}});
  await checkSaved('Row');

  // Inspect the nested definition from the source layer tree, not the projected record.
  for(const id of [outer,outerTemplate]) {
    await select(id);
    if(await layer(id).getAttribute('aria-expanded')==='false') await layer(id).press('ArrowRight');
  }
  await select(nested);
  await open();
  await expect(label('Dataset')).toHaveValue(datasetId);
  await expect(label('Array path')).toHaveValue(JSON.stringify(path('children')));
  await expect(label('Read array from parent record')).toBeChecked();
  await expect(label('Template')).toHaveValue(nestedTemplate);
  await expect(label('Empty view')).toHaveValue(nestedEmpty);
  await expect(label('Collection view')).not.toBeChecked();
  expect((await persisted(nested)).repeater.useParentItem).toBe(true);

  await page.reload();
  await enter();
  await select(owner);
  await checkSaved('Row');
  expect(await persisted(owner)).toEqual(edited);
  await select(blank);
  await open();
  await expect(label('Dataset')).toHaveValue(datasetId);
  await expect(label('Array path')).toHaveValue(JSON.stringify(path('rows')));
});
