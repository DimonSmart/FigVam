import {describe,expect,it} from 'vitest';
import {buildResourceFolders,findResourceFolder,movedResourceName,relativeResourceName,resourceNameError,resourceNameDiagnostics,resourceInFolder,selectResource,folderKey} from '../src/core/resource-folders';

describe.each(['tokens','images'] as const)('shared %s folder semantics',kind=>{
  const sep=kind==='tokens'?'.':'/';
  const name=(...parts:string[])=>parts.join(sep);
  const items=[{id:'one',name:name('Products','Equipment','Kettle')},{id:'two',name:name('products','Accessories','Mug')},{id:'three',name:'Root'}];
  it('merges case-insensitive implicit and explicit folders with recursive counts',()=>{
    const tree=buildResourceFolders(items,kind,['Products/Empty','Banners']);
    expect(tree.count).toBe(3);
    expect(findResourceFolder(tree,['PRODUCTS'])?.count).toBe(2);
    expect(findResourceFolder(tree,['Products','Equipment'])?.count).toBe(1);
    expect(findResourceFolder(tree,['products','empty'])?.count).toBe(0);
    expect(findResourceFolder(tree,['Banners'])?.count).toBe(0);
    expect(tree.children.size).toBe(2);
    expect(folderKey(['Products'])).toBe(folderKey(['products']));
  });
  it('supports relative names, moving to a parent and moving to root',()=>{
    expect(relativeResourceName(items[0]!.name,kind,['products'])).toBe(name('Equipment','Kettle'));
    expect(relativeResourceName(items[0]!.name,kind,['Products','Equipment'])).toBe('Kettle');
    expect(movedResourceName(items[0]!.name,kind,['Banners'])).toBe(name('Banners','Kettle'));
    expect(movedResourceName(items[0]!.name,kind,[])).toBe('Kettle');
    expect(resourceInFolder(items[1]!.name,kind,['PRODUCTS'])).toBe(true);
    expect(resourceInFolder(items[2]!.name,kind,['Products'])).toBe(false);
  });
  it('rejects duplicate names, folder/resource collisions and invalid paths',()=>{
    expect(resourceNameError(name('PRODUCTS','equipment','kettle'),items,kind)).not.toBe('');
    expect(resourceNameError('Products',items,kind)).not.toBe('');
    expect(resourceNameError('Banners',items,kind,null,['Banners/Empty'])).not.toBe('');
    expect(resourceNameError(name('a','','b'),items,kind)).not.toBe('');
    expect(resourceNameError('a'.repeat(257),items,kind)).not.toBe('');
    expect(resourceNameError(name('a',' b'),items,kind)).not.toBe('');
    expect(resourceNameError(items[0]!.name,items,kind,'one')).toBe('');
    expect(resourceNameDiagnostics([...items,{id:'old',name:'Products'}],kind).size).toBe(3);
  });
});
it('preserves both existing token name conventions',()=>{
  expect(relativeResourceName('Colors.Brand/Primary','tokens',['Colors'])).toBe('Brand/Primary');
  expect(movedResourceName('Brand.Primary','tokens',['Colors'])).toBe('Colors.Primary');
  expect(movedResourceName('Brand/Primary','tokens',['Colors'])).toBe('Colors/Primary');
  expect(findResourceFolder(buildResourceFolders([{id:'1',name:'Brand.Primary'},{id:'2',name:'Brand/Secondary'}],'tokens'),['Brand'])?.count).toBe(2);
});
it('selects a range, toggles, and preserves multi-selection when extending',()=>{
  expect([...selectResource(new Set(),['a','b','c'],'c','a',true,false)]).toEqual(['a','b','c']);
  expect([...selectResource(new Set(['a','b']),['a','b','c'],'a',null,false,true)]).toEqual(['b']);
  expect([...selectResource(new Set(['a']),['a','b','c'],'c','b',true,true)]).toEqual(['a','b','c']);
});
