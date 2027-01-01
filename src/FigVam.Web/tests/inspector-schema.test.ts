import {describe,it,expect} from 'vitest';
import {inspectorGroups,inspectorCoverage,instanceInspectorFields} from '../src/ui/inspector-schema';
const fields=new Set(['value','x','width','fontFamily','backgroundColor','borderColor','opacity','enabled','layout','overflow','scrollbarVisibility','gap','paddingTop','stickyVertical','imageClip','cornerRadius','allowIndeterminate','indeterminate']);
const groups=(kind:string,values:Record<string,unknown>,options:{instance?:boolean;hasChildren?:boolean}={})=>
  inspectorGroups({kind,value:n=>values[n],...options},fields).flatMap(s=>s.groups.map(g=>g.id));
describe('explicit inspector presentation',()=>{
  it('only exposes placement from the anchor of a component instance',()=>{
    expect(groups('Frame',{layout:'Horizontal',overflow:'ScrollBoth'},{instance:true})).toEqual(['xy','wh','sticky']);
    expect(instanceInspectorFields.has('backgroundColor')).toBe(false);
  });
  it('does not expose child layout on a text-only Button',()=>{
    expect(groups('Button',{layout:'Horizontal',overflow:'ScrollBoth'})).not.toContain('flow');
    expect(groups('Button',{layout:'Horizontal',overflow:'ScrollBoth'},{hasChildren:true})).toContain('flow');
  });
  it('reveals only applicable scrolling and gap groups',()=>{
    expect(groups('Frame',{layout:'Free',overflow:'Clip'})).not.toContain('gap');
    expect(groups('Frame',{layout:'Free',overflow:'Clip'})).not.toContain('scrollbar');
    expect(groups('Frame',{layout:'Horizontal',overflow:'ScrollVertical'})).toContain('gap');
    expect(groups('Frame',{layout:'Horizontal',overflow:'ScrollVertical'})).toContain('scrollbar');
  });
  it('prioritizes frequently edited properties without hiding any valid fields',()=>{
    const available=new Set(['text','fontFamily','fontSize','textColor','x','width','backgroundColor','borderColor','designState','opacity','layout','paddingTop']);
    const sections=(kind:string)=>inspectorGroups({kind,value:()=>undefined},available).map(s=>s.id);
    expect(sections('Text').slice(0,3)).toEqual(['content','text','geometry']);
    expect(sections('Button').slice(0,5)).toEqual(['content','text','fill','border','states']);
    expect(sections('Frame').slice(0,4)).toEqual(['fill','border','layout','geometry']);
    expect(sections('Line')[0]).toBe('border');
    const inputs=inspectorGroups({kind:'Text',value:()=>undefined},available).flatMap(s=>s.groups.flatMap(g=>g.fields));
    expect(new Set(inputs)).toEqual(new Set(available));
    expect(inputs.length).toBe(available.size);
  });
  it('requires an explicit decision for a newly defined property',()=>{
    expect(inspectorCoverage(['text','newProperty','rotationOrigin'])).toEqual({missing:['newProperty'],duplicate:[]});
  });
});
