import { t as translate } from "../../i18n/language";
import { useMemo,useState } from 'react';
import { Button } from '../../ui/Button';
import { StatusMessage, InlineError } from '../../ui/Feedback';
import { usageLabels,type Usage,type UsageMode,type UsageSummary } from './catalog';

export interface UsageListProps {
  usages:readonly Usage[];summary:UsageSummary|null;mode:UsageMode;status:string;error:string;
  changeMode(mode:UsageMode):void;navigate(usage:Usage):void;retry():void;goBack?():void;
}
export function ComponentUsageList(p:UsageListProps){
  const [query,setQuery]=useState(''),[kind,setKind]=useState('');
  const groups=useMemo(()=>{
    const result=new Map<string,{name:string;items:Usage[]}>();
    const needle=query.trim().toLocaleLowerCase();
    for(const usage of p.usages){
      if(kind&&usage.kind!==kind)continue;
      if(needle&&![usage.nodeName,usage.pageName,usage.screenName,usage.ownerComponentName,usage.targetName,usage.collectionName,usage.variantName,usageLabels[usage.kind]].some(v=>v?.toLocaleLowerCase().includes(needle)))continue;
      const key=JSON.stringify([usage.pageId,usage.screenId,usage.ownerComponentId]);
      const name=[usage.pageName??translate("Страница"),usage.screenName??translate("Экран"),usage.ownerComponentName].filter(Boolean).join(' / ');
      let group=result.get(key);
      if(!group){group={name,items:[]};result.set(key,group);}
      group.items.push(usage);
    }
    return [...result.entries()];
  },[p.usages,query,kind]);
  return <section aria-label={translate("Использования компонента")}>
    <h4>{translate("Использования")}</h4>
    {p.summary&&<p>{translate("Прямых ссылок: ")}{p.summary.directTotal}{translate(" · Затронутых экранов: ")}{p.summary.affectedScreenCount}</p>}
    <div role="group" aria-label={translate("Вид зависимостей")}>
      <Button type="button" aria-pressed={p.mode==='direct'} onClick={()=>p.changeMode('direct')}>{translate("Прямые")}{p.summary?' ('+p.summary.directTotal+')':''}</Button>
      <Button type="button" aria-pressed={p.mode==='impact'} onClick={()=>p.changeMode('impact')}>{translate("Косвенные")}{p.summary?' ('+p.summary.indirectTotal+')':''}</Button>
    </div>
    {p.mode!=='direct'&&p.mode!=='impact'&&<p role="status">{translate("Зависимости выбранного члена публичного контракта. Выберите «Прямые», чтобы увидеть все ссылки.")}</p>}
    <label>{translate("Поиск использований ")}<input value={query} onChange={e=>setQuery(e.target.value)}/></label>
    <label>{translate("Вид использования ")}<select value={kind} onChange={e=>setKind(e.target.value)}><option value="">{translate("Все виды")}</option>{Object.entries(usageLabels).map(([id,label])=><option key={id} value={id}>{label}</option>)}</select></label>
    <StatusMessage id="component-usages-status">{p.status}</StatusMessage>
    <InlineError id="component-usages-error">{p.error}</InlineError>
    {p.error&&<Button type="button" onClick={p.retry}>{translate("Повторить загрузку использований")}</Button>}
    <div id="component-usages" aria-label={translate("Использования компонента")}>
      {groups.map(([key,group])=><details open key={key}><summary>{group.name} ({group.items.length})</summary>
        <ul>{group.items.map(u=><li key={u.usageKey}>
          <Button type="button" disabled={!u.pageId||!u.screenId} onClick={()=>p.navigate(u)}>{u.nodeName}</Button>
          <small>{[usageLabels[u.kind]??u.kind,u.targetName,u.collectionName,u.variantName].filter(Boolean).join(' · ')}</small>
        </li>)}</ul>
      </details>)}
      {!groups.length&&!p.error&&<p>{query||kind?translate("Нет подходящих использований."):p.status.startsWith(translate("Загрузка"))?translate("Загрузка…"):translate("Использований нет.")}</p>}
    </div>
    {p.goBack&&<Button type="button" onClick={p.goBack}>{translate("Вернуться к предыдущему контексту")}</Button>}
  </section>;
}
