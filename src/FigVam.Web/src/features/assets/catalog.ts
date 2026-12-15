import type { components } from '../../api/schema.generated';
export type Asset = components['schemas']['DocumentAsset'];
export const maxDocumentBytes=64*1024*1024;
export const maxAssets=256;
export type SortKey='name'|'added'|'size'|'format'|'width'|'height';
export function assetName(a:Asset):string {return 'Image '+a.id.slice(0,8);}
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
export function selectAsset(previous:ReadonlySet<string>,ids:string[],id:string,anchor:string|null,range:boolean,toggle:boolean):Set<string>{
  if(range&&anchor&&ids.includes(anchor)){
    const start=ids.indexOf(anchor),end=ids.indexOf(id);
    return new Set([...(toggle?previous:[]),...ids.slice(Math.min(start,end),Math.max(start,end)+1)]);
  }
  const next=new Set(toggle?previous:[]);
  if(toggle&&next.has(id))next.delete(id);else next.add(id);
  return next;
}
export function formatBytes(n:number):string{return n<1024?n+' Б':n<1024*1024?(n/1024).toFixed(1)+' КиБ':(n/(1024*1024)).toFixed(1)+' МиБ';}
