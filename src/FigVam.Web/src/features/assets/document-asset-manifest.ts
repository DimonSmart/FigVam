import { t as translate } from "../../i18n/language";
import type { components } from '../../api/schema.generated';
import type { ImageLibraryContext } from './image-library';
import type { Asset } from './catalog';

export type FontFamily=components['schemas']['DocumentFontFamily'];
export type DocumentAssetManifest={documentId:string;revision:number|string;fonts?:FontFamily[];coverAssetId?:string|null;assets:Asset[]};
export const assetManifestUrl=(context:ImageLibraryContext)=>'/api/v1/documents/'+encodeURIComponent(context.documentId)+'/assets';

const manifests=new WeakMap<AbortSignal,{revision:number;request:Promise<DocumentAssetManifest>}>();
export function assetManifestIsCurrent(context:ImageLibraryContext):boolean{
  return manifests.get(context.signal)?.revision===context.revision;
}
export function readDocumentAssetManifest(context:ImageLibraryContext):Promise<DocumentAssetManifest>{
  const cache=manifests.get(context.signal);
  if(cache?.revision===context.revision)return cache.request;
  const request=context.request(assetManifestUrl(context)+'?revision='+context.revision,{},context.signal).then(raw=>{
    const manifest=raw as DocumentAssetManifest;
    if(manifest.documentId!==context.documentId||Number(manifest.revision)!==context.revision||
      !Array.isArray(manifest.assets)||(manifest.fonts!=null&&!Array.isArray(manifest.fonts))||(manifest.coverAssetId!=null&&typeof manifest.coverAssetId!=="string"))throw Error(translate("Некорректный каталог ресурсов."));
    return manifest;
  });
  manifests.set(context.signal,{revision:context.revision,request});
  void request.catch(()=>{if(manifests.get(context.signal)?.request===request)manifests.delete(context.signal);});
  return request;
}
