import { describe, expect, it } from 'vitest';
import { suggestedGuidedAlias, writeGuidedMarkdown } from '../src/canvas/guided-markdown';
import { defaultGuidedPauseMs, readGuidedPause, type GuidedStep, guidedSpeeds, guidedStepDelay, parseGuidedScenario, validGuidedSpeed } from '../src/canvas/guided-preview';

const id=(n:number)=>'00000000-0000-0000-0000-'+String(n).padStart(12,'0');
const first=id(1), done=id(2), input=id(3), button=id(4), other=id(5);
const compiledSteps:GuidedStep[]=[
  {heading:'Имя',text:'Введите имя.\n\nМожно использовать пример.',screenId:first,highlight:{nodeId:input,ms:1000},action:'input',nodeId:input,value:' Анна '},
  {heading:'Сохранение',text:'Сохранение',screenId:first,action:'click',nodeId:button,expect:{screenId:done}},
  {heading:'Результат',text:'Готовая карточка.',screenId:done,action:'note'},
];
describe('guided Markdown presentation',()=>{
  it('shortens only a highlight pause when highlights are off, then applies speed',()=>{
    const [step,,note]=compiledSteps;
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

it('writes the visual table, screen guard, aliases and old variable expectations',()=>{
  const scenario={id:id(6),name:'Клиент',startScreenId:first,steps:[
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
  expect(source.text).toContain('expect variable '+id(8)+' true');
  expect(source.bindings['client-name']).toEqual({screenId:first,nodeId:input});
  expect(source.bindings.details).toEqual({screenId:done});
  expect(parseGuidedScenario(JSON.stringify({...scenario,markdown:source})).steps).toEqual(scenario.steps);
});

it('scales automatic playback at quarter-step speeds through 5×',()=>{
  const step=compiledSteps[0]!;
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
