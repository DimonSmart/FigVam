import { t as translate } from "../../i18n/language";
import type { components } from '../../api/schema.generated';
import { expressionComplete, literal } from './behavior-expression-model';
export type ActionKind='navigate'|'openOverlay'|'closeOverlay'|'showVariant'|'setDemoValue'|'resetControlValue'|'selectDataset'|'resetPreview'|'setVariable'|'resetVariable'|'if'|'collectionAction';
export interface ActionDraft {type:ActionKind|'';screenId?:string;configuration?:components['schemas']['OverlayConfiguration']|null;variantId?:string|null;datasetId?:string|null;nodeId?:string;value?:string|null;variableId?:string;expression?:components['schemas']['BehaviorExpression'];condition?:components['schemas']['BehaviorExpression'];thenActions?:ActionDraft[];elseActions?:ActionDraft[];repeaterId?:string;operation?:number;scope?:number|null;view?:components['schemas']['CollectionView']|null;sort?:components['schemas']['CollectionSort'][]|null;target?:number|null;changes?:components['schemas']['CollectionFieldExpression'][]|null;destinationRepeaterId?:string|null;destinationParentKey?:components['schemas']['BehaviorExpression'];beforeKey?:components['schemas']['BehaviorExpression']}
export interface ScenarioDraft {id:string;screenId:string;nodeId:string;event:number|null;interactionPointId?:string|null;actions:ActionDraft[]}
export const eventLabels = [translate("По нажатию"), translate("При изменении"), translate("При наведении"), translate("При уходе указателя"), translate("При отправке"), translate("При фокусе"), translate("Контекстное меню")];
export const actionLabels:Record<ActionKind,string> = {
  navigate: translate("Перейти на экран"), openOverlay: translate("Открыть оверлей"), closeOverlay: translate("Закрыть оверлей"),
  showVariant: translate("Переключить вариант"), setDemoValue: translate("Установить значение"), resetControlValue: translate("Сбросить значение контрола"),
  selectDataset: translate("Выбрать датасет"), resetPreview: translate("Сбросить Preview"), setVariable:translate("Set variable"),resetVariable:translate("Reset variable"),if:translate('If'),collectionAction:translate("Collection action")
};
export const noValue = '__null__';
export const id = (value:unknown) => typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value);
export const clone = <T,>(value:T):T => structuredClone(value);
export const isActionKind=(value:string):value is ActionKind=>Object.hasOwn(actionLabels,value);
export function actionComplete(a:ActionDraft) {
  switch (a.type) {
    case 'navigate': return id(a.screenId);
    case 'openOverlay': return id(a.screenId) && validOverlayConfiguration(a.configuration);
    case 'showVariant': return a.variantId === null || id(a.variantId);
    case 'selectDataset': return a.datasetId === null || id(a.datasetId);
    case 'resetControlValue': return id(a.nodeId);
    case 'setDemoValue': return id(a.nodeId) && (a.expression ? a.value===null && expressionComplete(a.expression) : a.value === null || typeof a.value === 'string' && a.value.length <= 4096);
    case 'setVariable':return id(a.variableId)&&expressionComplete(a.expression);
    case 'resetVariable':return id(a.variableId);
    case 'collectionAction': {
      if(!id(a.repeaterId)||!Number.isInteger(a.operation)||a.operation!<0||a.operation!>23)return false;
      if(a.operation!<=18)return (a.operation!==0||a.view!=null)&&(a.operation!==3||a.sort!=null)&&(![2,4,7].includes(a.operation!)||expressionComplete(a.expression))&&(a.operation!==10||a.scope!=null);
      if([19,21,22].includes(a.operation!)&&(!Number.isInteger(a.target)||a.target!<0||a.target!>3||a.target===1&&!expressionComplete(a.expression)))return false;
      if([19,20].includes(a.operation!)&&(!a.changes?.length||a.changes.length>100||!a.changes.every(c=>c.path.length>0&&c.path.length<=32&&c.path.every(p=>p.type==='property'&&!!p.name)&&expressionComplete(c.expression))))return false;
      return a.operation!==22||id(a.destinationRepeaterId)&&a.target!==2&&(!a.destinationParentKey||expressionComplete(a.destinationParentKey))&&(!a.beforeKey||expressionComplete(a.beforeKey));
    }
    case 'if':return expressionComplete(a.condition)&&!!a.thenActions?.length&&a.thenActions.every(actionComplete)&&!!a.elseActions&&a.elseActions.every(actionComplete);
    case 'closeOverlay': case 'resetPreview': return true;
    default: return false;
  }
}
export function emptyAction(type:string):ActionDraft {
  if(type==='setVariable')return {type,expression:literal()};
  if(type==='collectionAction')return {type,operation:1};
  if(type==='if')return {type,condition:literal(),thenActions:[{type:''}],elseActions:[]};
  if (type === 'setDemoValue') return { type, value: null };
  return { type:isActionKind(type)?type:'' };
}

export function parameter(action:ActionDraft):string|null|undefined {
  if (action.type === 'navigate' || action.type === 'openOverlay') return action.screenId;
  if (action.type === 'showVariant') return action.variantId === null ? noValue : action.variantId;
  if (action.type === 'selectDataset') return action.datasetId === null ? noValue : action.datasetId;
  if (action.type === 'setDemoValue' || action.type === 'resetControlValue') return action.nodeId;
  return '';
}


export function validOverlayConfiguration(c:ActionDraft['configuration']):boolean {
  if(c==null)return true;
  const mode=c.placementMode??0;
  const finite=(v:unknown)=>typeof v==='number'&&Number.isFinite(v);
  const optional=(v:unknown)=>v==null||finite(v);
  const size=(v:unknown,min:unknown,max:unknown)=>optional(v)&&optional(min)&&optional(max)&&
    (v==null||Number(v)>=0)&&(min==null||Number(min)>=0)&&(max==null||Number(max)>=Number(min??0));
  return [0,1,2,3].includes(mode)&&
    [0,1,2,3,4,5,6,7,8,9,10,11,12].includes(c.placement??0)&&
    [0,1,2,3].includes(c.overflowStrategy??3)&&[0,1,2].includes(c.outsideClickPolicy??0)&&
    [0,1,2].includes(c.widthMode??0)&&[0,1,2].includes(c.heightMode??0)&&
    size(c.width,c.minWidth,c.maxWidth)&&size(c.height,c.minHeight,c.maxHeight)&&
    optional(c.offsetX)&&optional(c.offsetY)&&
    (mode===3&&!c.useEventPoint?finite(c.pointX)&&finite(c.pointY):c.pointX==null&&c.pointY==null)&&(!c.useEventPoint||mode===3)&&
    (c.anchorNodeId==null||mode===2&&id(c.anchorNodeId))&&
    (!(c.matchAnchorWidth||c.dismissOnAnchorLeave)||mode===2)&&
    (!(c.modal??true)||((c.interactive??true)&&c.outsideClickPolicy!==2))&&
    (c.backdropColor==null||/^#[0-9a-f]{8}$/i.test(c.backdropColor))&&
    (c.backdropTokenId==null||id(c.backdropTokenId)&&c.backdropColor==null);
}
