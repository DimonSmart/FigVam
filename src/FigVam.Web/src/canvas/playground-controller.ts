import { t as translate } from "../i18n/language";
import type { components } from '../api/schema.generated';
import { ApiError } from '../api/api-client';
import { aborted, errorMessage, requiredRecord, text } from '../api/decode';
import type { Theme } from '../core/tokens/token-model';
import type { PlaygroundChromeState } from './chrome-contracts';
import type { ConfirmedPreviewSession, PreviewSessionController } from './preview-session-controller';

type Schema=components['schemas'];
export type ComponentSettings=Schema['ComponentPlaygroundStart'];
export interface PlaygroundExperiment<TContext> {
    view:PlaygroundChromeState; initial:ComponentSettings; confirmed:ComponentSettings|null;
    session:PreviewSessionController; side:'A'|'B';
    designContext:TContext|null; designKey:string|null; focus:HTMLElement|null; serial:number; running:boolean; queued:boolean; restoreQueued:boolean;
  }

interface Options<TContext> {
  context():TContext|null;
  other():PlaygroundExperiment<TContext>|null;
  readPath(path:string,query:Record<string,string|number>,signal:AbortSignal):Promise<Record<string,unknown>>;
  documentSignal():AbortSignal;
  publish(experiment:PlaygroundExperiment<TContext>,patch?:Partial<PlaygroundChromeState>):void;
  applyPlayback(result:ConfirmedPreviewSession):void;
  renderActive():void;
  resetDrafts():void;
  selectTheme(theme:Theme):void;
  theme():Theme;
}

/** Owns the active Playground experiment, its configuration queue and versioned session retries.
 * The renderer owns the actual viewport and draws the confirmed snapshots. */
