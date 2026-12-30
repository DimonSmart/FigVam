import {describe,expect,it} from 'vitest';
import {guidedExpectationError,guidedClickKind,matchesGuidedAction,parseGuidedScenario} from '../src/canvas/guided-preview';
const id='bbaf1920-fc50-4890-9570-9e7a761f7a58', first='87d677b4-7498-45ef-b147-247f3761131b',
  second='90071e9e-4d81-46d4-b44d-81ab969dcadb', nodeId='6467a6ab-18d1-438a-8214-6153b48e951c';
const raw={id,name:'Демо',startScreenId:first,steps:[{text:'Нажмите кнопку',screenId:first,action:'click',nodeId,expect:{screenId:second,variable:{id,value:true}}}]};
describe('guided preview',()=>{
  it('pins steps to stable document IDs and rejects incomplete or incompatible start steps',()=>{
    expect(parseGuidedScenario(JSON.stringify(raw))).toEqual(raw);
    expect(()=>parseGuidedScenario(JSON.stringify({...raw,startScreenId:second}))).toThrow('Первый шаг');
    expect(()=>parseGuidedScenario(JSON.stringify({...raw,steps:[{...raw.steps[0],nodeId:undefined}]}))).toThrow('укажите элемент');
  });
  it('accepts Checkbox as a click target and matches its normal functional click',()=>{
    expect(guidedClickKind('Checkbox')).toBe(true);
    expect(guidedClickKind('Button')).toBe(true);
    expect(guidedClickKind('Switch')).toBe(true);
    expect(guidedClickKind('RadioButton')).toBe(true);
    expect(guidedClickKind('TextInput')).toBe(false);
    const step=parseGuidedScenario(JSON.stringify(raw)).steps[0]!;
    expect(matchesGuidedAction(step,{nodeId,event:'Click',role:'ClickSurface',hasValue:false})).toBe(true);
    expect(matchesGuidedAction(step,{nodeId,event:'Change',hasValue:true,value:'true'})).toBe(false);
  });
  it('distinguishes a matching real interaction from the expected result',()=>{
    const step=parseGuidedScenario(JSON.stringify(raw)).steps[0]!;
    expect(matchesGuidedAction(step,{nodeId,event:'Click',hasValue:false})).toBe(true);
    expect(matchesGuidedAction(step,{nodeId,event:'Focus',hasValue:false})).toBe(false);
    expect(guidedExpectationError(step,first,{[id]:{boolean:true}})).toContain('экран');
    expect(guidedExpectationError(step,second,{[id]:{boolean:false}})).toContain('состояние');
    expect(guidedExpectationError(step,second,{[id]:{boolean:true}})).toBeUndefined();
  });
  it('matches committed text input, but not blank values or a different control',()=>{
    const step=parseGuidedScenario(JSON.stringify({...raw,steps:[{...raw.steps[0],action:'input',value:'Coffee'}]})).steps[0]!;
    expect(matchesGuidedAction(step,{nodeId,event:'Change',hasValue:true,value:'Tea'})).toBe(true);
    expect(matchesGuidedAction(step,{nodeId,event:'Change',hasValue:true,value:'  '})).toBe(false);
    expect(matchesGuidedAction(step,{nodeId:second,event:'Change',hasValue:true,value:'Coffee'})).toBe(false);
  });
  it('matches the compiled functional occurrence, not the authored component anchor',()=>{
    const step=parseGuidedScenario(JSON.stringify({...raw,steps:[{...raw.steps[0],actionNodeId:second}]})).steps[0]!;
    expect(step.nodeId).toBe(nodeId);
    expect(matchesGuidedAction(step,{nodeId,event:'Click',hasValue:false})).toBe(false);
    expect(matchesGuidedAction(step,{nodeId:second,event:'Click',hasValue:false})).toBe(true);
  });
});
