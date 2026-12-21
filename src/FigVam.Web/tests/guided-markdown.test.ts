import { describe, expect, it } from 'vitest';
import { compileGuidedMarkdown, suggestedGuidedAlias, writeGuidedMarkdown } from '../src/canvas/guided-markdown';
import { defaultGuidedPauseMs, readGuidedPause, type GuidedStep, guidedSpeeds, guidedStepDelay, parseGuidedScenario, validGuidedSpeed } from '../src/canvas/guided-preview';

const id=(n:number)=>'00000000-0000-0000-0000-'+String(n).padStart(12,'0');
const first=id(1), done=id(2), input=id(3), button=id(4), other=id(5);
const screens=new Set([first,done]);
const nodes=new Map([[first,[{id:input,tag:'client-name',kind:'TextInput'},{id:button,tag:'save',kind:'Button'}]]]);
const source=['# Клиент','## Имя','Введите имя.','','Можно использовать пример.','\x60\x60\x60figvam',
  'highlight @client-name 1s','fill @client-name " Анна "','\x60\x60\x60','## Сохранение','\x60\x60\x60figvam',
  'click @save','expect screen @done','\x60\x60\x60','## Результат','Готовая карточка.'].join('\n');
const compile=(text=source)=>compileGuidedMarkdown(id(6),first,{text,bindings:{done:{screenId:done}}},{screens,nodes});

describe('guided Markdown',()=>{
  it('compiles titles, prose, presentation and real actions, carrying confirmed destination to the next step',()=>{
    const scenario=compile();
    expect(scenario.name).toBe('Клиент');
    expect(scenario.steps).toEqual([
      {heading:'Имя',text:'Введите имя.\n\nМожно использовать пример.',screenId:first,highlight:{nodeId:input,ms:1000},action:'input',nodeId:input,value:' Анна '},
      {heading:'Сохранение',text:'Сохранение',screenId:first,action:'click',nodeId:button,expect:{screenId:done}},
      {heading:'Результат',text:'Готовая карточка.',screenId:done,action:'note'},
    ]);
    expect(scenario.markdown?.bindings['client-name']).toEqual({screenId:first,nodeId:input});
    expect(parseGuidedScenario(JSON.stringify(scenario))).toEqual(scenario);
  });
  it('keeps stable identity across tag changes and never silently rebinds a deleted element',()=>{
    const saved=compile().markdown!;
    const changed=new Map([[first,[{id:input,tag:'name-renamed',kind:'TextInput'},{id:other,tag:'client-name',kind:'TextInput'},{id:button,kind:'Button'}]]]);
    expect(compileGuidedMarkdown(id(6),first,saved,{screens,nodes:changed}).steps[0]?.nodeId).toBe(input);
    changed.set(first,changed.get(first)!.filter(n=>n.id!==input));
    expect(()=>compileGuidedMarkdown(id(6),first,saved,{screens,nodes:changed})).toThrow('Строка 7: Элемент @client-name удалён');
  });
  it('reports ambiguous tags and unsupported collection paths rather than targeting the first match',()=>{
    const duplicate=new Map([[first,[{id:input,tag:'client-name',kind:'TextInput'},{id:other,tag:'client-name',kind:'TextInput'}]]]);
    expect(()=>compileGuidedMarkdown(id(6),first,{text:source,bindings:{}},{screens,nodes:duplicate})).toThrow('Строка 7: Тег @client-name неоднозначен');
    expect(()=>compile(source.replace('click @save','click @orders[3].edit'))).toThrow('Строка 12:');
  });
  it('validates duration, command ordering and target kind with source line numbers',()=>{
    expect(()=>compile(source.replace('1s','0s'))).toThrow('Строка 7: Длительность');
    expect(()=>compile(source.replace('click @save','click @client-name'))).toThrow('Строка 12: Тип');
    expect(()=>compile(source.replace('expect screen @done','expect screen @done\nclick @save'))).toThrow('Строка 14: expect screen');
  });
  it('shortens only a highlight pause when highlights are off, then applies speed',()=>{
    const [step,,note]=compile().steps;
    expect(guidedStepDelay([step!],0,{speed:1,highlights:true,pauseMs:2000})).toBe(1000);
    expect(guidedStepDelay([step!],0,{speed:2,highlights:false,pauseMs:2000})).toBe(250);
    expect(guidedStepDelay([note!],0,{speed:0.5,highlights:false,pauseMs:2000})).toBe(4000);
  });
  it('reuses a saved alias and avoids collisions for unrelated elements',()=>{
    const bindings={'client-name':{screenId:first,nodeId:input}};
    expect(suggestedGuidedAlias('New tag',bindings,{screenId:first,nodeId:input})).toBe('client-name');
    expect(suggestedGuidedAlias('Client name',bindings,{screenId:first,nodeId:other})).toBe('client-name-2');
  });
});

