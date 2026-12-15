import { describe, expect, it } from 'vitest';
import { columns, columnType, csvExport, describeSchema, parseFixture, renameColumn, setCell, usageIssue, previewCsv, tableSources, defaultTableSource, replaceTableValue, fixtureRanges, pathKey } from '../src/features/datasets/dataset-values';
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

describe('dataset table sources',()=>{
  it('selects a nested records array and preserves the surrounding JSON verbatim',()=>{
    const text='{"version":1.00, "topics":[{"title":"AI"}], "meta":{"name":"keep"}}';
    const root=JSON.parse(text);
    const source=defaultTableSource(tableSources(root))!;
    expect(source.label).toBe('$.topics');
    expect(replaceTableValue(text,source.path,[{title:'Updated'}])).toBe('{"version":1.00, "topics":[{"title":"Updated"}], "meta":{"name":"keep"}}');
  });
  it('offers root objects, scalar and mixed arrays and distinct nested sources',()=>{
    expect(tableSources({a:[1,null],b:[{x:1}],c:{d:[]}}).map(s=>[s.label,s.kind])).toEqual([['$','object'],['$.a','items'],['$.b','records'],['$.c.d','records']]);
    expect(defaultTableSource(tableSources([1]))?.kind).toBe('items');
    expect(defaultTableSource(tableSources({x:1}))?.kind).toBe('object');
    expect(defaultTableSource(tableSources(null))?.kind).toBe('scalar');
  });
  it('preserves original unsafe numbers in raw ranges and rejects unsafe edits',()=>{
    const text='{"a":[{"n":9007199254740993,"quoted":"a\\\"b","flag":false}],"other":-0}';
    const range=fixtureRanges(text).get(pathKey([{type:'property',name:'a'},{type:'index',index:0},{type:'property',name:'n'}]))!;
    expect(text.slice(range.start,range.end)).toBe('9007199254740993');
    expect(()=>replaceTableValue(text,[],null)).toThrow();
  });
});

it('uses concrete indices for arrays inside records and supports unusual keys',()=>{
  const text='{"a.b":[{"items":[1,2]}],"__proto__":[{"x":true}]}';
  const sources=tableSources(JSON.parse(text));
  const nested=sources.find(s=>s.label==='$["a.b"][0].items')!;
  expect(replaceTableValue(text,nested.path,[3])).toBe('{"a.b":[{"items":[3]}],"__proto__":[{"x":true}]}');
  const proto=sources.find(s=>s.label==='$.__proto__')!;
  expect(replaceTableValue(text,proto.path,[])).toBe('{"a.b":[{"items":[1,2]}],"__proto__":[]}');
});

it('summarizes column types without imposing a schema',()=>{
  const rows:Parameters<typeof columnType>[0]=[{a:'',b:1,c:null,d:false},{a:null,b:'1'},{a:'text',b:2,c:null}];
  expect(columnType(rows,'a')).toBe('string?');
  expect(columnType(rows,'b')).toBe('mixed');
  expect(columnType(rows,'c')).toBe('null · optional');
  expect(columnType(rows,'d')).toBe('boolean · optional');
  expect(columnType([{}],'constructor')).toBe('— · optional');
  expect(columnType([],'new')).toBe('—');
});
