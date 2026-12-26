import {buildResourceFolders,resourceInFolder,resourceParent,resourceLeaf,folderPath,pathSegments,selectResource,validResourceName,type ResourceFolderNode} from '../../core/resource-folders';
import type { components } from '../../api/schema.generated';
export type Asset = components['schemas']['DocumentAsset'];
export const maxDocumentBytes=64*1024*1024;
export const maxAssets=256;
export type SortKey='name'|'added'|'size'|'format'|'width'|'height';
export function assetName(a:Asset):string {return a.name??('Image '+a.id.replaceAll('-',''));}
// File/URL names are suggestions, not explicit resource paths. Preserve the
// selected folder even when the external basename contains invalid characters.
export function suggestedImageName(folder:string, fileName:string, fallback='Image'):string {
  const prefix=folder?folder+'/':'';
  const leaf=fileName.replace(/\.[^.]+$/,'').replace(/[\u0000-\u001f\u007f-\u009f\\/]/g,'_').trim();
  const proposed=prefix+leaf;
  return validResourceName(proposed,'images')?proposed:prefix+fallback;
}

export function imageFormat(a:Asset):string {return a.contentType.split('/')[1]?.replace('+xml','').toUpperCase()??a.contentType;}
export function imageAssets(items:Asset[]):Asset[]{return items.filter(a=>a.contentType.startsWith('image/'));}
export function visibleAssets(items:Asset[],search:string,format:string,sort:SortKey,descending:boolean):Asset[]{
  const query=search.trim().toLocaleLowerCase();
  const result=imageAssets(items).filter(a=>(!format||a.contentType===format)&&(!query||assetName(a).toLocaleLowerCase().includes(query)||imageFormat(a).toLocaleLowerCase().includes(query)));
  const compare=(a:Asset,b:Asset)=>sort==='added'?0:sort==='name'?assetName(a).localeCompare(assetName(b)):sort==='format'?a.contentType.localeCompare(b.contentType):sort==='size'?Number(a.byteLength)-Number(b.byteLength):Number(a[sort])-Number(b[sort]);
  result.sort(compare);
  if(descending)result.reverse();
  return result;
}
export const selectAsset=selectResource;

export function groupOf(a:Asset):string{return folderPath(resourceParent(assetName(a),'images'));}
export function leafName(a:Asset):string{return resourceLeaf(assetName(a),'images');}
export function imageGroups(items:Asset[]):{path:string;count:number}[]{
  const groups:{path:string;count:number}[]=[];
  function walk(node:ResourceFolderNode){if(node.segments.length)groups.push({path:node.segments.join('/'),count:node.count});for(const child of node.children.values())walk(child);}
  walk(buildResourceFolders(imageAssets(items).map(a=>({id:a.id,name:assetName(a)})),'images'));
  return groups.sort((a,b)=>a.path.localeCompare(b.path));
}
export function inGroup(a:Asset,group:string):boolean{return resourceInFolder(assetName(a),'images',pathSegments(group));}