export function createPlaygroundController<TContext extends {documentId:string;revision:number}>(options:Options<TContext>) {
  let playground:PlaygroundExperiment<TContext>|null=null;
  let playgroundTimer:ReturnType<typeof setTimeout>|undefined;
  function cancelScheduled(){clearTimeout(playgroundTimer);playgroundTimer=undefined;}
  function begin(experiment:PlaygroundExperiment<TContext>){cancelScheduled();playground=experiment;}
  function end(){const previous=playground;playground=null;cancelScheduled();return previous;}
  async function loadPlaygroundFixture(datasetId:string):Promise<string>{
    const p=playground;
    if(!p||p.view.configuration.datasetId!==datasetId)throw new Error(translate("Dataset не выбран."));
    const data=await options.readPath('datasets/'+encodeURIComponent(datasetId)+'/fixture',{},options.documentSignal());
    if(playground!==p||p.view.configuration.datasetId!==datasetId)throw new DOMException('Cancelled','AbortError');
    if(data.datasetId!==datasetId)throw new Error(translate("Получен другой Dataset."));
    return text(data.fixtureJson);
  }

  async function loadPlaygroundChoices(kind:'components'|'datasets'){
    const p=playground,source=options.context();if(!p||!source)return;
    const component=kind==='components';
    if(component?p.view.slotComponentsLoading:p.view.datasetLoading)return;
    const old=component?p.view.slotComponents??[]:p.view.datasetTotal===undefined?[]:p.view.datasets??[];
    const total=component?p.view.slotComponentsTotal:p.view.datasetTotal;
    if(total!==undefined&&old.length>=total)return;
    const current=()=>options.context()===source&&(playground===p||options.other()===p);
    const patch=(value:Partial<PlaygroundChromeState>)=>{
      if(!current())return;
      // Choices are revision-pinned metadata shared by both experiments.
      for(const experiment of [playground,options.other()])if(experiment){
        if(experiment===playground)options.publish(experiment,value);
        else experiment.view={...experiment.view,...value};
      }
    };
    patch(component?{slotComponentsLoading:true,slotComponentsError:undefined}:{datasetLoading:true,datasetError:undefined});
    try{
      const data=await options.readPath(kind,{offset:old.length,limit:100},options.documentSignal());
      const total=Number(data.total);
      if(!Array.isArray(data.items)||Number(data.offset)!==old.length||!Number.isSafeInteger(total)||
        total<old.length+data.items.length||!data.items.length&&old.length<total)
        throw new Error(translate("Сервер вернул неполный список."));
      const rows=data.items.map(requiredRecord);
      const ids=new Set(old.map(d=>d.id));
      for(const row of rows){const id=text(row.id);if(ids.has(id))throw new Error(translate("Повторяющийся идентификатор."));ids.add(id);}
      if(component)patch({slotComponents:[...p.view.slotComponents??[],...rows as unknown as Schema['ComponentDefinition'][]],slotComponentsTotal:total});
      else patch({datasets:[...(p.view.datasetTotal===undefined?[]:p.view.datasets??[]),...rows.map(row=>({id:text(row.id),name:text(row.name)}))],datasetTotal:total});
    }catch(error){
      if(!aborted(error))patch(component?{slotComponentsError:errorMessage(error)}:{datasetError:errorMessage(error)});
    }finally{
      patch(component?{slotComponentsLoading:false}:{datasetLoading:false});
    }
  }

  function structuralSettings(value:ComponentSettings){
    return JSON.stringify([value.definitionId,value.variantId,value.templateRole??null,value.datasetId??null,value.sourceInstanceId??null,value.sourceControlId??null,value.sourceTabId??null,value.ignoreSourceOverrides??false,value.useSourceVariant??false,value.overrides??{},value.slots??null,value.controlContext??null,value.tabs??null,value.datasetFixtureJson??null,value.initialVariables??null,value.rootSize??null]);
  }

  async function refreshPlaygroundParameters(p:PlaygroundExperiment<TContext>,settings:ComponentSettings,serial:number) {
    try {
      const result=await options.readPath('components/'+settings.definitionId,settings.variantId?{variantId:settings.variantId}:{},options.documentSignal());
      if(playground===p&&p.serial===serial)options.publish(p,{effective:requiredRecord(result.effectiveParameters??{}) as Schema['ComponentResponse']['effectiveParameters']});
    }catch(error){if(playground===p&&p.serial===serial&&!aborted(error))options.publish(p,{error:errorMessage(error)});}
  }

  async function flushPlayground(p:PlaygroundExperiment<TContext>,restore=false,retry=false) {
    const context=options.context();
    if(playground!==p||!context)return;
    if(p.running){p.queued=true;p.restoreQueued=restore;return;}
    p.running=true;
    const settings=restore?p.initial:p.view.configuration,serial=++p.serial;
    options.publish(p,{busy:true,error:undefined});
    try{
      const changed=!p.confirmed||structuralSettings(p.confirmed)!==structuralSettings(settings)||restore;
      const opening=!p.session.hasSession;
      let result:Awaited<ReturnType<PreviewSessionController['openComponent']>>;
      try{
        result=opening
          ? await p.session.openComponent(context.documentId,context.revision,settings)
          : restore?await p.session.restoreComponent()
          : changed?await p.session.configureComponent(settings)
          : await p.session.execute(4,undefined,{theme:settings.theme,viewport:settings.viewport});
      }catch(error){
        // Reconcile ambiguous responses on the same session. Only explicit Retry
        // after a definite expiry may start another session, and its restore
        // baseline must still be the original experiment configuration.
        if(!retry||!(error instanceof ApiError)||error.code!=='PREVIEW_SESSION_NOT_FOUND'||playground!==p||options.context()!==context)throw error;
        result=await p.session.openComponent(context.documentId,context.revision,p.initial);
        if(playground!==p)return;
        p.confirmed=p.initial;
        if(JSON.stringify(settings)!==JSON.stringify(p.initial))result=await p.session.configureComponent(settings);
        options.resetDrafts();
      }
      if(playground!==p)return;
      if(opening&&!p.confirmed)p.initial=settings;
      p.confirmed=settings;
      if(p.serial!==serial)return;
      if(changed){options.resetDrafts();}
      options.selectTheme(settings.theme===1?'Dark':'Light');
      if(p.view.resources)options.publish(p,{resources:{...p.view.resources,theme:options.theme()}});
      options.publish(p,{configuration:settings,busy:false,error:undefined});
      options.applyPlayback(result);
      void refreshPlaygroundParameters(p,settings,serial);
    }catch(error){
      if(playground!==p||p.serial!==serial||aborted(error))return;
      // A definitive configuration rejection leaves the previous confirmed
      // experiment intact. Do not label its runtime with an unapplied draft.
      const rejected=error instanceof ApiError&&(error.status===400||error.status===413);
      options.publish(p,{busy:false,error:errorMessage(error),...(rejected&&p.confirmed?{configuration:p.confirmed}:{})});
      if(p.session.confirmed){options.applyPlayback(p.session.confirmed);options.renderActive();}
    }finally{
      p.running=false;
      if(playground===p&&p.queued){const queuedRestore=p.restoreQueued;p.queued=false;p.restoreQueued=false;void flushPlayground(p,queuedRestore);}
    }
  }

  function configurePlayground(patch:Partial<ComponentSettings>) {
    const p=playground;if(!p)return;
    p.serial++;clearTimeout(playgroundTimer);
    options.publish(p,{configuration:{...p.view.configuration,...patch},busy:true,error:undefined});
    playgroundTimer=setTimeout(()=>void flushPlayground(p),180);
  }

  function restorePlayground() {
    const p=playground;if(!p)return;
    clearTimeout(playgroundTimer);
    options.publish(p,{configuration:p.initial,busy:true,error:undefined});
    void flushPlayground(p,true);
  }


  function retry(){if(!playground)return false;cancelScheduled();void flushPlayground(playground,false,true);return true;}
  return {get active(){return playground;},begin,end,cancelScheduled,
    loadFixture:loadPlaygroundFixture,loadChoices:loadPlaygroundChoices,configure:configurePlayground,
    restore:restorePlayground,flush:flushPlayground,refreshParameters:refreshPlaygroundParameters,retry};
}
