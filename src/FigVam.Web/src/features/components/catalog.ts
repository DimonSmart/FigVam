import { t as translate } from "../../i18n/language";
import { array, page, requiredRecord, text } from '../../api/decode';
import type { components } from '../../api/schema.generated';

type Schema = components['schemas'];
export interface Summary { id: string; name: string; templateKind: string | null; visualKey:string; libraryName?:string; libraryVersion?:string }
export type Filter = 'all' | 'ordinary' | 'template';
export type ViewMode = 'list' | 'grid';
export type Detail = Schema['ComponentDefinition'];
export type Usage = Schema['ComponentUsageReference'];
export interface UsageSummary {directTotal:number;indirectTotal:number;affectedScreenCount:number}
export type UsageMode = 'direct'|'impact'|`parameter:${string}`|`variant:${string}`|`slot:${string}`|`role:${string}`;
export function readUsageSummary(value:unknown):UsageSummary {
  const obj=requiredRecord(value);
  function count(v:unknown){if(typeof v!=='number'||!Number.isSafeInteger(v)||v<0)throw new TypeError(translate("Некорректное число использований."));return v;}
  return {directTotal:count(obj.directTotal),indirectTotal:count(obj.indirectTotal),affectedScreenCount:count(obj.affectedScreenCount)};
}
export const usageLabels:Readonly<Record<string,string>>={
  Instance:translate("Экземпляр"),NestedInstance:translate("Вложенный экземпляр"),CollectionItem:translate("Элемент коллекции"),
  CollectionGroupHeader:translate("Заголовок группы коллекции"),CollectionEmptyView:translate("Пустая коллекция"),
  TabHeaderTemplate:translate("Шаблон заголовков вкладок"),TabItemTemplate:translate("Шаблон вкладки"),
  ControlFullTemplate:translate("Полный шаблон контрола"),ControlPartTemplate:translate("Часть контрола")
};
export interface Group { name: string; path: string; groups: Group[]; items: Summary[] }
export const parameterTypes = ['Text', 'Asset', 'Bool', 'Number', 'TokenReference', 'Enum', 'StyleReference'];
export const variantKinds = ['Default', 'Hover', 'Disabled', 'Selected', 'Custom'];

export function summary(value: unknown): Summary {
  const obj = requiredRecord(value);
  return { id: text(obj.id), name: text(obj.name),
    templateKind: typeof obj.templateKind==='string'?obj.templateKind:obj.controlTemplate == null ? null : text(requiredRecord(obj.controlTemplate).controlKind),
    visualKey: typeof obj.visualKey==='string'?obj.visualKey:'',
    ...(typeof obj.libraryVersion==='string'?{libraryVersion:obj.libraryVersion,libraryName:typeof obj.libraryName==='string'?obj.libraryName:''}:{}) };
}
export function detail(value: unknown): Detail {
  const obj = requiredRecord(requiredRecord(value).component);
  summary(obj);
  text(obj.description);
  text(obj.rootNodeId);
  array(obj.parameters, requiredRecord);
  array(obj.slots, requiredRecord);
  array(obj.variants, requiredRecord);
  return obj as unknown as Detail;
}
export function usage(value: unknown): Usage {
  const obj = requiredRecord(value);
  const nullable=(v:unknown)=>v==null?null:text(v);
  return {usageKey:text(obj.usageKey),definitionId:text(obj.definitionId),kind:text(obj.kind),nodeId:text(obj.nodeId),
    nodeName:text(obj.nodeName),pageId:nullable(obj.pageId),pageName:nullable(obj.pageName),screenId:nullable(obj.screenId),screenName:nullable(obj.screenName),
    ownerComponentId:nullable(obj.ownerComponentId),ownerComponentName:nullable(obj.ownerComponentName),
    variantId:nullable(obj.variantId),variantName:nullable(obj.variantName),targetKey:nullable(obj.targetKey),targetName:nullable(obj.targetName),
    collectionId:nullable(obj.collectionId),collectionName:nullable(obj.collectionName),chain:array(obj.chain,text)};
}
export const readCatalog = (value: unknown) => page(value, summary);
export function mergeCatalog(previous: readonly Summary[], next: readonly Summary[]): Summary[] {
  return [...new Map([...previous, ...next].map(item => [item.id, item])).values()];
}
export function matchesFilter(item: Summary, filter: Filter): boolean {
  return filter === 'all' || (filter === 'template' ? item.templateKind !== null : item.templateKind === null);
}
export function leafName(name: string): string {
  return name.split('/').at(-1)?.trim() || name;
}
const compare = (a: string, b: string) => a.localeCompare(b, undefined, { sensitivity: 'base' }) || a.localeCompare(b);
export function groupCatalog(items: readonly Summary[], filter: Filter): Group {
  const root: Group = { name: '', path: '', groups: [], items: [] };
  for (const item of items) {
    if (!matchesFilter(item, filter)) continue;
    const names = item.name.split('/').slice(0, -1).map(s => s.trim()).filter(Boolean);
    let group = root;
    for (const name of names) {
      let next = group.groups.find(g => g.name === name);
      if (!next) { next = { name, path: group.path + '/' + name, groups: [], items: [] }; group.groups.push(next); }
      group = next;
    }
    group.items.push(item);
  }
  function sort(group: Group) {
    group.groups.sort((a,b) => compare(a.name,b.name));
    group.items.sort((a,b) => compare(leafName(a.name),leafName(b.name)) || compare(a.id,b.id));
    group.groups.forEach(sort);
  }
  sort(root);
  return root;
}
export function enumLabel(value: number, labels: readonly string[]): string {
  return labels[value] ? translate(labels[value]!) : translate("Неизвестный тип");
}
export type ResourceName = (kind: 'asset' | 'token' | 'style', id: string) => string | undefined;
export function displayValue(value: Schema['ComponentValue'], resourceName: ResourceName): string {
  if ('assetId' in value) return resourceName('asset', value.assetId) ?? translate("Ресурс недоступен");
  if ('tokenId' in value) return resourceName('token', value.tokenId) ?? translate("Токен недоступен");
  if ('styleId' in value) return resourceName('style', value.styleId) ?? translate("Стиль недоступен");
  if ('value' in value) return typeof value.value === 'boolean' ? (value.value ? translate("Да") : translate("Нет")) : String(value.value);
  return translate("Значение недоступно");
}
