import { applicationLanguage, t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { useEffect, useMemo, useRef, useState, type FormEvent, type KeyboardEvent } from 'react';
import { ArrowLeft, Database, Plus, Ellipsis, Copy, Check, ChevronDown, ChevronRight, Table2, Pencil, Link2, Upload, Download, Trash2, Undo2, Redo2 } from 'lucide-react';
import { Button } from '../../ui/Button';
import { Menu } from '@base-ui/react/menu';
import { IconButton } from '../../ui/IconButton';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { TextInput } from '../../ui/Inputs';
import { columns, columnType, csvExport, describeSchema, jsonType, parseFixture, previewCsv, renameColumn, setCell, tableSources, defaultTableSource, pathKey, fixtureRanges, replaceTableValue, valueAt, type TableSource, type Segment, type Json, type Row, type SchemaNode } from './dataset-values';
import type { State, DatasetUsage } from './datasets';
import { ImagePicker } from '../assets/image-picker';
import { DatasetUsages } from './dataset-usages';

interface Props {
  state:State;editable:boolean;busy:boolean;pendingRetry:boolean;
  select(id:string):void;reload():void;retryCommand():void;
  create(name:string,csv:boolean,content:string):void;replace(csv:boolean,content:string):void;
  remove(id:string,showUsages:()=>void):void;rename(id:string):void;duplicate(id:string):void;exportFixture(id:string,deliver:(name:string,fixture:string)=>void):void;openUsage(usage:DatasetUsage):void;change(text:string):void;discard():void;save():void;
}
type Tab='table'|'json'|'schema'|'usages';
function download(name:string,data:string,type:string){
  const url=URL.createObjectURL(new Blob([data],{type}));
  const link=document.createElement('a');link.href=url;link.download=name;link.click();
  setTimeout(()=>URL.revokeObjectURL(url),1000);
}
function copy(text:string){void navigator.clipboard.writeText(text).catch(()=>alert(translate("Не удалось скопировать данные.")));}
function usePathCopy(){
  const [copied,setCopied]=useState(false);
  useEffect(()=>{if(!copied)return;const timer=setTimeout(()=>setCopied(false),1200);return ()=>clearTimeout(timer);},[copied]);
  function copyPath(path:Segment[]){
    void navigator.clipboard.writeText(JSON.stringify(path)).then(()=>setCopied(true)).catch(()=>alert(translate("Не удалось скопировать данные.")));
  }
  return {copied,copyPath};
}
function CopyPath({path,label}:{path:Segment[];label:string}){
  const {copied,copyPath}=usePathCopy();
  return <IconButton className="dataset-schema-action" icon={copied?Check:Copy} iconSize={14} label={label} title={copied?translate("Скопировано"):label} onClick={()=>copyPath(path)}/>;
}
function SchemaTree({node,sources,openTable,showExamples}:{node:SchemaNode;sources:ReadonlySet<string>;openTable(path:Segment[]):void;showExamples:boolean}){
  const [expanded,setExpanded]=useState(true);
  return <li><div className="dataset-schema-row">
    <div className="dataset-schema-name">{node.children.length?<IconButton className="dataset-schema-toggle" icon={expanded?ChevronDown:ChevronRight} iconSize={14} label={(expanded?translate("Свернуть "):translate("Развернуть "))+node.label} aria-expanded={expanded} onClick={()=>setExpanded(v=>!v)}/>:<span className="dataset-schema-toggle-placeholder"/>}<strong title={node.label}>{node.label}</strong></div>
    <span className="dataset-schema-type">{node.types.join(' | ')||'—'}{node.optional?translate(" · optional"):''}</span>
    <small title={showExamples?node.examples.join(', '):undefined}>{showExamples?node.examples.join(', '):''}</small>
    <div className="dataset-schema-actions">
      {node.path&&node.types.includes('array')&&sources.has(pathKey(node.path))&&<IconButton className="dataset-schema-action" icon={Table2} iconSize={14} label={translate("Открыть таблицу: ")+node.label} onClick={()=>openTable(node.path!)}/>}
      {node.path&&node.path.length<=32&&<CopyPath path={node.path} label={translate("Копировать путь")}/>}
      {node.itemPath&&node.itemPath.length<=32&&<CopyPath path={node.itemPath} label={translate("Копировать путь элемента")}/>}
    </div></div>
    {expanded&&!!node.children.length&&<ul>{node.children.map(child=><SchemaTree key={child.label} node={child} sources={sources} openTable={openTable} showExamples={showExamples}/>)}</ul>}</li>;
}
type FixturePath=(string|number)[];
function assetReference(value:Json|undefined):string|undefined{
  if(value===null||typeof value!=='object'||Array.isArray(value)||Object.keys(value).length!==1)return;
  return typeof value.assetId==='string'?value.assetId:undefined;
}
function fixtureAssetReferences(value:Json):{path:FixturePath;id:string}[]{
  const result:{path:FixturePath;id:string}[]=[];
  function visit(v:Json,path:FixturePath){
    if(result.length>=256)return;
    const id=assetReference(v);if(id!==undefined){result.push({path,id});return;}
    if(Array.isArray(v))v.forEach((item,index)=>visit(item,[...path,index]));
    else if(v!==null&&typeof v==='object')Object.entries(v).forEach(([key,item])=>visit(item,[...path,key]));
  }
  visit(value,[]);return result;
}
function updateAssetReference(value:Json,path:FixturePath,id:string):Json{
  if(!path.length)return assetReference(value)!==undefined?{assetId:id}:value;
  const [key,...rest]=path;
  if(Array.isArray(value)&&typeof key==='number')return value.map((v,i)=>i===key?updateAssetReference(v,rest,id):v);
  if(value!==null&&typeof value==='object'&&!Array.isArray(value)&&typeof key==='string'&&Object.hasOwn(value,key))
    return {...value,[key]:updateAssetReference(value[key]!,rest,id)};
  return value;
}
function FixtureAssetEditors({text,editable,change}:{text:string;editable:boolean;change(text:string):void}){
  const [expanded,setExpanded]=useState(false);
  const parsed=useMemo(()=>expanded?parseFixture(text):null,[text,expanded]);
  const refs=parsed?.valid&&parsed.lossless?fixtureAssetReferences(parsed.value):[];
  return <details className="dataset-asset-references" onToggle={e=>setExpanded(e.currentTarget.open)}>
    <summary>{translate("Ссылки на изображения")}</summary>
    {expanded&&(!parsed?.valid||!parsed.lossless?<small>{translate("Требуется корректный JSON без потери точности.")}</small>:refs.length?<div>{refs.map(({path,id})=>{
      const label=path.join('.')||translate("Корень");
      return <div key={JSON.stringify(path)}><span>{label}</span><ImagePicker label={translate("Изображение ")+label} value={id} disabled={!editable} change={assetId=>{if(assetId)change(JSON.stringify(updateAssetReference(parsed.value,path,assetId),null,2));}}/></div>;
    })}</div>:<small>{translate("Нет ссылок на изображения.")}</small>)}
  </details>;
}
type CellKind='missing'|'null'|'string'|'number'|'boolean'|'object'|'array'|'asset';
const cellKinds:CellKind[]=['missing','null','string','number','boolean','object','array','asset'];
function cellKind(value:Json|undefined):CellKind{return assetReference(value)!==undefined?'asset':jsonType(value) as CellKind;}
function cellText(value:Json|undefined):string{
  if(value===undefined)return '—';
  if(value===null)return 'null';
  if(typeof value==='string')return value===''?'""':value;
  if(Array.isArray(value))return '['+value.length+']';
  if(typeof value==='object')return '{'+Object.keys(value).length+'}';
  return String(value);
}
function CellDialog({value,label,editable,allowMissing,change,close,path}:{value:Json|undefined;label:string;editable:boolean;allowMissing:boolean;change(v:Json|undefined):void;close():void;path?:Segment[]}){
  const [kind,setKind]=useState<CellKind>(()=>cellKind(value));
  const [raw,setRaw]=useState(()=>typeof value==='string'?value:JSON.stringify(value, null,2)??'');
  const [asset,setAsset]=useState(()=>assetReference(value)??'');
  const dialog=useRef<HTMLDialogElement>(null);
  useEffect(()=>{dialog.current?.showModal();},[]);
  const parsed=kind==='number'||kind==='object'||kind==='array'?parseFixture(raw):null;
  const valid=kind==='asset'?!!asset:parsed?parsed.valid&&parsed.lossless&&jsonType(parsed.value)===kind:true;
  function selectKind(next:CellKind){
    setKind(next);
    setRaw(next==='string'?(typeof value==='string'?value:cellText(value)):next==='number'?'0':next==='boolean'?'false':next==='object'?'{}':next==='array'?'[]':'');
  }
  function apply(){
    if(!editable||!valid)return;
    const next=kind==='missing'?undefined:kind==='null'?null:kind==='string'?raw:kind==='boolean'?raw==='true':kind==='asset'?{assetId:asset}:parsed?.valid?parsed.value:undefined;
    change(next);close();
  }
  return <dialog ref={dialog} className="dataset-dialog dataset-value-dialog" onCancel={e=>{e.preventDefault();close();}}>
    <h3>{label}</h3>
    <label>{translate("Тип")}<select aria-label={translate("Тип ")+label} disabled={!editable} value={kind} onChange={e=>selectKind(e.currentTarget.value as CellKind)}>
      {cellKinds.filter(t=>allowMissing||t!=='missing').map(t=><option key={t} value={t}>{t}</option>)}</select></label>
    {kind==='string'&&<textarea aria-label={label} rows={8} value={raw} readOnly={!editable} onChange={e=>setRaw(e.currentTarget.value)}/>}
    {kind==='number'&&<input aria-label={label} value={raw} readOnly={!editable} aria-invalid={!valid} onChange={e=>setRaw(e.currentTarget.value)}/>}
    {kind==='boolean'&&<label><input aria-label={label} type="checkbox" checked={raw==='true'} disabled={!editable} onChange={e=>setRaw(String(e.currentTarget.checked))}/> true</label>}
    {(kind==='object'||kind==='array')&&<><textarea aria-label={'JSON '+label} rows={12} value={raw} readOnly={!editable} onChange={e=>setRaw(e.currentTarget.value)}/><FixtureAssetEditors text={raw} editable={editable} change={setRaw}/></>}
    {kind==='asset'&&<ImagePicker label={label} value={asset} disabled={!editable} change={setAsset}/>}
    {!valid&&<InlineError>{translate("Значение не соответствует выбранному типу или не может быть сохранено без потери точности.")}</InlineError>}
    <div className="dataset-toolbar">{path&&path.length<=32&&<CopyPath path={path} label={translate("Копировать путь поля")}/>}<Button onClick={close}>{editable?translate("Отмена"):translate("Закрыть")}</Button>{editable&&<Button disabled={!valid} onClick={apply}>{translate("Применить")}</Button>}</div>
  </dialog>;
}
function Cell({value,editable,change,label,allowMissing=true,path}:{value:Json|undefined;editable:boolean;change(v:Json|undefined):void;label:string;allowMissing?:boolean;path?:Segment[]}){
  const [draft,setDraft]=useState<string|null>(null),[dialog,setDialog]=useState(false);
  const display=useRef<HTMLButtonElement>(null),input=useRef<HTMLInputElement>(null);
  const cancelled=useRef(false),selectOnOpen=useRef(true),touch=useRef(false);
  const kind=cellKind(value),preview=cellText(value);
  const parsed=draft!==null&&kind==='number'?parseFixture(draft):null;
  const valid=kind!=='number'||!!(parsed?.valid&&parsed.lossless&&typeof parsed.value==='number');
  const short=kind==='number'||(kind==='string'&&typeof value==='string'&&value.length<=120&&!/[\r\n]/.test(value));
  const editing=draft!==null;
  useEffect(()=>{if(editing){input.current?.focus();if(selectOnOpen.current)input.current?.select();else if(input.current)input.current.setSelectionRange(input.current.value.length,input.current.value.length);}},[editing]);
  function start(initial?:string){
    if(editable&&short){cancelled.current=false;selectOnOpen.current=initial===undefined;setDraft(initial??String(value));}
    else setDialog(true);
  }
  function finish(commit:boolean,focus:boolean){
    if(draft===null||cancelled.current)return;
    cancelled.current=true;
    if(commit&&valid&&editable){
      const next=kind==='number'&&parsed?.valid?parsed.value:draft;
      if(next!==value)change(next);
    }
    setDraft(null);
    if(focus)requestAnimationFrame(()=>display.current?.focus());
  }
  function close(){setDialog(false);requestAnimationFrame(()=>display.current?.focus());}
  function tabTarget(backward:boolean):HTMLElement|undefined{
    const current=input.current,table=current?.closest('table');
    if(!current||!table)return;
    const cells=[...table.querySelectorAll<HTMLElement>('.dataset-cell-display,.dataset-inline-editor,.dataset-cell .image-picker>button')];
    const index=cells.indexOf(current);
    return index<0?undefined:cells[index+(backward?-1:1)];
  }
  return <div className="dataset-cell" onContextMenu={e=>{if(draft!==null)return;e.preventDefault();setDialog(true);}}>
    {draft!==null?<input ref={input} className="dataset-inline-editor" aria-label={label} aria-invalid={!valid} value={draft} onChange={e=>setDraft(e.currentTarget.value)}
      onBlur={()=>finish(true,false)} onKeyDown={e=>{if(e.key==='Escape'){e.preventDefault();e.stopPropagation();finish(false,true);}else if(e.key==='Enter'){e.preventDefault();if(valid)finish(true,true);}else if(e.key==='Tab'){if(!valid){e.preventDefault();return;}const target=tabTarget(e.shiftKey);if(target){e.preventDefault();finish(true,false);requestAnimationFrame(()=>target.focus());}}}}/>
    :kind==='asset'&&editable?<ImagePicker label={label} value={assetReference(value)!} change={id=>{if(id)change({assetId:id});}}/>
    :<button type="button" ref={display} className="dataset-cell-display" data-kind={kind} aria-label={label} aria-description={editable?translate("Enter или двойной клик — редактировать; контекстное меню — изменить тип"):translate("Enter — полное значение")} title={kind==='object'||kind==='array'?JSON.stringify(value):preview}
      onPointerDown={e=>{touch.current=e.pointerType==='touch';}} onPointerCancel={()=>{touch.current=false;}}
      onClick={()=>{if(touch.current){touch.current=false;setDialog(true);}}} onDoubleClick={()=>start()} onKeyDown={e=>{
        if(e.key==='Enter'||e.key==='F2'){e.preventDefault();start();}
        else if(e.key==='ContextMenu'||(e.shiftKey&&e.key==='F10')){e.preventDefault();setDialog(true);}
        else if(editable&&short&&e.key.length===1&&!e.ctrlKey&&!e.metaKey&&!e.altKey){e.preventDefault();start(e.key);}
      }}>{preview}</button>}
    {dialog&&<CellDialog value={value} label={label} editable={editable} allowMissing={allowMissing} change={change} close={close} path={path}/>}
  </div>;
}
function GridMenu({label,children,triggerClass="dataset-grid-menu-trigger"}:{label:string;children:React.ReactNode;triggerClass?:string}){
  return <Menu.Root><Menu.Trigger className={triggerClass} aria-label={label} title={label}><Ellipsis size={15}/></Menu.Trigger>
    <Menu.Portal><Menu.Positioner className="dataset-grid-menu-positioner" sideOffset={4} align="end"><Menu.Popup className="dataset-grid-menu">{children}</Menu.Popup></Menu.Positioner></Menu.Portal>
  </Menu.Root>;
}
const tablePlural=new Intl.PluralRules(applicationLanguage);
function TableDimensions({rowCount,columnCount}:{rowCount:number;columnCount:number}){
  const rowNoun={one:translate("строка"),few:translate("строки"),many:translate("строк"),other:translate("строк"),two:translate("строки"),zero:translate("строк")};
  const columnNoun={one:translate("столбец"),few:translate("столбца"),many:translate("столбцов"),other:translate("столбцов"),two:translate("столбца"),zero:translate("столбцов")};
  return <small className="dataset-table-dimensions">{rowCount} {rowNoun[tablePlural.select(rowCount)]} · {columnCount} {columnNoun[tablePlural.select(columnCount)]}</small>;
}
function TableEditor({rows,sourcePath,editable,change}:{rows:Row[];sourcePath:Segment[];editable:boolean;change(rows:Row[]):void}){
  const {copied,copyPath}=usePathCopy();
  const canCopyRecord=sourcePath.length<32;
  const rowActions=editable||canCopyRecord;
  const [extra,setExtra]=useState<string[]>([]),[query,setQuery]=useState(''),[sort,setSort]=useState<{key:string;desc:boolean}|null>(null),[rowPage,setRowPage]=useState(0);
  const fields=[...new Set([...columns(rows),...extra])];
  const [widths,setWidths]=useState<Record<string,number>>({});
  const width=(key:string)=>Object.hasOwn(widths,key)?widths[key]!:key==='body'||key==='excerpt'||key==='title'?260:160;
  const types=useMemo(()=>new Map(fields.map(key=>[key,columnType(rows,key)])),[rows,extra]);
  function resize(key:string,start:number,initial:number,event:React.PointerEvent<HTMLSpanElement>){
    const handle=event.currentTarget;
    handle.setPointerCapture(event.pointerId);
    event.preventDefault();
    handle.onpointermove=e=>setWidths(prev=>({...prev,[key]:Math.max(80,Math.min(800,initial+e.clientX-start))}));
    handle.onlostpointercapture=()=>{handle.onpointermove=null;};
  }
  const visible=rows.map((row,index)=>({row,index})).filter(({row})=>JSON.stringify(row).toLocaleLowerCase().includes(query.toLocaleLowerCase()));
  if(sort)visible.sort((a,b)=>{const x=Object.hasOwn(a.row,sort.key)?JSON.stringify(a.row[sort.key]):'',y=Object.hasOwn(b.row,sort.key)?JSON.stringify(b.row[sort.key]):'';return (x??'').localeCompare(y??'',undefined,{numeric:true})*(sort.desc?-1:1)||a.index-b.index;});
  const pageSize=Math.min(100,Math.max(1,Math.floor(10000/Math.max(1,fields.length)))),page=Math.min(rowPage,Math.max(0,Math.ceil(visible.length/pageSize)-1));
  function addField(){
    const key=prompt(translate("Имя поля"));if(key===null||!key.trim()||fields.includes(key))return;
    if(rows.length)change(rows.map(row=>Object.fromEntries([...Object.entries(row),[key,'']])));else setExtra(prev=>[...prev,key]);
  }
  async function removeField(key:string){
    if(!(await requestConfirmation(translate("Удалить поле «")+key+translate("» из всех записей?"),{action:translate("Удалить")})))return;
    setExtra(prev=>prev.filter(k=>k!==key));change(rows.map(row=>Object.fromEntries(Object.entries(row).filter(([k])=>k!==key))));
  }
  function renameField(key:string){
    const next=prompt(translate("Новое имя поля"),key);if(next===null||!next.trim()||next===key||fields.includes(next))return;
    setExtra(prev=>prev.map(k=>k===key?next:k));change(renameColumn(rows,key,next));
  }
  function move(index:number,delta:number){
    const target=index+delta;if(target<0||target>=rows.length)return;
    const next=[...rows];[next[index],next[target]]=[next[target]!,next[index]!];change(next);
  }
  function paste(){
    const raw=prompt(translate("Вставьте строки TSV (без заголовка; значения добавляются как строки)"));
    if(raw===null||!fields.length)return;
    const values=raw.replace(/\r\n/g,'\n').split('\n').map(line=>line.split('\t'));
    if(values.some(row=>row.length>fields.length)){alert(translate("Количество значений превышает количество полей."));return;}
    change([...rows,...values.map(row=>Object.fromEntries(row.map((v,i)=>[fields[i]!,v])))]);
  }
  return <div className="dataset-table-editor">
    <div className="dataset-toolbar"><TextInput aria-label={translate("Поиск по содержимому")} placeholder={translate("Поиск по содержимому…")} value={query} onChange={event=>setQuery(event.currentTarget.value)}/>
      <Button disabled={!editable} onClick={addField}>{translate("+ Поле")}</Button><Button disabled={!editable} onClick={()=>change([...rows,Object.fromEntries(fields.map(k=>[k,'']))])}>{translate("+ Добавить запись")}</Button>
      <GridMenu label={translate("Операции с таблицей")} triggerClass="dataset-toolbar-menu-trigger">
        <Menu.Item disabled={!editable||!fields.length} onClick={paste}>{translate("Вставить TSV")}</Menu.Item>
        <Menu.Item disabled={!fields.length} onClick={()=>copy([fields.join('\t'),...visible.map(({row})=>fields.map(k=>Object.hasOwn(row,k)?JSON.stringify(row[k]):'').join('\t'))].join('\n'))}>{translate("Копировать TSV")}</Menu.Item>
      </GridMenu>
      <TableDimensions rowCount={rows.length} columnCount={fields.length}/>
      <small className="dataset-grid-hint"><span className="dataset-pointer-hint">{editable?translate("Двойной клик / Enter — правка · ПКМ — тип и значение"):translate("Enter — полное значение")}</span><span className="dataset-touch-hint">{translate("Коснитесь ячейки, чтобы открыть значение и тип.")}</span></small>
      <small role="status">{copied?translate("Скопировано"):''}</small>
      {sort&&<Button onClick={()=>setSort(null)}>{translate("Сбросить сортировку")}</Button>}{visible.length>pageSize&&<><Button disabled={page===0} onClick={()=>setRowPage(page-1)}>←</Button><small>{page*pageSize+1}–{Math.min((page+1)*pageSize,visible.length)}{translate(" из ")}{visible.length}</small><Button disabled={(page+1)*pageSize>=visible.length} onClick={()=>setRowPage(page+1)}>→</Button></>}
    </div>
    <div className="dataset-table-scroll"><table className="dataset-table dataset-grid" style={{width:42+fields.reduce((n,key)=>n+width(key),0)+(rowActions?40:0)}}><colgroup><col style={{width:42}}/>{fields.map(key=><col key={key} style={{width:width(key)}}/>)}{rowActions&&<col style={{width:40}}/>}</colgroup><thead><tr><th scope="col" className="dataset-grid-index">#</th>{fields.map(key=><th key={key} scope="col" aria-sort={sort?.key===key?(sort.desc?'descending':'ascending'):'none'}>
      <div className="dataset-grid-heading"><button type="button" className="dataset-grid-sort" onClick={()=>setSort({key,desc:sort?.key===key?!sort.desc:false})}><strong title={key}>{key}{sort?.key===key?(sort.desc?' ↓':' ↑'):''}</strong><small>{types.get(key)}</small></button>
      {editable&&<GridMenu label={translate("Операции с полем ")+key}><Menu.Item onClick={()=>renameField(key)}>{translate("Переименовать")}</Menu.Item><Menu.Item onClick={()=>removeField(key)}>{translate("Удалить поле")}</Menu.Item></GridMenu>}</div>
      <span className="dataset-grid-resize" role="separator" aria-label={translate("Ширина ")+key} aria-orientation="vertical" aria-valuemin={80} aria-valuemax={800} aria-valuenow={width(key)} tabIndex={0} onPointerDown={e=>resize(key,e.clientX,width(key),e)} onKeyDown={e=>{if(e.key==='ArrowLeft'||e.key==='ArrowRight'){e.preventDefault();setWidths(prev=>({...prev,[key]:Math.max(80,Math.min(800,width(key)+(e.key==='ArrowLeft'?-16:16)))}));}}}/>
    </th>)}{rowActions&&<th scope="col" aria-label={translate("Операции записи")}/>}</tr></thead><tbody>
      {visible.slice(page*pageSize,(page+1)*pageSize).map(({row,index})=>{
        const rowPath:Segment[]=[...sourcePath,{type:'index',index}];
        return <tr key={index}><th scope="row" className="dataset-grid-index">{index+1}</th>{fields.map(key=>{
          const exists=Object.hasOwn(row,key);
          return <td key={key}><Cell label={key+' '+(index+1)} value={exists?row[key]:undefined} path={exists?[...rowPath,{type:'property',name:key}]:undefined} editable={editable} change={value=>change(setCell(rows,index,key,value))}/></td>;
        })}{rowActions&&<td className="dataset-grid-row-menu"><GridMenu label={translate("Операции записи ")+(index+1)}>
          {canCopyRecord&&<Menu.Item onClick={()=>copyPath(rowPath)}>{translate("Копировать путь записи")}</Menu.Item>}
          {editable&&<><Menu.Item disabled={index===0||!!sort||!!query} onClick={()=>move(index,-1)}>{translate("Переместить выше")}</Menu.Item>
          <Menu.Item disabled={index===rows.length-1||!!sort||!!query} onClick={()=>move(index,1)}>{translate("Переместить ниже")}</Menu.Item>
          <Menu.Item onClick={()=>change([...rows.slice(0,index+1),structuredClone(row),...rows.slice(index+1)])}>{translate("Дублировать запись")}</Menu.Item>
          <Menu.Item onClick={()=>change(rows.filter((_,i)=>i!==index))}>{translate("Удалить запись")}</Menu.Item></>}
        </GridMenu></td>}</tr>;
      })}
    </tbody></table>{!visible.length&&<p className="dataset-empty">{query?translate("Нет результатов поиска."):translate("Нет записей. Добавьте поля и первую запись.")}</p>}</div>
  </div>;
}
function ValueTable({value,source,text,lossless,editable,change}:{value:Json;source:TableSource;text:string;lossless:boolean;editable:boolean;change(value:Json):void}){
  const ranges=useMemo(()=>lossless?null:fixtureRanges(text),[text,lossless]);
  const [page,setPage]=useState(0);
  const pageSize=100;
  const count=Array.isArray(value)?value.length:value!==null&&typeof value==='object'?Object.keys(value).length:1;
  const currentPage=Math.min(page,Math.max(0,Math.ceil(count/pageSize)-1));
  const offset=currentPage*pageSize;
  const pager=count>pageSize?<div className="dataset-toolbar"><Button disabled={currentPage===0} onClick={()=>setPage(currentPage-1)}>←</Button><small>{offset+1}–{Math.min(offset+pageSize,count)}{translate(" из ")}{count}</small><Button disabled={offset+pageSize>=count} onClick={()=>setPage(currentPage+1)}>→</Button></div>:null;
  function raw(path:Segment[]){const range=ranges?.get(pathKey(path));return range?text.slice(range.start,range.end):'';}
  const rows=source.kind==='records'?(value as Row[]):null;
  const fields=rows?columns(rows):[];
  if(rows)return <><div className="dataset-toolbar"><TableDimensions rowCount={rows.length} columnCount={fields.length}/></div>{pager}<div className="dataset-table-scroll"><table className="dataset-table"><thead><tr><th>#</th>{fields.map(key=><th key={key}>{key}<small className="dataset-grid-type">{columnType(rows,key)}</small></th>)}{source.path.length<32&&<th scope="col" aria-label={translate("Операции записи")}/>}</tr></thead><tbody>
    {rows.slice(offset,offset+pageSize).map((row,position)=>{
      const index=offset+position,rowPath:Segment[]=[...source.path,{type:'index',index}];
      return <tr key={index}><th scope="row">{index+1}</th>{fields.map(key=>{
        const path:Segment[]=[...rowPath,{type:'property',name:key}];
        return <td key={key}>{Object.hasOwn(row,key)?<><code className="dataset-raw-value">{raw(path)}</code>{path.length<=32&&<CopyPath path={path} label={translate("Копировать путь поля ")+key+' '+(index+1)}/>}</>:'—'}</td>;
      })}{rowPath.length<=32&&<td><CopyPath path={rowPath} label={translate("Копировать путь записи ")+(index+1)}/></td>}</tr>;
    })}
  </tbody></table></div></>;
  const entries:[string,Json,Segment|null][]=Array.isArray(value)?value.map((v,index)=>[String(index),v,{type:'index',index}]):value!==null&&typeof value==='object'?Object.entries(value).map(([name,v])=>[name,v,{type:'property',name}]):[['$',value,null]];
  function update(segment:Segment|null,next:Json|undefined){
    if(!editable)return;
    if(segment?.type==='index'&&Array.isArray(value)){if(next!==undefined)change(value.map((v,i)=>i===segment.index?next:v));}
    else if(segment?.type==='property'&&value!==null&&typeof value==='object'&&!Array.isArray(value))change(setCell([value],0,segment.name,next)[0]!);
    else if(!segment&&next!==undefined)change(next);
  }
  return <>{pager}<div className="dataset-table-scroll"><table className="dataset-table"><thead><tr><th>{Array.isArray(value)?translate("Индекс"):translate("Поле")}</th><th>{translate("Тип")}</th><th>{translate("Значение")}</th></tr></thead><tbody>
    {entries.slice(offset,offset+pageSize).map(([key,v,segment])=><tr key={key}><th>{key}</th><td>{jsonType(v)}</td><td>{lossless?<Cell label={key} value={v} path={segment?[...source.path,segment]:source.path} editable={editable} allowMissing={segment?.type==='property'} change={next=>update(segment,next)}/>:<code className="dataset-raw-value">{raw(segment?[...source.path,segment]:source.path)}</code>}</td></tr>)}
  </tbody></table></div></>;
}
function JsonEditor({text,editable,change}:{text:string;editable:boolean;change(text:string):void}){
  const input=useRef<HTMLTextAreaElement>(null),gutter=useRef<HTMLPreElement>(null),highlight=useRef<HTMLPreElement>(null),[search,setSearch]=useState('');
  const parts=text.split(/("(?:\\.|[^"\\])*"|-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?|\b(?:true|false|null)\b)/g);
  function syntax(part:string){return part.startsWith('"')?'string':/^(true|false|null)$/.test(part)?'literal':/^-?\d/.test(part)?'number':undefined;}
  function find(){
    const el=input.current;if(!el||!search)return;
    let at=text.indexOf(search,el.selectionEnd);if(at<0)at=text.indexOf(search);
    if(at>=0){el.focus();el.setSelectionRange(at,at+search.length);}
  }
  return <div className="dataset-json-editor"><div className="dataset-toolbar">
    <Button disabled={!editable} onClick={()=>{const parsed=parseFixture(text);if(parsed.valid&&parsed.lossless)change(JSON.stringify(parsed.value,null,2));else alert(translate("Форматирование недоступно без потери точности или исправления JSON."));}}>{translate("Format JSON")}</Button>
    <TextInput aria-label={translate("Поиск JSON")} value={search} onChange={e=>setSearch(e.currentTarget.value)} onKeyDown={e=>{if(e.key==='Enter'&&!e.nativeEvent.isComposing){e.preventDefault();find();}}}/><Button onClick={find}>{translate("Найти")}</Button><Button onClick={()=>copy(text)}>{translate("Копировать JSON")}</Button>
  </div><FixtureAssetEditors text={text} editable={editable} change={change}/><div className="dataset-code"><pre ref={gutter} aria-hidden="true">{text.split('\n').map((_,i)=>i+1).join('\n')}</pre><div className="dataset-code-body"><pre ref={highlight} className="dataset-highlight" aria-hidden="true">{parts.map((part,i)=><span key={i} data-syntax={i%2===1?syntax(part):undefined}>{part}</span>)}{'\n'}</pre><textarea id="dataset-fixture" ref={input} aria-label={translate("JSON-фикстура")} spellCheck={false} wrap="off" value={text} readOnly={!editable}
    onScroll={e=>{if(gutter.current)gutter.current.scrollTop=e.currentTarget.scrollTop;if(highlight.current){highlight.current.scrollTop=e.currentTarget.scrollTop;highlight.current.scrollLeft=e.currentTarget.scrollLeft;}}} onChange={e=>change(e.currentTarget.value)}/></div></div></div>;
}
function ImportDialog({creating,busy,close,submit}:{creating:boolean;busy:boolean;close():void;submit(name:string,csv:boolean,text:string):void}){
  const dialog=useRef<HTMLDialogElement>(null),[name,setName]=useState(''),[format,setFormat]=useState(creating?'table':'json'),[content,setContent]=useState(''),[error,setError]=useState('');
  useEffect(()=>{dialog.current?.showModal();},[]);
  const fixture=format==='table'?'[]':format==='object'?'{}':content;
  const preview=useMemo(()=>format==='csv'?null:parseFixture(fixture),[format,fixture]);
  const csvPreview=useMemo(()=>format==='csv'?previewCsv(fixture):null,[format,fixture]);
  async function onSubmit(e:FormEvent<HTMLFormElement>){
    e.preventDefault();const parsed=format==='csv'?null:parseFixture(fixture);
    if(parsed&&!parsed.valid){setError(parsed.error);return;}
    if(csvPreview&&!csvPreview.valid){setError(csvPreview.error);return;}
    if(!creating&&!(await requestConfirmation(translate("Заменить содержимое датасета?"),{action:translate("Заменить"),container:dialog.current})))return;
    if(!dialog.current?.open)return;
    submit(name,format==='csv',fixture);close();
  }
  return <dialog ref={dialog} className="dataset-dialog" onCancel={e=>{e.preventDefault();close();}}><form onSubmit={onSubmit}>
    <h2>{creating?translate("Новый датасет"):translate("Импорт содержимого")}</h2>
    {creating&&<label>{translate("Имя датасета")}<TextInput autoFocus required maxLength={256} value={name} onChange={e=>setName(e.currentTarget.value)}/></label>}
    <label>{translate("Начальное содержимое")}<select aria-label={creating?translate("Формат нового снимка"):translate("Формат замены")} value={format} onChange={e=>setFormat(e.currentTarget.value)}>
      {creating&&<><option value="table">{translate("Пустая таблица")}</option><option value="object">{translate("Пустой объект JSON")}</option></>}
      <option value="json">{translate("Импорт JSON")}</option><option value="csv">{translate("Импорт CSV")}</option>
    </select></label>
    {(format==='json'||format==='csv')&&<><input aria-label={translate("Файл данных")} type="file" accept={format==='csv'?'.csv,text/csv':'.json,application/json'} onChange={async e=>{
      const file=e.currentTarget.files?.[0];if(!file)return;
      if(file.size>65536){setError(translate("Файл превышает 64 КиБ."));return;}
      try{setContent(await file.text());setError('');}catch{setError(translate("Не удалось прочитать файл."));}
    }}/><label>{creating?translate("Содержимое нового снимка"):translate("Содержимое замены")}<textarea required value={content} onChange={e=>setContent(e.currentTarget.value)}/></label></>}
    {format==='json'&&<FixtureAssetEditors text={content} editable={!busy} change={setContent}/>}
    {preview?.valid&&<small>{translate("JSON валиден · ")}{Array.isArray(preview.value)?preview.value.length+translate(" записей"):jsonType(preview.value)} · {new TextEncoder().encode(fixture).length}{translate(" Б")}</small>}
    {preview&&!preview.valid&&content&&<small role="status">{preview.error}</small>}{csvPreview?.valid&&<small>{translate("CSV валиден · ")}{csvPreview.rows}{translate(" записей · ")}{csvPreview.fields}{translate(" полей · значения импортируются как строки.")}</small>}{csvPreview&&!csvPreview.valid&&content&&<small role="status">{csvPreview.error}</small>}
    <InlineError>{error}</InlineError><div className="dataset-toolbar"><Button onClick={close}>{translate("Отмена")}</Button><Button type="submit" disabled={busy||!!preview&&!preview.valid||!!csvPreview&&!csvPreview.valid}>{creating?translate("Создать датасет"):translate("Заменить фикстуру")}</Button></div>
  </form></dialog>;
}
function Editor({props,requestedTab,showList}:{props:Props;requestedTab:{tab:Tab|'import';intent:number}|null;showList():void}){
  const {state,editable,busy,save,discard}=props;
  const text=state.draft?.text??state.detail?.fixture??'';
  const parsed=useMemo(()=>parseFixture(text),[text]);
  const [history,setHistory]=useState<{past:string[];future:string[]}>({past:[],future:[]});
  useEffect(()=>{setHistory({past:[],future:[]});},[state.detail?.fixture]);
  function change(next:string){if(next===text)return;setHistory(h=>({past:[...h.past.slice(-49),text],future:[]}));props.change(next);}
  function undo(){const last=history.past.at(-1);if(last===undefined)return;setHistory(h=>({past:h.past.slice(0,-1),future:[text,...h.future]}));props.change(last);}
  function redo(){const next=history.future[0];if(next===undefined)return;setHistory(h=>({past:[...h.past,text],future:h.future.slice(1)}));props.change(next);}
  const sources=useMemo(()=>parsed.valid?tableSources(parsed.value):[],[parsed]);
  const [selectedSource,setSelectedSource]=useState<string|null>(null);
  const source=sources.find(s=>pathKey(s.path)===selectedSource)??defaultTableSource(sources);
  const sourceValue=parsed.valid&&source?valueAt(parsed.value,source.path):undefined;
  const sourceRows=source?.kind==='records'&&Array.isArray(sourceValue)?sourceValue as Row[]:null;
  const safeRows=parsed.valid&&parsed.lossless?sourceRows:null;
  const [tab,setTab]=useState<Tab>(()=>source?.kind==='records'?'table':'json');
  const sourceKeys=useMemo(()=>new Set(sources.map(s=>pathKey(s.path))),[sources]);
  function openTable(path:Segment[]){setSelectedSource(pathKey(path));setTab('table');}
  function changeSource(value:Json){if(source)change(replaceTableValue(text,source.path,value));}
  const [importOpen,setImportOpen]=useState(false);
  useEffect(()=>{if(requestedTab?.tab==='import')setImportOpen(true);else if(requestedTab)setTab(requestedTab.tab);},[requestedTab]);
  const canEdit=editable&&!busy&&!!state.detail&&!state.draft?.conflict;
  const canSave=canEdit&&!!state.draft&&parsed.valid;
  const view=tab==='table'&&!parsed.valid?'json':tab;
  function keyDown(e:KeyboardEvent){
    if(!(e.ctrlKey||e.metaKey))return;const key=e.key.toLowerCase();if(key==='s'){e.preventDefault();if(canSave)save();}else if(canEdit&&(key==='z'||key==='y')){e.preventDefault();if(key==='y'||e.shiftKey)redo();else undo();}
  }
  async function exportCsv(){
    if(!safeRows)return;
    const csv=csvExport(safeRows);if(!csv){alert(translate("CSV требует непустые имена полей."));return;}
    if(csv.lossy&&!(await requestConfirmation(translate("Экспортировать CSV?\nCSV не сохраняет типы, вложенные значения и различия между null и отсутствующим полем."),{action:translate("Экспортировать"),destructive:false})))return;
    download((state.detail?.name??'dataset')+'.csv',csv.text,'text/csv;charset=utf-8');
  }
  return <main className="dataset-editor" onKeyDown={keyDown}>
    <Button className="dataset-mobile-list" onClick={showList}><ArrowLeft size={18} aria-hidden="true"/>{translate("Датасеты")}</Button>
    <div className="dataset-mobile-feedback"><DatasetFeedback props={props} mobile/></div>
    <header className="dataset-editor-header"><div><h2 id="dataset-title">{state.detail?.name??translate("Локальный черновик")}</h2><small>{state.detail?.connectorId?translate("Удалённый источник · локальная фикстура"):translate("Локальный JSON")}</small></div>
      <div className="dataset-toolbar">
        <IconButton icon={Undo2} label={translate("Undo")} title={translate("Отменить правку черновика")} onClick={undo} disabled={!canEdit||!history.past.length}/>
        <IconButton icon={Redo2} label={translate("Redo")} title={translate("Повторить правку черновика")} onClick={redo} disabled={!canEdit||!history.future.length}/>
        <Button className="primary-action" onClick={save} disabled={!canSave}>{translate("Сохранить")}</Button>
        <GridMenu label={translate("Импорт и экспорт")} triggerClass="dataset-toolbar-menu-trigger">
          <Menu.Item disabled={!canEdit} onClick={()=>setImportOpen(true)}>{translate("Импорт")}</Menu.Item>
          <Menu.Item onClick={()=>download((state.detail?.name??'dataset')+'.json',text,'application/json')} disabled={!parsed.valid}>{translate("Экспорт JSON")}</Menu.Item>
          <Menu.Item disabled={!safeRows} title={safeRows?translate("Экспорт выбранного массива"):translate("CSV доступен для массива объектов без потери точности")} onClick={exportCsv}>{translate("Экспорт CSV")}</Menu.Item>
        </GridMenu>
      </div>
    </header>
    <div className="dataset-tabs" role="tablist" aria-label={translate("Представление датасета")}>
      {(['table','json','schema','usages'] as const).map(key=><Button role="tab" key={key} aria-selected={view===key} disabled={key==='table'&&!parsed.valid} title={key==='table'&&!parsed.valid?translate("Исправьте ошибки JSON, чтобы открыть таблицу."):undefined} onClick={()=>setTab(key)}>{{table:translate("Таблица"),json:'JSON',schema:translate("Структура"),usages:translate("Связи")}[key]}</Button>)}
    </div>
    {state.draft?.conflict&&<div role="alert" className="dataset-conflict">{translate("Сохранённые данные изменились. Черновик сохранён локально. ")}<Button onClick={()=>copy(text)}>{translate("Копировать черновик")}</Button><Button onClick={async()=>{if(await requestConfirmation(translate("Отказаться от черновика?"),{action:translate("Отказаться")}))discard();}}>{translate("Загрузить актуальные данные")}</Button></div>}
    {parsed.valid&&source&&sourceValue!==undefined&&<div className="dataset-view-panel" hidden={view!=='table'}>
      <div className="dataset-toolbar"><label>{translate("Источник строк ")}<select aria-label={translate("Источник строк")} value={pathKey(source.path)} onChange={e=>setSelectedSource(e.currentTarget.value)}>{sources.map(s=><option key={pathKey(s.path)} value={pathKey(s.path)}>{s.label} · {s.kind==='records'?translate("записи"):s.kind==='items'?translate("элементы"):s.kind==='object'?translate("поля"):translate("значение")}</option>)}</select></label></div>
      {!parsed.lossless&&<p role="status">{translate("Таблица только для чтения: JSON содержит числа, которые нельзя безопасно преобразовать в JavaScript Number. Исходные значения показаны без округления. Для редактирования используйте JSON.")}</p>}
      {safeRows?<TableEditor key={pathKey(source.path)} rows={safeRows} sourcePath={source.path} editable={canEdit} change={changeSource}/>:<ValueTable key={pathKey(source.path)} value={sourceValue} source={source} text={text} lossless={parsed.lossless} editable={canEdit&&parsed.lossless} change={changeSource}/>}
    </div>}
    <div className="dataset-view-panel" hidden={view!=='json'}><JsonEditor text={text} editable={canEdit} change={change}/></div>
    {view==='schema'&&(parsed.valid?<div className="dataset-schema"><ul><SchemaTree node={describeSchema([parsed.value])} sources={sourceKeys} openTable={openTable} showExamples={parsed.lossless}/></ul></div>:<p>{translate("Исправьте JSON для анализа структуры.")}</p>)}
    {view==='usages'&&<DatasetUsages state={state} parsed={parsed} busy={busy} openUsage={props.openUsage}/>}
    <footer className="dataset-footer"><span role="status">{!parsed.valid?parsed.error:state.draft?translate("Несохранённые изменения"):translate("Данные валидны")}</span><small>{new TextEncoder().encode(text).length}{translate(" Б")}</small>
      {state.draft&&!state.draft.conflict&&<Button disabled={busy} onClick={async()=>{if(await requestConfirmation(translate("Отказаться от изменений?"),{action:translate("Отказаться")})){discard();setHistory({past:[],future:[]});}}}>{translate("Отменить изменения")}</Button>}</footer>
    {importOpen&&<ImportDialog creating={false} busy={busy} close={()=>setImportOpen(false)} submit={(_name,csv,content)=>csv?props.replace(true,content):change(content)}/>}
  </main>;
}
function DatasetFeedback({props,mobile=false}:{props:Props;mobile?:boolean}){
  const {state}=props;
  return <>
    <StatusMessage id={mobile?'dataset-mobile-status':'datasets-status'}>{state.status}</StatusMessage><InlineError id={mobile?'dataset-mobile-error':'datasets-error'}>{state.error}</InlineError>
    <Button id={mobile?'dataset-mobile-retry':'datasets-retry'} hidden={!state.retry} onClick={props.reload}>{translate("Повторить загрузку датасетов")}</Button>
    <Button id={mobile?'dataset-mobile-command-retry':'dataset-command-retry'} hidden={!props.pendingRetry} onClick={props.retryCommand}>{translate("Повторить операцию с датасетом")}</Button>
  </>;
}
export function DatasetWorkspace(props:Props){
  const {state,editable,busy,select}=props;
  const [query,setQuery]=useState(''),[createOpen,setCreateOpen]=useState(false),[mobileList,setMobileList]=useState(!state.selection);
  const [requestedTab,setRequestedTab]=useState<{id:string;tab:Tab|'import';intent:number}|null>(null);
  useEffect(()=>{setQuery('');setCreateOpen(false);setRequestedTab(null);},[state.formKey]);
  useEffect(()=>{setMobileList(!state.selection);},[state.selection]);
  function open(id:string){setMobileList(false);select(id);}
  function showTab(id:string,tab:Tab|'import'){setRequestedTab(prev=>({id,tab,intent:(prev?.intent??0)+1}));open(id);}
  const list=useMemo(()=>state.items.filter(i=>i.name.toLocaleLowerCase().includes(query.toLocaleLowerCase())).sort((a,b)=>a.name.localeCompare(b.name,undefined,{numeric:true})||a.id.localeCompare(b.id)),[state.items,query]);
  function listKeys(e:KeyboardEvent<HTMLUListElement>){
    if(!['ArrowDown','ArrowUp','Home','End'].includes(e.key))return;
    const buttons=Array.from(e.currentTarget.querySelectorAll<HTMLButtonElement>('.dataset-select'));
    const index=buttons.indexOf(document.activeElement as HTMLButtonElement);
    if(index<0)return;
    const next=e.key==='Home'?0:e.key==='End'?buttons.length-1:index+(e.key==='ArrowDown'?1:-1);
    if(buttons[next]){e.preventDefault();buttons[next]?.focus();}
  }
  const hasEditor=!!state.selection&&!!(state.detail||state.draft);
  return <div className="dataset-workspace-grid" data-mobile-view={mobileList||!hasEditor?'list':'editor'}>
    <aside className="dataset-explorer"><header><h2 id="datasets-title">{translate("Датасеты ")}<small>{state.total}</small></h2><Button aria-label={translate("Новый датасет")} title={translate("Новый датасет")} disabled={!editable||busy} onClick={()=>setCreateOpen(true)}><Plus size={16}/></Button></header>
      <TextInput aria-label={translate("Поиск датасетов")} placeholder={translate("Поиск датасетов…")} value={query} onChange={e=>setQuery(e.currentTarget.value)}/>
      <ul id="datasets-list" aria-label={translate("Датасеты документа")} onKeyDown={listKeys}>{list.map(item=><li key={item.id}>
        <Button className="dataset-select" aria-pressed={state.selection===item.id} onClick={()=>{setRequestedTab(null);open(item.id);}}><Database size={16} aria-hidden="true"/><span><strong>{item.name}{state.dirtyIds.includes(item.id)?' •':''}</strong><small>{item.connectorId?translate("Remote · "):''}{item.fixtureBytes}{translate(" Б")}</small></span></Button>
        <GridMenu label={translate("Операции: ")+item.name} triggerClass="dataset-context-trigger">
          <Menu.Item disabled={!editable||busy} onClick={()=>props.rename(item.id)}><Pencil size={15} aria-hidden="true"/>{translate("Переименовать")}</Menu.Item>
          <Menu.Item disabled={busy} onClick={()=>showTab(item.id,'usages')}><Link2 size={15} aria-hidden="true"/>{translate("Использования")}</Menu.Item>
          <Menu.Item disabled={!editable||busy} onClick={()=>props.duplicate(item.id)}><Copy size={15} aria-hidden="true"/>{translate("Дублировать")}</Menu.Item>
          <Menu.Separator className="dataset-menu-separator"/>
          <Menu.Item disabled={!editable||busy||state.conflictingIds.includes(item.id)} onClick={()=>showTab(item.id,'import')}><Upload size={15} aria-hidden="true"/>{translate("Импортировать")}</Menu.Item>
          <Menu.Item disabled={state.selection===item.id&&!!state.draft&&!parseFixture(state.draft.text).valid} onClick={()=>props.exportFixture(item.id,(name,fixture)=>download(name+'.json',fixture,'application/json'))}><Download size={15} aria-hidden="true"/>{translate("Экспортировать JSON")}</Menu.Item>
          <Menu.Separator className="dataset-menu-separator"/>
          <Menu.Item className="dataset-menu-destructive" disabled={!editable||busy} onClick={()=>props.remove(item.id,()=>showTab(item.id,'usages'))}><Trash2 size={15} aria-hidden="true"/>{translate("Удалить датасет")}</Menu.Item>
        </GridMenu>
      </li>)}{state.orphanDrafts.filter(d=>d.name.toLocaleLowerCase().includes(query.toLocaleLowerCase())).map(d=><li key={d.id}><Button className="dataset-select" aria-pressed={state.selection===d.id} onClick={()=>open(d.id)}><Database size={16}/><span><strong>{d.name} •</strong><small>{translate("Удалённый датасет · локальный черновик")}</small></span></Button></li>)}</ul>
      {query&&!list.length&&<p className="dataset-empty">{translate("Нет результатов поиска.")}</p>}
      <DatasetFeedback props={props}/>
      {editable&&<small className="dataset-session-note">{translate("Черновики сохраняются при переключении в текущей сессии.")}</small>}
    </aside>
    {state.selection&&(state.detail||state.draft)?<Editor key={state.selection} props={props} showList={()=>setMobileList(true)} requestedTab={requestedTab?.id===state.selection&&state.detail?requestedTab:null}/>:<main className="dataset-empty-area"><Database size={36}/><h2>{state.total?translate("Выберите датасет"):translate("Создайте первый датасет")}</h2>{!state.total&&editable&&<Button disabled={busy} onClick={()=>setCreateOpen(true)}>{translate("Создать датасет")}</Button>}</main>}
    {createOpen&&<ImportDialog creating busy={busy} close={()=>setCreateOpen(false)} submit={props.create}/>}
  </div>;
}
