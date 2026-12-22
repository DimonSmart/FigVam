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
  it('requires an explicit decision for a newly defined property',()=>{
    expect(inspectorCoverage(['text','newProperty','rotationOrigin'])).toEqual({missing:['newProperty'],duplicate:[]});
  });
});
