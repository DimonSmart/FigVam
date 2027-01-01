const {test, expect, bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');

const text=value=>({type:'string',value});
const number=value=>({type:'number',value});
async function seed(request,{withCheckboxes=false,withSameScreen=false}={}){
  const documentId=randomUUID(), pageId=randomUUID(), screens=[randomUUID(),randomUUID(),randomUUID()];
  const [catalog,form,done]=screens;
  const [add, input, save, result, placed]=Array.from({length:5},()=>randomUUID());
  const headers={Authorization:'Bearer '+bearer};
  const base='/api/v1/documents/'+documentId;
  async function post(url,data){const res=await request.post(url,{headers,data});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  let revision=0;
  async function command(name,data){
    const res=await post(base+'/commands/'+name,{commandId:randomUUID(),...(name==='create-variable'||name==='create-scenario'||name==='set-property-binding'?{expectedRevision:revision}:{}),...data});
    revision=res.revision;return res;
  }
  await post('/api/v1/documents',{documentId,name:'Сценарий заказа'});
  await command('add-page',{pageId,name:'Заказы'});
  for(const [screenId,name] of [[catalog,'Каталог'],[form,'Форма'],[done,'Готово']])await command('add-screen',{pageId,screenId,name,dimensions:{width:540,height:380}});
  for(const [nodeId,parentId,kind,name,y] of [[add,catalog,'Button','Новый заказ',28],[input,form,'TextInput','Имя',28],[save,form,'Button','Сохранить заказ',105],[result,done,'Text','Заказ оформлен',28]]){
    await command('add-node',{nodeId,parentId,kind,name,properties:{x:number(30),y:number(y),width:number(230),height:number(42),
      ...(kind==='TextInput'?{}:{text:text(name)})}});
  }
  const checkbox=randomUUID(), customCheckbox=randomUUID(), disabledCheckbox=randomUUID(), hiddenCheckbox=randomUUID();
  if(withCheckboxes){
    const flag=value=>({type:'boolean',value});
    for(const [nodeId,name,y,extra] of [
      [checkbox,'Алиса',160,{}],
      [disabledCheckbox,'Недоступный игрок',215,{enabled:flag(false)}],
      [hiddenCheckbox,'Скрытый игрок',270,{visible:flag(false)}],
      [customCheckbox,'Борис',325,{}],
    ])await command('add-node',{nodeId,parentId:form,kind:'Checkbox',name,properties:{
      x:number(30),y:number(y),width:number(230),height:number(42),
      text:text(name),checked:flag(false),...extra
    }});
    const templateRoot=randomUUID(),definitionId=randomUUID();
    await command('add-node',{nodeId:templateRoot,parentId:done,kind:'Frame',name:'Custom Checkbox source',properties:{
      x:number(300),y:number(100),width:number(200),height:number(42),
      layout:{type:'enum',value:'Free'},backgroundColor:{type:'color',red:70,green:100,blue:190,alpha:255}
    }});
    await command('add-component-definition',{componentId:definitionId,rootNodeId:templateRoot,name:'Custom Checkbox',description:'Guided test'});
    await command('edit-nodes',{expectedRevision:revision,operations:[{action:'set-control-template-roles',nodeId:definitionId,
      controlTemplateRoles:{controlKind:'Checkbox',roles:{[templateRoot]:'ClickSurface'}}}]});
    await command('edit-nodes',{expectedRevision:revision,operations:[{action:'set-control-template',nodeId:customCheckbox,
      controlTemplate:{full:{assignment:{definitionId,contextBindings:{},stateVariants:[]},parameterOverrides:{}},partTemplates:{}}}]});
  }
  await command('create-variable',{variable:{id:placed,name:'orderPlaced',type:0,initialValue:{type:0,boolean:false},allowNull:false}});
  const go=screenId=>({type:'navigate',screenId});
  const saveResult={type:'setVariable',variableId:placed,expression:{type:'literal',value:{type:0,boolean:true}}};
  await command('create-scenario',{scenario:{id:randomUUID(),screenId:catalog,nodeId:add,event:0,actions:[go(form)]}});
  await command('create-scenario',{scenario:{id:randomUUID(),screenId:form,nodeId:save,event:0,actions:[
    {type:'if',condition:{type:'unary',operation:0,operand:{type:'unary',operation:1,operand:{type:'controlValue',nodeId:input}}},
      thenActions:[saveResult,go(done)],elseActions:[]}
  ]}});
  const scenario={id:randomUUID(),name:'Как завести заказ',startScreenId:catalog,steps:[
    {text:'Откройте форму заказа.',screenId:catalog,action:'click',nodeId:add,expect:{screenId:form}},
    {text:'Укажите имя заказчика.',screenId:form,action:'input',nodeId:input,value:'Тестовый заказ'},
    {text:'Сохраните заказ.',screenId:form,action:'click',nodeId:save,expect:{screenId:done,variable:{id:placed,value:true}}},
    {text:'Здесь показан результат.',screenId:done,action:'note'},
  ]};
  let sameScreenGuide;
  if(withSameScreen){
    const first=randomUUID(), second=randomUUID();
    for(const [nodeId,name,y] of [[first,'Город засыпает',100],[second,'Мафия просыпается',160]])
      await command('add-node',{nodeId,parentId:catalog,kind:'Button',name,properties:{
        x:number(30),y:number(y),width:number(230),height:number(42),text:text(name)
      }});
    await command('set-property-binding',{nodeId:second,property:'visible',expression:{type:'variable',variableId:placed}});
    await command('create-scenario',{scenario:{id:randomUUID(),screenId:catalog,nodeId:first,event:0,actions:[saveResult]}});
    sameScreenGuide={id:randomUUID(),name:'День и ночь',startScreenId:catalog,steps:[
      {text:'Город засыпает',screenId:catalog,action:'click',nodeId:first,expect:{variable:{id:placed,value:true}}},
      {text:'Мафия просыпается',screenId:catalog,action:'click',nodeId:second},
    ]};
  }
  const read=async()=>await (await request.get(base+'/document.json',{headers})).json();
  return {documentId,scenario,catalog,form,done,add,input,save,checkbox,customCheckbox,disabledCheckbox,hiddenCheckbox,sameScreenGuide,read};
}

async function editAtOtherScreen(page,f){
  await page.goto('/documents/'+f.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select').filter({hasText:'Готово'}).click();
  await expect(page.locator('#open-preview')).toBeEnabled();
  await page.locator('#open-preview').click();
  await expect(page.locator('#preview-viewport')).toContainText('Заказ оформлен');
  await page.getByRole('button',{name:'Вернуться в редактор',exact:true}).click();
  await page.getByRole('tab',{name:'Сценарии',exact:true}).click();
}
async function saveFixture(request,f,definition){
  const before=await f.read();
  const response=await request.post('/api/v1/documents/'+f.documentId+'/commands/edit-guides',{
    headers:{Authorization:'Bearer '+bearer},
    data:{commandId:randomUUID(),expectedRevision:before.revision,changes:[{id:definition.id,definition,addOnly:false}]}
  });
  expect(response.ok(),await response.text()).toBeTruthy();
}
async function openGuide(page,name){
  await page.getByRole('table',{name:'Список сценариев'}).getByRole('button',{name,exact:true}).click();
}
function guideRow(page,name){
  return page.getByRole('table',{name:'Список сценариев'}).getByRole('row').filter({has:page.getByRole('button',{name,exact:true})});
}
function showSettings(page){
  return page.getByRole('group',{name:'Параметры показа'});
}
async function launchGuide(page,name,{manual=false,speed=1,highlight=true}={}){
  const settings=showSettings(page);
  await settings.getByRole('checkbox',{name:'По щелчку'}).setChecked(manual);
  const selector=settings.getByRole('combobox',{name:'Скорость показа'});
  if(manual)await expect(selector).toBeDisabled();
  else await selector.selectOption(String(speed));
  await settings.getByRole('checkbox',{name:'Подсветка'}).setChecked(highlight);
  await guideRow(page,name).getByRole('button',{name:'Пуск',exact:true}).click();
}
test('guided Preview starts on its own screen and both modes use real Preview actions',async({page,request})=>{
  const f=await seed(request);
  await saveFixture(request,f,f.scenario);
  const before=await f.read();
  await editAtOtherScreen(page,f);
  await launchGuide(page,f.scenario.name,{manual:true});
  const preview=page.locator('#preview-viewport'), guide=page.getByRole('complementary',{name:'Ход сценария'}), target=preview.locator('[data-guided-target]');
  const player=page.getByRole('region',{name:'Показ сценария'});
  await expect(player).toBeVisible();
  await expect(player.locator('header')).toHaveCount(0);
  await expect(player.getByRole('group',{name:'Тема приложения',exact:true})).toHaveCount(0);
  await expect(player.getByRole('group',{name:'Тема документа',exact:true})).toHaveCount(0);
  await expect(target).toHaveAttribute('data-visual-node',f.add);
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(target).toHaveAttribute('data-visual-node',f.input);
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(target).toHaveAttribute('data-visual-node',f.save);
  await expect(preview.getByRole('textbox',{name:'Имя'})).toHaveValue('Тестовый заказ');
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(preview).toContainText('Заказ оформлен');
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await guide.getByRole('button',{name:'Закрыть показ'}).click();
  await expect(guide).toHaveCount(0);
  await expect(guideRow(page,f.scenario.name).getByRole('button',{name:'Пуск'})).toBeFocused();
  await launchGuide(page,f.scenario.name,{speed:2.25});
  await expect(guide).toContainText('Сценарий завершён',{timeout:15000});
  await expect(preview).toContainText('Заказ оформлен');
  await page.keyboard.press('Escape');
  await expect(guide).toHaveCount(0);
  await launchGuide(page,f.scenario.name,{manual:true});
  await expect(target).toHaveAttribute('data-visual-node',f.add);
  expect(await f.read()).toEqual(before);
});
test('guided Preview waits for the confirmed layout when the next target appears on the same screen',async({page,request})=>{
  const f=await seed(request,{withSameScreen:true});
  await saveFixture(request,f,f.sameScreenGuide);
  await editAtOtherScreen(page,f);
  const title=f.sameScreenGuide.name, [first,second]=f.sameScreenGuide.steps;
  const guide=page.getByRole('complementary',{name:'Ход сценария'}),preview=page.locator('#preview-viewport');
  const target=preview.locator('[data-guided-target]');
  await launchGuide(page,title,{manual:true});
  await expect(target).toHaveAttribute('data-visual-node',first.nodeId);
  await expect(preview.getByRole('button',{name:second.text})).toBeHidden();
  // Hold the authoritative layout response so the old DOM is definitely still mounted.
  const mounted=await preview.getAttribute('data-preview-session-version');
  let release,seen;
  const released=new Promise(resolve=>{release=resolve;});
  const requested=new Promise(resolve=>{seen=resolve;});
  await page.route(url=>url.pathname.endsWith('/screens/'+f.catalog+'/layout')&&
    url.searchParams.has('previewSessionVersion')&&url.searchParams.get('previewSessionVersion')!==mounted,async route=>{
    seen();await released;await route.continue();
  });
  try{
    await guide.getByRole('button',{name:'Дальше'}).click();
    await requested;
    await expect(guide).toContainText('Мафия просыпается');
    await expect(guide.getByRole('alert')).toHaveCount(0);
    await expect(preview.getByRole('button',{name:second.text})).toBeHidden();
  }finally{release();}
  await expect(target).toHaveAttribute('data-visual-node',second.nodeId);
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await guide.getByRole('button',{name:'Закрыть показ'}).click();
  await page.unrouteAll({behavior:'wait'});
  await launchGuide(page,title,{speed:2.25});
  await expect(guide).toContainText('Сценарий завершён',{timeout:15000});
});
test('guided Checkbox is authorable and toggles through real Preview in manual and automatic playback',async({page,request})=>{
  const f=await seed(request,{withCheckboxes:true});
  await editAtOtherScreen(page,f);
  const title='Голос Алисы';
  await page.getByRole('button',{name:'Новый сценарий',exact:true}).click();
  await page.getByRole('textbox',{name:'Название сценария'}).fill(title);
  await page.getByRole('combobox',{name:'Стартовый экран',exact:true}).selectOption(f.form);
  const table=page.getByRole('table',{name:'Шаги сценария'}),add=page.getByRole('button',{name:'Добавить шаг',exact:true});
  await add.click();
  await page.getByRole('button',{name:'Нажать элемент',exact:true}).click();
  await table.getByLabel('Выбрать цель шага 1').click();
  await table.getByRole('combobox',{name:'Элемент шага 1'}).selectOption(f.checkbox);
  await add.click();
  await page.getByRole('button',{name:'Нажать элемент',exact:true}).click();
  await table.getByLabel('Выбрать цель шага 2').click();
  await table.getByRole('combobox',{name:'Элемент шага 2'}).selectOption(f.customCheckbox);
  await add.click();
  await page.getByRole('button',{name:'Показать подсказку',exact:true}).click();
  await table.getByRole('textbox',{name:'Подсказка шага 3'}).fill('Голоса учтены');
  await table.getByRole('spinbutton',{name:'Длительность подсказки 3'}).fill('2');
  await page.getByRole('button',{name:'Сохранить сценарий',exact:true}).click();
  await expect(page.getByRole('button',{name:'Сохранить сценарий',exact:true})).toBeDisabled();
  await page.getByRole('button',{name:'К списку',exact:true}).click();
  const before=await f.read();
  const saved=before.document.guides.find(g=>g.definition.name===title);
  expect(saved.definition.steps[0]).toMatchObject({nodeId:f.checkbox,action:'click'});
  expect(saved.definition.markdown.text).toContain('click @');

  const preview=page.locator('#preview-viewport'),guide=page.getByRole('complementary',{name:'Ход сценария'});
  const checkbox=preview.getByRole('checkbox',{name:'Алиса'}),customCheckbox=preview.getByRole('checkbox',{name:'Борис'});
  await launchGuide(page,title,{manual:true});
  await expect(checkbox).toHaveAttribute('aria-checked','false');
  const actualClick=page.waitForRequest(r=>r.method()==='POST'&&r.url().endsWith('/interact')&&
    r.postDataJSON().interactions?.some(i=>i.nodeId===f.checkbox&&i.event==='Click'&&i.role==='ClickSurface'));
  await guide.getByRole('button',{name:'Дальше'}).click();
  await actualClick;
  await expect(checkbox).toHaveAttribute('aria-checked','true');
  await expect(customCheckbox).toHaveAttribute('aria-checked','false');
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(customCheckbox).toHaveAttribute('aria-checked','true');
  await expect(guide).toContainText('Голоса учтены');
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await guide.getByRole('button',{name:'Закрыть показ'}).click();
  await launchGuide(page,title,{speed:2.25});
  await expect(guide).toContainText('Сценарий завершён',{timeout:15000});
  await expect(checkbox).toHaveAttribute('aria-checked','true');
  await expect(customCheckbox).toHaveAttribute('aria-checked','true');
  await page.keyboard.press('Escape');
  expect(await f.read()).toEqual(before);
});
test('guided Checkbox reports disabled and hidden targets rather than advancing',async({page,request})=>{
  const f=await seed(request,{withCheckboxes:true});
  for(const [nodeId,name] of [[f.disabledCheckbox,'Недоступный голос'],[f.hiddenCheckbox,'Скрытый голос']])
    await saveFixture(request,f,{id:randomUUID(),name,startScreenId:f.form,
      steps:[{text:'Отметьте голос',screenId:f.form,action:'click',nodeId}]});
  const before=await f.read();
  await editAtOtherScreen(page,f);
  const guide=page.getByRole('complementary',{name:'Ход сценария'});
  for(const title of ['Недоступный голос','Скрытый голос']){
    await launchGuide(page,title,{manual:true});
    await expect(guide.getByRole('alert')).toHaveText('Элемент не найден, скрыт или недоступен на этом экране.');
    await expect(guide.getByRole('button',{name:'Дальше'})).toHaveCount(0);
    await expect(guide).not.toContainText('Сценарий завершён');
    await guide.getByRole('button',{name:'Закрыть показ'}).click();
  }
  expect(await f.read()).toEqual(before);
});

test('guided Preview reports a mismatch instead of declaring success',async({page,request})=>{
  const f=await seed(request);
  const step={...f.scenario.steps[0],expect:{screenId:f.done}};
  await saveFixture(request,f,{...f.scenario,steps:[step]});
  await editAtOtherScreen(page,f);
  await launchGuide(page,f.scenario.name);
  const guide=page.getByRole('complementary',{name:'Ход сценария'});
  await expect(guide.getByRole('alert')).toHaveText('Ожидаемый экран не открылся.');
  await expect(page.locator('#preview-viewport').getByRole('textbox',{name:'Имя'})).toBeVisible();
  await expect(guide).not.toContainText('Сценарий завершён');
});

test('authors and reopens a scenario using the workspace, without changing the document',async({page,request})=>{
  const f=await seed(request), before=await f.read();
  await editAtOtherScreen(page,f);
  await page.getByRole('button',{name:'Новый сценарий',exact:true}).click();
  await page.getByRole('textbox',{name:'Название сценария'}).fill('Переход к форме');
  await page.getByRole('combobox',{name:'Стартовый экран',exact:true}).selectOption(f.catalog);
  const table=page.getByRole('table',{name:'Шаги сценария'});
  const add=page.getByRole('button',{name:'Добавить шаг',exact:true});
  await expect(table.getByRole('row')).toHaveCount(2);
  await add.click();
  await page.getByRole('button',{name:'Показать подсказку',exact:true}).click();
  await table.getByRole('textbox',{name:'Подсказка шага 1'}).fill('Нажмите «Новый заказ».');
  await table.getByRole('spinbutton',{name:'Длительность подсказки 1'}).fill('2');
  await add.click();
  await page.getByRole('button',{name:'Нажать элемент',exact:true}).click();
  await table.getByLabel('Выбрать цель шага 2').click();
  await table.getByRole('combobox',{name:'Элемент шага 2'}).selectOption(f.add);
  await add.click();
  await page.getByRole('button',{name:'Проверить открытый экран',exact:true}).click();
  await table.getByRole('combobox',{name:'Открытый экран 3'}).selectOption(f.form);
  await expect(table.getByRole('row')).toHaveCount(5);
  await expect(table.getByText('Ожидаемый экран после шага')).toHaveCount(0);
  await page.getByRole('button',{name:'Сохранить сценарий'}).click();
  await expect(page.getByRole('button',{name:'К списку',exact:true})).toBeEnabled();
  await expect(page.getByRole('button',{name:'Сохранить сценарий',exact:true})).toBeDisabled();
  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.getByRole('tab',{name:'Сценарии',exact:true}).click();
  await launchGuide(page,'Переход к форме',{manual:true});
  await page.getByRole('complementary',{name:'Ход сценария'}).getByRole('button',{name:'Дальше'}).click();
  await page.getByRole('complementary',{name:'Ход сценария'}).getByRole('button',{name:'Дальше'}).click();
  await expect(page.getByRole('complementary',{name:'Ход сценария'})).toContainText('Сценарий завершён');
  const after=await f.read();
  expect(after.document.guides).toHaveLength(1);
  expect({...after.document,guides:[]}).toEqual(before.document);
});

test('Markdown picker binds a readable reference and manual playback waits before acting',async({page,request})=>{
  const f=await seed(request), before=await f.read();
  await editAtOtherScreen(page,f);
  await page.getByRole('button',{name:'Новый сценарий',exact:true}).click();
  await page.getByRole('button',{name:'Markdown',exact:true}).click();
  await page.getByRole('combobox',{name:'Стартовый экран'}).selectOption(f.form);
  const source=page.getByRole('textbox',{name:'Markdown сценария'});
  const prose=['# Клиент','## Указать имя','Введите имя клиента.','\x60\x60\x60figvam'].join('\n');
  await source.fill(prose+'\nhighlight ');
  await source.press('End');
  await page.getByRole('button',{name:'Выбрать на форме'}).click();
  const map=page.getByLabel('Схема формы');
  await map.getByRole('button',{name:'Выбрать Имя',exact:true}).click();
  await page.getByLabel('Имя ссылки (без @)').fill('client-name');
  await page.getByRole('button',{name:'Вставить ссылку'}).click();
  await expect(source).toHaveValue(prose+'\nhighlight @client-name');
  await source.fill(prose+'\nhighlight @client-name 5s\nfill @client-name "Анна"\n\x60\x60\x60');
  await page.getByRole('button',{name:'Сохранить сценарий'}).click();
  await expect(page.getByRole('button',{name:'К списку',exact:true})).toBeEnabled();
  await expect(page.getByRole('button',{name:'Сохранить сценарий',exact:true})).toBeDisabled();
  await expect(page.getByRole('button',{name:'Сохранить сценарий'})).toBeDisabled();

  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.getByRole('tab',{name:'Сценарии',exact:true}).click();
  await launchGuide(page,'Клиент',{manual:true});
  const guide=page.getByRole('complementary',{name:'Ход сценария'}), preview=page.locator('#preview-viewport');
  await expect(guide).toContainText('Указать имя');
  await expect(guide).toContainText('Введите имя клиента.');
  const field=preview.getByRole('textbox',{name:'Имя'});
  const mark=preview.locator('[data-guided-target]');
  await expect(mark).toHaveAttribute('data-visual-node',f.input);
  await expect(field).toHaveValue('');
  await expect(guide.getByRole('checkbox')).toHaveCount(0);
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await expect(field).toHaveValue('Анна');
  await guide.getByRole('button',{name:'Закрыть показ'}).click();
  await launchGuide(page,'Клиент',{manual:true,highlight:false});
  await expect(field).toHaveValue('');
  await expect(mark).toHaveCount(0);
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await expect(field).toHaveValue('Анна');
  const after=await f.read();
  expect(after.document.guides).toHaveLength(1);
  expect({...after.document,guides:[]}).toEqual(before.document);
});


test('an explicit screen precondition stops a guide instead of secretly navigating', async({page,request})=>{
  const f=await seed(request);
  const {expect:_,...click}=f.scenario.steps[0];
  await saveFixture(request,f,{...f.scenario,steps:[click,{action:'require',text:'',screenId:f.done}]});
  await editAtOtherScreen(page,f);
  await launchGuide(page,f.scenario.name,{manual:true});
  const banner=page.getByRole('complementary',{name:'Ход сценария'});
  await banner.getByRole('button',{name:'Дальше'}).click();
  await expect(banner.getByRole('alert')).toHaveText('Для этого шага нужен другой экран. Проверьте переход в прототипе.');
  await expect(page.locator('#preview-viewport').getByRole('textbox',{name:'Имя'})).toBeVisible();
  await expect(banner).not.toContainText('Сценарий завершён');
});

test('migrates a local guide once, hides the list while open and retains targets when switching modes',async({page,request})=>{
  const f=await seed(request);
  await page.addInitScript(({key,scenario})=>{
    if(sessionStorage.getItem('guide-seeded'))return;
    sessionStorage.setItem('guide-seeded','true');
    localStorage.setItem(key,JSON.stringify([scenario]));
  },{key:'figvam:guided:v1:'+f.documentId,scenario:f.scenario});
  await editAtOtherScreen(page,f);
  await openGuide(page,f.scenario.name);
  await expect(page.getByRole('table',{name:'Список сценариев'})).toHaveCount(0);
  await expect(page.getByText('Импорт сценария из JSON')).toHaveCount(0);
  await expect.poll(async()=>await page.evaluate(key=>localStorage.getItem(key),'figvam:guided:v1:'+f.documentId)).toBeNull();
  const before=await f.read();
  expect(before.document.guides).toHaveLength(1);
  await page.getByRole('button',{name:'Markdown',exact:true}).click();
  const source=page.getByRole('textbox',{name:'Markdown сценария'});
  await expect(source).toBeVisible();
  const previous=await source.inputValue();
  expect(previous).toContain('click @');
  await source.fill(previous.replace('Укажите имя заказчика.','Введите имя.'));
  await page.getByRole('button',{name:'Визуально',exact:true}).click();
  await expect(page.getByRole('table',{name:'Шаги сценария'})).toBeVisible();
  await expect(page.getByRole('textbox',{name:'Подсказка шага 2'})).toHaveValue('Введите имя.');
  await page.getByRole('button',{name:'Сохранить сценарий'}).click();
  await expect(page.getByRole('button',{name:'К списку',exact:true})).toBeEnabled();
  await expect(page.getByRole('button',{name:'Сохранить сценарий',exact:true})).toBeDisabled();
  await expect(page.getByRole('button',{name:'Сохранить сценарий'})).toBeDisabled();
  const saved=await f.read();
  expect(saved.document.guides).toHaveLength(1);
  const definition=saved.document.guides[0].definition;
  expect(definition.steps[1].nodeId).toBe(f.input);
  expect(definition.steps[2].expect.variable.value).toBe(true);
});

test('saves in the editor, launches from the list and persists through restart, undo and redo',async({page,request,server})=>{
  const f=await seed(request);
  await editAtOtherScreen(page,f);
  await page.getByRole('button',{name:'Новый сценарий',exact:true}).click();
  await page.getByRole('textbox',{name:'Название сценария'}).fill('Новая подсказка');
  await page.getByRole('combobox',{name:'Стартовый экран',exact:true}).selectOption(f.catalog);
  await page.getByRole('button',{name:'Добавить шаг',exact:true}).click();
  await page.getByRole('button',{name:'Показать подсказку',exact:true}).click();
  await page.getByRole('textbox',{name:'Подсказка шага 1'}).fill('Покажите каталог.');
  await expect(page.getByRole('button',{name:/Пуск|Запустить/i})).toHaveCount(0);
  await page.getByRole('button',{name:'Сохранить сценарий'}).click();
  await page.getByRole('button',{name:'К списку',exact:true}).click();
  await launchGuide(page,'Новая подсказка',{manual:true});
  await expect(page.getByRole('complementary',{name:'Ход сценария'})).toContainText('Покажите каталог.');
  const saved=await f.read();
  expect(saved.document.guides).toHaveLength(1);
  // Read the persisted historical revision too, so journal replay is covered.
  const path='/api/v1/documents/'+f.documentId;
  const headers={Authorization:'Bearer '+bearer};
  const replay=await request.get(path+'/guides?revision='+saved.revision,{headers});
  expect(replay.ok()).toBeTruthy();
  expect((await replay.json()).items[0].definition.name).toBe('Новая подсказка');
  for(const [command,count] of [['undo',0],['redo',1]]){
    const res=await request.post(path+'/commands/'+command,{headers,data:{commandId:randomUUID()}});
    expect(res.ok(),await res.text()).toBeTruthy();
    expect((await f.read()).document.guides).toHaveLength(count);
  }
  await server.restart();
  const recovered=await fetch(server.url+path+'/guides',{headers});
  expect(recovered.ok).toBeTruthy();
  expect((await recovered.json()).items[0].definition.name).toBe('Новая подсказка');
});


test('shared playback settings and a floating banner leave the full viewport to the prototype', async({page,request})=>{
  const f=await seed(request);
  await saveFixture(request,f,f.scenario);
  const another={...f.scenario,id:randomUUID(),name:'Другая демонстрация'};
  await saveFixture(request,f,another);
  await editAtOtherScreen(page,f);
  const table=page.getByRole('table',{name:'Список сценариев'}), settings=showSettings(page);
  const speed=settings.getByRole('combobox',{name:'Скорость показа'});
  const pause=settings.getByRole('combobox',{name:'Пауза по умолчанию'});
  const manual=settings.getByRole('checkbox',{name:'По щелчку'});
  const highlight=settings.getByRole('checkbox',{name:'Подсветка'});
  await expect(table.getByRole('checkbox')).toHaveCount(0);
  await expect(table.getByRole('combobox')).toHaveCount(0);
  await expect(table.getByRole('columnheader')).toHaveCount(2);
  const secondRow=guideRow(page,another.name);
  await expect(secondRow.getByRole('cell')).toHaveCount(2);
  const firstCell=secondRow.getByRole('cell').first();
  const launch=firstCell.getByRole('button',{name:'Пуск',exact:true});
  const scenarioName=firstCell.getByRole('button',{name:another.name,exact:true});
  await expect(launch).toHaveText('');
  await expect(launch).toHaveAttribute('title','Запустить сценарий');
  const launchBounds=await launch.boundingBox(),nameBounds=await scenarioName.boundingBox();
  expect(nameBounds.x-launchBounds.x-launchBounds.width).toBeGreaterThanOrEqual(0);
  expect(nameBounds.x-launchBounds.x-launchBounds.width).toBeLessThanOrEqual(12);
  await expect(speed).toHaveValue('1');
  await expect(speed.locator('option')).toHaveCount(20);
  await expect(pause).toHaveValue('2000');
  await pause.selectOption('4000');
  await speed.selectOption('4.75');
  await manual.check();
  await highlight.uncheck();
  await expect(speed).toBeDisabled();
  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.getByRole('tab',{name:'Сценарии',exact:true}).click();
  await expect(manual).toBeChecked();
  await expect(highlight).not.toBeChecked();
  await expect(speed).toHaveValue('4.75');
  await expect(pause).toHaveValue('4000');
  await expect(pause).toBeDisabled();
  await guideRow(page,another.name).getByRole('button',{name:'Пуск',exact:true}).click();
  const player=page.getByRole('region',{name:'Показ сценария'});
  const banner=page.getByRole('complementary',{name:'Ход сценария'});
  const viewport=page.locator('#preview-viewport');
  await expect(banner).toContainText('Шаг 1 из 4');
  await expect(banner).toContainText('Откройте форму заказа.');
  await expect(banner.getByRole('checkbox')).toHaveCount(0);
  await expect(banner.getByRole('combobox')).toHaveCount(0);
  await expect(banner.getByRole('button',{name:'Дальше'})).toBeEnabled();
  await expect(viewport.locator('[data-guided-target]')).toHaveCount(0);
  const size=page.viewportSize();
  expect(await player.boundingBox()).toEqual({x:0,y:0,width:size.width,height:size.height});
  const initial=await banner.boundingBox();
  const grip=await banner.getByRole('button',{name:'Переместить подсказку'}).boundingBox();
  await page.mouse.move(grip.x+grip.width/2,grip.y+grip.height/2);
  await page.mouse.down();
  await page.mouse.move(grip.x-290,grip.y+170,{steps:10});
  await page.mouse.up();
  await expect.poll(async()=>(await banner.boundingBox()).x).toBeLessThan(initial.x-100);
  await expect.poll(async()=>(await banner.boundingBox()).y).toBeGreaterThan(initial.y+100);
  await page.setViewportSize({width:540,height:430});
  await expect.poll(async()=>{const {x,y,width,height}=await banner.boundingBox();return x>=0&&y>=0&&x+width<=541&&y+height<=431;}).toBeTruthy();
  await expect(viewport.getByRole('button',{name:'Новый заказ'})).toBeVisible();
  await banner.getByRole('button',{name:'Дальше'}).click();
  await expect(viewport.getByRole('textbox',{name:'Имя'})).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(table).toBeVisible();
  await expect(guideRow(page,another.name).getByRole('button',{name:'Пуск'})).toBeFocused();
});

test('automatic playback waits before input unless the script already supplies a pause',async({page,request})=>{
  const f=await seed(request);
  const inputStep=f.scenario.steps[1];
  const plain={id:randomUUID(),name:'Ввод с общей паузой',startScreenId:f.form,steps:[inputStep]};
  const timed={...plain,id:randomUUID(),name:'Ввод после подсказки',steps:[
    {text:'Теперь введите имя.',screenId:f.form,action:'banner',durationMs:400},inputStep,
  ]};
  await saveFixture(request,f,plain);
  await saveFixture(request,f,timed);
  await editAtOtherScreen(page,f);
  await showSettings(page).getByRole('combobox',{name:'Пауза по умолчанию'}).selectOption('8000');
  const input=page.locator('#preview-viewport').getByRole('textbox',{name:'Имя'});
  const guide=page.getByRole('complementary',{name:'Ход сценария'});
  await launchGuide(page,plain.name,{speed:2});
  await expect(input).toHaveValue('');
  await expect(input).toHaveValue(inputStep.value,{timeout:6500});
  await expect(guide).toContainText('Сценарий завершён');
  await guide.getByRole('button',{name:'Закрыть показ'}).click();
  await launchGuide(page,timed.name,{speed:2});
  await expect(input).toHaveValue(inputStep.value,{timeout:3000});
  await expect(guide).toContainText('Сценарий завершён');
});

test('Markdown source fills the available editor height without hiding the actions',async({page,request})=>{
  const f=await seed(request);
  await saveFixture(request,f,f.scenario);
  await page.setViewportSize({width:1440,height:950});
  await editAtOtherScreen(page,f);
  await openGuide(page,f.scenario.name);
  await page.getByRole('button',{name:'Markdown',exact:true}).click();
  const source=page.getByRole('textbox',{name:'Markdown сценария'});
  await expect(source).toBeVisible();
  const original=await source.inputValue();
  const height=async()=>await source.evaluate(el=>el.clientHeight);
  await expect.poll(height).toBeGreaterThan(500);
  await expect(page.getByRole('button',{name:'Сохранить сценарий'})).toBeInViewport();
  await page.setViewportSize({width:1280,height:720});
  await expect.poll(height).toBeGreaterThan(300);
  await expect.poll(height).toBeLessThan(570);
  await expect(page.getByRole('button',{name:'Сохранить сценарий'})).toBeInViewport();
  await page.getByText('Синтаксис Markdown',{exact:true}).click();
  await expect(source).toHaveValue(original);
  await expect.poll(height).toBeGreaterThan(170);
  await page.getByRole('button',{name:'Визуально',exact:true}).click();
  await expect(page.getByRole('table',{name:'Шаги сценария'})).toBeVisible();
  expect(await source.count()).toBe(0);
});

test('retries guided save with the original command after losing its accepted response',async({page,request})=>{
  const f=await seed(request),before=await f.read();
  await editAtOtherScreen(page,f);
  await page.getByRole('button',{name:'Новый сценарий',exact:true}).click();
  await page.getByRole('textbox',{name:'Название сценария'}).fill('Потерянный ответ');
  await page.getByRole('button',{name:'Добавить шаг',exact:true}).click();
  await page.getByRole('button',{name:'Показать подсказку',exact:true}).click();
  await page.getByRole('textbox',{name:'Подсказка шага 1'}).fill('Пример');
  const sent=[];
  await page.route('**/commands/edit-guides',async route=>{
    sent.push(route.request().postDataJSON());
    const response=await route.fetch();
    expect(response.ok(),await response.text()).toBeTruthy();
    if(sent.length===1)await route.abort('failed');
    else await route.fulfill({response});
  });
  const save=page.getByRole('button',{name:'Сохранить сценарий',exact:true});
  await save.click();
  await expect.poll(()=>sent.length).toBe(1);
  await expect(save).toBeEnabled();
  expect((await f.read()).revision).toBe(before.revision+1);
  await save.click();
  await expect(save).toBeDisabled();
  expect(sent).toHaveLength(2);
  expect(sent[1]).toEqual(sent[0]);
  const after=await f.read();
  expect(after.revision).toBe(before.revision+1);
  expect(after.document.guides).toHaveLength(1);
});

test('retries component creation without duplicating a committed component',async({page,request})=>{
  const f=await seed(request),before=await f.read();
  await editAtOtherScreen(page,f);
  await page.locator('#document-mode-editor').click();
  await page.locator('#tab-components').click();
  await page.getByRole('button',{name:'Создать компонент',exact:true}).click();
  await page.getByRole('group',{name:'Новый компонент'}).getByLabel('Название',{exact:true}).fill('Retry component');
  const sent=[];
  await page.route('**/commands/edit-nodes',async route=>{
    sent.push(route.request().postDataJSON());
    const response=await route.fetch();
    expect(response.ok(),await response.text()).toBeTruthy();
    if(sent.length===1)await route.abort('failed');
    else await route.fulfill({response});
  });
  const create=page.getByRole('button',{name:'Создать и открыть',exact:true});
  await create.click();
  await expect.poll(()=>sent.length).toBe(1);
  await expect(create).toBeEnabled();
  expect((await f.read()).revision).toBe(before.revision+1);
  await create.click();
  await expect(create).toHaveCount(0);
  expect(sent).toHaveLength(2);
  expect(sent[1]).toEqual(sent[0]);
  const after=await f.read();
  expect(after.revision).toBe(before.revision+1);
  expect(after.document.componentDefinitions.filter(c=>c.name==='Retry component')).toHaveLength(1);
});

test('automatic show pauses, resumes, and keeps header controls fixed as captions change',async({page,request},testInfo)=>{
  const f=await seed(request);
  const long='Длинное описание шага. '.repeat(18).trim();
  const scenario={id:randomUUID(),name:'Проверка паузы',startScreenId:f.form,steps:[
    {...f.scenario.steps[1],text:''},
    {action:'banner',screenId:f.form,text:'Короткая подсказка',durationMs:3000},
    {action:'banner',screenId:f.form,text:long,durationMs:3000},
    {...f.scenario.steps[1],value:'После паузы',text:'Готово'},
  ]};
  await saveFixture(request,f,scenario);
  await editAtOtherScreen(page,f);
  await showSettings(page).getByRole('combobox',{name:'Пауза по умолчанию'}).selectOption('3000');
  await launchGuide(page,scenario.name);
  const guide=page.getByRole('complementary',{name:'Ход сценария'}), input=page.locator('#preview-viewport').getByRole('textbox',{name:'Имя'});
  const pause=guide.getByRole('button',{name:'Пауза',exact:true});
  const resume=guide.getByRole('button',{name:'Продолжить показ',exact:true});
  const next=guide.getByRole('button',{name:'Дальше',exact:true});
  await expect(next).toBeEnabled();
  await pause.click();
  await expect(resume).toHaveAttribute('title','Продолжить показ');
  const bounds=await next.boundingBox(), pauseBounds=await resume.boundingBox();
  await page.waitForTimeout(3300);
  await expect(input).toHaveValue('');
  await expect(guide).toContainText('Шаг 1 из 4');
  await next.click();
  await expect(guide).toContainText('Короткая подсказка');
  await expect(resume).toBeVisible();
  expect(await next.boundingBox()).toEqual(bounds);
  expect(await resume.boundingBox()).toEqual(pauseBounds);
  await next.click();
  await expect(guide).toContainText(long);
  expect(await next.boundingBox()).toEqual(bounds);
  expect(await resume.boundingBox()).toEqual(pauseBounds);
  await page.screenshot({path:testInfo.outputPath('paused-desktop.png')});
  await page.setViewportSize({width:390,height:600});
  await expect(next).toBeInViewport();
  await expect(resume).toBeInViewport();
  const narrowBounds=await next.boundingBox();
  await next.click();
  await expect(guide).toContainText('Шаг 4 из 4');
  expect(await next.boundingBox()).toEqual(narrowBounds);
  await expect(input).toHaveValue('Тестовый заказ');
  await page.screenshot({path:testInfo.outputPath('paused-narrow.png')});
  await resume.click();
  await expect(input).toHaveValue('После паузы');
  await expect(guide).toContainText('Сценарий завершён');
  await expect(next).toBeDisabled();
});

test('pausing a submitted interaction allows confirmation but prevents the next automatic action',async({page,request})=>{
  const f=await seed(request);
  await saveFixture(request,f,f.scenario);
  await editAtOtherScreen(page,f);
  const guide=page.getByRole('complementary',{name:'Ход сценария'}), preview=page.locator('#preview-viewport');
  let release,seen;
  const released=new Promise(resolve=>{release=resolve;});
  const requested=new Promise(resolve=>{seen=resolve;});
  await page.route('**/preview/sessions/*/interact',async route=>{
    if(route.request().postDataJSON()?.interactions?.some(i=>i.event==='Click'&&i.nodeId===f.add)){
      seen();
      await released;
    }
    await route.continue();
  });
  await launchGuide(page,f.scenario.name,{speed:5});
  try{
    await requested;
    await expect(guide.getByRole('button',{name:'Дальше'})).toBeDisabled();
    await guide.getByRole('button',{name:'Пауза',exact:true}).click();
  }finally{release();}
  const input=preview.getByRole('textbox',{name:'Имя'});
  await expect(input).toBeVisible();
  await expect(guide).toContainText('Шаг 2 из 4');
  await page.waitForTimeout(1000);
  await expect(input).toHaveValue('');
  await expect(guide).toContainText('Шаг 2 из 4');
  await guide.getByRole('button',{name:'Продолжить показ'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await expect(preview).toContainText('Заказ оформлен');
});

test('scenario transition graph uses authored events and real previews, and prints',async({page,request},testInfo)=>{
  const f=await seed(request,{withSameScreen:true});
  await saveFixture(request,f,f.scenario);
  const before=await f.read();
  await editAtOtherScreen(page,f);
  await page.getByRole('button',{name:'Граф переходов',exact:true}).click();
  const graph=page.getByRole('region',{name:'Граф переходов',exact:true});
  await expect(graph.locator('.transition-graph-card')).toHaveCount(3);
  await expect(graph.locator('.transition-edge-label')).toHaveCount(2);
  await expect(graph.locator('.transition-thumbnail[data-preview-state=ready]')).toHaveCount(3,{timeout:30000});
  await expect(graph.locator('.transition-thumbnail-host')).toContainText(['Новый заказ','Сохранить заказ','Заказ оформлен']);
  await graph.locator('.transition-card-title').filter({hasText:'Каталог'}).click();
  await expect(graph.locator('.transition-action-details')).toContainText('Город засыпает');
  await graph.locator('.transition-edge-label').filter({hasText:'Сохранить заказ'}).click();
  await expect(graph.locator('.transition-action-details')).toContainText('Если');
  await graph.getByLabel('Баланс').selectOption('transitions');
  await expect(graph.locator('.transition-graph-card')).toHaveCount(3);
  await page.emulateMedia({media:'print'});
  const pdf=await page.pdf({path:testInfo.outputPath('transition-graph.pdf'),printBackground:true,preferCSSPageSize:true});
  expect((pdf.toString('latin1').match(/\/Type\s*\/Page\b/g)??[]).length).toBe(1);
  const pageSize=pdf.toString('latin1').match(/\/MediaBox\s*\[0 0 ([\d.]+) ([\d.]+)\]/);
  expect(pageSize).not.toBeNull();
  expect(Number(pageSize[1])).toBeGreaterThan(Number(pageSize[2]));
  const pageRules=await page.evaluate(()=>[...document.styleSheets].filter(sheet=>sheet.href?.endsWith('/graph-print.css')).flatMap(sheet=>[...sheet.cssRules].map(rule=>({type:rule.constructor.name,selector:rule.selectorText}))));
  expect(pageRules).toEqual([{type:'CSSPageRule',selector:'graphA4'},{type:'CSSPageRule',selector:'graphA3'}]);
  await page.screenshot({path:testInfo.outputPath('transition-graph-print.png'),fullPage:true});
  await page.emulateMedia({media:'screen'});
  await page.screenshot({path:testInfo.outputPath('transition-graph.png'),fullPage:true});
  expect((await f.read()).revision).toBe(before.revision);
});

test('guided component instance fills and clicks its compiled functional occurrences',async({page,request})=>{
  const f=await seed(request);
  const base='/api/v1/documents/'+f.documentId,headers={Authorization:'Bearer '+bearer};
  async function post(url,data){const res=await request.post(url,{headers,data});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  async function cmd(name,data){return post(base+'/commands/'+name,{commandId:randomUUID(),...data});}
  const [root,input,button,componentId,anchor]=Array.from({length:5},()=>randomUUID());
  await cmd('add-node',{nodeId:root,parentId:f.done,kind:'Frame',properties:{width:number(230),height:number(130)}});
  await cmd('add-node',{nodeId:input,parentId:root,kind:'TextInput',name:'Component name',properties:{width:number(200),height:number(36)}});
  await cmd('add-node',{nodeId:button,parentId:root,kind:'Button',name:'Component save',properties:{text:text('Component save'),y:number(60),width:number(200),height:number(36)}});
  await cmd('add-component-definition',{componentId,rootNodeId:root,name:'Form component',description:'Guided test'});
  await cmd('insert-component-instance',{nodeId:anchor,definitionId:componentId,parentId:f.form,position:2,placement:{x:number(290),y:number(30)}});
  const scenarioId=randomUUID(),name='Component demonstration';
  const markup='# '+name+'\n## Name\nEnter the name.\n```figvam\nfill @component "Grace Hopper"\n```\n## Save\nClick save.\n```figvam\nclick @component\n```';
  const compiled=await post(base+'/guides/compile',{scenarioId,startScreenId:f.form,markdown:markup,bindings:{component:{screenId:f.form,nodeId:anchor}},revision:(await f.read()).revision});
  const definition=compiled.definition;
  expect(definition.steps[0].nodeId).toBe(anchor);
  expect(definition.steps[0].actionNodeId).not.toBe(input);
  await saveFixture(request,f,definition);
  await editAtOtherScreen(page,f);await launchGuide(page,name,{manual:true});
  const guide=page.getByRole('complementary',{name:'Ход сценария'}),preview=page.locator('#preview-viewport');
  await expect(guide.getByRole('button',{name:'Дальше'})).toBeEnabled();
  const fillRequest=page.waitForRequest(r=>r.method()==='POST'&&r.url().endsWith('/interact')&&r.postDataJSON().interactions?.some(i=>i.nodeId===definition.steps[0].actionNodeId&&i.event==='Change'));
  await guide.getByRole('button',{name:'Дальше'}).click();await fillRequest;
  await expect(preview.locator('[data-visual-node="'+definition.steps[0].actionNodeId+'"] input')).toHaveValue('Grace Hopper');
  await expect(guide).toContainText('Шаг 2 из 2');
  const clickRequest=page.waitForRequest(r=>r.method()==='POST'&&r.url().endsWith('/interact')&&r.postDataJSON().interactions?.some(i=>i.nodeId===definition.steps[1].actionNodeId&&i.event==='Click'));
  await guide.getByRole('button',{name:'Дальше'}).click();await clickRequest;
  await expect(guide).toContainText('Сценарий завершён');
  await guide.getByRole('button',{name:'Закрыть показ'}).click();
  await launchGuide(page,name,{speed:2.25});
  await expect(guide).toContainText('Сценарий завершён',{timeout:15000});
});

test('ordinary Preview names the current screen during navigation and back',async({page,request})=>{
  const f=await seed(request);
  await page.goto('/documents/'+f.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select').filter({hasText:'Каталог'}).click();
  await page.locator('#open-preview').click();
  await expect(page.locator('#preview-title')).toHaveText('Preview / Каталог');
  await page.locator('#preview-viewport').getByRole('button',{name:'Новый заказ'}).click();
  await expect(page.locator('#preview-title')).toHaveText('Preview / Форма');
  await page.locator('#preview-back').click();
  await expect(page.locator('#preview-title')).toHaveText('Preview / Каталог');
});
