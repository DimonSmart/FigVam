import {t} from '../i18n/language';
import type { AppearanceEffect, EffectsValue, FillLayer, FillPaint, FillsValue, FillValue, NodePropertyValue, ResolvableValue, ShadowValue } from '../core/tokens/token-model';
import { compatibleToken } from '../core/tokens/token-resolution';
import type { PropertyModel, RawValue } from './property-control-contract';

export type AppearanceValue=FillValue|FillsValue|EffectsValue;
export const blankPaint=():FillPaint=>({kind:'solid',color:{red:47,green:87,blue:191,alpha:255}});
export const blankShadow=():ShadowValue=>({type:'shadow',offsetX:0,offsetY:4,blurRadius:8,spreadRadius:0,color:{red:0,green:0,blue:0,alpha:64}});
export const newFill=():FillLayer=>({id:crypto.randomUUID(),enabled:true,paint:blankPaint()});
export type AppearanceMode='fills'|'effects'|'fill';
export type LegacyProperty=(name:string)=>NodePropertyValue|null|undefined;
export function upgradeAppearance(mode:'fills'|'effects',property:LegacyProperty):FillsValue|EffectsValue{
  if(mode==='fills'){
    const layers:FillLayer[]=[];
    const gradient=property('linearGradient'),background=property('backgroundColor');
    if(gradient?.type==='linearGradient')layers.push({id:crypto.randomUUID(),enabled:true,paint:{kind:'linear',angle:gradient.angle,stops:gradient.stops}});
    if(background?.type==='color'||background?.type==='token')layers.push({id:crypto.randomUUID(),enabled:true,
      paint:background.type==='color'?{kind:'solid',color:{red:background.red,green:background.green,blue:background.blue,alpha:background.alpha}}:{kind:'solid',colorTokenId:background.tokenId}});
    return {type:'fills',layers};
  }
  const effects:EffectsValue['layers']=[];
  for(const name of ['shadow','innerShadow','layerBlur','backgroundBlur'] as const){
    const value=property(name);
    let effect:AppearanceEffect|undefined;
    if(name==='shadow'||name==='innerShadow'){
      if(value?.type==='token')effect={kind:'shadow',inner:name==='innerShadow',tokenId:value.tokenId};
      else if(value?.type==='shadow')effect={kind:'shadow',inner:name==='innerShadow',shadow:value};
    }else if(value?.type==='number'&&value.value>0)
      effect={kind:'blur',background:name==='backgroundBlur',radius:value.value};
    else if(value?.type==='token')effect={kind:'blur',background:name==='backgroundBlur',tokenId:value.tokenId};
    if(effect)effects.push({id:crypto.randomUUID(),enabled:true,effect});
  }
  return {type:'effects',layers:effects};
}
export function readAppearance(raw:RawValue):AppearanceValue|null{
  if(typeof raw!=='string'||!raw)return null;
  try {const value=JSON.parse(raw);return value&&['fill','fills','effects'].includes(value.type)?value:null;}catch{return null;}
}
export function createAppearanceSpec(mode:AppearanceMode,model:PropertyModel,value:ResolvableValue|null|undefined,legacy?:LegacyProperty){
  const choices=(type:'Color'|'Fill'|'Shadow'|'Dimension')=>[...model.tokens.values()].filter(token=>compatibleToken(token,{tokenType:type,tokenCategory:type==='Dimension'?'Radius':null})).map(t=>[t.id,t.name] as const);
  // Raw JSON is the inspector's private draft value. The UI never exposes it;
  // the existing typed property/command validation is still authoritative.
  const initial=value?.type===mode?JSON.stringify(value):mode==='fill'?JSON.stringify({type:'fill',paint:blankPaint()}):'';
  return {kind:'appearance' as const,mode,model,legacy,choices,initial,count:1,label:mode==='fill'?t("Paint"):mode==='fills'?t("Fill layers"):t("Effect layers"),
    validate(raw:RawValue):{value?:AppearanceValue;error?:string;index?:number}{
      const data=readAppearance(raw);
      if(!data||data.type!==mode)return {error:t("Choose a paint or enable the layer collection.")};
      if(data.type!=='fill'&&(!Array.isArray(data.layers)||data.layers.length>16))return {error:t("Up to 16 layers are supported.")};
      return {value:data};
    },
    resolvedRaw(result:{value:ResolvableValue|null}):RawValue{return result.value?.type===mode?JSON.stringify(result.value):initial;}
  };
}
