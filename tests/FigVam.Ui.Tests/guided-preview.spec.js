const {test, expect, bearer}=require('./fixtures');
const {randomUUID}=require('node:crypto');

const text=value=>({type:'string',value});
const number=value=>({type:'number',value});
async function seed(request){
  const documentId=randomUUID(), pageId=randomUUID(), screens=[randomUUID(),randomUUID(),randomUUID()];
  const [catalog,form,done]=screens;
  const [add, input, save, result, placed]=Array.from({length:5},()=>randomUUID());
  const headers={Authorization:'Bearer '+bearer};
  const base='/api/v1/documents/'+documentId;
  async function post(url,data){const res=await request.post(url,{headers,data});expect(res.ok(),await res.text()).toBeTruthy();return res.json();}
  let revision=0;
  async function command(name,data){
    const res=await post(base+'/commands/'+name,{commandId:randomUUID(),...(name==='create-variable'||name==='create-scenario'?{expectedRevision:revision}:{}),...data});
    revision=res.revision;return res;
  }
  await post('/api/v1/documents',{documentId,name:'Сценарий заказа'});
  await command('add-page',{pageId,name:'Заказы'});
  for(const [screenId,name] of [[catalog,'Каталог'],[form,'Форма'],[done,'Готово']])await command('add-screen',{pageId,screenId,name,dimensions:{width:540,height:380}});
  for(const [nodeId,parentId,kind,name,y] of [[add,catalog,'Button','Новый заказ',28],[input,form,'TextInput','Имя',28],[save,form,'Button','Сохранить заказ',105],[result,done,'Text','Заказ оформлен',28]]){
    await command('add-node',{nodeId,parentId,kind,name,properties:{x:number(30),y:number(y),width:number(230),height:number(42),
      ...(kind==='TextInput'?{}:{text:text(name)})}});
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
  const read=async()=>await (await request.get(base+'/document.json',{headers})).json();
  return {documentId,scenario,catalog,form,done,add,input,save,read};
}

async function editAtOtherScreen(page,f){
  await page.goto('/documents/'+f.documentId);
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.locator('#screens .screen-select').filter({hasText:'Готово'}).click();
  await expect(page.locator('#open-preview')).toBeEnabled();
  await page.locator('#open-preview').click();
  await expect(page.locator('#preview-viewport')).toContainText('Заказ оформлен');
  await page.getByRole('button',{name:'Вернуться в Design'}).click();
  await page.getByRole('button',{name:'Сценарии',exact:true}).click();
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
async function launchGuide(page,name,{manual=false,speed=1}={}){
  const row=guideRow(page,name);
  await row.getByRole('checkbox',{name:'По щелчку'}).setChecked(manual);
  const selector=row.getByRole('combobox',{name:'Скорость показа'});
  if(manual)await expect(selector).toBeDisabled();
  else await selector.selectOption(String(speed));
  await row.getByRole('button',{name:'Пуск',exact:true}).click();
}
test('guided Preview starts on its own screen and both modes use real Preview actions',async({page,request})=>{
  const f=await seed(request);
  await saveFixture(request,f,f.scenario);
  const before=await f.read();
  await editAtOtherScreen(page,f);
  await launchGuide(page,f.scenario.name,{manual:true});
  const preview=page.locator('#preview-viewport'), guide=page.getByRole('complementary',{name:'Ход сценария'}), target=preview.locator('[data-guided-target]');
  const previewHeader=page.locator('header').filter({has:page.locator('#preview-title')});
  await expect(previewHeader.getByRole('group',{name:'Тема документа',exact:true})).toBeVisible();
  await expect(previewHeader.getByRole('group',{name:'Тема приложения',exact:true})).toHaveCount(0);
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
  await guide.getByRole('button',{name:'Продолжить без подсказок'}).click();
  await expect(guide).toHaveCount(0);
  await expect(previewHeader.getByRole('group',{name:'Тема приложения',exact:true})).toBeVisible();
  await expect(previewHeader.getByRole('group',{name:'Тема документа',exact:true})).toBeVisible();
  await expect(preview).toContainText('Заказ оформлен');
  await page.getByRole('button',{name:'Вернуться в Design'}).click();
  await launchGuide(page,f.scenario.name,{speed:2.25});
  await expect(guide).toContainText('Сценарий завершён',{timeout:15000});
  await expect(preview).toContainText('Заказ оформлен');
  await page.getByRole('button',{name:'Начать заново'}).click();
  await expect(target).toHaveAttribute('data-visual-node',f.add);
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
  await page.getByRole('button',{name:'Нажать кнопку',exact:true}).click();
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
  await page.getByRole('button',{name:'Сценарии',exact:true}).click();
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
  await page.getByRole('button',{name:'Сценарии',exact:true}).click();
  await launchGuide(page,'Клиент',{manual:true});
  const guide=page.getByRole('complementary',{name:'Ход сценария'}), preview=page.locator('#preview-viewport');
  await expect(guide).toContainText('Указать имя');
  await expect(guide).toContainText('Введите имя клиента.');
  const field=preview.getByRole('textbox',{name:'Имя'});
  const mark=preview.locator('[data-guided-target]');
  await expect(mark).toHaveAttribute('data-visual-node',f.input);
  await expect(field).toHaveValue('');
  await guide.getByRole('checkbox',{name:'Подсветка'}).uncheck();
  await expect(mark).toHaveCount(0);
  await expect(field).toHaveValue('');
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await expect(field).toHaveValue('Анна');
  await page.getByRole('button',{name:'Вернуться в Design'}).click();
  await launchGuide(page,'Клиент',{speed:0.25});
  await expect(guide.getByRole('combobox',{name:'Скорость показа'})).toHaveValue('0.25');
  await expect(mark).toHaveAttribute('data-visual-node',f.input);
  await expect(field).toHaveValue('');
  await guide.getByRole('button',{name:'Пауза',exact:true}).click();
  await guide.getByRole('combobox',{name:'Скорость показа'}).selectOption('2');
  await guide.getByRole('checkbox',{name:'Подсветка'}).uncheck();
  await expect(field).toHaveValue('');
  await guide.getByRole('button',{name:'Продолжить показ'}).click();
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


test('the list exposes both timing modes, all speed increments and independent saved settings', async({page,request})=>{
  const f=await seed(request);
  await saveFixture(request,f,f.scenario);
  const another={...f.scenario,id:randomUUID(),name:'Другая демонстрация'};
  await saveFixture(request,f,another);
  await editAtOtherScreen(page,f);
  const table=page.getByRole('table',{name:'Список сценариев'});
  await expect(table.getByRole('columnheader',{name:'Шагов'})).toHaveCount(0);
  const row=guideRow(page,f.scenario.name);
  const speed=row.getByRole('combobox',{name:'Скорость показа'});
  await expect(speed).toHaveValue('1');
  await expect(speed.locator('option')).toHaveCount(20);
  await speed.selectOption('4.75');
  const manual=row.getByRole('checkbox',{name:'По щелчку'});
  await manual.check();
  await expect(speed).toBeDisabled();
  await expect(guideRow(page,another.name).getByRole('combobox')).toHaveValue('1');
  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.getByRole('button',{name:'Сценарии',exact:true}).click();
  await expect(manual).toBeChecked();
  await manual.uncheck();
  await expect(speed).toBeEnabled();
  await expect(speed).toHaveValue('4.75');
  await row.getByRole('button',{name:'Пуск',exact:true}).click();
  const player=page.getByRole('complementary',{name:'Ход сценария'});
  await expect(player.getByRole('combobox',{name:'Скорость показа'})).toHaveValue('4.75');
  await expect(player).toContainText('Сценарий завершён');
  await page.getByRole('button',{name:'Вернуться в Design'}).click();
  await expect(table).toBeVisible();
  await expect(page.getByRole('region',{name:'Редактор сценария'})).toHaveCount(0);
});
