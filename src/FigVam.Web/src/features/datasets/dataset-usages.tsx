import { t as translate } from "../../i18n/language";
import { useMemo, useState } from 'react';
import { ArrowUpRight, Check, ChevronDown, ChevronRight, CircleAlert, CircleHelp } from 'lucide-react';
import { IconButton } from '../../ui/IconButton';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import { InlineError } from '../../ui/Feedback';
import type { DatasetUsage, State } from './datasets';
import type { Parsed } from './dataset-values';
import { usageEntries, groupUsages, filterUsageGroups, type UsageEntry, type UsageFilter } from './dataset-usage-values';

function UsageStatus({entry}:{entry:UsageEntry}){
  const Icon=entry.status==='issue'?CircleAlert:entry.status==='ok'?Check:CircleHelp;
  const label=entry.status==='issue'?translate("Проблема"):entry.status==='ok'?translate("Совместимо"):translate("Не проверено");
  return <span className={'dataset-usage-status dataset-usage-'+entry.status} title={entry.message} aria-label={label}><Icon size={14} aria-hidden="true"/>{entry.status!=='ok'&&<span>{label}</span>}</span>;
}
export function DatasetUsages({state,parsed,busy,openUsage}:{state:State;parsed:Parsed;busy:boolean;openUsage(usage:DatasetUsage):void}){
  const [query,setQuery]=useState(''),[filter,setFilter]=useState<UsageFilter>('all'),[collapsed,setCollapsed]=useState<Set<string>>(new Set());
  const entries=useMemo(()=>usageEntries(state.usages,parsed,!!state.draft),[state.usages,parsed,!!state.draft]);
  const groups=useMemo(()=>groupUsages(entries),[entries]);
  const visible=useMemo(()=>filterUsageGroups(groups,query,filter),[groups,query,filter]);
  const issues=entries.filter(e=>e.status==='issue').length,unchecked=entries.filter(e=>e.status==='unchecked').length;
  const visibleCount=visible.reduce((n,g)=>n+g.entries.length,0);
  function toggle(key:string){setCollapsed(prev=>{const next=new Set(prev);if(next.has(key))next.delete(key);else next.add(key);return next;});}
  return <section className="dataset-usage-inspector">
    <div className="dataset-usage-heading"><h3>{translate("Использования (")}{entries.length})</h3><span>{groups.length}{translate(" элементов")}</span><span className="dataset-usage-basis">{state.draft?translate("Локальный черновик"):translate("Сохранённая фикстура")}</span></div>
    {state.usageError?<InlineError>{state.usageError}</InlineError>:!state.usagesLoaded?<p role="status">{translate("Загрузка связей…")}</p>:!entries.length?<p>{translate("Датасет не используется.")}</p>:<>
      <div className="dataset-usage-summary" aria-label={translate("Сводка проверки")}>
        <span className="dataset-usage-ok"><Check size={14}/>{translate(" Совместимо: ")}{entries.length-issues-unchecked}</span>
        <span className={issues?'dataset-usage-issue':''}><CircleAlert size={14}/>{translate(" Проблемы: ")}{issues}</span>
        <span className="dataset-usage-unchecked"><CircleHelp size={14}/>{translate(" Не проверено: ")}{unchecked}</span>
      </div>
      {state.draft&&!parsed.valid&&<InlineError>{translate("Исправьте JSON, чтобы проверить связи по черновику.")}</InlineError>}
      <div className="dataset-toolbar dataset-usage-toolbar"><TextInput aria-label={translate("Поиск связей")} placeholder={translate("Поиск элемента, поля или пути…")} value={query} onChange={e=>setQuery(e.currentTarget.value)}/>
        <select aria-label={translate("Фильтр связей")} value={filter} onChange={e=>setFilter(e.currentTarget.value as UsageFilter)}><option value="all">{translate("Все связи")}</option><option value="issue">{translate("Только проблемы")}</option><option value="unchecked">{translate("Не проверено")}</option><option value="ok">{translate("Совместимые")}</option></select>
        <Button onClick={()=>setCollapsed(new Set())}>{translate("Развернуть все")}</Button><Button onClick={()=>setCollapsed(new Set(groups.map(g=>g.key)))}>{translate("Свернуть все")}</Button>
        <small aria-live="polite">{visibleCount}{translate(" из ")}{entries.length}</small>
      </div>
      <div className="dataset-usage-scroll">
        <div className="dataset-usage-columns dataset-usage-grid"><span>{translate("Использование")}</span><span>{translate("Поле / параметр")}</span><span>{translate("Путь в датасете")}</span><span>{translate("Проверка")}</span></div>
        {!visible.length?<p className="dataset-empty">{translate("Нет связей, соответствующих фильтру.")}</p>:visible.map(group=>{
          const open=!collapsed.has(group.key),first=group.entries[0]!,problems=group.entries.filter(e=>e.status==='issue').length;
          return <section key={group.key} className="dataset-usage-group">
            <div className="dataset-usage-group-header">
              <button type="button" className="dataset-usage-toggle" aria-expanded={open} aria-label={(open?translate("Свернуть "):translate("Развернуть "))+group.nodeName} onClick={()=>toggle(group.key)}>{open?<ChevronDown size={16}/>:<ChevronRight size={16}/>}<strong title={group.nodeName}>{group.nodeName}</strong></button>
              <small title={group.location} className="dataset-usage-location">{group.location}</small>
              <span className="dataset-usage-count">{group.entries.length}{translate(" связей")}{problems>0&&<span className="dataset-usage-issue"> · {problems}{translate(" проблем")}</span>}</span>
              <IconButton className="dataset-usage-navigate" icon={ArrowUpRight} label={translate("Перейти к элементу: ")+group.nodeName} disabled={!first.usage.pageId||!first.usage.screenId||busy} title={first.usage.pageId&&first.usage.screenId?translate("Перейти к элементу"):translate("Элемент вне экрана; переход недоступен")} onClick={()=>openUsage(first.usage)}/>
            </div>
            {open&&<ul className="dataset-usage-list">{group.entries.map(entry=><li className="dataset-usage-row" key={entry.index}>
              <div className="dataset-usage-grid"><span title={entry.usage.kind}>{entry.kindLabel}</span><span title={entry.usage.property??entry.usage.scenarioId??entry.target}>{entry.target}</span><code title={entry.source}>{entry.source}</code><UsageStatus entry={entry}/></div>
              {entry.status==='issue'&&<p className="dataset-usage-diagnostic">{entry.message}</p>}
            </li>)}</ul>}
          </section>;
        })}
      </div>
    </>}
  </section>;
}
