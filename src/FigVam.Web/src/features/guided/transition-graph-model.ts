import { t } from '../../i18n/language';
import { actionLabels, eventLabels, type ActionDraft, type ScenarioDraft } from '../interactions/interaction-model';
import { describeExpression } from '../interactions/behavior-expression-editor';
import type { GuideScreen } from './guided-workspace';

export type GraphAction = { scenarioId:string; path:string; trigger:string; event:string; condition:string; action:string };
export type GraphNode = {screen:GuideScreen; local:GraphAction[]; overlay:boolean};
export type GraphEdge = {id:string; source:string; target:string; kind:'navigate'|'openOverlay'; actions:GraphAction[]};
export type TransitionGraph = {nodes:GraphNode[]; edges:GraphEdge[]};

/** This is an event-to-target overview, not an execution log. Conditional
 * branches are possible routes; reset/close overlay have no static destination. */
export function projectTransitionGraph(screens:GuideScreen[], scenarios:ScenarioDraft[],
  names:ReadonlyMap<string,string>):TransitionGraph {
  const nodes=new Map(screens.map(screen=>[screen.id,{screen,local:[],overlay:false} as GraphNode]));
  const edges=new Map<string,GraphEdge>();
  for(const scenario of scenarios){
    const source=nodes.get(scenario.screenId);
    if(!source)continue;
    const trigger=names.get(scenario.nodeId)||scenario.nodeId.slice(0,8);
    const event=eventLabels[scenario.event??-1]??String(scenario.event);
    function walk(actions:ActionDraft[],path:string,conditions:string[]){
      actions.forEach((action,index)=>{
        const id=path+(index+1);
        if(action.type==='if'){
          const condition=action.condition?describeExpression(action.condition,null):'?';
          walk(action.thenActions??[],id+'.T.',[...conditions,t('If')+' '+condition]);
          walk(action.elseActions??[],id+'.F.',[...conditions,t('Else')+' ('+condition+')']);
          return;
        }
        if(!action.type)return;
        const detail:GraphAction={scenarioId:scenario.id,path:id,trigger,event,condition:conditions.join(' / '),action:actionLabels[action.type]};
        const target=action.screenId?nodes.get(action.screenId):undefined;
        if((action.type==='navigate'||action.type==='openOverlay')&&target){
          if(action.type==='openOverlay')target.overlay=true;
          const key=[scenario.screenId,action.screenId,action.type].join(':');
          let edge=edges.get(key);
          if(!edge){edge={id:key,source:scenario.screenId,target:target.screen.id,kind:action.type,actions:[]};edges.set(key,edge);}
          edge.actions.push(detail);
        }else source!.local.push(detail);
      });
    }
    walk(scenario.actions,'',[]);
  }
  return {nodes:[...nodes.values()],edges:[...edges.values()]};
}
