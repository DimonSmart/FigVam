import { t as translate } from "../../i18n/language";
import { requestConfirmation } from '../../ui/confirmation';
import { prepareDocumentCommand, type DocumentCommandOperation } from '../../api/document-commands';
import { DatasetWorkspace } from './dataset-workspace';
import { parseFixture } from './dataset-values';
import { createViewModel } from '../../app/view-model';
import { ApiError, type ApiClient } from '../../api/api-client';
import { requiredRecord, text, page, errorMessage, aborted } from '../../api/decode';
import type { components } from '../../api/schema.generated';

type Schemas = components['schemas'];
type DatasetCommand =
  | {command:'add-dataset';body:Schemas['AddDatasetRequest']}
  | {command:'add-csv-dataset';body:Schemas['AddCsvDatasetRequest']}
  | {command:'replace-dataset-fixture';body:Schemas['ReplaceDatasetFixtureRequest']}
  | {command:'replace-dataset-fixture-from-csv';body:Schemas['ReplaceDatasetFixtureFromCsvRequest']}
  | {command:'rename-dataset';body:Schemas['RenameDatasetRequest']}
  | {command:'delete-dataset';body:Schemas['DeleteDatasetRequest']};
type Operation={mutation:DocumentCommandOperation;selection:string|null;selectionEpoch:number;busy:boolean;clearDraft?:string};
export type DatasetUsage=Schemas['DatasetUsage'];
export type Summary={id:string;name:string;fixtureBytes:number;connectorId:string|null;rootKind:string|null;itemCount:number|null};
export type Draft={name:string;base:string;text:string;revision:number;conflict:boolean};
export interface State {items:Summary[];selection:string|null;detail:{name:string;fixture:string;revision:number;connectorId:string|null}|null;usages:DatasetUsage[];usageError:string;usagesLoaded:boolean;total:number;status:string;error:string;retry:boolean;formKey:number;draft:Draft|null;dirtyIds:string[];conflictingIds:string[];orphanDrafts:{id:string;name:string}[]}
interface Context {documentId:string|null;documentRole:string|null;revision:number|null;catalogRevision:number|null;token:string|null;generation:number;navigationEpoch:number}
interface Options {
  model:ReturnType<typeof createDatasetsModel>;request:ApiClient;getContext():Context;pageSize:number;isActive():boolean;openUsage(usage:DatasetUsage):void;
  startRequest():{signal:AbortSignal;current:number};
  synchronizeConfirmation(signal:AbortSignal, revision:number, current:()=>boolean):Promise<unknown>;
  refreshWorkspace(signal:AbortSignal,current:()=>boolean):Promise<unknown>;
  run(action:()=>Promise<unknown>,work:(signal:AbortSignal,current:()=>boolean)=>Promise<unknown>):Promise<unknown>;
}
const initial=():State=>({items:[],selection:null,detail:null,usages:[],usageError:'',usagesLoaded:false,total:0,status:'',error:'',retry:false,formKey:0,draft:null,dirtyIds:[],conflictingIds:[],orphanDrafts:[]});
export function createDatasetsModel(){return createViewModel(DatasetWorkspace);}
export function createDatasets({model,request,getContext,isActive,openUsage,startRequest,synchronizeConfirmation,refreshWorkspace,run}:Options){
  const operations=new Map<string,Operation>();
  const drafts=new Map<string,Map<string,Draft>>();
  let state=initial(),generation=0,selectionEpoch=0,catalogRevision:number|null=null;
  let readController:AbortController|null=null;
  const editable=()=>['Owner','Editor'].includes(getContext().documentRole??'');
  function getDraft(id=state.selection){const doc=getContext().documentId;return doc&&id?drafts.get(doc)?.get(id)??null:null;}
  function setDraft(id:string,draft:Draft|null){
    const doc=getContext().documentId;if(!doc)return;
    if(!draft){drafts.get(doc)?.delete(id);if(!drafts.get(doc)?.size)drafts.delete(doc);return;}
    let map=drafts.get(doc);if(!map){map=new Map();drafts.set(doc,map);}map.set(id,draft);
  }
  function change(text:string){
    const id=state.selection,detail=state.detail;if(!id||!detail||!editable()||operations.has(getContext().documentId??''))return;
    const previous=getDraft(id);
    const draft:Draft={name:detail.name,base:previous?.base??detail.fixture,text,revision:previous?.revision??detail.revision,conflict:previous?.conflict??false};
    setDraft(id,text===detail.fixture?null:draft);render();
  }
  function discard(){if(state.selection){setDraft(state.selection,null);if(!state.items.some(i=>i.id===state.selection))render({selection:null,detail:null,error:''});else render({error:''});void load();}}
  function select(id:string){
    if(id===state.selection&&state.detail)return;
    selectionEpoch++;render({selection:id,detail:null,usages:[],usagesLoaded:false,usageError:'',error:''});void load();
  }
  function render(patch:Partial<State>={}){
    state={...state,...patch,draft:getDraft(patch.selection===undefined?state.selection:patch.selection)};
    const doc=getContext().documentId,op=doc?operations.get(doc):undefined;
    const local=doc?drafts.get(doc):undefined;
    state={...state,dirtyIds:[...local?.keys()??[]],conflictingIds:[...local?.entries()??[]].filter(([,draft])=>draft.conflict).map(([id])=>id),orphanDrafts:[...local?.entries()??[]].filter(([id])=>!state.items.some(i=>i.id===id)).map(([id,d])=>({id,name:d.name}))};
    model.publish({state,editable:editable(),busy:!!op,pendingRetry:!!op&&!op.busy,select,
      reload:()=>{catalogRevision=null;if(getContext().documentId){const refresh=()=>run(refresh,refreshWorkspace);void refresh();}},
      retryCommand:()=>{if(op)void command(op);},create,replace,remove,rename,duplicate,exportFixture,change,discard,save,openUsage});
  }
  function reset(){readController?.abort();readController=null;generation++;selectionEpoch++;catalogRevision=null;state={...initial(),formKey:state.formKey+1};render();}
  async function load():Promise<void>{
    if(!isActive())return;
    readController?.abort();const controller=new AbortController();readController=controller;
    const {documentId:doc,revision}=getContext(),current=++generation;
    if(!doc||revision===null||!Number.isSafeInteger(revision))return;
    const valid=()=>!controller.signal.aborted&&current===generation&&doc===getContext().documentId&&revision===getContext().revision;
    const base='/api/v1/documents/'+encodeURIComponent(doc)+'/datasets';
    render({status:translate("Загрузка датасетов…"),error:'',retry:false});
    try{
      if(catalogRevision!==revision){
        const items:Summary[]=[];let total=0;
        do {
          const response=await request(base+'?revision='+revision+'&offset='+items.length+'&limit=100',{},controller.signal,valid);
          if(!valid())return;
          const result=page(response,item=>{const i=requiredRecord(item);return{id:text(i.id),name:text(i.name),fixtureBytes:typeof i.fixtureBytes==='number'?i.fixtureBytes:0,connectorId:typeof i.connectorId==='string'?i.connectorId:null,rootKind:typeof i.rootKind==='string'?i.rootKind:null,itemCount:typeof i.itemCount==='number'?i.itemCount:null};});
          total=result.total;
          if(!result.items.length&&items.length<total)throw Error(translate("Неполный каталог датасетов."));
          items.push(...result.items);
          if(items.length>1000||items.length>total)throw Error(translate("Некорректный каталог датасетов."));
        }while(items.length<total);
        catalogRevision=revision;
        const selected=state.selection;
        // A deleted dataset with a dirty local draft remains accessible for copying.
        if(selected&&!items.some(item=>item.id===selected)&&!getDraft(selected))state.selection=null;
        render({items,total,detail:state.selection===selected?state.detail:null});
      }
      if(state.selection){
        const id=state.selection,item=state.items.find(i=>i.id===id);
        if(!item){
          const draft=getDraft(id);
          if(draft){setDraft(id,{...draft,conflict:true});render({detail:null,usages:[],usagesLoaded:false,error:translate("Датасет удалён. Скопируйте локальный черновик."),status:''});}else render({selection:null,detail:null,status:''});
          return;
        }
        const fixture=await request(base+'/'+encodeURIComponent(id)+'/fixture?revision='+revision,{},controller.signal,valid);
        if(!valid()||state.selection!==id)return;
        const saved=text(requiredRecord(fixture).fixtureJson);
        const draft=getDraft(id);
        if(draft){
          if(draft.text===saved)setDraft(id,null);
          else if(draft.base===saved)setDraft(id,{...draft,revision,conflict:false});
          else setDraft(id,{...draft,conflict:true});
        }
        render({detail:{name:item.name,fixture:saved,revision,connectorId:item.connectorId},usages:[],usagesLoaded:false,usageError:''});
        try {
          const usages:DatasetUsage[]=[];let total=0;
          do {
            const response=await request(base+'/'+encodeURIComponent(id)+'/usages?revision='+revision+'&offset='+usages.length+'&limit=100',{},controller.signal,valid);
            if(!valid()||state.selection!==id)return;
            const result=page(response,item=>requiredRecord(item) as unknown as DatasetUsage);
            total=result.total;
            if(!result.items.length&&usages.length<total)throw Error(translate("Неполный список связей."));
            usages.push(...result.items);
          }while(usages.length<total);
          render({usages,usagesLoaded:true});
        }catch(error){if(valid()&&!aborted(error))render({usageError:errorMessage(error),usagesLoaded:false});}
      }
      const pending=operations.get(doc);
      render({status:state.total?translate("Датасетов: ")+state.total:translate("Датасетов пока нет.")});
      if(pending&&!pending.busy)render({error:translate("Результат операции неизвестен или обновление не завершено. Повторите операцию.")});
    }catch(error){if(valid()&&!aborted(error))render({status:'',error:errorMessage(error),retry:true});}
  }
  async function command(op:Operation){
    const ctx=getContext(),doc=ctx.documentId;
    if(!doc||!editable()||op.busy||operations.get(doc)!==op)return;
    const active=()=>{const now=getContext();return operations.get(doc)===op&&now.documentId===doc&&now.token===ctx.token&&now.navigationEpoch===ctx.navigationEpoch&&editable();};
    op.busy=true;render({error:'',status:translate("Сохранение датасета…")});
    
    try{
      const result=await op.mutation.execute({request,isCurrent:active,synchronize:async confirmation=>{
        const {signal,current}=startRequest();
        const selectionChanged=selectionEpoch===op.selectionEpoch&&state.selection!==op.selection;
        if(selectionChanged)render({selection:op.selection,detail:null,usages:[],usagesLoaded:false,usageError:''});
        const previousRead=generation;
        const refreshed=await synchronizeConfirmation(signal, confirmation.revision, active);
        if(active()&&!signal.aborted&&refreshed===true&&selectionChanged&&generation===previousRead)void load();
        return active()&&current===getContext().generation&&!signal.aborted&&refreshed===true&&(getContext().revision??-1)>=confirmation.revision;
      }});
      if(operations.get(doc)!==op)return;
      if(result.kind==='confirmed'&&result.synchronization==='synced'){
        operations.delete(doc);if(op.clearDraft){drafts.get(doc)?.delete(op.clearDraft);if(!drafts.get(doc)?.size)drafts.delete(doc);}if(active()||getContext().documentId===doc&&getContext().navigationEpoch===ctx.navigationEpoch){render({status:translate("Изменение сохранено.")});void load();}
      }else if(result.kind==='rejected'||result.kind==='conflict'){
        const visible=active(),error=result.error;operations.delete(doc);
        if(visible){
          const code=error instanceof ApiError?error.code:undefined;
          if(code==='REVISION_CONFLICT'){const draft=getDraft(op.clearDraft??null);if(draft&&op.clearDraft)setDraft(op.clearDraft,{...draft,conflict:true});render({status:'',error:translate("Документ изменился. Обновите датасеты перед повтором."),retry:true});}
          else if(code==='DATASET_IN_USE'||code==='SCENARIO_IN_USE')render({status:'',error:translate("Датасет используется. Удалите ссылки перед удалением.")});
          else render({status:'',error:errorMessage(error)});
        }
      }else if(active()&&(result.kind==='confirmed'||result.kind==='uncertain')){
        render({status:'',error:result.kind==='confirmed'?translate("Изменение подтверждено. Повторите обновление."):translate("Результат операции неизвестен. Повторите операцию с тем же идентификатором.")});
      }
    }finally{
      op.busy=false;
      if(getContext().documentId===doc&&getContext().token===ctx.token&&getContext().navigationEpoch===ctx.navigationEpoch){render();}
    }
  }
  function submit(commandValue:DatasetCommand,selection:string|null,clearDraft?:string){
    const doc=getContext().documentId;if(!doc||!editable()||operations.has(doc))return;
    const mutation=prepareDocumentCommand(doc,commandValue.command,commandValue.body);
    const op:Operation={mutation,selection,selectionEpoch,busy:false,clearDraft};
    operations.set(doc,op);void command(op);
  }
  function create(name:string,csv:boolean,content:string,openCopy=true){
    const datasetId=crypto.randomUUID(),base={commandId:crypto.randomUUID(),datasetId,name};
    submit(csv?{command:'add-csv-dataset',body:{...base,csv:content}}:{command:'add-dataset',body:{...base,fixtureJson:content}},openCopy?datasetId:state.selection);
  }
  function replace(csv:boolean,content:string){
    const revision=state.detail?.revision,datasetId=state.selection;if(revision===undefined||!datasetId||getDraft()?.conflict)return;
    const base={commandId:crypto.randomUUID(),datasetId,expectedRevision:revision};
    submit(csv?{command:'replace-dataset-fixture-from-csv',body:{...base,csv:content}}:{command:'replace-dataset-fixture',body:{...base,fixtureJson:content}},datasetId,datasetId);
  }
  // Row actions are independent of the displayed dataset. Bind async reads and
  // confirmations to the original document, revision and access.
  function rowTarget(id:string,write:boolean){
    const ctx=getContext(),doc=ctx.documentId,revision=ctx.revision;
    const item=state.items.find(i=>i.id===id);
    if(!doc||revision===null||!item||!isActive()||!ctx.token||write&&(!editable()||operations.has(doc)))return null;
    const valid=()=>{
      const now=getContext();
      return isActive()&&now.documentId===doc&&now.revision===revision&&now.token===ctx.token&&
        now.navigationEpoch===ctx.navigationEpoch&&(!write||editable()&&!operations.has(doc));
    };
    const path='/api/v1/documents/'+encodeURIComponent(doc)+'/datasets/'+encodeURIComponent(id);
    return {item,revision,valid,path};
  }
  type RowTarget=NonNullable<ReturnType<typeof rowTarget>>;
  async function rowFixture(target:RowTarget){
    const {item,revision,path,valid}=target;
    if(state.selection===item.id&&state.detail?.revision===revision)return state.detail.fixture;
    const fixture=await request(path+'/fixture?revision='+revision,{},undefined,valid);
    return text(requiredRecord(fixture).fixtureJson);
  }
  async function rowRead<T>(target:RowTarget,read:()=>Promise<T>,apply:(value:T)=>void){
    try{
      const value=await read();
      if(target.valid())apply(value);
    }catch(error){if(target.valid()&&!aborted(error))render({error:errorMessage(error)});}
  }
  function rename(id:string){
    const target=rowTarget(id,true);if(!target)return;
    const name=prompt(translate("Имя датасета"),target.item.name)?.trim();
    if(target.valid()&&name&&name!==target.item.name)
      submit({command:'rename-dataset',body:{commandId:crypto.randomUUID(),datasetId:id,expectedRevision:target.revision,name}},state.selection);
  }
  async function remove(id:string,showUsages:()=>void){
    const target=rowTarget(id,true);if(!target)return;
    let used:boolean;
    try{
      used=state.selection===id&&state.detail?.revision===target.revision&&state.usagesLoaded?state.usages.length>0:
        page(await request(target.path+'/usages?revision='+target.revision+'&offset=0&limit=1',{},undefined,target.valid),requiredRecord).total>0;
    }catch(error){
      if(target.valid()&&!aborted(error))render({error:errorMessage(error)});
      return;
    }
    if(!target.valid())return;
    if(used){showUsages();return;}
    if(!(await requestConfirmation(translate("Удалить датасет «")+target.item.name+'»?',{action:translate("Удалить")}))||!target.valid())return;
    submit({command:'delete-dataset',body:{commandId:crypto.randomUUID(),datasetId:id,expectedRevision:target.revision}},state.selection===id?null:state.selection,id);
  }
  function duplicate(id:string){
    const target=rowTarget(id,true);if(!target)return;
    const copy=(fixture:string)=>{
      const name=prompt(translate("Имя копии датасета"),target.item.name+translate(" — копия"));
      if(target.valid()&&name?.trim())create(name.trim(),false,fixture,state.selection===id);
    };
    if(state.selection===id&&state.detail?.revision===target.revision)copy(state.detail.fixture);
    else void rowRead(target,()=>rowFixture(target),copy);
  }
  function exportFixture(id:string,deliver:(name:string,fixture:string)=>void){
    const target=rowTarget(id,false);if(!target)return;
    const exportJson=(fixture:string)=>{
      const draft=getDraft(id)?.text??fixture;
      if(parseFixture(draft).valid)deliver(target.item.name,draft);
      else render({error:translate("Исправьте ошибки JSON перед экспортом.")});
    };
    const draft=getDraft(id);
    if(draft)exportJson(draft.text);
    else if(state.selection===id&&state.detail?.revision===target.revision)exportJson(state.detail.fixture);
    else void rowRead(target,()=>rowFixture(target),exportJson);
  }
  function save(){
    const draft=getDraft();if(!draft||draft.conflict||!parseFixture(draft.text).valid)return;
    replace(false,draft.text);
  }
  render();return{reset,load,select,hasDirtyDraft:()=>drafts.size>0,
    clearCommands:()=>{operations.clear();drafts.clear();},
    discardDocument:(doc:string,keepDraft=false)=>{if(!keepDraft){operations.delete(doc);drafts.delete(doc);}},
    refreshAccess:()=>render()};
}
