import { t as translate } from "../../i18n/language";
export type Json = null | boolean | number | string | Json[] | { [key:string]: Json };
export type Row = { [key:string]:Json };
export type Parsed = {valid:true;value:Json;rows:Row[]|null;lossless:boolean}|{valid:false;error:string};
const object = (v:Json):v is Row => v!==null && typeof v==='object' && !Array.isArray(v);
const tokens = /"(?:\\.|[^"\\])*"|-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?|[{}\[\],:]/g;

// Compare decimal values rather than binary floating-point approximations.
function decimal(s:string):string {
  const match=/^(-?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/.exec(s)!;
  const fraction=match[3]??'';
  let digits=(match[2]!+fraction).replace(/^0+/,'');
  if(!digits)return match[1]==='-'?'-0':'0';
  const trailing=digits.length-digits.replace(/0+$/,'').length;
  digits=digits.replace(/0+$/,'');
  return match[1]+digits+'e'+(BigInt(match[4]??'0')-BigInt(fraction.length)+BigInt(trailing));
}
function inspect(text:string) {
  const parts=text.match(tokens)??[];
  let properties=0,depth=0,maxDepth=0;
  const numbers:string[]=[];
  for(let i=0;i<parts.length;i++){
    const t=parts[i]!;
    if(t==='{'||t==='['){depth++;maxDepth=Math.max(maxDepth,depth);}
    else if(t==='}'||t===']')depth--;
    else if(t.startsWith('"')){if(parts[i+1]===':')properties++;}
    else if(/^[-\d]/.test(t))numbers.push(decimal(t));
  }
  return {properties,maxDepth,numbers:numbers.sort()};
}
function countProperties(value:Json):number {
  if(Array.isArray(value))return value.reduce<number>((n,v)=>n+countProperties(v),0);
  if(object(value))return Object.values(value).reduce<number>((n,v)=>n+countProperties(v),Object.keys(value).length);
  return 0;
}
export function parseFixture(text:string):Parsed {
  if(new TextEncoder().encode(text).length>65536)return {valid:false,error:translate("Максимальный размер JSON — 64 КиБ.")};
  try{
    const value=JSON.parse(text) as Json;
    const source=inspect(text);
    if(source.maxDepth>32)return {valid:false,error:translate("Максимальная глубина JSON — 32.")};
    if(source.properties!==countProperties(value))return {valid:false,error:translate("JSON содержит повторяющиеся ключи.")};
    const result=inspect(JSON.stringify(value));
    const lossless=JSON.stringify(source.numbers)===JSON.stringify(result.numbers);
    return {valid:true,value,lossless,rows:lossless&&Array.isArray(value)&&value.every(object)?value:null};
  }catch(error){return {valid:false,error:error instanceof Error?error.message:String(error)};}
}
export function columns(rows:readonly Row[]):string[]{
  return [...new Set(rows.flatMap(row=>Object.keys(row)))];
}
export function setCell(rows:readonly Row[],index:number,key:string,value:Json|undefined):Row[]{
  return rows.map((row,i)=>{
    if(i!==index)return row;
    const next={...row};
    if(value===undefined)delete next[key];
    else Object.defineProperty(next,key,{value,enumerable:true,writable:true,configurable:true});
    return next;
  });
}
export function renameColumn(rows:readonly Row[],oldKey:string,newKey:string):Row[]{
  if(oldKey===newKey)return [...rows];
  if(columns(rows).includes(newKey))throw new Error(translate("Поле с таким именем уже существует."));
  return rows.map(row=>Object.fromEntries(Object.entries(row).map(([key,value])=>[key===oldKey?newKey:key,value])));
}
export const jsonType=(v:Json|undefined)=>v===undefined?'missing':v===null?'null':Array.isArray(v)?'array':typeof v;
export type Segment={type:'property';name:string}|{type:'index';index:number};
export interface SchemaNode {label:string;types:string[];optional:boolean;examples:string[];path:Segment[]|null;itemPath:Segment[]|null;children:SchemaNode[]}
export function describeSchema(values:readonly Json[],label='$',optional=false,path:Segment[]|null=[],itemPath:Segment[]|null=null):SchemaNode {
  const records=values.filter(object);
  const arrays=values.filter((v):v is Json[]=>Array.isArray(v));
  const grouped=new Map<string,Json[]>();
  for(const record of records)for(const [key,value] of Object.entries(record)){
    const group=grouped.get(key);if(group)group.push(value);else grouped.set(key,[value]);
  }
  const append=(base:Segment[]|null,key:string):Segment[]|null=>base&&key.length>0&&key.length<=256&&!/[\x00-\x1f\x7f]/.test(key)?[...base,{type:'property',name:key}]:null;
  const fields=[...grouped].map(([key,found])=>describeSchema(found,key,found.length!==records.length,append(path,key),append(itemPath,key)));
  // Aggregate array members have only a relative, not a document-root, path.
  if(arrays.length)fields.push(describeSchema(arrays.flat(),'[*]',false,null,[]));
  return {label,types:[...new Set(values.map(jsonType))],optional,examples:[...new Set(values.filter(v=>v===null||typeof v!=='object').map(v=>JSON.stringify(v)))].slice(0,3),path,itemPath,children:fields};
}
export function csvExport(rows:readonly Row[]):{text:string;lossy:boolean}|null {
  const keys=columns(rows);
  if(!keys.length||keys.some(k=>!k.trim()))return null;
  const quote=(s:string)=>'"'+s.replaceAll('"','""')+'"';
  let lossy=false;
  const lines=rows.map(row=>keys.map(key=>{
    const v=Object.hasOwn(row,key)?row[key]:undefined;
    if(typeof v!=='string')lossy=true;
    return quote(v===undefined||v===null?'':typeof v==='string'?v:JSON.stringify(v));
  }).join(','));
  return {text:[keys.map(quote).join(','),...lines].join('\r\n'),lossy};
}

/** Paths in the actual dataset or a repeater's relative item context. */
export function schemaPaths(values:readonly Json[]):{label:string;path:Segment[];types:string[]}[]{
  const results:{label:string;path:Segment[];types:string[]}[]=[];
  function walk(node:SchemaNode,label:string){
    if(node.path&&node.path.length<=32)results.push({label,path:node.path,types:node.types});
    for(const child of node.children)if(child.path)walk(child,label+' / '+child.label);
  }
  walk(describeSchema(values),'$');
  return results;
}
export function valueAt(value:Json,path:unknown):Json|undefined{
  if(!Array.isArray(path))return undefined;
  let next:Json|undefined=value;
  for(const p of path){
    if(p?.type==='property'&&next!==undefined&&object(next)&&Object.hasOwn(next,p.name))next=next[p.name];
    else if(p?.type==='index'&&Array.isArray(next)&&Number.isInteger(p.index)&&p.index>=0)next=next[p.index];
    else return undefined;
  }
  return next;
}

export type BindingShape={path:readonly ({type?:string;name?:string;index?:number|string})[];operation?:number;expectedType?:number};
export function bindingIssue(root:Json,binding:BindingShape):string|null{
  let value:Json|undefined=root;
  for(const segment of binding.path){
    if(segment.type==='property'){
      if(value===undefined)break;
      if(!object(value))return translate("Путь требует объект.");
      value=typeof segment.name==='string'&&Object.hasOwn(value,segment.name)?value[segment.name]:undefined;
    }else if(segment.type==='index'){
      if(value===undefined)break;
      if(!Array.isArray(value))return translate("Путь требует массив.");
      value=value[Number(segment.index)];
    }else return translate("Неизвестный сегмент пути.");
  }
  const op=binding.operation??0;
  if(op===3)return null; // IsPresent intentionally accepts missing.
  if(value===undefined)return translate("Отсутствует значение.");
  if(op===4)return null; // IsNull accepts any present type.
  if(op===1||op===2)return Array.isArray(value)?null:translate("Операция требует массив.");
  const expected=['any','string','number','boolean','object','array'][binding.expectedType??0];
  return expected==='any'||jsonType(value)===expected?null:translate("Несовместимый тип значения.");
}
export function usageIssue(root:Json,binding:BindingShape,source?:BindingShape|null):string|null{
  if(!source)return bindingIssue(root,binding);
  const error=bindingIssue(root,source);
  if(error)return error;
  const rows=valueAt(root,source.path);
  if(!Array.isArray(rows))return translate("Источник коллекции должен быть массивом.");
  if(rows.length>1000)return translate("Коллекция превышает лимит записей.");
  for(let i=0;i<rows.length;i++){
    const issue=bindingIssue(rows[i]!,binding);
    if(issue)return translate("Запись ")+(i+1)+': '+issue;
  }
  return null;
}


// Preview-only CSV grammar check. The existing server importer remains authoritative
// for the final conversion and document-wide limits.
export function previewCsv(csv:string):{valid:true;rows:number;fields:number}|{valid:false;error:string}{
  const bad=(error:string)=>({valid:false as const,error});
  if(!csv||csv.charCodeAt(0)===0xfeff)return bad(translate("CSV пуст или содержит BOM."));
  if(new TextEncoder().encode(csv).length>65536)return bad(translate("Максимальный размер CSV — 64 КиБ."));
  const rows:string[][]=[];let row:string[]=[],field='',quoted=false,closed=false,start=true;
  const finish=()=>{row.push(field);field='';start=true;closed=false;};
  for(let i=0;i<csv.length;i++){
    const c=csv[i]!;
    if(quoted){
      if(c==='"'){if(csv[i+1]==='"'){field+='"';i++;}else{quoted=false;closed=true;}}
      else if(c==='\r'){if(csv[i+1]!=='\n')return bad(translate("Некорректный перевод строки."));field+='\r\n';i++;}
      else if(/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f]/.test(c))return bad(translate("Недопустимый символ CSV."));
      else field+=c;
      continue;
    }
    if(c==='"'){if(!start||closed)return bad(translate("Некорректные кавычки CSV."));quoted=true;start=false;continue;}
    if(c===','||c==='\n'||c==='\r'){
      if(c==='\r'&&csv[++i]!=='\n')return bad(translate("Некорректный перевод строки."));
      finish();if(c!==','){rows.push(row);row=[];}continue;
    }
    if(closed||/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f]/.test(c))return bad(translate("Некорректное поле CSV."));
    field+=c;start=false;
  }
  if(quoted)return bad(translate("Незакрытые кавычки CSV."));
  if(row.length||field.length||!start||closed){finish();rows.push(row);}
  const headers=rows[0];if(!headers||headers.some(h=>!h.trim())||new Set(headers).size!==headers.length)return bad(translate("Нужны уникальные непустые имена полей."));
  if(rows.slice(1).some(r=>r.length!==headers.length))return bad(translate("Количество значений в записи не совпадает с заголовком."));
  const json=JSON.stringify(rows.slice(1).map(r=>Object.fromEntries(headers.map((h,i)=>[h,r[i]!]))));
  if(new TextEncoder().encode(json).length>65536)return bad(translate("Преобразованный JSON превышает 64 КиБ."));
  return {valid:true,rows:rows.length-1,fields:headers.length};
}


