import { t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import {useEffect,useState} from 'react';
import {Button} from '../../ui/Button';
import {page,errorMessage,requiredRecord} from '../../api/decode';
import type {ApiClient} from '../../api/api-client';
import type {components} from '../../api/schema.generated';
import {detail,readCatalog,usage,usageLabels,leafName,type Detail,type Summary,type Usage} from './catalog';
type S=components['schemas'];
export type ContractEdit=S['ComponentContractEdit'];
export type LifecycleMode='rename'|'group'|'description'|'replace'|'delete';
type Mapping=Record<string,string>;
type Member={id:string;name:string};
type Props={findUsages():void;source:Detail;mode:LifecycleMode;context:{documentId:string;revision:number};request:ApiClient;editable:boolean;edit(edit:ContractEdit,revision:number):boolean;close():void};
function compatible(a:S['ComponentParameter'],b:S['ComponentParameter']){
  return a.type===b.type&&a.tokenType===b.tokenType&&a.tokenCategory===b.tokenCategory&&a.styleType===b.styleType&&
    (a.enumValues??[]).every(v=>b.enumValues?.includes(v));
}
function propose<T extends Member>(from:T[],to:T[],match:(a:T,b:T)=>boolean):Mapping{
  const result:Mapping={};
  for(const a of from){const matches=to.filter(b=>a.name===b.name&&match(a,b));if(matches.length===1&&matches[0]&&!Object.values(result).includes(matches[0].id))result[a.id]=matches[0].id;}
  return result;
}
function MappingFields<T extends Member>(p:{label:string;from:T[];to:T[];mapping:Mapping;set(value:Mapping):void;match(a:T,b:T):boolean}){
  return <fieldset><legend>{p.label}</legend>{p.from.map(a=><label key={a.id}>{a.name}<select value={p.mapping[a.id]??''} onChange={e=>{
    const next={...p.mapping};if(e.target.value)next[a.id]=e.target.value;else delete next[a.id];p.set(next);
  }}><option value="">{translate("Не сопоставлен")}</option>{p.to.filter(b=>p.match(a,b)).map(b=><option key={b.id} value={b.id} disabled={Object.entries(p.mapping).some(([id,value])=>id!==a.id&&value===b.id)}>{b.name}</option>)}</select></label>)}</fieldset>;
}
export function ComponentLifecyclePanel(p:Props){
  const [name,setName]=useState(p.mode==='group'?p.source.name.split('/').slice(0,-1).join('/').trim():p.source.name),[description,setDescription]=useState(p.source.description);
  const [catalog,setCatalog]=useState<Summary[]>([]),[references,setReferences]=useState<Usage[]>([]),[loaded,setLoaded]=useState(false),[error,setError]=useState('');
  const [targetId,setTargetId]=useState(''),[target,setTarget]=useState<Detail|null>(null),[parameters,setParameters]=useState<Mapping>({}),[slots,setSlots]=useState<Mapping>({}),[variants,setVariants]=useState<Mapping>({});
  const [validation,setValidation]=useState<{key:string;compatible:boolean;message:string}|null>(null),[checking,setChecking]=useState(false);
  const [action,setAction]=useState(p.mode==='delete'?'delete-definition':'replace-usages'),[selected,setSelected]=useState<string[]|null>(null);
  const {documentId,revision}=p.context,base='/api/v1/documents/'+encodeURIComponent(documentId)+'/components';
  const lifecycle=p.mode==='replace'||p.mode==='delete';
  useEffect(()=>{
    if(!lifecycle)return;
    const controller=new AbortController(),active=()=>!controller.signal.aborted;
    async function read(){
      try{
        let items:Usage[]=[],total=0;
        do{const result=page(await p.request(base+'/'+encodeURIComponent(p.source.id)+'/references?revision='+revision+'&mode=direct&offset='+items.length+'&limit=100',{},controller.signal,active),usage);total=result.total;if(!result.items.length&&items.length<total)throw Error(translate("Неполный список использований."));items.push(...result.items);}while(items.length<total&&active());
        if(!active())return;setReferences(items);
        let definitions:Summary[]=[],count=0;
        do{const result=readCatalog(await p.request(base+'/catalog?revision='+revision+'&offset='+definitions.length+'&limit=100',{},controller.signal,active));count=result.total;if(!result.items.length&&definitions.length<count)throw Error(translate("Неполный каталог."));definitions.push(...result.items);}while(definitions.length<count&&active());
        if(active()){setCatalog(definitions.filter(c=>c.id!==p.source.id));setLoaded(true);}
      }catch(e){if(active())setError(errorMessage(e));}
    }
    void read();return()=>controller.abort();
  },[p.request,p.source.id,base,revision,lifecycle]);
  useEffect(()=>{
    setTarget(null);if(!targetId)return;
    const controller=new AbortController(),active=()=>!controller.signal.aborted;
    void p.request(base+'/'+encodeURIComponent(targetId)+'?revision='+revision,{},controller.signal,active).then(v=>{
      if(!active())return;const t=detail(v);setTarget(t);setParameters(propose(p.source.parameters,t.parameters,compatible));setSlots(propose(p.source.slots,t.slots,()=>true));setVariants(propose(p.source.variants,t.variants,(a,b)=>a.kind===b.kind));
    }).catch(e=>{if(active())setError(errorMessage(e));});
    return()=>controller.abort();
  },[p.request,p.source,base,revision,targetId]);
  const replace=action==='replace-usages'||action==='replace-and-delete';
  const resetting=action==='reset-template-usages';
  const templates=references.filter(u=>!u.usageKey.startsWith('instance:'));
  const resetKeys=selected===null?templates.map(u=>u.usageKey):selected.filter(k=>templates.some(u=>u.usageKey===k));
  const count=resetting?resetKeys.length:selected?.length??references.length;
  const hasTemplates=references.some(u=>!u.usageKey.startsWith('instance:'));
  function command():ContractEdit{
    let edit:ContractEdit;
    if(!lifecycle){const fullName=p.mode==='group'?(name.trim()?name.trim().replace(/\s*\/+\s*$/,'')+' / '+leafName(p.source.name):leafName(p.source.name)):name.trim();
      edit={action:'metadata',definitionId:p.source.id,name:fullName,description};}
    else {edit={action,definitionId:p.source.id,...(resetting?{usageKeys:resetKeys}:action==='replace-usages'&&selected!==null?{usageKeys:selected}:{}),...(replace&&target?{replacement:{definitionId:target.id,parameterIds:parameters,slotIds:slots,variantIds:variants}}:{})};}
    return edit;
  }
  const validationKey=JSON.stringify(command());
  const [checkController,setCheckController]=useState<AbortController|null>(null);
  useEffect(()=>()=>checkController?.abort(),[checkController]);
  async function check(){
    checkController?.abort();const controller=new AbortController();setCheckController(controller);
    setChecking(true);setError('');setValidation(null);
    try{const response=requiredRecord(await p.request(base+'/'+encodeURIComponent(p.source.id)+'/validate-lifecycle?revision='+revision,{method:'POST',body:validationKey},controller.signal,()=>!controller.signal.aborted));
      if(controller.signal.aborted)return;
      const diagnostic=response.diagnostic?requiredRecord(response.diagnostic):null;
      setValidation({key:validationKey,compatible:response.compatible===true,message:typeof diagnostic?.message==='string'?diagnostic.message:''});
    }catch(e){if(!controller.signal.aborted)setError(errorMessage(e));}finally{if(!controller.signal.aborted)setChecking(false);}
  }
  function submit(){if(p.edit(command(),revision))p.close();else setError(translate("Не удалось начать изменение. Проверьте текущую ревизию и права."));}
  const title={rename:translate("Переименовать компонент"),group:translate("Переместить в группу"),description:translate("Изменить описание"),replace:translate("Заменить использования"),delete:translate("Удалить компонент")}[p.mode];
  const valid=!lifecycle?(p.mode==='group'||!!name.trim()):loaded&&(!replace||!!target&&count>0)&&(action!=='delete-definition'||references.length===0)&&(action!=='detach-and-delete'||!hasTemplates)&&(!resetting||resetKeys.length>0);
  return <section className="component-lifecycle" aria-label={title}><h3>{title}</h3><p>{p.source.name}</p>
    {!lifecycle&&<>{p.mode!=='description'&&<label>{p.mode==='group'?translate("Путь группы"):translate("Название")}<input value={name} onChange={e=>setName(e.target.value)} maxLength={256}/></label>}{p.mode==='description'&&<label>{translate("Описание")}<textarea value={description} onChange={e=>setDescription(e.target.value)} maxLength={4096}/></label>}</>}
    {lifecycle&&<>{!loaded&&<p role="status">{translate("Загрузка использований…")}</p>}{loaded&&<>
      <p>{translate("Прямых ссылок: ")}{references.length}{translate(". Исходное визуальное дерево сохраняется при удалении определения.")}</p>
      <ul>{[...new Set(references.map(u=>u.kind))].map(kind=><li key={kind}>{usageLabels[kind]??kind}: {references.filter(u=>u.kind===kind).length}</li>)}</ul>
      <Button type="button" onClick={p.findUsages}>{translate("Просмотреть использования")}</Button>
      {p.mode==='delete'&&<label>{translate("Действие")}<select value={action} onChange={e=>{setAction(e.target.value);setSelected(null);}}>
        <option value="delete-definition" disabled={references.length>0}>{translate("Удалить определение")}</option>
        <option value="replace-and-delete" disabled={!references.length}>{translate("Заменить все и удалить")}</option>
        <option value="detach-and-delete" disabled={hasTemplates||!references.length}>{translate("Отсоединить все и удалить")}</option>
        <option value="reset-template-usages" disabled={!hasTemplates}>{translate("Вернуть стандартное оформление шаблонов")}</option>
      </select></label>}
      {resetting&&<fieldset><legend>{translate("Ссылки для сброса (")}{count})</legend><p role="status">{translate("Локальные параметры и состояния выбранных шаблонов будут сброшены. Определение и обычные экземпляры останутся.")}</p>{templates.map(u=><label key={u.usageKey}><input type="checkbox" checked={resetKeys.includes(u.usageKey)} onChange={e=>setSelected(e.target.checked?[...resetKeys,u.usageKey]:resetKeys.filter(k=>k!==u.usageKey))}/>{[u.pageName,u.screenName,u.nodeName,usageLabels[u.kind],u.targetName].filter(Boolean).join(' / ')}</label>)}</fieldset>}
      {hasTemplates&&p.mode==='delete'&&<p>{translate("Для отсоединения сначала переназначьте шаблоны контролов. Можно заменить все ссылки совместимым компонентом.")}</p>}
      {p.mode==='replace'&&<fieldset><legend>{translate("Область замены (")}{count})</legend><label><input type="checkbox" checked={selected===null} onChange={e=>setSelected(e.target.checked?null:[])}/>{translate("Все использования")}</label>
        {selected!==null&&references.map(u=><label key={u.usageKey}><input type="checkbox" checked={selected.includes(u.usageKey)} onChange={e=>setSelected(e.target.checked?[...selected,u.usageKey]:selected.filter(k=>k!==u.usageKey))}/>{[u.pageName,u.screenName,u.nodeName,usageLabels[u.kind],u.targetName].filter(Boolean).join(' / ')}</label>)}
      </fieldset>}
      {replace&&<><label>{translate("Новый компонент")}<select value={targetId} onChange={e=>setTargetId(e.target.value)}><option value="">{translate("Выберите компонент")}</option>{catalog.map(c=><option key={c.id} value={c.id}>{c.name}</option>)}</select></label>
        {target&&<><MappingFields label={translate("Параметры")} from={p.source.parameters} to={target.parameters} mapping={parameters} set={setParameters} match={compatible}/><MappingFields label={translate("Варианты")} from={p.source.variants} to={target.variants} mapping={variants} set={setVariants} match={(a,b)=>a.kind===b.kind}/><MappingFields label={translate("Слоты")} from={p.source.slots} to={target.slots} mapping={slots} set={setSlots} match={()=>true}/><p>{translate("Несопоставленные используемые параметры, варианты и слоты блокируют операцию. Сервер проверит совместимость всех ссылок.")}</p></>}
      </>}
    </>}</>}
    {error&&<p role="alert">{error}</p>}
    {lifecycle&&<><Button type="button" disabled={!valid||checking} onClick={()=>void check()}>{translate("Проверить совместимость")}</Button>
      {validation?.key===validationKey&&<p role="status">{validation.compatible?translate("Операция совместима."):validation.message||translate("Операция несовместима.")}</p>}</>}
    <Button type="button" disabled={!p.editable||!valid||lifecycle&&(checking||validation?.key!==validationKey||!validation.compatible)} onClick={async()=>{if(!lifecycle||await requestConfirmation(resetting?translate("Сбросить выбранные шаблоны и их индивидуальное оформление?"):translate("Подтвердить операцию над компонентом?"),{action:resetting?translate("Сбросить"):translate("Подтвердить")}))submit();}}>{translate("Подтвердить")}</Button>
    <Button type="button" onClick={p.close}>{translate("Отмена")}</Button>
  </section>;
}
