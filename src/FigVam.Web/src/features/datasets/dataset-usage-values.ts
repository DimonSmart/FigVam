import { t as translate } from "../../i18n/language";
import type { DatasetUsage } from './datasets';
import { usageIssue, type Parsed, type BindingShape } from './dataset-values';

export type UsageStatus='ok'|'issue'|'unchecked';
export type UsageEntry={usage:DatasetUsage;index:number;status:UsageStatus;message:string;kindLabel:string;target:string;source:string};
export type UsageGroup={key:string;nodeName:string;location:string;entries:UsageEntry[]};
const kinds:Record<string,string>={
  DataBinding:translate("Привязка свойства"),Collection:translate("Источник коллекции"),ItemBinding:translate("Привязка записи"),
  ItemKey:translate("Ключ записи"),SearchField:translate("Поиск"),SortField:translate("Сортировка"),GroupField:translate("Группировка"),
  ComponentParameterBinding:translate("Параметр компонента"),PrototypeBinding:translate("Привязка прототипа"),
  CollectionFilter:translate("Фильтр коллекции"),SelectDataset:translate("Выбор датасета"),Scenario:translate("Сценарий")
};
export function bindingPath(binding:BindingShape,root='$'):string{
  return root+binding.path.map(s=>{
    if(s.type==='index')return '['+String(s.index)+']';
    if(s.type==='property'&&typeof s.name==='string')return /^[a-zA-Z_$][\w$]*$/.test(s.name)?'.'+s.name:'['+JSON.stringify(s.name)+']';
    return '[?]';
  }).join('');
}
function sourceLabel(usage:DatasetUsage):string{
  if(!usage.binding)return '—';
  return usage.itemSource?bindingPath(usage.itemSource)+'[*]'+bindingPath(usage.binding,''):bindingPath(usage.binding);
}
function targetLabel(usage:DatasetUsage):string{
  if(usage.kind==='ComponentParameterBinding'&&usage.property?.startsWith('parameter:'))return 'ID '+usage.property.slice('parameter:'.length);
  return usage.property??(usage.scenarioId?'ID '+usage.scenarioId:'—');
}
export function usageEntries(usages:readonly DatasetUsage[],parsed:Parsed,isDraft:boolean):UsageEntry[]{
  return usages.map((usage,index)=>{
    let status:UsageStatus='unchecked',message=translate("Для этой связи нет проверяемого пути.");
    if(isDraft){
      if(!parsed.valid)message=translate("Черновик содержит ошибки JSON; проверка невозможна.");
      else if(usage.binding){
        const issue=usageIssue(parsed.value,usage.binding,usage.itemSource);
        status=issue?'issue':'ok';message=issue??translate("Путь совместим с черновиком.");
      }
    }else if(usage.diagnostic){status='issue';message=usage.diagnostic.message;}
    else if(usage.binding){status='ok';message=translate("Путь совместим с сохранённой фикстурой.");}
    return {usage,index,status,message,kindLabel:Object.hasOwn(kinds,usage.kind)?kinds[usage.kind]!:usage.kind,target:targetLabel(usage),source:sourceLabel(usage)};
  });
}
export function groupUsages(entries:readonly UsageEntry[]):UsageGroup[]{
  const groups=new Map<string,UsageGroup>();
  for(const entry of entries){
    const u=entry.usage,key=JSON.stringify([u.pageId,u.screenId,u.ownerComponentId,u.nodeId]);
    let group=groups.get(key);
    if(!group){
      group={key,nodeName:u.nodeName,location:[u.pageName,u.screenName,u.ownerComponentName].filter(Boolean).join(' / ')||translate("Вне экрана"),entries:[]};
      groups.set(key,group);
    }
    group.entries.push(entry);
  }
  return [...groups.values()].sort((a,b)=>a.location.localeCompare(b.location)||a.nodeName.localeCompare(b.nodeName));
}
export type UsageFilter='all'|UsageStatus;
export function filterUsageGroups(groups:readonly UsageGroup[],query:string,filter:UsageFilter):UsageGroup[]{
  const q=query.trim().toLocaleLowerCase();
  return groups.flatMap(group=>{
    const groupMatch=!q||[group.nodeName,group.location].join(' ').toLocaleLowerCase().includes(q);
    const entries=group.entries.filter(e=>(filter==='all'||e.status===filter)&&(groupMatch||[e.kindLabel,e.usage.kind,e.target,e.source,e.message,e.usage.property,e.usage.scenarioId].join(' ').toLocaleLowerCase().includes(q)));
    return entries.length?[{...group,entries}]:[];
  });
}
