import { t as translate } from "../../i18n/language";
import { createDocumentCommand } from '../../api/document-commands';
import { createCommandRetrySlot } from '../../app/command-retry-slot';
import type { ApiClient } from '../../api/api-client';
import type { createRequestRunner } from '../../app/request-runner';
import type { ComponentCreationInput } from './components';

interface Options {
  request:ApiClient;
  context():{documentId:string|null;revision:number|null;editable:boolean;editPending:boolean;variantId:string|null;selectedIds:readonly string[]};
  run:ReturnType<typeof createRequestRunner>['run'];
  synchronize(signal:AbortSignal,revision:number,current:()=>boolean):Promise<boolean|void>;
  openSource(rootId:string):Promise<void>;
}

/** Retains generated component identities and the prepared command until confirmation. */
export function createComponentCreation(options:Options){
  const componentCreation=createCommandRetrySlot<string>();
  async function createLibraryComponent(input:ComponentCreationInput):Promise<boolean>{
    const {documentId:id,revision,editable,editPending,variantId,selectedIds}=options.context();
    if(!id||revision===null||!editable||editPending||variantId)return false;
    const nodeIds=input.fromSelection?[...selectedIds]:[];
    if(input.fromSelection&&!nodeIds.length)return false;
    let confirmed=false, root:string|undefined;
    await options.run(null,async(signal,current)=>{
      const valid=()=>current()&&options.context().documentId===id;
      const entry=componentCreation.prepare(id,JSON.stringify({input,nodeIds}),()=>{
        const root=nodeIds.length===1?nodeIds[0]!:crypto.randomUUID(),definitionId=crypto.randomUUID();
        const operation=createDocumentCommand(id,'edit-nodes',{expectedRevision:revision,operations:[{
          action:'edit-component-contract',nodeId:definitionId,componentEdit:{action:input.fromSelection?'create-selection':'create-empty',
            definitionId,nodeId:root,nodeIds,name:input.name,description:input.description,width:input.width,height:input.height}}]});
        return {operation,value:root};
      });
      const outcome=await entry.operation.execute({request:options.request,signal,isCurrent:valid,synchronize:ack=>options.synchronize(signal,ack.revision,valid)});
      componentCreation.settle(entry,outcome);
      if(outcome.kind==='rejected'||outcome.kind==='conflict'||outcome.kind==='uncertain')throw outcome.error;
      if(outcome.kind!=='confirmed'||outcome.synchronization!=='synced')throw new Error(translate("Создание не подтверждено. Повторите исходную операцию."));
      confirmed=valid();root=entry.value;
    });
    if(confirmed&&root)await options.openSource(root);
    return confirmed;
  }
  return {create:createLibraryComponent,discard:componentCreation.discard};
}
