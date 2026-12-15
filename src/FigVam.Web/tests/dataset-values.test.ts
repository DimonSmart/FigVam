import { describe, expect, it } from 'vitest';
import { columns, csvExport, describeSchema, parseFixture, renameColumn, setCell, usageIssue, previewCsv } from '../src/features/datasets/dataset-values';
describe('dataset values',()=>{
  it('distinguishes missing, null, false, zero and empty strings',()=>{
    const parsed=parseFixture('[{"a":null,"b":false,"c":0,"d":""},{}]');
    if(!parsed.valid||!parsed.rows)throw Error('expected table');
    expect(columns(parsed.rows)).toEqual(['a','b','c','d']);
    expect(setCell(parsed.rows,0,'a',undefined)).toEqual([{b:false,c:0,d:''},{}]);
    expect(setCell(parsed.rows,1,'a',null)).toEqual([{a:null,b:false,c:0,d:''},{a:null}]);
    expect(renameColumn(parsed.rows,'a','x')).toEqual([{x:null,b:false,c:0,d:''},{}]);
    expect(csvExport(parsed.rows)?.lossy).toBe(true);
    expect(describeSchema(parsed.rows,'items').children.find(x=>x.label==='a')?.optional).toBe(true);
  });
  it('does not silently round numbers or discard duplicate keys',()=>{
    expect(parseFixture('[{"n":9007199254740993}]')).toMatchObject({valid:true,rows:null,lossless:false});
    expect(parseFixture('[{"n":1.00}]')).toMatchObject({valid:true,lossless:true});
    expect(parseFixture('{"x":1,"x":2}')).toMatchObject({valid:false});
    expect(parseFixture('[1,{}]')).toMatchObject({valid:true,rows:null});
    expect(parseFixture('[]')).toMatchObject({valid:true,rows:[]});
  });
  it('treats special property names as ordinary data',()=>{
    const rows=setCell([{}],0,'__proto__',null);
    expect(JSON.stringify(rows)).toBe('[{"__proto__":null}]');
    expect(Object.getPrototypeOf(rows[0])).toBe(Object.prototype);
  });
  it('does not advertise aggregate array paths as binding expressions',()=>{
    const schema=describeSchema([[{name:'a'},{other:true}]]);
    expect(schema.children[0]?.children[0]?.path).toBeNull();
    expect(schema.children[0]?.children[0]?.itemPath).toEqual([{type:'property',name:'name'}]);
    expect(schema.children[0]?.children[0]?.optional).toBe(true);
  });
  it('reports the first affected collection row when a draft changes the schema',()=>{
    const source={path:[],operation:0,expectedType:5};
    const binding={path:[{type:'property',name:'title'}],operation:0,expectedType:1};
    expect(usageIssue([{title:'ok'},{title:'also ok'}],binding,source)).toBeNull();
    expect(usageIssue([{title:'ok'},{}],binding,source)).toContain('Запись 2');
    expect(usageIssue([{title:false}],binding,source)).toContain('Несовместимый тип');
    expect(parseFixture('[{"n":-0}]')).toMatchObject({valid:true,lossless:false});
  });
  it('previews CSV syntax and row count without changing data',()=>{
    expect(previewCsv('name,active\r\n"A,B",false\r\n')).toEqual({valid:true,rows:1,fields:2});
    expect(previewCsv('name,name\nA,B')).toMatchObject({valid:false});
    expect(previewCsv('name,active\nA')).toMatchObject({valid:false});
    expect(previewCsv('name\n"A')).toMatchObject({valid:false});
  });
  it('handles a near-limit fixture with heterogeneous records without losing fields',()=>{
    const rows=Array.from({length:600},(_,id)=>({id,title:'x'.repeat(65),...(id%2?{active:false}:{note:null})}));
    const text=JSON.stringify(rows);
    expect(new TextEncoder().encode(text).length).toBeLessThan(65536);
    const parsed=parseFixture(text);
    if(!parsed.valid||!parsed.rows)throw Error('expected table');
    const changed=setCell(parsed.rows,599,'title','Updated');
    expect(changed[599]?.title).toBe('Updated');
    expect(changed[0]).toEqual(rows[0]);
    expect(describeSchema([changed]).children[0]?.children.map(x=>x.label)).toEqual(['id','title','note','active']);
  });
});
