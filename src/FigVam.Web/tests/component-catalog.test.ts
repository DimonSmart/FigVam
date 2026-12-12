import { describe, expect, it } from 'vitest';
import { displayValue, groupCatalog, leafName, mergeCatalog, parameterTypes, summary } from '../src/features/components/catalog';

describe('component library catalog',()=>{
  const item=(id:string,name:string,templateKind:string|null=null)=>({id,name,templateKind,visualKey:'v1'});
  it('creates nested sorted groups without changing names, and filters by contract rather than naming',()=>{
    const items=[item('1','Buttons / Secondary'),item('2','Buttons / Nested / Icon'),item('3','Buttons / Primary'),item('4','Templates / Button'),item('5','Controls / Slider','Slider')];
    const root=groupCatalog(items,'all');
    expect(root.groups.map(g=>g.name)).toEqual(['Buttons','Controls','Templates']);
    expect(root.groups[0]?.items.map(i=>leafName(i.name))).toEqual(['Primary','Secondary']);
    expect(root.groups[0]?.groups[0]?.items[0]?.name).toBe('Buttons / Nested / Icon');
    expect(groupCatalog(items,'template').groups.map(g=>g.name)).toEqual(['Controls']);
    expect(groupCatalog(items,'ordinary').groups.map(g=>g.name)).toEqual(['Buttons','Templates']);
  });
  it('merges paginated entries and replaces a changed entry by stable ID',()=>{
    expect(mergeCatalog([item('1','One'),item('2','Two')],[{...item('2','Changed'),visualKey:'v2'},item('3','Three')])).toEqual([item('1','One'),{...item('2','Changed'),visualKey:'v2'},item('3','Three')]);
    expect(summary(item('1','One','Button'))).toEqual(item('1','One','Button'));
  });
  it('displays every supported parameter kind without exposing reference IDs',()=>{
    const names=(_kind:string,id:string)=>id==='available'?'Resource name':undefined;
    expect(parameterTypes).toEqual(['Text','Asset','Bool','Number','TokenReference','Enum','StyleReference']);
    expect(displayValue({valueType:'text',value:'Title'},names)).toBe('Title');
    expect(displayValue({valueType:'number',value:42},names)).toBe('42');
    expect(displayValue({valueType:'bool',value:true},names)).toBe('Да');
    expect(displayValue({valueType:'enum',value:'Large'},names)).toBe('Large');
    expect(displayValue({valueType:'asset',assetId:'available'},names)).toBe('Resource name');
    expect(displayValue({valueType:'token',tokenId:'missing-id'},names)).toBe('Токен недоступен');
    expect(displayValue({valueType:'style',styleId:'missing-id'},names)).toBe('Стиль недоступен');
  });
});
