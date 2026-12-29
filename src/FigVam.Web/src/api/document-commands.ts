import { t as translate } from "../i18n/language";
import { ApiError } from './api-client';
import { array, requiredRecord, text } from './decode';
import type { paths, components } from './schema.generated';

type NameOf<T> = T extends `/api/v1/documents/{documentId}/commands/${infer Name}` ? Name : never;
export type DocumentCommandName = NameOf<keyof paths>;
type Endpoint<K extends DocumentCommandName> = paths[`/api/v1/documents/{documentId}/commands/${K}`]['post'];
export type DocumentCommandRequest<K extends DocumentCommandName> = Endpoint<K>['requestBody']['content']['application/json'];
export type DocumentCommandResponse<K extends DocumentCommandName> = Endpoint<K>['responses'][200]['content']['application/json'];
type CommandBody = { commandId: string };
type Send = (path: string, options: RequestInit, signal?: AbortSignal | null, isCurrent?: () => boolean) => Promise<unknown>;
type Transport = Send & { command?: Send };
export type CommandConfirmation = Omit<components['schemas']['CommandResponse'], 'revision'> & {revision: number};

export function createCommandBody<T extends object>(data: T, commandId: string = crypto.randomUUID()): T & CommandBody {
  return { ...data, commandId };
}

function commandPath(documentId: string, command: DocumentCommandName) {
  return '/api/v1/documents/' + encodeURIComponent(documentId) + '/commands/' + command;
}

export function decodeCommandConfirmation(raw: unknown, documentId: string, commandId: string): CommandConfirmation {
  const value = requiredRecord(raw);
  if (value.status !== 'ACCEPTED' || typeof value.revision !== 'number' || !Number.isSafeInteger(value.revision) || value.revision < 0 ||
      text(value.documentId).toLowerCase() !== documentId.toLowerCase() ||
      text(value.commandId).toLowerCase() !== commandId.toLowerCase())
    throw new TypeError(translate("Некорректное подтверждение команды."));
  const nullableId = (id: unknown) => id === null ? null : text(id);
  return {status: value.status, documentId: text(value.documentId), commandId: text(value.commandId),
    revision: value.revision, pageId: nullableId(value.pageId), screenId: nullableId(value.screenId),
    nodeId: nullableId(value.nodeId), versionId: nullableId(value.versionId), affectedIds: array(value.affectedIds, text)};
}

export type CommandFailure = 'rejected' | 'conflict' | 'uncertain';
export function classifyCommandFailure(error: unknown, _current = true, timeoutIsUncertain = true): CommandFailure {
  if (!(error instanceof ApiError) || error.status >= 500 || (timeoutIsUncertain && error.status === 408)) return 'uncertain';
  return error.status === 409 || error.code === 'REVISION_CONFLICT' ? 'conflict' : 'rejected';
}

export type CommandState =
  | {kind: 'ready' | 'pending'}
  | {kind: CommandFailure; error: unknown}
  | {kind: 'confirmed'; confirmation: CommandConfirmation; synchronization: 'pending' | 'synced' | 'failed' | 'stale'; error?: unknown};

interface Execution {
  request: Transport;
  signal?: AbortSignal | null;
  isCurrent(): boolean;
  synchronize(confirmation: CommandConfirmation): Promise<boolean | void>;
  validate?(confirmation: CommandConfirmation): void;
}

/** Owns one intent and its serialized wire payload. A confirmed write is never resent,
 * including when subsequent read/synchronization fails. No automatic network retries. */
function preparedOperation<C extends DocumentCommandName | 'upload-asset' | 'import-component-package' | 'edit-asset' | 'shared-library'>(documentId: string, command: C, commandId: string, path: string, options: () => RequestInit) {
  let state: CommandState = {kind:'ready'};
  let running = false;
  async function execute(execution: Execution): Promise<CommandState> {
    if (running || state.kind === 'rejected' || state.kind === 'conflict' ||
        (state.kind === 'confirmed' && state.synchronization === 'synced') ||
        execution.signal?.aborted || !execution.isCurrent()) return state;
    running = true;
    try {
      let confirmation: CommandConfirmation;
      if (state.kind === 'confirmed') confirmation = state.confirmation;
      else {
        state = {kind:'pending'};
        try {
          const value = await (execution.request.command ?? execution.request)(path, options(), execution.signal);
          confirmation = decodeCommandConfirmation(value, documentId, commandId);
          execution.validate?.(confirmation);
        } catch (error) {
          state = {kind:classifyCommandFailure(error, execution.isCurrent()),error};
          return state;
        }
      }
      if (execution.signal?.aborted || !execution.isCurrent()) {
        state = {kind:'confirmed',confirmation,synchronization:'stale'};
        return state;
      }
      state = {kind:'confirmed',confirmation,synchronization:'pending'};
      try {
        const synchronized = await execution.synchronize(confirmation);
        state = {kind:'confirmed',confirmation,
          synchronization: execution.signal?.aborted || !execution.isCurrent() ? 'stale' : synchronized === false ? 'failed' : 'synced'};
      } catch (error) {
        state = {kind:'confirmed',confirmation,synchronization:'failed',error};
      }
      return state;
    } finally { running = false; }
  }
  return {documentId,command,commandId,getSnapshot:()=>state,execute};
}
export type DocumentCommandOperation = ReturnType<typeof preparedOperation<DocumentCommandName>>;

export function prepareDocumentCommand<K extends DocumentCommandName>(documentId: string, command: K,
  body: DocumentCommandRequest<NoInfer<K>>): DocumentCommandOperation {
  const payload = JSON.stringify(body);
  return preparedOperation(documentId, command, body.commandId, commandPath(documentId, command), () => ({method:'POST',body:payload}));
}

