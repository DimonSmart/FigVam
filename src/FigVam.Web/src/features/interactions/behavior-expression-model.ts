import type { components } from '../../api/schema.generated';
export type Value = components['schemas']['PrototypeValue'];
export type Expression = components['schemas']['BehaviorExpression'];
export const emptyValue = (type:number):Value => type===0?{type,boolean:false}:type===1?{type,string:''}:{type,number:0};
export const literal = (type=0):Expression => ({type:'literal',value:emptyValue(type)});
export function expressionComplete(e:Expression|undefined,depth=1):boolean{
  if(!e||depth>16)return false;
  const uuid=(v:string)=>/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v);
  switch(e.type){
    case 'literal':return e.value.type>=0&&e.value.type<=2&&(!('number' in e.value)||e.value.number==null||Number.isFinite(Number(e.value.number)));
    case 'variable':return uuid(e.variableId);
    case 'controlValue':return uuid(e.nodeId);
    case 'eventValue':return true;
    case 'datasetValue':return uuid(e.datasetId)&&e.binding.path.every(p=>p.type==='property'?!!p.name:p.type==='index'&&Number(p.index)>=0)&&(!e.filter||(e.binding.operation===1&&expressionComplete(e.filter,depth+1)));
    case 'itemValue':return !(e.parent&&e.useBindingContext)&&e.binding.path.every(p=>p.type==='property'?!!p.name:p.type==='index'&&Number(p.index)>=0);
    case 'itemMetadata':return Number.isInteger(e.field)&&e.field>=0&&e.field<=4;
    case 'groupState':return Number.isInteger(e.field)&&e.field>=0&&e.field<=9;
    case 'collectionState':return uuid(e.repeaterId)&&Number.isInteger(e.field)&&e.field>=0&&e.field<=15&&(![3,11,12].includes(e.field)||e.scope!=null)&&(e.field===15?!!e.selectedItemBinding&&e.selectedItemBinding.path.every(p=>p.type==='property'?!!p.name:p.type==='index'&&Number(p.index)>=0):e.selectedItemBinding==null);
    case 'unary':return expressionComplete(e.operand,depth+1);
    case 'binary':return expressionComplete(e.left,depth+1)&&expressionComplete(e.right,depth+1);
    case 'if':return expressionComplete(e.condition,depth+1)&&expressionComplete(e.then,depth+1)&&expressionComplete(e.else,depth+1);
    default:return false;
  }
}
