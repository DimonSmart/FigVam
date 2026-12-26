import { t as translate } from "../i18n/language";
export type ResourceKind='tokens'|'images';
export interface NamedResource {id:string;name:string}
export interface ResourceFolderNode {segments:string[];count:number;children:Map<string,ResourceFolderNode>}
export interface FolderEdit {action:'create'|'rename'|'move-folder'|'delete'|'move-resources';source?:string;destination?:string;resourceIds?:string[];promote?:boolean}
export const splitResourceName=(name:string,kind:ResourceKind)=>String(name).split(kind==='tokens'?/[./]/:/\//);
export const folderKey=(parts:readonly string[])=>JSON.stringify(parts.map(p=>p.toLowerCase()));
export const pathSegments=(path:string)=>path?path.split('/'):[];
export const folderPath=(parts:readonly string[])=>parts.join('/');
export const resourceParent=(name:string,kind:ResourceKind)=>splitResourceName(name,kind).slice(0,-1);
export const resourceLeaf=(name:string,kind:ResourceKind)=>splitResourceName(name,kind).at(-1)??'';
export const movedResourceName=(name:string,kind:ResourceKind,destination:readonly string[])=>[...destination,resourceLeaf(name,kind)].join(kind==='tokens'&&!name.includes('/')?'.':'/');
export const sameFolder=(a:readonly string[],b:readonly string[])=>folderKey(a)===folderKey(b);
export const within=(parts:readonly string[],parent:readonly string[])=>parent.length<=parts.length&&parent.every((p,i)=>p.toLowerCase()===parts[i]?.toLowerCase());
export const resourceInFolder=(name:string,kind:ResourceKind,parts:readonly string[])=>within(resourceParent(name,kind),parts);
export function relativeResourceName(name:string,kind:ResourceKind,parts:readonly string[]):string{
  if(!parts.length||!resourceInFolder(name,kind,parts))return name;
  // Retain original separators in mixed token paths rather than normalizing display.
  return name.slice(parts.join('/').length+1);
}
export function findResourceFolder(root:ResourceFolderNode,parts:readonly string[]):ResourceFolderNode|undefined{
  let node:ResourceFolderNode|undefined=root;
  for(const part of parts)node=node&&[...node.children.values()].find(c=>c.segments.at(-1)?.toLowerCase()===part.toLowerCase());
  return node;
}
export function buildResourceFolders(items:readonly NamedResource[],kind:ResourceKind,explicit:readonly string[]=[]):ResourceFolderNode{
  const root:ResourceFolderNode={segments:[],count:0,children:new Map()};
  function add(parts:string[],increment:boolean){
    let node=root;if(increment)node.count++;
    for(const segment of parts){
      if(!segment.trim())break;
      let child=[...node.children.values()].find(c=>c.segments.at(-1)?.toLowerCase()===segment.toLowerCase());
      if(!child){child={segments:[...node.segments,segment],count:0,children:new Map()};node.children.set(segment,child);}
      node=child;if(increment)node.count++;
    }
  }
  for(const path of explicit)add(pathSegments(path),false);
  for(const item of items)add(splitResourceName(item.name,kind).slice(0,-1),true);
  return root;
}
export function validResourceName(name:string,kind:ResourceKind){
  return !!name.trim()&&name.length<=256&&!/[\u0000-\u001f\u007f-\u009f\\]/.test(name)&&splitResourceName(name,kind).every(p=>!!p&&p.trim()===p&&p!=='.'&&p!=='..');
}
export function resourceNameError(name:string,items:readonly NamedResource[],kind:ResourceKind,excludeId:string|null=null,explicit:readonly string[]=[]){
  if(!validResourceName(name,kind))return translate("Имя должно содержать непустые сегменты (до 256 символов).");
  const parts=splitResourceName(name,kind);
  for(const item of items){if(item.id===excludeId)continue;const other=splitResourceName(item.name,kind);if(within(parts,other)||within(other,parts))return translate("Конфликт имени ресурса или папки: ")+item.name;}
  for(const path of explicit)if(within(pathSegments(path),parts))return translate("Конфликт имени ресурса и папки: ")+path;
  return '';
}
export function resourceNameDiagnostics(items:readonly NamedResource[],kind:ResourceKind,explicit:readonly string[]=[]){
  const result=new Map<string,string>(),byPath=new Map<string,NamedResource[]>();
  for(const item of items){
    const path=folderKey(splitResourceName(item.name,kind)),peers=byPath.get(path);
    if(peers)peers.push(item);else byPath.set(path,[item]);
    if(!validResourceName(item.name,kind))result.set(item.id,translate("Некорректный путь ресурса: ")+item.name);
  }
  const folderPaths=new Set<string>();
  for(const item of items){
    const parts=splitResourceName(item.name,kind);
    for(let i=1;i<parts.length;i++)folderPaths.add(folderKey(parts.slice(0,i)));
  }
  for(const path of explicit){
    const parts=pathSegments(path);
    for(let i=1;i<=parts.length;i++)folderPaths.add(folderKey(parts.slice(0,i)));
  }
  for(const [path,peers] of byPath){
    for(const item of peers){
      if(folderPaths.has(path))result.set(item.id,translate("Конфликт имени ресурса и папки: ")+item.name);
      else if(peers.length>1)result.set(item.id,translate("Конфликт имени ресурса: ")+item.name);
      const parts=splitResourceName(item.name,kind);
      if(parts.some((_,i)=>i>0&&byPath.has(folderKey(parts.slice(0,i)))))result.set(item.id,translate("Конфликт родительской папки: ")+item.name);
    }
  }
  return result;
}
export function selectResource(previous:ReadonlySet<string>,ids:readonly string[],id:string,anchor:string|null,range:boolean,toggle:boolean):Set<string>{
  if(range&&anchor&&ids.includes(anchor)){
    const start=ids.indexOf(anchor),end=ids.indexOf(id);
    return new Set([...(toggle?previous:[]),...ids.slice(Math.min(start,end),Math.max(start,end)+1)]);
  }
  const next=new Set(toggle?previous:[]);
  if(toggle&&next.has(id))next.delete(id);else next.add(id);
  return next;
}
