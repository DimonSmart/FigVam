import { t as translate } from "../i18n/language";
import { guidedExpectationError, guidedClickKind, readGuidedPause, validGuidedSpeed, guidedNeedsScreen, guidedPresentationOnly, guidedStepDelay, matchesGuidedAction, type GuidedPresentation, type GuidedMode, type GuidedScenario, type GuidedStep } from './guided-preview';
import type { CanvasNode } from './canvas-model';
import type { PreviewChromeSink } from './chrome-contracts';
import type { ConfirmedPreviewSession, ControlInteraction } from './preview-session-controller';
import { requiredRecord, text } from '../api/decode';

interface Options {
  chrome:Pick<PreviewChromeSink,'patch'>;
  host:HTMLElement;
  baseSurface:string;
  occurrences():readonly {node:CanvasNode;surface:string}[];
  screenId():string|undefined;
  confirmed():ConfirmedPreviewSession|null;
  execute(interaction:ControlInteraction):Promise<void>;
}

/** Owns the scenario run, timing, highlighting and interpretation of confirmed Preview actions. */
export function createGuidedPlayback(options:Options) {
  type GuidedRun={scenario:GuidedScenario;mode:GuidedMode;index:number;busy:boolean;paused:boolean;remainingMs?:number;settings:GuidedPresentation;blocked?:string};
  let guided:GuidedRun|null=null, guidedTimer:ReturnType<typeof setTimeout>|undefined;
  let renderedGuidedScreen:string|null=null;
  let timerDeadline=0;
  function clearTimer(){clearTimeout(guidedTimer);guidedTimer=undefined;}
  // A screen can stay open while its runtime state changes every visible node.
  // Only inspect targets after the confirmed session version has been mounted.
  function renderedCurrentSession(){
    const confirmed=options.confirmed();
    return !!confirmed&&options.screenId()!==undefined&&options.screenId()===renderedGuidedScreen&&
      options.host.dataset.previewSessionId===confirmed.sessionId&&
      options.host.dataset.previewSessionVersion===String(confirmed.version);
  }
  let highlight:HTMLElement|null=null;
  function clearGuidedTarget(){
    highlight?.removeAttribute('data-guided-target');highlight=null;
  }
  function stopGuided(){
    clearTimer();guided=null;clearGuidedTarget();options.chrome.patch({guided:undefined});
  }
  function guidedVisual(nodeId:string){
    const target=options.occurrences().find(({node,surface})=>surface===options.baseSurface&&node.id===nodeId)?.node;
    if(!target)return null;
    const visual=options.host.querySelector<HTMLElement>('.preview-screen[data-preview-instance=""]:not([inert]) [data-visual-node="'+CSS.escape(target.id)+'"]');
    return visual?.getClientRects().length?{target,visual}:null;
  }
  function targetForStep(step:GuidedStep){
    const id=step.actionNodeId??step.nodeId;
    const found=id?guidedVisual(id):null;
    if(!found)return null;
    const {target,visual}=found;
    if(step.actionNodeId&&step.nodeId){
      const byId=new Map(options.occurrences().filter(o=>o.surface===options.baseSurface).map(o=>[o.node.id,o.node]));
      let current:CanvasNode|undefined=target;
      while(current&&current.id!==step.nodeId)current=byId.get(current.parentId);
      if(!current)return null;
    }
    const available=(element:HTMLElement|null)=>!!element&&element.getClientRects().length>0&&
      !element.closest('[inert]')&&!element.matches(':disabled,[aria-disabled="true"]');
    if(step.action==='click'){
      const toggle=options.occurrences().find(({node,surface})=>surface===options.baseSurface&&
        node.togglePart?.controlId===target.id)?.node;
      if(toggle?.togglePart){
        if(!toggle.togglePart.enabled)return null;
        const part=guidedVisual(toggle.id)?.visual;
        const role=toggle.togglePart.kind==='RadioButton'?'radio':toggle.togglePart.kind==='Switch'?'switch':'checkbox';
        const surface=toggle.togglePart.native?part?.querySelector<HTMLElement>(':scope > button[role="'+role+'"]'):
          part?.matches('[role="'+role+'"]')?part:null;
        return available(surface??null)?{...found,clickRole:'ClickSurface'}:null;
      }
      if(!guidedClickKind(target.kind))return null;
      const surface=visual.querySelector<HTMLElement>(':scope > button');
      return available(surface)?{...found,clickRole:target.kind==='Button'?undefined:'ClickSurface'}:null;
    }
    if(step.action==='note')return {...found,clickRole:undefined};
    const input=options.occurrences().find(({node,surface})=>surface===options.baseSurface&&
      node.textInputPart?.controlId===target.id&&node.textInputPart.role==='InputEditor')?.node;
    const part=input?guidedVisual(input.id)?.visual:visual;
    const editor=part?.querySelector<HTMLElement>(':scope > :is(input,textarea):not([readonly]):not([type=password])')??null;
    return (input||target.kind==='TextInput')&&input?.textInputPart?.isPassword!==true&&input?.textInputPart?.enabled!==false&&available(editor)
      ?{...found,clickRole:undefined}:null;
  }
  let lastGuidedView='';
  function syncGuided(){
    const run=guided;if(!run)return;
    const step=run.scenario.steps[run.index];
    const currentScreen=options.screenId();
    const loaded=renderedCurrentSession();
    let visual:HTMLElement|null=null;
    if(step&&loaded&&!run.blocked&&!run.busy){
      if(guidedNeedsScreen(step)&&currentScreen!==step.screenId)run.blocked=translate("Для этого шага нужен другой экран. Проверьте переход в прототипе.");
      else{
        const target=step.nodeId?targetForStep(step):null;
        const marked=step.highlight?guidedVisual(step.highlight.nodeId):((run.mode==='try'||(run.scenario.implicitHighlights??!run.scenario.markdown)&&step.text)?target:null);
        if(step.nodeId&&!target||step.highlight&&!marked)run.blocked=translate("Элемент не найден, скрыт или недоступен на этом экране.");
        else if(run.settings.highlights)visual=marked?.visual??null;
      }
    }
    const confirmed=options.confirmed();
    if(step?.action==='require'&&loaded&&!run.blocked&&!run.busy&&!run.paused&&confirmed){
      settleGuided(run,step,confirmed);return;
    }
    if(highlight!==visual){
      clearGuidedTarget();highlight=visual;
      highlight?.scrollIntoView({block:'nearest',inline:'nearest'});
    }
    if(highlight&&!highlight.hasAttribute('data-guided-target'))highlight.setAttribute('data-guided-target','');
    const phase=run.blocked?'blocked':!step?'complete':!loaded?'loading':'step';
    const current=JSON.stringify([run.scenario.id,run.mode,phase,run.index,run.blocked,run.busy,run.paused,run.settings]);
    if(current!==lastGuidedView){
      lastGuidedView=current;
      const caption=step?.text?step:run.scenario.steps.slice(0,run.index).reverse().find(previous=>!!previous.text);
      options.chrome.patch({guided:{name:run.scenario.name,mode:run.mode,index:Math.min(run.index+1,run.scenario.steps.length),
        total:run.scenario.steps.length,text:caption?.text??'',heading:step?.heading,phase,action:step?.action,
        message:run.blocked,busy:run.busy,paused:run.paused}});
    }
    if(!step||phase!=='step'||run.mode!=='watch'||run.busy||run.paused||guidedTimer!==undefined)return;
    const delay=run.remainingMs??guidedStepDelay(run.scenario.steps,run.index,run.settings);
    timerDeadline=performance.now()+delay;
    guidedTimer=setTimeout(()=>{
      guidedTimer=undefined;
      if(guided===run&&!run.paused&&run.scenario.steps[run.index]===step)advanceGuided();
    },delay);
  }
  function togglePause(){
    const run=guided;
    if(!run||run.mode!=='watch'||run.blocked||!run.scenario.steps[run.index])return;
    run.paused=!run.paused;
    if(run.paused&&guidedTimer!==undefined){
      run.remainingMs=Math.max(0,timerDeadline-performance.now());
      clearTimer();
    }
    syncGuided();
  }
  function advanceGuided(){
    const run=guided,step=run?.scenario.steps[run.index],result=options.confirmed();
    if(!run||!step||!result||run.blocked||run.busy||
      !renderedCurrentSession()||guidedNeedsScreen(step)&&renderedGuidedScreen!==step.screenId)return;
    if(guidedPresentationOnly(step.action)||step.action==='require'){settleGuided(run,step,result);return;}
    if(run.mode==='try')return;
    const target=targetForStep(step);
    if(!step.nodeId||!target){run.blocked=translate("Элемент больше недоступен.");syncGuided();return;}
    const interaction:ControlInteraction=step.action==='click'
      ?{nodeId:target.target.id,event:'Click',role:target.clickRole,targetSurfaceId:options.baseSurface,hasValue:false}
      :{nodeId:target.target.id,event:'Change',targetSurfaceId:options.baseSurface,hasValue:true,value:step.value};
    clearTimer();run.remainingMs=undefined;run.busy=true;syncGuided();
    void options.execute(interaction).finally(()=>{
      if(guided!==run||!run.busy)return;
      run.busy=false;
      if(run.scenario.steps[run.index]===step&&!run.blocked)run.blocked=translate("Preview не подтвердил действие.");
      syncGuided();
    });
  }
  function settleGuided(run:GuidedRun, step:GuidedStep, result:ConfirmedPreviewSession, rejection?:string){
    if(guided!==run||run.blocked||run.scenario.steps[run.index]!==step)return;
    clearTimer();run.remainingMs=undefined;
    const snapshot=requiredRecord(result.preview.session);
    const selection=requiredRecord(snapshot.selection);
    run.busy=false;
    run.blocked=rejection??guidedExpectationError(step,text(selection.screenId),requiredRecord(snapshot.variableValues??{}));
    if(!run.blocked){run.index++;clearGuidedTarget();}
    syncGuided();
  }

  function begin(scenario:GuidedScenario,mode:GuidedMode,settings:GuidedPresentation){
    clearTimer();
    guided={scenario,mode,index:0,busy:false,paused:false,settings:{speed:validGuidedSpeed(settings.speed)?settings.speed:1,
      highlights:settings.highlights,pauseMs:readGuidedPause(settings.pauseMs)}};
    lastGuidedView='';renderedGuidedScreen=null;
  }
  function rendered(screenId:string|null){renderedGuidedScreen=screenId;syncGuided();}
  function fail(message:string){if(guided){clearTimer();guided.blocked=message;syncGuided();}}
  function capture(interaction:ControlInteraction|undefined,automatic:boolean):((result:ConfirmedPreviewSession)=>void)|null{
    const run=guided,step=run?.scenario.steps[run.index];
    if(run&&run.mode!=='try'&&step&&!automatic&&interaction&&['Click','Change','Submit'].includes(interaction.event))return null;
    const observes=!!(run&&step&&interaction&&renderedGuidedScreen===step.screenId&&matchesGuidedAction(step,interaction));
    return result=>{
      if(observes&&run&&step)settleGuided(run,step,result,result.simulation?.simulationStatus==='Rejected'
        ?result.simulation.diagnostics[0]?.message??translate("Действие отклонено в Preview.")
        :!result.simulation||Number(result.simulation.completedEventCount)<1?translate("Preview не подтвердил действие."):undefined);
      else if(step&&guidedNeedsScreen(step)&&run===guided&&interaction&&options.screenId()!==step.screenId&&guided)
        fail(translate("Открыт другой экран. Начните сценарий заново или продолжите без подсказок."));
    };
  }
  return {get active(){return guided!==null;},begin,rendered,fail,capture,sync:syncGuided,advance:advanceGuided,togglePause,stop:stopGuided};
}
