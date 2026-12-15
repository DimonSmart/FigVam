import { describe, expect, it } from 'vitest';
import type { DatasetUsage } from '../src/features/datasets/datasets';
import { parseFixture } from '../src/features/datasets/dataset-values';
import { bindingPath, usageEntries, groupUsages, filterUsageGroups } from '../src/features/datasets/dataset-usage-values';

const usage=(nodeId:string,overrides:Partial<DatasetUsage>={}):DatasetUsage=>({
  nodeId,nodeName:'Same name',kind:'DataBinding',pageId:'page',pageName:'Page',screenId:'screen',screenName:'Screen',ownerComponentId:null,ownerComponentName:null,
  binding:{path:[{type:'property',name:'title'}],expectedType:1},...overrides
});
describe('dataset usage inspector',()=>{
  it('groups by identity, not display name, and preserves every reference',()=>{
    const entries=usageEntries([usage('a'),usage('a'),usage('b'),usage('a',{screenId:'other'})],parseFixture('{"title":"AI"}'),true);
    const groups=groupUsages(entries);
    expect(groups).toHaveLength(3);
    expect(groups.map(g=>g.entries.length).sort()).toEqual([1,1,2]);
  });
  it('distinguishes draft diagnostics, saved diagnostics and unchecked references',()=>{
    const items=[usage('a'),usage('a',{binding:{path:[{type:'property',name:'missing'}]}}),usage('a',{binding:null}),usage('b',{diagnostic:{code:'missing',message:'Saved error'}})];
    const parsed=parseFixture('{"title":"AI"}');
    expect(usageEntries(items,parsed,true).map(e=>e.status)).toEqual(['ok','issue','unchecked','ok']);
    expect(usageEntries(items,parsed,false).map(e=>e.status)).toEqual(['ok','ok','unchecked','issue']);
    expect(usageEntries(items,parseFixture('{'),true).map(e=>e.status)).toEqual(['unchecked','unchecked','unchecked','unchecked']);
    expect(filterUsageGroups(groupUsages(usageEntries(items,parsed,true)),'missing','issue').flatMap(g=>g.entries)).toHaveLength(1);
  });
  it('shows item-relative paths and escapes unusual property names',()=>{
    const row=usage('a',{itemSource:{path:[{type:'property',name:'topics'}]},binding:{path:[{type:'property',name:'a.b'},{type:'index',index:'2'}]}});
    expect(bindingPath(row.binding!)).toBe('$["a.b"][2]');
    expect(usageEntries([row],parseFixture('{}'),false)[0]?.source).toBe('$.topics[*]["a.b"][2]');
  });
});