export type TableSource={path:Segment[];label:string;kind:'records'|'items'|'object'|'scalar'};
export const pathKey=(path:readonly Segment[])=>JSON.stringify(path);
export function displayPath(path:readonly Segment[]):string {
  return '$'+path.map(s=>s.type==='index'?'['+s.index+']':/^[a-zA-Z_$][\w$]*$/.test(s.name)?'.'+s.name:'['+JSON.stringify(s.name)+']').join('');
}
export function tableSources(root:Json):TableSource[]{
  const sources:TableSource[]=[];
  function walk(value:Json,path:Segment[]){
    if(Array.isArray(value)){
      sources.push({path,label:displayPath(path),kind:value.every(object)?'records':'items'});
      value.forEach((v,index)=>walk(v,[...path,{type:'index',index}]));
    }else if(object(value)){
      if(!path.length)sources.push({path,label:'$',kind:'object'});
      for(const [name,v] of Object.entries(value))walk(v,[...path,{type:'property',name}]);
    }else if(!path.length)sources.push({path,label:'$',kind:'scalar'});
  }
  walk(root,[]);
  return sources;
}
export function defaultTableSource(sources:readonly TableSource[]):TableSource|undefined{
  return sources.find(s=>!s.path.length&&s.kind!=='object')??sources.find(s=>s.kind==='records')??sources.find(s=>s.kind==='items')??sources[0];
}

