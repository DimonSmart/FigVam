import { useEffect, useRef, useState } from 'react';
import { ImagePicker } from '../assets/image-picker';
import { Thumbnail, sharedThumbnailCache, type ImageLibraryContext } from '../assets/image-library';
import { readDocumentAssetManifest, type DocumentAssetManifest } from '../assets/document-asset-manifest';
import { createDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import { Button } from '../../ui/Button';

export function DocumentCoverSettings({context,canEdit}:{context:ImageLibraryContext;canEdit:boolean}){
  const [manifest,setManifest]=useState<DocumentAssetManifest>();
  const [error,setError]=useState('');
  const [busy,setBusy]=useState(false);
  const [retry,setRetry]=useState<DocumentCommandOperation>();
  const [refresh,setRefresh]=useState(0);
  const running=useRef(false);
  const current=Number(manifest?.revision)===context.revision;
  const cover=current?manifest?.coverAssetId??'':'';
  const asset=current?manifest?.assets.find(a=>a.id===cover):undefined;
  useEffect(()=>{
    let active=true;
    void readDocumentAssetManifest(context).then(value=>{if(active)setManifest(value);},
      reason=>{if(active)setError(String(reason));});
    return()=>{active=false;};
  },[context.scope,context.revision,refresh]);
  async function execute(operation:DocumentCommandOperation){
    if(running.current||!canEdit||context.signal.aborted)return;
    running.current=true;setBusy(true);setError('');setRetry(undefined);
    try{
      const result=await operation.execute({request:context.request,signal:context.signal,
        isCurrent:()=>!context.signal.aborted,synchronize:confirmation=>context.synchronize(confirmation.revision)});
      if(context.signal.aborted)return;
      if(result.kind==='confirmed'&&result.synchronization==='synced')return;
      if(result.kind==='uncertain'||(result.kind==='confirmed'&&result.synchronization==='failed')){
        setRetry(operation);setError('Не удалось подтвердить или обновить обложку. Повторите операцию.');
      }else if(result.kind==='conflict'){
        setError('Документ изменился. Обновите данные и выберите изображение снова.');
        setRefresh(n=>n+1);
      }else if(result.kind==='rejected')setError(String(result.error));
    }finally{running.current=false;setBusy(false);}
  }
  function change(id:string){
    if(!current||id===cover||busy||retry||!canEdit)return;
    void execute(createDocumentCommand(context.documentId,'set-document-cover',{expectedRevision:context.revision,assetId:id||null}));
  }
  return <section className="settings-block" aria-labelledby="document-cover-title">
    <h2 id="document-cover-title">Обложка документа</h2>
    <p>Изображение из библиотеки, которое отображается в списке документов.</p>
    {asset&&<div className="settings-cover-preview"><Thumbnail asset={asset} context={context} cache={sharedThumbnailCache(context)}/></div>}
    <ImagePicker label="Обложка документа" value={cover} allowClear disabled={!current||!canEdit||busy||!!retry} change={change}/>
    {!current&&!error&&<p role="status">Загрузка обложки…</p>}
    {error&&<p role="alert">{error}</p>}
    {retry&&<Button disabled={busy||!canEdit} onClick={()=>void execute(retry)}>Повторить</Button>}
    {!current&&error&&!retry&&<Button onClick={()=>{setError('');setRefresh(n=>n+1);}}>Обновить</Button>}
  </section>;
}
