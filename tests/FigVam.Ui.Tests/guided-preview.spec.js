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
async function importScenario(page,scenario){
  await page.getByText('Импорт сценария из JSON',{exact:true}).click();
  await page.getByRole('textbox',{name:'JSON сценария'}).fill(JSON.stringify(scenario));
  await page.getByRole('button',{name:'Импортировать сценарий'}).click();
}
test('guided Preview starts on its own screen and both modes use real Preview actions',async({page,request})=>{
  const f=await seed(request), before=await f.read();
  await editAtOtherScreen(page,f);
  await importScenario(page,f.scenario);
  await page.getByRole('button',{name:'Попробовать',exact:true}).click();
  const preview=page.locator('#preview-viewport'), guide=page.getByRole('complementary',{name:'Ход сценария'}), target=preview.locator('[data-guided-target]');
  await expect(target).toHaveAttribute('data-visual-node',f.add);
  await preview.getByRole('button',{name:'Новый заказ'}).click();
  await expect(target).toHaveAttribute('data-visual-node',f.input);
  await preview.getByRole('textbox',{name:'Имя'}).fill('Мой заказ');
  await preview.getByRole('textbox',{name:'Имя'}).press('Tab');
  await expect(target).toHaveAttribute('data-visual-node',f.save);
  await expect(preview.getByRole('textbox',{name:'Имя'})).toHaveValue('Мой заказ');
  await preview.getByRole('button',{name:'Сохранить заказ'}).click();
  await expect(preview).toContainText('Заказ оформлен');
  await guide.getByRole('button',{name:'Дальше'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await guide.getByRole('button',{name:'Продолжить без подсказок'}).click();
  await expect(guide).toHaveCount(0);
  await expect(preview).toContainText('Заказ оформлен');
  await page.getByRole('button',{name:'Вернуться в Design'}).click();
  await page.getByRole('button',{name:'Смотреть',exact:true}).click();
  await expect(guide).toContainText('Сценарий завершён',{timeout:15000});
  await expect(preview).toContainText('Заказ оформлен');
  await page.getByRole('button',{name:'Начать заново'}).click();
  await expect(target).toHaveAttribute('data-visual-node',f.add);
  expect(await f.read()).toEqual(before);
});
test('guided Preview reports a mismatch instead of declaring success',async({page,request})=>{
  const f=await seed(request);
  await editAtOtherScreen(page,f);
  const step={...f.scenario.steps[0],expect:{screenId:f.done}};
  await importScenario(page,{...f.scenario,steps:[step]});
  await page.getByRole('button',{name:'Смотреть',exact:true}).click();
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
  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.getByRole('button',{name:'Сценарии',exact:true}).click();
  await expect(page.getByText('Переход к форме',{exact:true})).toBeVisible();
  await page.getByRole('button',{name:'Попробовать',exact:true}).click();
  await page.getByRole('complementary',{name:'Ход сценария'}).getByRole('button',{name:'Дальше'}).click();
  await page.locator('#preview-viewport').getByRole('button',{name:'Новый заказ'}).click();
  await expect(page.getByRole('complementary',{name:'Ход сценария'})).toContainText('Сценарий завершён');
  expect(await f.read()).toEqual(before);
});

test('Markdown picker binds a readable reference and manual playback waits before acting',async({page,request})=>{
  const f=await seed(request), before=await f.read();
  await editAtOtherScreen(page,f);
  await page.getByRole('button',{name:'Новый Markdown-сценарий'}).click();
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
  await expect(page.getByText('Клиент',{exact:true})).toBeVisible();

  await page.reload();
  await page.getByLabel('Bearer-токен',{exact:true}).fill(bearer);
  await page.getByRole('button',{name:'Продолжить',exact:true}).click();
  await page.getByRole('button',{name:'Сценарии',exact:true}).click();
  await page.getByRole('button',{name:'По щелчку'}).click();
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
  await page.getByRole('button',{name:'Смотреть',exact:true}).click();
  await expect(mark).toHaveAttribute('data-visual-node',f.input);
  await expect(field).toHaveValue('');
  await guide.getByRole('button',{name:'Пауза',exact:true}).click();
  await guide.getByRole('combobox',{name:'Скорость показа'}).selectOption('2');
  await guide.getByRole('checkbox',{name:'Подсветка'}).uncheck();
  await expect(field).toHaveValue('');
  await guide.getByRole('button',{name:'Продолжить показ'}).click();
  await expect(guide).toContainText('Сценарий завершён');
  await expect(field).toHaveValue('Анна');
  expect(await f.read()).toEqual(before);
});


test('an explicit screen precondition stops a guide instead of secretly navigating', async({page,request})=>{
  const f=await seed(request);
  await editAtOtherScreen(page,f);
  const {expect:_,...click}=f.scenario.steps[0];
  await importScenario(page,{...f.scenario,steps:[click,{action:'require',text:'',screenId:f.done}]});
  await page.getByRole('button',{name:'По щелчку'}).click();
  const banner=page.getByRole('complementary',{name:'Ход сценария'});
  await banner.getByRole('button',{name:'Дальше'}).click();
  await expect(banner.getByRole('alert')).toHaveText('Для этого шага нужен другой экран. Проверьте переход в прототипе.');
  await expect(page.locator('#preview-viewport').getByRole('textbox',{name:'Имя'})).toBeVisible();
  await expect(banner).not.toContainText('Сценарий завершён');
});
