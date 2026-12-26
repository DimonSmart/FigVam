import { t as translate } from "../../i18n/language";
import type { components } from '../../api/schema.generated';
import { requiredRecord, array, text } from '../../api/decode';
import { actionLabels, type ActionDraft, type ScenarioDraft } from './interaction-model';
export function toApiAction(action:ActionDraft):components['schemas']['PreviewAction']{
    switch(action.type){
      case 'navigate':case 'openOverlay':
        if(!action.screenId)throw new TypeError(translate("Выберите экран"));
        return action.type==='openOverlay'
          ? {type:action.type,screenId:action.screenId,...(action.configuration!=null?{configuration:action.configuration}:{})}
          : {type:action.type,screenId:action.screenId};
      case 'showVariant':return {type:action.type,variantId:action.variantId??null};
      case 'selectDataset':return {type:action.type,datasetId:action.datasetId??null};
      case 'resetControlValue':
        if(!action.nodeId)throw new TypeError(translate("Выберите элемент"));
        return {type:action.type,nodeId:action.nodeId};
      case 'setDemoValue':
        if(!action.nodeId)throw new TypeError(translate("Выберите элемент"));
        return {type:action.type,nodeId:action.nodeId,value:action.expression?null:action.value??null,expression:action.expression};
      case 'setVariable':if(!action.variableId||!action.expression)throw new TypeError(translate("Incomplete variable assignment"));return {type:action.type,variableId:action.variableId,expression:action.expression};
      case 'resetVariable':if(!action.variableId)throw new TypeError(translate("Select variable"));return {type:action.type,variableId:action.variableId};
      case 'collectionAction':if(!action.repeaterId||action.operation===undefined)throw new TypeError(translate("Select collection and operation"));return {type:action.type,repeaterId:action.repeaterId,operation:action.operation,expression:action.expression,view:action.view,sort:action.sort,scope:action.scope,target:action.target,changes:action.changes,destinationRepeaterId:action.destinationRepeaterId,destinationParentKey:action.destinationParentKey,beforeKey:action.beforeKey};
      case 'if':if(!action.condition)throw new TypeError(translate("Missing condition"));return {type:action.type,condition:action.condition,thenActions:(action.thenActions??[]).map(toApiAction),elseActions:(action.elseActions??[]).map(toApiAction)};
      case 'closeOverlay':case 'resetPreview':return {type:action.type};
      default:throw new TypeError(translate("Выберите действие"));
    }
}
export function toApiScenario(scenario:ScenarioDraft):components['schemas']['PreviewScenario']{
  if(scenario.event===null)throw new TypeError(translate("Выберите событие"));
  return {id:scenario.id,screenId:scenario.screenId,nodeId:scenario.nodeId,event:scenario.event,...(scenario.interactionPointId?{interactionPointId:scenario.interactionPointId}:{}),actions:scenario.actions.map(toApiAction)};
}
export function readAction(a:unknown):ActionDraft{const v=requiredRecord(a),type=text(v.type);if(!Object.hasOwn(actionLabels,type))throw new TypeError(translate("Неизвестное действие"));switch(type){case 'navigate':return{type,screenId:text(v.screenId)};case 'openOverlay':return{type,screenId:text(v.screenId),...(v.configuration!=null?{configuration:requiredRecord(v.configuration) as components['schemas']['OverlayConfiguration']}:{})};case 'showVariant':return{type,variantId:v.variantId==null?null:text(v.variantId)};case 'selectDataset':return{type,datasetId:v.datasetId==null?null:text(v.datasetId)};case 'resetControlValue':return{type,nodeId:text(v.nodeId)};case 'setDemoValue':return{type,nodeId:text(v.nodeId),value:v.value==null?null:text(v.value),...(v.expression==null?{}:{expression:v.expression as components['schemas']['BehaviorExpression']})};case 'setVariable':return{type,variableId:text(v.variableId),expression:requiredRecord(v.expression) as components['schemas']['BehaviorExpression']};case 'resetVariable':return{type,variableId:text(v.variableId)};case 'collectionAction':return{type,repeaterId:text(v.repeaterId),operation:Number(v.operation),...(v.expression==null?{}:{expression:v.expression as components['schemas']['BehaviorExpression']}),view:v.view as ActionDraft['view'],sort:v.sort as ActionDraft['sort'],scope:v.scope==null?null:Number(v.scope),target:v.target==null?undefined:Number(v.target),changes:v.changes as ActionDraft['changes'],destinationRepeaterId:v.destinationRepeaterId==null?undefined:text(v.destinationRepeaterId),destinationParentKey:v.destinationParentKey as ActionDraft['destinationParentKey'],beforeKey:v.beforeKey as ActionDraft['beforeKey']};case 'if':return{type,condition:requiredRecord(v.condition) as components['schemas']['BehaviorExpression'],thenActions:array(v.thenActions,readAction),elseActions:array(v.elseActions,readAction)};case 'closeOverlay':case 'resetPreview':return{type};default:throw new TypeError(translate("Неизвестное действие"));}}
export function readScenario(value:unknown):ScenarioDraft{const s=requiredRecord(value);if(typeof s.event!=='number'||!Number.isInteger(s.event))throw new TypeError(translate("Некорректное взаимодействие"));return{id:text(s.id),screenId:text(s.screenId),nodeId:text(s.nodeId),event:s.event,...(s.interactionPointId==null?{}:{interactionPointId:text(s.interactionPointId)}),actions:array(s.actions,readAction)};}