// Ranges in the original, already validated JSON. Never round a number for display.
export function fixtureRanges(text:string):Map<string,{start:number;end:number}>{
  const parts=[...text.matchAll(/"(?:\\.|[^"\\])*"|-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?|true|false|null|[{}\[\],:]/g)];
  const ranges=new Map<string,{start:number;end:number}>();
  let i=0;
  function walk(path:Segment[]){
    const first=parts[i++]!;
    const start=first.index!;
    if(first[0]==='{'){
      while(parts[i]![0]!=='}'){
        const name=JSON.parse(parts[i++]![0]) as string;
        i++;walk([...path,{type:'property',name}]);
        if(parts[i]![0]===',')i++;else break;
      }
      i++;
    }else if(first[0]==='['){
      let index=0;
      while(parts[i]![0]!==']'){
        walk([...path,{type:'index',index:index++}]);
        if(parts[i]![0]===',')i++;else break;
      }
      i++;
    }
    const last=parts[i-1]!;
    ranges.set(pathKey(path),{start,end:last.index!+last[0].length});
  }
  walk([]);
  return ranges;
}
export function replaceTableValue(text:string,path:Segment[],value:Json):string{
  const parsed=parseFixture(text);
  if(!parsed.valid||!parsed.lossless)throw new Error(translate("Небезопасное изменение JSON."));
  const range=fixtureRanges(text).get(pathKey(path));
  if(!range)throw new Error(translate("Источник таблицы больше не существует."));
  return text.slice(0,range.start)+JSON.stringify(value)+text.slice(range.end);
}

/** A descriptive summary, never a schema or a conversion rule. */
export function columnType(rows:readonly Row[],key:string):string{
  const types=new Set<string>();let optional=false,nullable=false;
  for(const row of rows){
    if(!Object.hasOwn(row,key)){optional=true;continue;}
    const v=row[key];
    if(v===null)nullable=true;
    else types.add(jsonType(v));
  }
  const type=types.size>1?'mixed':types.size===1?[...types][0]!:nullable?'null':'—';
  return type+(nullable&&types.size?'?':'')+(optional?' · optional':'');
}