it('compiles a screen precondition and timed banner as independent rows',()=>{
  const text=['# Заказ','## Открыть форму','\x60\x60\x60figvam','click @save','\x60\x60\x60','## Подтверждение',
    'Заказ оформлен.','\x60\x60\x60figvam','require screen @done','banner 2s','\x60\x60\x60'].join('\n');
  const scenario=compile(text);
  expect(scenario.steps.map(s=>s.action)).toEqual(['click','require','banner']);
  expect(scenario.steps[0]?.expect).toBeUndefined();
  expect(scenario.steps[1]?.screenId).toBe(done);
  expect(scenario.steps[2]).toMatchObject({text:'Заказ оформлен.',durationMs:2000});
});

it('uses a pinned next target as a precondition without expecting a result from the previous action',()=>{
  const text=['# Заказ','## Открыть','\x60\x60\x60figvam','click @save','\x60\x60\x60','## Далее',
    '\x60\x60\x60figvam','banner 1s','fill @buyer "Анна"','\x60\x60\x60'].join('\n');
  const catalog={screens,nodes:new Map([...nodes,[done,[{id:other,tag:'buyer',kind:'TextInput'}]]])};
  const scenario=compileGuidedMarkdown(id(6),first,{text,bindings:{buyer:{screenId:done,nodeId:other}}},catalog);
  expect(scenario.steps[0]?.expect).toBeUndefined();
  expect(scenario.steps[1]?.action).toBe('banner');
  expect(scenario.steps[2]).toMatchObject({screenId:done,nodeId:other});
});

it('round trips the visual table, screen guard, aliases and old variable expectations',()=>{
  const base=compile();
  const scenario={...base,markdown:undefined,steps:[
    {screenId:first,action:'banner' as const,text:'Короткая подсказка',durationMs:1700},
    {screenId:first,action:'highlight' as const,text:'',highlight:{nodeId:input,ms:1000}},
    {screenId:first,action:'input' as const,text:'',nodeId:input,value:'Анна'},
    {screenId:first,action:'click' as const,text:'',nodeId:button,expect:{variable:{id:id(8),value:true}}},
    {screenId:done,action:'require' as const,text:''},
    {screenId:done,action:'note' as const,text:'Готово'},
  ]};
  const source=writeGuidedMarkdown(scenario,new Map([[input,'client-name'],[button,'save'],[done,'details']]));
  expect(source.text).toContain('fill @client-name "Анна"');
  expect(source.text).toContain('require screen @details');
  const rebuilt=compileGuidedMarkdown(scenario.id,first,source,{screens,nodes});
  expect(rebuilt.steps).toEqual(scenario.steps);
});

it('scales automatic playback at quarter-step speeds through 5×',()=>{
  const step=compile().steps[0]!;
  expect(guidedSpeeds).toHaveLength(20);
  expect(guidedSpeeds[0]).toBe(0.25);
  expect(guidedSpeeds.at(-1)).toBe(5);
  for(const speed of [0,0.1,1.1,5.25,NaN,'2'])expect(validGuidedSpeed(speed)).toBe(false);
  expect(guidedStepDelay([step],0,{speed:0.25,highlights:true,pauseMs:2000})).toBe(4000);
  expect(guidedStepDelay([step],0,{speed:5,highlights:true,pauseMs:2000})).toBe(200);
});

it('automatic pacing applies only when authored timing is absent',()=>{
  const base={screenId:'form',text:''};
  const click:GuidedStep={...base,action:'click',nodeId:'save'};
  const input:GuidedStep={...base,action:'input',nodeId:'name',value:'Анна'};
  const requireScreen:GuidedStep={...base,action:'require'};
  const highlight:GuidedStep={...base,action:'highlight',highlight:{nodeId:'name',ms:1800}};
  const banner:GuidedStep={...base,action:'banner',durationMs:6000};
  const settings={speed:2,highlights:true,pauseMs:4000};
  expect(guidedStepDelay([click,input],0,settings)).toBe(2000);
  expect(guidedStepDelay([click,input],1,settings)).toBe(2000);
  expect(guidedStepDelay([banner,input],0,settings)).toBe(3000);
  expect(guidedStepDelay([banner,input],1,settings)).toBe(0);
  expect(guidedStepDelay([highlight,requireScreen,input],0,{...settings,highlights:false})).toBe(450);
  expect(guidedStepDelay([highlight,requireScreen,input],1,settings)).toBe(0);
  expect(guidedStepDelay([highlight,requireScreen,input],2,settings)).toBe(0);
  expect(guidedStepDelay([banner,{...input,highlight:highlight.highlight}],1,settings)).toBe(900);
  expect(guidedStepDelay([input],0,{...settings,pauseMs:0})).toBe(0);
  expect(readGuidedPause(0)).toBe(0);
  expect(readGuidedPause(undefined)).toBe(defaultGuidedPauseMs);
  expect(readGuidedPause(-1)).toBe(defaultGuidedPauseMs);
});
