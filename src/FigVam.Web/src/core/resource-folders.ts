export type ResourceKind='tokens'|'images';
export interface NamedResource {id:string;name:string}
export interface ResourceFolderNode {segments:string[];count:number;children:Map<string,ResourceFolderNode>}
export interface FolderEdit {action:'create'|'rename'|'move-folder'|'delete'|'move-resources';source?:string;destination?:string;resourceIds?:string[];promote?:boolean}
export const splitResourceName=(name:string,kind:ResourceKind)=>String(name).split(kind==='tokens'?/[./]/:/\//);
export const folderKey=(parts:readonly string[])=>JSON.stringify(parts.map(p=>p.toLowerCase()));
export const pathSegments=(path:string)=>path?path.split('/'):[];
export const folderPath=(parts:readonly string[])=>parts.join('/');
export const sameFolder=(a:readonly string[],b:readonly string[])=>folderKey(a)===folderKey(b);
export const within=(parts:readonly string[],parent:readonly string[])=>parent.length<=parts.length&&parent.every((p,i)=>p.toLowerCase()===parts[i]?.toLowerCase());
export const resourceInFolder=(name:string,kind:ResourceKind,parts:readonly string[])=>within(splitResourceName(name,kind).slice(0,-1),parts);
export const relativeResourceName=(name:string,kind:ResourceKind,parts:readonly string[])=>parts.length?splitResourceName(name,kind).slice(parts.length).join(kind==='tokens'&&!name.includes('/')?'.':'/'):name;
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
  return !!name.trim()&&name.length<=256&&!/[\u0000-\u001f\u007f-\u009f]/.test(name)&&splitResourceName(name,kind).every(p=>!!p.trim());
}
export function resourceNameError(name:string,items:readonly NamedResource[],kind:ResourceKind,excludeId:string|null=null,explicit:readonly string[]=[]){
  if(!validResourceName(name,kind))return 'Имя должно содержать непустые сегменты (до 256 символов).';
  const parts=splitResourceName(name,kind);
  for(const item of items){if(item.id===excludeId)continue;const other=splitResourceName(item.name,kind);if(within(parts,other)||within(other,parts))return 'Конфликт имени ресурса или папки: '+item.name;}
  for(const path of explicit)if(within(pathSegments(path),parts))return 'Конфликт имени ресурса и папки: '+path;
  return '';
}
export function resourceNameDiagnostics(items:readonly NamedResource[],kind:ResourceKind,explicit:readonly string[]=[]){
  const result=new Map<string,string>();
  for(const item of items){const error=resourceNameError(item.name,items,kind,item.id,explicit);if(error)result.set(item.id,error);}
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
