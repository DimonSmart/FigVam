import { t as translate } from "../i18n/language";
import type {ApiClient} from './api-client';
import {requiredRecord,array,text} from './decode';
import type {ResourceKind} from '../core/resource-folders';
export async function readResourceFolders(request:ApiClient,base:string,revision:number,kind:ResourceKind,signal?:AbortSignal,isCurrent?:()=>boolean):Promise<string[]>{
  const result=requiredRecord(await request(base+'/resource-folders?kind='+kind+'&revision='+revision,{},signal,isCurrent));
  if(result.revision!==revision||result.kind!==kind||!Array.isArray(result.explicitPaths))throw new Error(translate("Некорректный ответ о папках ресурсов."));
  return array(result.explicitPaths,text);
}
