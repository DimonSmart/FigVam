import { describe,it,expect } from 'vitest';
import { visibleAssets,selectAsset,imageAssets,suggestedImageName,type Asset } from '../src/features/assets/catalog';
const asset=(id:string,contentType='image/png',size=10):Asset=>({id,contentType,byteLength:size,sha256:id,width:10,height:20});
describe('image asset catalog',()=>{
  const items=[asset('bbbbbbbb'),asset('aaaaaaaa','image/jpeg',30),asset('font','font/woff2',100)];
  it('excludes fonts, searches and sorts without changing source order',()=>{
    expect(imageAssets(items).length).toBe(2);
    expect(visibleAssets(items,'aaaa','','added',false).map(a=>a.id)).toEqual(['aaaaaaaa']);
    expect(visibleAssets(items,'','','size',true).map(a=>a.id)).toEqual(['aaaaaaaa','bbbbbbbb']);
    expect(items[0]?.id).toBe('bbbbbbbb');
  });
  it('keeps the selected folder when external names are malformed',()=>{
    expect(suggestedImageName('Illustration',' Coast house .svg')).toBe('Illustration/Coast house');
    expect(suggestedImageName('Illustration','  .svg')).toBe('Illustration/Image');
    expect(suggestedImageName('Illustration','bad/name.png')).toBe('Illustration/bad_name');
    expect(suggestedImageName('Illustration','x'.repeat(256)+'.png')).toBe('Illustration/Image');
  });
  it('selects ranges and toggles individual items',()=>{
    expect([...selectAsset(new Set(),['a','b','c'],'c','a',true,false)]).toEqual(['a','b','c']);
    expect([...selectAsset(new Set(['a','b']),['a','b','c'],'a',null,false,true)]).toEqual(['b']);
  });
});
