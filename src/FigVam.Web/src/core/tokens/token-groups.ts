import {buildResourceFolders,splitResourceName,resourceNameError,resourceNameDiagnostics,resourceInFolder,relativeResourceName,type ResourceFolderNode,type NamedResource} from '../resource-folders';
export type NamedToken=NamedResource;
export type TokenGroup=ResourceFolderNode;
export const tokenSegments=(name:string)=>splitResourceName(name,'tokens');
export const tokenNameError=(name:string,items:readonly NamedToken[],excludeId:string|null=null,explicit:readonly string[]=[])=>resourceNameError(name,items,'tokens',excludeId,explicit);
export const buildTokenGroups=(items:readonly NamedToken[],explicit:readonly string[]=[])=>buildResourceFolders(items,'tokens',explicit);
export const shortTokenName=(name:string,group:readonly string[])=>relativeResourceName(name,'tokens',group);
export function matchesTokenSearch(item: NamedToken, search: string) {
  const q = search.trim().toLowerCase();
  return !q || item.name.toLowerCase().includes(q) || tokenSegments(item.name).join('.').toLowerCase().includes(q);
}
export function filteredTokens<T extends NamedToken, TType>(items: readonly T[], search: string, selectedTypes: ReadonlySet<TType>, typeOf: (item: T) => TType): T[] {
  return items.filter(item => selectedTypes.has(typeOf(item)) && matchesTokenSearch(item, search));
}
export function tokensInGroup<T extends NamedToken>(items:readonly T[],group:readonly string[]):T[]{
  return items.filter(item=>resourceInFolder(item.name,'tokens',group)).sort((a,b)=>a.name.localeCompare(b.name));
}
export function qualifyTokenName(name: string, group: readonly string[]) {
  return group.length && !/[./]/.test(name) ? [...group,name].join('.') : name;
}

export const tokenNameDiagnostics=(items:readonly NamedToken[],explicit:readonly string[]=[])=>resourceNameDiagnostics(items,'tokens',explicit);
