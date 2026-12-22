import { useState } from 'react';
import { resolveStyleSample, expandStyleFields, textStyleCss, palette, styleType, literalOf, type StyleType, type DesignStyle, type ValueDraft, type FieldDraft, createStyleDraft, rebaseStyleDraft, sameStyleDraft, type StyleDraft, type StyleSample } from './style-values';
import type { ComponentType } from 'react';
import { TypographyEditor } from './typography-editor';
import { Button } from '../../ui/Button';
import { Checkbox, TextInput } from '../../ui/Inputs';
import { createViewModel } from '../../app/view-model';
import { inlineRenameEvents } from '../../ui/inline-rename';
import { ResourceUsages } from '../../ui/ResourceUsages';
import type { ApiClient } from '../../api/api-client';
import { createDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import { toApiNodeProperties } from '../../api/command-value-contracts';
import { requiredRecord, array, text, errorMessage } from '../../api/decode';
import { nodeProperty } from '../../canvas/render-model';
import type { DesignToken, NodePropertyValue, TokenType, TokenCategory, Theme } from '../../core/tokens/token-model';

interface Usage {label?:string;kind:string;property?:string;theme?:string|number|null;indirect?:boolean;ownerId:string;chain?:string[]}
interface Context {documentId:string|null;documentRole:string|null;revision:number|null;generation:number;navigationEpoch:number}
interface Options {models:ReturnType<typeof createStyleModels>;selectLayer(id:string):void;request:ApiClient;getContext():Context;getTokens():DesignToken[];startRequest():{signal:AbortSignal;current:number};readPages(signal:AbortSignal, revision?:number):Promise<unknown>}
function style(value:unknown):DesignStyle{const s=requiredRecord(value);return{id:text(s.id),name:text(s.name),type:typeof s.type==='number'?s.type:text(s.type),fields:expandStyleFields(Object.fromEntries(Object.entries(requiredRecord(s.fields)).map(([name,v])=>[name,nodeProperty(v)]))),basedOnStyleId:s.basedOnStyleId==null?null:text(s.basedOnStyleId)};}
function usage(value:unknown):Usage{const v=requiredRecord(value);return{kind:text(v.kind),ownerId:text(v.ownerId),label:v.label==null?undefined:text(v.label),property:v.property==null?undefined:text(v.property),theme:v.theme==null?null:typeof v.theme==='number'?v.theme:text(v.theme),indirect:v.indirect===true,chain:array(v.chain??[],text)};}
import { normalizedTokenType, normalizedTokenCategory } from '../../core/tokens/token-resolution';

interface StyleFieldProps {type:StyleType;sample:StyleSample;parentName:string;change(field:string,source:'inherit'|'literal'|'alias',value?:string):void;rows:FieldDraft[];tokens:DesignToken[];invalid:Readonly<Record<string,string>>;updateDraft(part:ValueDraft,key:'mode'|'direct'|'alias',value:string):void;setActive(field:string,active:boolean):void}
function StyleFields(props:StyleFieldProps){
  const {rows,tokens,invalid,updateDraft,setActive}=props;
  if(props.type==='TextStyle')return <TypographyEditor {...props}/>;
  function tokenOptions(type:TokenType|null,category:TokenCategory|null,value:string){
    const options=type?tokens.filter(token=>normalizedTokenType(token.type)===type&&normalizedTokenCategory(token.category)===category):[];
    return <><option value="">Выберите токен</option>
      {options.map(item=><option key={item.id} value={item.id}>{item.name}</option>)}
      {value&&!options.some(item=>item.id===value)&&<option value={value} disabled>Недоступная ссылка</option>}</>;
  }
  return <>{rows.map(row=>{
      const hidden=!row.active||row.mode==='alias',options=palette[row.field];
      return <div className="style-field-row" key={row.field}>
        <label className="ui-checkbox-row"><span>Задать {row.label}{row.fallback}</span><Checkbox aria-label={row.label+': переопределить'} checked={row.active}
          onChange={event=>setActive(row.field,event.currentTarget.checked)}/></label>
        <select aria-label={row.label+': источник'} hidden={!row.active} value={row.mode} onChange={event=>updateDraft(row,'mode',event.currentTarget.value)}>
          <option value="literal">Прямое</option>{row.tokenType&&<option value="alias">Токен</option>}
        </select>
        {options?
          <select aria-label={row.label} hidden={hidden} value={row.direct} onChange={event=>updateDraft(row,'direct',event.currentTarget.value)}>
            {options.map(value=><option key={value}>{value}</option>)}
          </select>:<TextInput aria-label={row.label+': значение'} aria-invalid={!!invalid[row.field]||undefined} hidden={hidden} value={row.direct}
            onChange={event=>updateDraft(row,'direct',event.currentTarget.value)}/>}
        <select aria-label={row.label+': ссылка на токен'} aria-invalid={!!invalid[row.field]||undefined} hidden={!row.active||row.mode!=='alias'} value={row.alias}
          onChange={event=>updateDraft(row,'alias',event.currentTarget.value)}>{tokenOptions(row.tokenType,row.category,row.alias)}</select>
        {invalid[row.field]&&<p className="token-invalid">{invalid[row.field]}</p>}
      </div>;
    })}</>;

}
interface StylePanelProps {
  items:DesignStyle[]; selectedId:string|null; name:string; type:StyleType; parentId:string; writable:boolean; busy:boolean;
  preview:Record<Theme,StyleSample>; error:string; nameError:string; status:string; retryVisible:boolean;retry():void; Fields:ComponentType; Usages:ComponentType;
  select(id:string):void; changeName(value:string):void; changeType(value:StyleType):void; changeParent(value:string):void; finishEdit(name:boolean):void; cancelName():void; save():void; remove():void;
}
function StylePanel(p:StylePanelProps) {
  const [query,setQuery]=useState('');
  const term=query.trim().toLocaleLowerCase();
  const shown=p.items.filter(item=>item.id===p.selectedId||item.name.toLocaleLowerCase().includes(term));
  const parents=p.items.filter(item=>styleType(item)===p.type&&item.id!==p.selectedId);
  return <div id="styles-panel">
    <h3>Стили оформления</h3><p id="styles-total" role="status">Стили: {p.items.length}</p>
    <p id="styles-error" role="alert">{p.error}</p><p id="styles-status" role="status" aria-live="polite">{p.status}</p>
    <Button hidden={!p.retryVisible} onClick={p.retry}>Повторить операцию</Button>
    <div className="style-library-grid">
      <section className="style-library-catalog" aria-label="Каталог стилей">
        <label>Найти стиль<TextInput type="search" value={query} onChange={event=>setQuery(event.currentTarget.value)}/></label>
        <label htmlFor="styles-list">Стили документа</label>
        <select id="styles-list" size={9} aria-label="Выбрать стиль или создать новый" value={p.selectedId??''} onChange={event=>p.select(event.currentTarget.value)}>
          {(p.writable||!p.selectedId)&&<option value="">{p.writable?'+ Новый стиль':'Выберите стиль'}</option>}
          {(['TextStyle','BorderStyle'] as const).map(type=>{
            const group=shown.filter(item=>styleType(item)===type);
            return group.length>0&&<optgroup key={type} label={type==='TextStyle'?'Текст':'Границы'}>
              {group.map(item=><option key={item.id} value={item.id}>{item.name}</option>)}
            </optgroup>;
          })}
        </select>
        {!shown.length&&<p>{term?'Нет совпадений.':'Сохранённых стилей пока нет.'}</p>}
      </section>
      <section className="style-library-editor" aria-label="Настройки стиля">
    <form id="styles-form" hidden={!p.writable} onSubmit={event=>{event.preventDefault();p.save();}}
      onBlur={event=>{if(p.selectedId&&event.target instanceof HTMLInputElement&&event.target.type==='text'&&event.target.id!=='styles-name')p.finishEdit(false);}}
      onKeyDown={event=>{if(p.selectedId&&event.key==='Enter'&&!event.nativeEvent.isComposing&&event.target instanceof HTMLInputElement&&event.target.type==='text'&&event.target.id!=='styles-name'){event.preventDefault();p.finishEdit(false);}}}>
      <label htmlFor="styles-name">Имя стиля</label><TextInput id="styles-name" maxLength={256} required aria-invalid={!!p.nameError||undefined} value={p.name} onChange={event=>p.changeName(event.currentTarget.value)} {...(p.selectedId?inlineRenameEvents(()=>p.finishEdit(true),p.cancelName):{})}/>
      {p.nameError&&<p className="token-invalid">{p.nameError}</p>}
      <label htmlFor="styles-type">Тип</label><select id="styles-type" disabled={!!p.selectedId} value={p.type} onChange={event=>p.changeType(event.currentTarget.value==='TextStyle'?'TextStyle':'BorderStyle')}>
        <option value="TextStyle">Текст</option><option value="BorderStyle">Граница</option>
      </select>
      <label htmlFor="styles-based-on">Основан на стиле</label>
      <select id="styles-based-on" value={p.parentId} onChange={event=>p.changeParent(event.currentTarget.value)}>
        <option value="">Без родителя</option>{parents.map(item=><option key={item.id} value={item.id}>{item.name}</option>)}
        {p.parentId&&!parents.some(item=>item.id===p.parentId)&&<option value={p.parentId} disabled>Недоступная ссылка</option>}
      </select>
      <div id="styles-fields"><p.Fields/></div><Button id="styles-save" type="submit" hidden={!!p.selectedId} disabled={!p.writable||p.busy}>Создать стиль</Button>
    </form>
    <Button id="styles-delete" type="button" hidden={!p.writable||!p.selectedId} disabled={p.busy} onClick={p.remove}>Удалить неиспользуемый стиль</Button>
      </section>
      <aside className="style-library-details" aria-label="Предпросмотр и использования">
    <div id="styles-preview" aria-label="Предпросмотр оформления">
      {(['Light','Dark'] as const).map(theme=>{
        const sample=p.preview[theme],errors=Object.values(sample).flatMap(f=>f.error?[f.error]:[]);
        const get=(name:string)=>sample[name]?.value;
        const scalar=(name:string)=>{const v=get(name);return v&&'value' in v?v.value:undefined;};
        const color=(name:string)=>{const v=get(name);return v?.type==='color'?'rgba('+v.red+','+v.green+','+v.blue+','+v.alpha/255+')':undefined;};
        const num=(key:string)=>{const v=scalar(key);return typeof v==='number'?v:undefined;};
        return <div key={theme} className={'style-preview-card '+theme.toLowerCase()} data-theme={theme}>
          <small>{theme==='Light'?'Светлая тема':'Тёмная тема'}</small>
          {p.type==='TextStyle'?<div className="style-text-sample" style={textStyleCss(sample)}>Утренний кофе</div>:
            <div className="style-border-sample" style={{borderColor:color('borderColor'),borderWidth:num('borderWidth')??1,borderStyle:scalar('borderPattern')==='Dashed'?'dashed':scalar('borderPattern')==='Dotted'?'dotted':'solid',borderRadius:num('cornerRadius'),borderTopLeftRadius:num('radiusTopLeft'),borderTopRightRadius:num('radiusTopRight'),borderBottomLeftRadius:num('radiusBottomLeft'),borderBottomRightRadius:num('radiusBottomRight')}}>Образец</div>}
          {!!errors.length&&<p role="alert">{errors.join('; ')}</p>}
        </div>;
      })}
    </div><h4>Использования стиля</h4>
    <ul id="styles-usages" aria-label="Прямые и косвенные использования стиля">{p.selectedId?<p.Usages/>:<li>Сначала выберите сохранённый стиль.</li>}</ul>
      </aside>
    </div>
  </div>;
}
export function createStyleModels(){return {panel:createViewModel(StylePanel),fields:createViewModel(StyleFields),usage:createViewModel(ResourceUsages)};}

export function createStyles({ models, selectLayer, request, getContext, getTokens, startRequest, readPages }:Options) {
  let items:DesignStyle[]=[], selectedId:string|null=null,busy=false,tokenSignature='';
  type StyleValue=NodePropertyValue|string|null;
  type Change={base:StyleValue;value:StyleValue;ready:boolean;blocked:boolean};
  type AutoSave={id:string;style:DesignStyle;sent:Map<string,Change>;acknowledged:boolean};
  type Entry={operation:DocumentCommandOperation;selection:string|null;running:boolean;draftKey:string;submitted:StyleDraft;auto?:AutoSave};
  const autoChanges=new Map<string,Map<string,Change>>();
  const invalidFields=new Map<string,Map<string,string>>();
  const currentInvalid=()=>Object.fromEntries(invalidFields.get(selectedId??'')??[]);
  let timer:ReturnType<typeof setTimeout>|undefined;
  const equal=(a:unknown,b:unknown)=>JSON.stringify(a??null,(_,value)=>value&&typeof value==='object'&&!Array.isArray(value)?Object.fromEntries(Object.keys(value).sort().map(key=>[key,value[key]])):value)===JSON.stringify(b??null,(_,value)=>value&&typeof value==='object'&&!Array.isArray(value)?Object.fromEntries(Object.keys(value).sort().map(key=>[key,value[key]])):value);
  const fieldValue=(style:DesignStyle,key:string):StyleValue=>key==='name'?style.name:key==='parent'?style.basedOnStyleId:style.fields[key]??null;
  function withValue(style:DesignStyle,key:string,value:StyleValue):DesignStyle {
    if(key==='name')return {...style,name:String(value)};
    if(key==='parent')return {...style,basedOnStyleId:typeof value==='string'?value:null};
    const fields={...style.fields};
    if(value===null)delete fields[key];
    else if(typeof value!=='string')fields[key]=value;
    return {...style,fields};
  }
  function projectStyle(saved:DesignStyle|undefined){
    if(!saved)return saved;
    let projected=saved;
    for(const [key,change] of autoChanges.get(saved.id)??[])projected=withValue(projected,key,change.value);
    return projected;
  }
  function rowValue(row:FieldDraft):StyleValue {
    if(!row.active)return null;
    if(row.mode==='alias'){
      if(!row.alias)throw new Error('Выберите токен для '+row.label);
      return {type:'token',tokenId:row.alias};
    }
    return literalOf(row.field,row.direct);
  }
  function schedule(delay=500){
    clearTimeout(timer);
    timer=setTimeout(()=>{timer=undefined;void flushAuto();},delay);
  }
  function capture(key:string,read:()=>StyleValue,delay:number,ready=true){
    const saved=chosen();
    if(!saved||!editable())return;
    const changes=autoChanges.get(saved.id)??new Map<string,Change>();
    autoChanges.set(saved.id,changes);
    try {
      const value=read(),previous=changes.get(key),sent=pending()?.auto;
      const activeChange=sent?.id===saved.id&&!sent.acknowledged?sent.sent.get(key):undefined;
      const base=previous&&!previous.blocked&&previous!==activeChange?previous.base:activeChange?activeChange.value:fieldValue(saved,key);
      if(equal(value,base)&&!activeChange)changes.delete(key);
      else changes.set(key,{base,value,ready,blocked:false});
      invalidFields.get(saved.id)?.delete(key);
      if(!pending())error='';
    }catch(failure){
      changes.delete(key);
      const invalid=invalidFields.get(saved.id)??new Map<string,string>();
      invalid.set(key,errorMessage(failure));invalidFields.set(saved.id,invalid);
    }
    if(!invalidFields.get(saved.id)?.size)invalidFields.delete(saved.id);
    if(!changes.size)autoChanges.delete(saved.id);
    renderFields();publishPanel();
    if(ready)schedule(delay);
  }
  function finishEdit(name:boolean){
    const saved=chosen();
    if(!saved)return;
    const change=autoChanges.get(saved.id)?.get('name');
    if(name&&change&&!change.blocked)change.ready=true;
    schedule(0);
  }
  function cancelName(){
    const saved=chosen();
    if(!saved)return;
    const sent=pending()?.auto;
    const activeChange=sent?.id===saved.id?sent.sent.get('name'):undefined;
    draftName=String(activeChange?.value??saved.name);
    const changes=autoChanges.get(saved.id);
    if(activeChange)changes?.set('name',activeChange);
    else changes?.delete('name');
    invalidFields.get(saved.id)?.delete('name');
    if(!pending())error='';publishPanel();
  }
  async function flushAuto(){
    if(busy||pending()||!editable()||getContext().revision===null)return;
    for(const [id,changes] of autoChanges){
      const saved=items.find(item=>item.id===id);
      if(!saved){autoChanges.delete(id);invalidFields.delete(id);continue;}
      let projected=saved;
      const sent=new Map<string,Change>();
      for(const [key,change] of changes){
        if(!change.ready||change.blocked)continue;
        const current=fieldValue(saved,key);
        if(equal(current,change.value)){changes.delete(key);continue;}
        if(!equal(current,change.base)){
          change.blocked=true;
          error='Стиль изменился другим участником. Проверьте значение и отредактируйте его снова.';
          continue;
        }
        projected=withValue(projected,key,change.value);sent.set(key,change);
      }
      if(!changes.size)autoChanges.delete(id);
      if(sent.size){
        await write('upsert-style',{style:projected},id,{id,style:projected,sent,acknowledged:false});
        return;
      }
    }
    publishPanel();
  }
  function acknowledgeAuto(auto:AutoSave,doc:string){
    if(auto.acknowledged)return;
    auto.acknowledged=true;
    const changes=autoChanges.get(auto.id);
    for(const [key,sent] of auto.sent)if(changes?.get(key)===sent)changes.delete(key);
    if(!changes?.size)autoChanges.delete(auto.id);
    // Keep input typed during the write, including a change back to the original value.
    // Advance only acknowledged fields, not another participant's later values.
    const confirmed=createStyleDraft(auto.style);
    const advance=(base:StyleDraft):StyleDraft=>({
      ...base,name:auto.sent.has('name')?confirmed.name:base.name,
      parent:auto.sent.has('parent')?confirmed.parent:base.parent,
      rows:base.rows.map(row=>auto.sent.has(row.field)?confirmed.rows.find(next=>next.field===row.field)??row:row)
    });
    const key=doc+':'+auto.id;
    const stored=drafts.get(key);
    if(stored)stored.base=advance(stored.base);
    if(selectedId===auto.id)baseline=advance(baseline);
  }
  const pendingCommands=new Map<string,Entry>();
  const pending=()=>pendingCommands.get(getContext().documentId??'');
  let draftName='',draftType:StyleType='TextStyle',draftParent='',status='',error='',lastWritable=false;
  let styleUsages:Usage[]=[],styleUsageRequest=0;
  let usageController: AbortController | null = null;
  const editable = () => ['Owner', 'Editor'].includes(getContext().documentRole??'');
  const chosen = () => items.find(style => style.id === selectedId);
  const tokens = () => getTokens() ?? [];
  let rows:FieldDraft[]=[];

  function updateDraft(part:ValueDraft, key:'mode'|'direct'|'alias', value:string) {
    if(key==='mode')part.mode=value==='alias'?'alias':'literal';else part[key]=value;
    if(!chosen()){renderFields();publishPanel();return;}
    const row=rows.find(item=>item===part);
    if(row)capture(row.field,()=>rowValue(row),key==='direct'&&!palette[row.field]?500:0);
  }
  function changeTypography(field:string,source:'inherit'|'literal'|'alias',value?:string){
    const row=rows.find(item=>item.field===field);if(!row)return;
    row.active=source!=='inherit';
    if(source==='literal'){row.mode='literal';row.direct=value??row.direct;}
    else if(source==='alias'){row.mode='alias';row.alias=value??row.alias;}
    if(!chosen()){renderFields();publishPanel();return;}
    capture(field,()=>rowValue(row),source==='literal'?350:0);
  }
  function draftPreview(theme:Theme):StyleSample{
    const fields:Record<string,NodePropertyValue>={};
    for(const row of rows)try{
      const value=rowValue(row);
      if(value&&typeof value!=='string')fields[row.field]=value;
    }catch{const saved=projectStyle(chosen())?.fields[row.field];if(saved)fields[row.field]=saved;}
    const draft:DesignStyle={id:selectedId??'draft',name:draftName,type:draftType,basedOnStyleId:draftParent||null,fields};
    const styles=new Map(items.map(item=>[item.id,item]));styles.set(draft.id,draft);
    return resolveStyleSample(draft,styles,new Map(tokens().map(token=>[token.id,token])),theme);
  }
  function renderFields(){models.fields.publish({type:draftType,sample:draftPreview('Light'),parentName:items.find(item=>item.id===draftParent)?.name??'',change:changeTypography,
    rows,tokens:tokens(),invalid:currentInvalid(),updateDraft,
    setActive:(field,active)=>{const row=rows.find(item=>item.field===field);if(row){row.active=active;renderFields();publishPanel();capture(field,()=>rowValue(row),0);}}});}
  let baseline=createStyleDraft(null);
  const drafts=new Map<string,{base:StyleDraft;local:StyleDraft}>();
  const draftKey=()=> (getContext().documentId??'')+':'+(selectedId??'new');
  const snapshot=():StyleDraft=>({name:draftName,type:draftType,parent:draftParent,rows});
  function persistDraft(){
    const local=snapshot();
    if(sameStyleDraft(baseline,local)&&pending()?.auto?.id!==selectedId)drafts.delete(draftKey());
    else drafts.set(draftKey(),{base:structuredClone(baseline),local:structuredClone(local)});
  }
  function restoreDraft(){
    baseline=createStyleDraft(chosen());
    const saved=drafts.get(draftKey());
    const next=saved?rebaseStyleDraft(saved.base,saved.local,baseline):structuredClone(baseline);
    draftName=next.name;draftType=next.type;draftParent=next.parent;rows=next.rows;
    renderFields();
  }
  function buildFields(style:DesignStyle|null|undefined,type:StyleType){
    rows=createStyleDraft(style,type).rows;renderFields();
  }


  function select(id:string){
    finishEdit(true);
    persistDraft();
    selectedId=items.some(item=>item.id===id)?id:null;
    render(true);
    void loadUsages();
  }

  function publishPanel() {
    lastWritable=editable();
    models.panel.publish({items,selectedId,name:draftName,type:draftType,parentId:draftParent,writable:lastWritable,busy:busy||!!pending(),retryVisible:lastWritable&&!!pending()&&!pending()?.running,retry:()=>{const op=pending();if(op)void executeStyleCommand(op);},preview:{Light:draftPreview('Light'),Dark:draftPreview('Dark')},
      error:error||Object.values(currentInvalid())[0]||(Array.from(autoChanges.get(selectedId??'')?.values()??[]).some(change=>change.blocked)?'Стиль изменился другим участником. Проверьте значение и отредактируйте его снова.':''),
      nameError:currentInvalid().name??'',status,
      Fields:models.fields.Component,Usages:models.usage.Component,
      select,
      changeName:value=>{draftName=value;publishPanel();capture('name',()=>{const name=value.trim();if(!name||name.length>256||/[\u0000-\u001f\u007f-\u009f]/.test(name))throw new Error('Введите название стиля.');return name;},500,false);},
      changeType:value=>{draftType=value;draftParent='';buildFields(chosen(),value);publishPanel();},
      changeParent:value=>{draftParent=value;renderFields();publishPanel();capture('parent',()=>value||null,0);},finishEdit,cancelName,save:saveStyle,remove:deleteStyle});
  }
  function render(resetDraft = false) {
    if (resetDraft) {
      restoreDraft();
    } else renderFields();
    publishPanel();
    models.usage.publish({usages:styleUsages,name:id=>items.find(item=>item.id===id)?.name??id,selectLayer});
  }

  function reset() {
    clearTimeout(timer);timer=undefined;autoChanges.clear();invalidFields.clear();drafts.clear(); items = []; selectedId = null; busy = false; tokenSignature = '';
    usageController?.abort(); usageController=null;
    styleUsages = []; styleUsageRequest++;
    error = ''; status = '';
    render(true);
  }

  async function read(base:string,revision:number,signal:AbortSignal,isCurrent:()=>boolean) {
    const all:DesignStyle[]=[];let total:number;
    do {
      const response=requiredRecord(await request(base+'/styles?revision='+revision+'&offset='+all.length+'&limit=100',{},signal,isCurrent));
      if (response.revision !== revision || !Array.isArray(response.items) ||
          typeof response.total!=='number'||!Number.isInteger(response.total) || response.offset !== all.length)
        throw new Error('Некорректный ответ списка стилей.');
      all.push(...response.items.map(style));
      total = response.total;
      if (all.length < total && response.items.length === 0) throw new Error('Неполный список стилей.');
    } while (all.length < total);
    return all;
  }

  function apply(next:DesignStyle[], usagesChanged = false) {
    const nextTokenSignature = JSON.stringify(tokens().map(token =>
      [token.id, token.name, token.type, token.category, token.values]));
    const changed = JSON.stringify(items) !== JSON.stringify(next) ||
      tokenSignature !== nextTokenSignature;
    const previous=JSON.stringify(chosen());
    persistDraft();
    tokenSignature = nextTokenSignature;
    items = next;
    if (selectedId && !items.some(item => item.id === selectedId)) {
      drafts.delete(draftKey());
      selectedId = null;
      usageController?.abort();
      styleUsages = [];
    }
    if (changed || lastWritable !== editable()) render(previous!==JSON.stringify(chosen()));
    if (changed || usagesChanged) refreshSelectedUsages();
  }

  function refreshSelectedUsages() {
    if (selectedId) void loadUsages();
  }

  async function write(endpoint:'upsert-style'|'delete-style',payload:{style?:DesignStyle;styleId?:string},id:string|null=selectedId,auto?:AutoSave){
    const {documentId,revision}=getContext();
    if(!editable()||busy||pending()||!documentId||revision===null)return;
    try{
      let operation:DocumentCommandOperation;
      if(endpoint==='upsert-style'&&payload.style){
        const {style}=payload;
        operation=createDocumentCommand(documentId,endpoint,{expectedRevision:revision,style:{...style,type:styleType(style)==='TextStyle'?0:1,fields:toApiNodeProperties(style.fields)}});
      }else if(endpoint==='delete-style'&&payload.styleId){
        operation=createDocumentCommand(documentId,endpoint,{expectedRevision:revision,styleId:payload.styleId});
      }else throw new TypeError('Некорректная команда стиля');
      const entry:Entry={operation,selection:id,running:false,draftKey:draftKey(),submitted:structuredClone(snapshot()),auto};pendingCommands.set(documentId,entry);await executeStyleCommand(entry);
    }catch(failure){error=errorMessage(failure);publishPanel();}
  }
  async function executeStyleCommand(entry:Entry){
    const doc=entry.operation.documentId,epoch=getContext().navigationEpoch;
    if(entry.running||!editable()||getContext().documentId!==doc||pendingCommands.get(doc)!==entry)return;
    entry.running=true;busy=true;const originSelection=selectedId;error='';status='Сохранение…';publishPanel();
    const active=()=>getContext().documentId===doc&&getContext().navigationEpoch===epoch&&pendingCommands.get(doc)===entry;
    try{
      const result=await entry.operation.execute({request,isCurrent:()=>active()&&editable(),
        synchronize:async confirmation=>{
          const {signal,current}=startRequest();
          const previousUsageRead=usageController;
          persistDraft();
          if(entry.auto)acknowledgeAuto(entry.auto,doc);
          else {
            const stored=drafts.get(entry.draftKey);
            if(stored&&sameStyleDraft(stored.local,entry.submitted))drafts.delete(entry.draftKey);
            if(selectedId===originSelection){selectedId=entry.selection;render(true);}
          }
          const refreshed=await readPages(signal, confirmation.revision);
          if(active()&&!signal.aborted&&refreshed===true&&selectedId===entry.selection&&selectedId!==originSelection&&usageController===previousUsageRead)void loadUsages();
          return active()&&!signal.aborted&&current===getContext().generation&&refreshed===true&&(getContext().revision??-1)>=confirmation.revision;
        }});
      if(result.kind==='confirmed'&&result.synchronization==='synced'){
        if(active())status='Стиль сохранён.';
        if(pendingCommands.get(doc)===entry)pendingCommands.delete(doc);
      }else if(result.kind==='rejected'||result.kind==='conflict'){
        if(active()){
          status='';error=errorMessage(result.error);
          if(entry.auto){
            for(const change of autoChanges.get(entry.auto.id)?.values()??[])change.blocked=true;
            if(result.kind==='conflict'){
              const {signal}=startRequest();
              try{await readPages(signal);}catch{/* Live synchronization remains available. */}
            }
          }
        }
        if(pendingCommands.get(doc)===entry)pendingCommands.delete(doc);
      }else if(active()){status='';error=result.kind==='confirmed'?'Команда подтверждена. Повторите обновление.':'Результат неизвестен. Повторите ту же операцию.';}
    }finally{
      entry.running=false;
      if(getContext().documentId===doc&&getContext().navigationEpoch===epoch){busy=false;render();if(!pending())schedule(0);}
    }
  }

  async function loadUsages() {
    const id = selectedId, doc = getContext().documentId, revision = getContext().revision;
    usageController?.abort();
    const controller=new AbortController(); usageController=controller;
    const generation = ++styleUsageRequest;
    const valid = () => !controller.signal.aborted && generation === styleUsageRequest &&
      id === selectedId && doc === getContext().documentId;
    styleUsages = []; render();
    if (!id || !doc || !Number.isSafeInteger(revision)) return;
    try {
      const found:Usage[]=[];let total:number;
      do {
        const response=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(doc)+'/styles/'+encodeURIComponent(id)+'/usages?revision='+revision+'&offset='+found.length+'&limit=100',{},controller.signal,valid));
        if (response.revision !== revision || response.offset !== found.length ||
            !Array.isArray(response.items)||typeof response.total!=='number')throw new Error('Некорректный ответ использований стиля.');
        found.push(...response.items.map(usage)); total = response.total;
        if (found.length < total && response.items.length === 0) throw new Error('Неполный список использований.');
      } while (found.length < total);
      if (valid()) {
        styleUsages = found;
        render();
      }
    } catch (failure) {
      if (valid()) { error = errorMessage(failure); publishPanel(); }
    }
  }
  function saveStyle() {
    if(chosen()){finishEdit(true);return;}
    try {
      const existing = chosen();
      const name = draftName.trim();
      if (!name || name.length > 256) throw new Error('Введите название стиля.');
      const type=draftType;
      const fields:Record<string,NodePropertyValue>={};
      for (const row of rows) {
        if (!row.active) continue;
        const value = row.mode === 'alias'
          ? (row.alias ? { type: 'token' as const, tokenId: row.alias } : null)
          : literalOf(row.field, row.direct);
        if (!value) throw new Error('Выберите токен для ' + row.label);
        fields[row.field] = value;
      }
      const id = existing?.id ?? crypto.randomUUID();
      write('upsert-style', { style: { id, name, type: type === 'TextStyle' ? 0 : 1,
        fields, basedOnStyleId: draftParent || null } }, id);
    } catch (failure) { error = errorMessage(failure); publishPanel(); }
  }
  function deleteStyle() {
    if (selectedId) void write('delete-style', { styleId: selectedId }, null);
  }
  render(true);
  return { reset, select, clearCommands:()=>{clearTimeout(timer);timer=undefined;autoChanges.clear();invalidFields.clear();pendingCommands.clear();drafts.clear();},discardDocument:(doc:string)=>{if(doc===getContext().documentId){clearTimeout(timer);timer=undefined;autoChanges.clear();invalidFields.clear();}pendingCommands.delete(doc);for(const key of drafts.keys())if(key.startsWith(doc+':'))drafts.delete(key);}, read, apply, refreshSelectedUsages, get items() { return items; } };
}