export function createDocumentCommand<K extends DocumentCommandName>(documentId: string, command: K,
  data: Omit<DocumentCommandRequest<NoInfer<K>>, 'commandId'>, commandId: string = crypto.randomUUID()): DocumentCommandOperation {
  const payload = JSON.stringify({...data,commandId});
  return preparedOperation(documentId, command, commandId, commandPath(documentId, command), () => ({method:'POST',body:payload}));
}

/** Asset upload is a command-stream mutation with an immutable binary payload. */
export function prepareAssetUpload(documentId: string, assetId: string, file: Blob, commandId: string = crypto.randomUUID(), contentType: string = file.type || 'image/png', name?:string) {
  const path = '/api/v1/documents/' + encodeURIComponent(documentId) + '/assets/' + encodeURIComponent(assetId) +
    '?' + new URLSearchParams({commandId,...(name?{name}:{})});
  return preparedOperation(documentId, 'upload-asset', commandId, path, () => ({
    method:'PUT', headers:{'Content-Type':contentType}, body:file
  }));
}
export type FontUploadContentType=keyof paths['/api/v1/documents/{documentId}/assets/{assetId}/font']['put']['requestBody']['content'];
export function prepareFontUpload(documentId:string, file:File, contentType:FontUploadContentType, font:{
  familyId:string;familyName:string;faceId:string;faceName:string;weightFrom:number;weightTo:number;style:'normal'|'italic';
},commandId=crypto.randomUUID()){
  const query=new URLSearchParams({...font,weightFrom:String(font.weightFrom),weightTo:String(font.weightTo),commandId});
  const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/assets/'+crypto.randomUUID()+'/font?'+query;
  return preparedOperation(documentId,'upload-asset',commandId,path,()=>({method:'PUT',headers:{'Content-Type':contentType},body:file}));
}
export function prepareExternalFont(documentId:string, expectedRevision:number, externalUrl:string|null, font:{
  familyId:string;familyName:string;faceId:string;faceName:string;weightFrom:number;weightTo:number;style:'normal'|'italic';
},commandId=crypto.randomUUID()){
  type Body=paths['/api/v1/documents/{documentId}/assets/external-font']['post']['requestBody']['content']['application/json'];
  const body:Body={commandId,expectedRevision,externalUrl,font:{...font,style:font.style==='italic'?1:0}};
  const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/assets/external-font';
  const payload=JSON.stringify(body);
  return preparedOperation(documentId,'upload-asset',commandId,path,()=>({method:'POST',body:payload}));
}
export function prepareAssetImport(documentId: string, assetId: string, url: string, commandId: string = crypto.randomUUID(), name?:string) {
  type ImportBody = paths['/api/v1/documents/{documentId}/assets/{assetId}/import']['post']['requestBody']['content']['application/json'];
  const body: ImportBody = {commandId, url,...(name?{name}:{})};
  const payload = JSON.stringify(body);
  const path = '/api/v1/documents/' + encodeURIComponent(documentId) + '/assets/' + encodeURIComponent(assetId) + '/import';
  return preparedOperation(documentId, 'upload-asset', commandId, path, () => ({method:'POST', body:payload}));
}
export type AssetUploadOperation = ReturnType<typeof prepareAssetUpload>;

export function prepareComponentPackageImport(documentId:string, file:Blob, expectedRevision:number, selectedRoots:string[], reuse:Readonly<Record<string,string>>={}, commandId:string=crypto.randomUUID()){
  const query=new URLSearchParams({commandId,expectedRevision:String(expectedRevision)});
  for(const id of selectedRoots)query.append('selectedRoots',id);
  for(const [source,target] of Object.entries(reuse))query.append('reuseAsset',source+':'+target);
  const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/component-packages/import?'+query;
  return preparedOperation(documentId,'import-component-package',commandId,path,()=>({method:'POST',headers:{'Content-Type':'application/zip'},body:file}));
}

export function prepareAssetMetadata(documentId:string,expectedRevision:number,names:Record<string,string>,commandId=crypto.randomUUID()){
  const body=JSON.stringify({commandId,expectedRevision,names});
  const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/assets/metadata';
  return preparedOperation(documentId,'edit-asset',commandId,path,()=>({method:'POST',body}));
}
export function prepareAssetDeletion(documentId:string,expectedRevision:number,assetIds:string[],commandId=crypto.randomUUID()){
  const body=JSON.stringify({commandId,expectedRevision,assetIds});
  const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/assets/delete';
  return preparedOperation(documentId,'edit-asset',commandId,path,()=>({method:'POST',body}));
}
export function prepareAssetReplacement(documentId:string,expectedRevision:number,assetId:string,file:Blob,commandId=crypto.randomUUID()){
  const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/assets/'+encodeURIComponent(assetId)+'?'+new URLSearchParams({commandId,expectedRevision:String(expectedRevision),replace:'true'});
  return preparedOperation(documentId,'edit-asset',commandId,path,()=>({method:'PUT',headers:{'Content-Type':file.type||'application/octet-stream'},body:file}));
}

export function prepareSharedLibraryMutation(documentId:string, action:'install'|'detach', sourceDocumentId:string, expectedRevision:number, version?:string, commandId=crypto.randomUUID()){
  const body=JSON.stringify({commandId,expectedRevision,sourceDocumentId,...(action==='install'?{version}:{})});
  const path='/api/v1/documents/'+encodeURIComponent(documentId)+'/libraries/'+action;
  return preparedOperation(documentId,'shared-library',commandId,path,()=>({method:'POST',body}));
}
