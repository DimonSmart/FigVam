import { useEffect, useRef, useState } from 'react';
import { X, Search } from 'lucide-react';
import { t as translate } from '../../i18n/language';
import { Button } from '../../ui/Button';
import { IconButton } from '../../ui/IconButton';
import { TextInput } from '../../ui/Inputs';
import type { components } from '../../api/schema.generated';
import { errorMessage } from '../../api/decode';

export type SearchMatch=components['schemas']['DocumentSearchMatch'];
export type SearchResponse=components['schemas']['DocumentSearchResponse'];
export interface SearchOptions {query:string;field:string;caseSensitive:boolean;offset:number;revision?:number}
export interface ReplaceOptions {query:string;replacement:string;field:string;caseSensitive:boolean;expectedRevision:number;nodeId?:string}
export interface SearchActions {
  search(options:SearchOptions,signal:AbortSignal):Promise<SearchResponse>;
  replace(options:ReplaceOptions):Promise<number>;
  open(item:SearchMatch):void;
}
const pageSize=30;
export function DocumentSearchPanel({actions,editable,close}:{actions:SearchActions;editable:boolean;close():void}){
  const [query,setQuery]=useState(''),[field,setField]=useState('any'),[caseSensitive,setCaseSensitive]=useState(false),[replacement,setReplacement]=useState('');
  const [result,setResult]=useState<SearchResponse|null>(null),[busy,setBusy]=useState(false),[error,setError]=useState(''),[status,setStatus]=useState('');
  const request=useRef<AbortController|null>(null);
  useEffect(()=>()=>request.current?.abort(),[]);
  function invalidate(){request.current?.abort();request.current=null;setResult(null);setBusy(false);setError('');setStatus('');}
  async function search(offset=0,pinned?:number){
    if(!query)return;
    request.current?.abort();const controller=new AbortController();request.current=controller;setBusy(true);setError('');
    try{const response=await actions.search({query,field,caseSensitive,offset,revision:pinned},controller.signal);if(!controller.signal.aborted)setResult(response);}
    catch(e){if(!controller.signal.aborted){setResult(null);setError(errorMessage(e));}}
    finally{if(request.current===controller){request.current=null;setBusy(false);}}
  }
  async function replace(nodeId?:string){
    if(!result||busy||!editable||!['text','name'].includes(field))return;
    setBusy(true);setError('');setStatus('');
    try{const count=await actions.replace({query,replacement,field,caseSensitive,expectedRevision:Number(result.revision),nodeId});setStatus(translate('Изменено элементов: {0}',count));setResult(null);await search();}
    catch(e){setError(errorMessage(e));setResult(null);setBusy(false);}
  }
  const replaceMode=editable&&['name','text'].includes(field);
  return <section className="document-operation-panel version-history-panel document-search-panel" role="dialog" aria-labelledby="document-search-title">
    <div className="operation-panel-header"><h2 id="document-search-title">{translate('Поиск и замена')}</h2><IconButton icon={X} label={translate('Закрыть поиск')} onClick={close}/></div>
    <form onSubmit={e=>{e.preventDefault();setStatus('');void search();}}>
      <label>{translate('Искать')}<TextInput id="document-search-query" aria-label={translate('Искать')} autoFocus disabled={busy} value={query} maxLength={256} onChange={e=>{setQuery(e.currentTarget.value);invalidate();}}/></label>
      <label>{translate('Поле')}<select aria-label={translate('Поле')} disabled={busy} value={field} onChange={e=>{setField(e.currentTarget.value);invalidate();}}>
        {([['any','Все поля'],['name','Имя'],['text','Текст'],['kind','Тип'],['tag','Семантический ключ'],['token','Дизайн-токен']] as const).map(([v,label])=><option key={v} value={v}>{translate(label)}</option>)}
      </select></label>
      <label><input type="checkbox" disabled={busy} checked={caseSensitive} onChange={e=>{setCaseSensitive(e.currentTarget.checked);invalidate();}}/>{translate('Учитывать регистр')}</label>
      <Button type="submit" disabled={!query||busy}><Search size={14} aria-hidden="true"/>{translate('Найти')}</Button>
    </form>
    {replaceMode&&<div className="document-search-replace"><label>{translate('Заменить на')}<TextInput aria-label={translate('Заменить на')} disabled={busy} value={replacement} maxLength={4096} onChange={e=>setReplacement(e.currentTarget.value)}/></label>
      <Button disabled={busy||!result||!result.replaceableTotal} onClick={()=>void replace()}>{translate('Заменить все ({0})',result?.replaceableTotal??0)}</Button></div>}
    {error&&<p role="alert">{error}</p>}{status&&<p role="status">{status}</p>}
    {result&&<><p role="status">{translate('Совпадений: {0} · Доступно для замены: {1}',result.total,result.replaceableTotal)}</p>
      <ul className="document-search-results">{result.items.map((item,index)=><li key={item.nodeId+':'+item.field+':'+item.property+':'+(item.variantId??'')+':'+index}>
        <Button className="document-search-result" disabled={!item.screenId||!item.pageId} onClick={()=>{actions.open(item);close();}}>
          <strong>{item.name} · {item.kind}</strong><small>{[item.pageName,item.screenName,item.componentName,item.variantName].filter(Boolean).join(' / ')}</small><span>{item.property}: {item.excerpt}</span>
        </Button>
        {replaceMode&&item.replaceable&&<Button disabled={busy} onClick={()=>void replace(item.nodeId)}>{translate('Заменить в элементе')}</Button>}
      </li>)}</ul>
      <div className="operation-panel-actions"><Button disabled={busy||Number(result.offset)===0} onClick={()=>void search(Math.max(0,Number(result.offset)-pageSize),Number(result.revision))}>{translate('Назад')}</Button><Button disabled={busy||Number(result.offset)+pageSize>=Number(result.total)} onClick={()=>void search(Number(result.offset)+pageSize,Number(result.revision))}>{translate('Далее')}</Button></div>
    </>}
  </section>;
}
