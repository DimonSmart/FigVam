import { requiredRecord, text, array } from '../api/decode';
import { normalizedTokenType, normalizedTokenCategory } from '../core/tokens/token-resolution';
import type { AppearanceEffect, FillPaint, GradientStop, ColorChannels, DesignToken, NodePropertyValue, PropertyDefinition, ShadowValue, Theme, TokenExpression, TokenValue } from '../core/tokens/token-model';
import type { Bounds, CanvasNode, CanvasKind, LayoutBox, NodeProperties, DisclosureOwner, DisclosurePart, DisclosureVisualPart } from './canvas-model';
import type { RenderModel } from './screen-renderer';

export function number(value:unknown):number {
  if(typeof value!=='number'||!Number.isFinite(value))throw new TypeError('Invalid numeric field in render model');
  return value;
}
function bool(value:unknown):boolean {
  if(typeof value!=='boolean')throw new TypeError('Invalid boolean field in render model');
  return value;
}
export function readTheme(value:unknown):Theme {
  if(value!=='Light'&&value!=='Dark')throw new TypeError('Invalid document theme');
  return value;
}
function color(value:unknown):ColorChannels {
  const c=requiredRecord(value);return {red:number(c.red),green:number(c.green),blue:number(c.blue),alpha:number(c.alpha)};
}
function shadow(value:Record<string,unknown>):ShadowValue {
  return {type:'shadow',offsetX:number(value.offsetX),offsetY:number(value.offsetY),blurRadius:number(value.blurRadius),spreadRadius:number(value.spreadRadius),color:color(value.color)};
}
function expression(value:unknown):TokenExpression {
  const v=requiredRecord(value);
  if(v.expression==='alias')return {expression:'alias',tokenId:text(v.tokenId)};
  if(v.expression==='literal')return {expression:'literal',value:tokenValue(v.value)};
  throw new TypeError('Invalid token expression');
}
function stop(value:unknown):GradientStop{
  const v=requiredRecord(value);
  return {position:number(v.position),color:v.color==null?null:color(v.color),tokenId:v.tokenId==null?null:text(v.tokenId)};
}
export function paint(value:unknown):FillPaint{
  const p=requiredRecord(value);
  switch(p.kind){
    case 'solid':return {kind:'solid',color:p.color==null?null:color(p.color),colorTokenId:p.colorTokenId==null?null:text(p.colorTokenId)};
    case 'linear':return {kind:'linear',angle:number(p.angle),stops:array(p.stops,stop)};
    case 'radial':return {kind:'radial',centerX:number(p.centerX??.5),centerY:number(p.centerY??.5),stops:array(p.stops,stop)};
    case 'image':{
      const fit=p.fit??'Cover';if(fit!=='Cover'&&fit!=='Contain'&&fit!=='Stretch')throw new TypeError('Invalid image fit');
      return {kind:'image',assetId:text(p.assetId),fit,focalX:number(p.focalX??.5),focalY:number(p.focalY??.5)};
    }
    default:throw new TypeError('Invalid fill paint');
  }
}
function appearanceEffect(value:unknown):AppearanceEffect{
 const v=requiredRecord(value),tokenId=v.tokenId==null?null:text(v.tokenId);
 if(v.kind==='shadow')return {kind:'shadow',inner:bool(v.inner),shadow:v.shadow==null?null:shadow(requiredRecord(v.shadow)),tokenId};
 if(v.kind==='blur')return {kind:'blur',background:bool(v.background),radius:v.radius==null?null:number(v.radius),tokenId};
 throw new TypeError('Invalid effect');
}
function tokenValue(value:unknown):TokenValue {
  const v=requiredRecord(value);
  switch(v.type){
    case 'color':return {type:'color',...color(v)};
    case 'fill':return {type:'fill',paint:paint(v.paint)};
    case 'shadow':return shadow(v);
    case 'shadowFields':return {type:'shadowFields',offsetX:number(v.offsetX),offsetY:number(v.offsetY),blurRadius:number(v.blurRadius),spreadRadius:number(v.spreadRadius),color:expression(v.color)};
    case 'spacing':case 'dimension':case 'number':case 'fontWeight':return {type:v.type,value:number(v.value)};
    case 'fontFamily':return {type:'fontFamily',value:text(v.value)};
    case 'geometry':return {type:'geometry',radius:number(v.radius)};
    case 'typography':return {type:'typography',fontFamily:text(v.fontFamily),fontSize:number(v.fontSize),fontWeight:number(v.fontWeight),lineHeight:number(v.lineHeight),letterSpacing:v.letterSpacing==null?undefined:number(v.letterSpacing)};
    case 'typographyFields':return {type:'typographyFields',fontFamily:expression(v.fontFamily),fontSize:expression(v.fontSize),fontWeight:expression(v.fontWeight),lineHeight:expression(v.lineHeight),letterSpacing:v.letterSpacing==null?undefined:expression(v.letterSpacing)};
    default:throw new TypeError('Invalid token value');
  }
}
export function nodeProperty(value:unknown):NodePropertyValue {
  const v=requiredRecord(value);
  switch(v.type){
    case 'richText':return {type:'richText',runs:array(v.runs,r=>{const x=requiredRecord(r);return {text:text(x.text),bold:x.bold==null?null:bool(x.bold),italic:x.italic==null?null:bool(x.italic),underline:x.underline==null?null:bool(x.underline),fontSize:x.fontSize==null?null:number(x.fontSize),color:x.color==null?null:text(x.color),colorTokenId:x.colorTokenId==null?null:text(x.colorTokenId)};})};
    case 'fills':return {type:'fills',layers:array(v.layers,item=>{const x=requiredRecord(item);return {id:text(x.id),enabled:x.enabled!==false,paint:x.paint==null?null:paint(x.paint),tokenId:x.tokenId==null?null:text(x.tokenId)};})};
    case 'effects':return {type:'effects',layers:array(v.layers,item=>{const x=requiredRecord(item);return {id:text(x.id),enabled:x.enabled!==false,effect:appearanceEffect(x.effect)};})};
    case 'path': return {type:'path',closed:bool(v.closed),points:array(v.points,item=>{
      const p=requiredRecord(item),point=(value:unknown)=>{const a=requiredRecord(value);return {x:number(a.x),y:number(a.y)};};
      return {...point(p),incoming:p.incoming==null?null:point(p.incoming),outgoing:p.outgoing==null?null:point(p.outgoing),smooth:p.smooth===true};
    })};
    case 'linearGradient': return {type:'linearGradient',angle:number(v.angle),stops:array(v.stops, item=>{
      const stop=requiredRecord(item);
      return {position:number(stop.position),color:stop.color==null?null:color(stop.color),tokenId:stop.tokenId==null?null:text(stop.tokenId)};
    })};
    case 'color':return {type:'color',...color(v)};
    case 'shadow':return shadow(v);
    case 'string':case 'enum':return {type:v.type,value:text(v.value)};
    case 'number':return {type:'number',value:number(v.value)};
    case 'boolean':return {type:'boolean',value:bool(v.value)};
    case 'token':return {type:'token',tokenId:text(v.tokenId)};
    case 'asset':return {type:'asset',assetId:text(v.assetId)};
    case 'style':return {type:'style',styleId:text(v.styleId)};
    case 'typography':return {type:'typography',value:tokenValue(v.value)};
    default:throw new TypeError('Invalid node property');
  }
}
export function properties(value:unknown):NodeProperties {
  return Object.fromEntries(Object.entries(requiredRecord(value)).map(([name,v])=>[name,nodeProperty(v)]));
}
export function token(value:unknown):DesignToken {
  const v=requiredRecord(value),type=normalizedTokenType(v.type),category=normalizedTokenCategory(v.category),values=requiredRecord(v.values);
  if(type===null)throw new TypeError('Invalid token type');
  return {id:text(v.id),name:text(v.name),type,category,values:{Light:values.Light==null?undefined:expression(values.Light),Dark:values.Dark==null?undefined:expression(values.Dark)}};
}
function definition(value:unknown):PropertyDefinition {
  const v=requiredRecord(value);
  return {type:text(v.type),dataBindingExpectedTypes:v.dataBindingExpectedTypes==null?undefined:array(v.dataBindingExpectedTypes,number),enumValues:v.enumValues==null?undefined:array(v.enumValues,text),required:v.required===true,pattern:v.pattern==null?null:text(v.pattern),styleType:v.styleType==null?null:typeof v.styleType==='number'?v.styleType:text(v.styleType),tokenType:normalizedTokenType(v.tokenType),tokenCategory:normalizedTokenCategory(v.tokenCategory),
    legacyTokenType:normalizedTokenType(v.legacyTokenType),minimum:v.minimum==null?null:number(v.minimum),
    maximum:v.maximum==null?null:number(v.maximum),maxLength:v.maxLength==null?null:number(v.maxLength),
    numericFontWeight:v.numericFontWeight===true,richTextAllowed:v.richTextAllowed===true,defaultValue:v.defaultValue==null?null:nodeProperty(v.defaultValue)};
}
export function kind(value:unknown):CanvasKind & {kind:string} {
  const v=requiredRecord(value);
  return {kind:text(v.kind),semanticRole:text(v.semanticRole),canContainChildren:bool(v.canContainChildren),
    previewEvents:array(v.previewEvents,number),
    properties:Object.fromEntries(Object.entries(requiredRecord(v.properties)).map(([name,d])=>[name,definition(d)]))};
}
function bounds(value:unknown):Bounds {
  const v=requiredRecord(value);return{x:number(v.x),y:number(v.y),width:number(v.width),height:number(v.height)};
}
export function box(value:unknown):LayoutBox & {objectId:string} {
  const v=requiredRecord(value);const scroll=v.scrollState==null?null:requiredRecord(v.scrollState);return{objectId:text(v.objectId),bounds:bounds(v.bounds),clip:v.clip==null?null:bounds(v.clip),...(v.viewportBounds==null?{}:{viewportBounds:bounds(v.viewportBounds)}),...(v.viewportClip==null?{}:{viewportClip:bounds(v.viewportClip)}),...(v.stickyOffsetX==null?{}:{stickyOffsetX:number(v.stickyOffsetX)}),...(v.stickyOffsetY==null?{}:{stickyOffsetY:number(v.stickyOffsetY)}),...(scroll==null?{}:{scrollState:{x:number(scroll.x),y:number(scroll.y),minimumX:number(scroll.minimumX),maximumX:number(scroll.maximumX),minimumY:number(scroll.minimumY),maximumY:number(scroll.maximumY)}}),...(v.originX==null?{}:{originX:number(v.originX)}),...(v.originY==null?{}:{originY:number(v.originY)}),...(v.gridColumnBounds==null?{}:{gridColumnBounds:array(v.gridColumnBounds,bounds)}),...(v.gridRowBounds==null?{}:{gridRowBounds:array(v.gridRowBounds,bounds)}),...(v.gridColumnFillResize==null?{}:{gridColumnFillResize:array(v.gridColumnFillResize,number)}),...(v.gridRowFillResize==null?{}:{gridRowFillResize:array(v.gridRowFillResize,number)}),...(v.gridColumn==null?{}:{gridColumn:number(v.gridColumn)}),...(v.gridRow==null?{}:{gridRow:number(v.gridRow)}),...(v.splitterBounds==null?{}:{splitterBounds:bounds(v.splitterBounds)}),...(v.splitActualRatio==null?{}:{splitActualRatio:number(v.splitActualRatio)}),...(v.splitAvailableLength==null?{}:{splitAvailableLength:number(v.splitAvailableLength)}),...(v.splitMinimumRatio==null?{}:{splitMinimumRatio:number(v.splitMinimumRatio)}),...(v.splitMaximumRatio==null?{}:{splitMaximumRatio:number(v.splitMaximumRatio)})};
}
type Schema=import('../api/schema.generated').components['schemas'];
function componentValue(value:unknown):Schema['ComponentValue'] {
  const x=requiredRecord(value);
  switch(x.valueType){
    case 'text':case 'enum':return{valueType:x.valueType,value:text(x.value)};
    case 'bool':return{valueType:'bool',value:bool(x.value)};
    case 'number':return{valueType:'number',value:number(x.value)};
    case 'asset':return{valueType:'asset',assetId:text(x.assetId)};
    case 'token':return{valueType:'token',tokenId:text(x.tokenId)};
    case 'style':return{valueType:'style',styleId:text(x.styleId)};
    default:throw new TypeError('Invalid component value');
  }
}
function templateAssignment(value:unknown):Schema['ControlTemplateAssignment']{
  const x=requiredRecord(value);
  return{definitionId:text(x.definitionId),contextBindings:Object.fromEntries(Object.entries(requiredRecord(x.contextBindings)).map(([k,v])=>[k,text(v)])),
    stateVariants:array(x.stateVariants,v=>{const s=requiredRecord(v);return{state:number(s.state),variantId:text(s.variantId)}})};
}
function templateUse(value:unknown):Schema['ControlTemplateUse']{
  const v=requiredRecord(value);
  return{assignment:templateAssignment(v.assignment),parameterOverrides:Object.fromEntries(Object.entries(requiredRecord(v.parameterOverrides)).map(([k,x])=>[k,componentValue(x)]))};
}
function disclosureOwner(value:unknown):DisclosureOwner {
  const x=requiredRecord(value);
  return {controlId:text(x.controlId),kind:text(x.kind),value:text(x.value),displayValue:text(x.displayValue),
    placeholder:text(x.placeholder),hasValue:bool(x.hasValue),enabled:bool(x.enabled),invalid:bool(x.invalid),
    expanded:bool(x.expanded),query:x.query==null?null:text(x.query),activeKey:x.activeKey==null?null:text(x.activeKey),
    allowEmpty:bool(x.allowEmpty),allowCustom:bool(x.allowCustom),minimumDate:text(x.minimumDate),maximumDate:text(x.maximumDate),
    weekStartsOn:text(x.weekStartsOn),month:number(x.month),year:number(x.year),today:text(x.today),
    selectedDate:text(x.selectedDate),activeDate:text(x.activeDate),minimumTime:text(x.minimumTime),maximumTime:text(x.maximumTime),
    minuteStep:number(x.minuteStep),hourCycle:text(x.hourCycle),hour:number(x.hour),minute:number(x.minute),
    draftTime:text(x.draftTime),showAlpha:bool(x.showAlpha),draftColor:text(x.draftColor),hue:number(x.hue),alpha:number(x.alpha),
    options:array(x.options??[],item=>{const option=requiredRecord(item);return{id:text(option.id),label:text(option.label)}}),
    swatches:array(x.swatches??[],text)};
}
function disclosurePart(value:unknown):DisclosurePart {
  const x=requiredRecord(value);
  return {controlId:text(x.controlId),kind:text(x.kind),role:text(x.role),key:x.key==null?null:text(x.key),
    value:text(x.value),label:text(x.label),enabled:bool(x.enabled),selected:bool(x.selected),active:bool(x.active),
    invalid:bool(x.invalid),state:x.state==null?'Default':String(x.state),stateKey:text(x.stateKey),native:x.native===true};
}
function disclosureVisualPart(value:unknown):DisclosureVisualPart {
  const x=requiredRecord(value);
  return {controlId:text(x.controlId),kind:text(x.kind),role:text(x.role),stateKey:text(x.stateKey)};
}
export function node(value:unknown):CanvasNode {
  const v=requiredRecord(value);
  const h=v.tabHeader==null?null:requiredRecord(v.tabHeader), t=v.tabControl==null?null:requiredRecord(v.tabControl);
  const p=v.numericPart==null?null:requiredRecord(v.numericPart),c=v.controlTemplate==null?null:requiredRecord(v.controlTemplate);
  const q=v.togglePart==null?null:requiredRecord(v.togglePart);
  const e=v.textInputPart==null?null:requiredRecord(v.textInputPart);
  const r=v.rangePart==null?null:requiredRecord(v.rangePart);
  const disclosureOwnerValue=v.disclosureOwner==null?null:disclosureOwner(v.disclosureOwner);
  const disclosurePartValue=v.disclosurePart==null?null:disclosurePart(v.disclosurePart);
  const disclosureVisualPartValue=v.disclosureVisualPart==null?null:disclosureVisualPart(v.disclosureVisualPart);
  const collection=v.designCollection==null?null:requiredRecord(v.designCollection), occurrence=v.designOccurrence==null?null:requiredRecord(v.designOccurrence);
  return{...(v.designComponentOwnerId==null?{}:{designComponentOwnerId:text(v.designComponentOwnerId)}),...(collection?{designCollection:{datasetId:text(collection.datasetId),datasetName:text(collection.datasetName),templateNodeId:text(collection.templateNodeId),sourceCount:number(collection.sourceCount),visibleCount:number(collection.visibleCount),displayedCount:number(collection.displayedCount)}}:{}),...(occurrence?{designOccurrence:{repeaterId:text(occurrence.repeaterId),templateNodeId:text(occurrence.templateNodeId),sourceNodeId:text(occurrence.sourceNodeId),itemKey:occurrence.itemKey==null?null:text(occurrence.itemKey),occurrenceId:text(occurrence.occurrenceId)}}:{}),...(disclosureOwnerValue?{disclosureOwner:disclosureOwnerValue}:{}),...(disclosurePartValue?{disclosurePart:disclosurePartValue}:{}),
    ...(disclosureVisualPartValue?{disclosureVisualPart:disclosureVisualPartValue}:{}),...(r?{rangePart:{controlId:text(r.controlId),kind:text(r.kind),value:number(r.value),minimum:number(r.minimum),maximum:number(r.maximum),step:number(r.step),normalizedValue:number(r.normalizedValue),orientation:text(r.orientation),enabled:bool(r.enabled),invalid:bool(r.invalid),indeterminate:bool(r.indeterminate),stateKey:text(r.stateKey),state:number(r.state),native:bool(r.native),referenceId:r.referenceId==null?undefined:text(r.referenceId),thumbId:r.thumbId==null?undefined:text(r.thumbId)}}:{}),...(e?{textInputPart:{controlId:text(e.controlId),role:text(e.role),value:text(e.value),placeholder:text(e.placeholder),hasValue:bool(e.hasValue),enabled:bool(e.enabled),invalid:bool(e.invalid),multiline:bool(e.multiline),isPassword:bool(e.isPassword),stateKey:text(e.stateKey),state:number(e.state),native:bool(e.native)}}:{}),...(q?{togglePart:{controlId:text(q.controlId),kind:text(q.kind),text:text(q.text),group:text(q.group),checked:bool(q.checked),indeterminate:bool(q.indeterminate),allowIndeterminate:bool(q.allowIndeterminate),enabled:bool(q.enabled),invalid:bool(q.invalid),stateKey:text(q.stateKey),state:number(q.state),native:bool(q.native)}}:{}),...(v.buttonState==null?{}:{buttonState:number(v.buttonState)}),...(v.buttonUsesNativeState==null?{}:{buttonUsesNativeState:bool(v.buttonUsesNativeState)}),...(p?{numericPart:{controlId:text(p.controlId),stateKey:text(p.stateKey),role:text(p.role),value:number(p.value),minimum:number(p.minimum),maximum:number(p.maximum),step:number(p.step),placeholder:text(p.placeholder),enabled:bool(p.enabled),invalid:bool(p.invalid),canIncrement:bool(p.canIncrement),canDecrement:bool(p.canDecrement)}}:{}),...(c?{controlTemplate:{full:templateUse(c.full),partTemplates:Object.fromEntries(Object.entries(requiredRecord(c.partTemplates)).map(([k,x])=>[k,templateUse(x)]))}}:{}),numericTemplateOwner:v.numericTemplateOwner===true,...(h?{tabHeader:{controlId:text(h.controlId),tabId:text(h.tabId),title:text(h.title),enabled:bool(h.enabled),selected:bool(h.selected),vertical:h.placement===2||h.placement===3||h.placement==='Left'||h.placement==='Right'}}:{}),...(t?{tabControl:{tabs:array(t.tabs,item=>{const x=requiredRecord(item);return{contentNodeId:text(x.contentNodeId),title:text(x.title),enabled:bool(x.enabled),headerTemplate:x.headerTemplate==null?null:templateAssignment(x.headerTemplate),headerParameters:x.headerParameters==null?null:Object.fromEntries(Object.entries(requiredRecord(x.headerParameters)).map(([k,v])=>[k,componentValue(v)]))}}),defaultTabId:t.defaultTabId==null?null:text(t.defaultTabId),placement:number(t.placement),headerTemplate:templateAssignment(t.headerTemplate)}}:{}),repeater:v.repeater==null?undefined:requiredRecord(v.repeater) as unknown as CanvasNode['repeater'],templateVisual:v.templateVisual===true,tabHeaderPanel:v.tabHeaderPanel===true,id:text(v.id),name:v.name==null?undefined:text(v.name),kind:text(v.kind),parentId:text(v.parentId),properties:v.properties==null?{}:properties(v.properties),childCount:v.childCount==null?undefined:number(v.childCount),canContainChildren:v.canContainChildren===true};
}
export function readRenderModel(value:unknown):RenderModel {
  const v=requiredRecord(value);
  const overrides=new Map(array(v.overrides??[],item=>{const r=requiredRecord(item);return [text(r.nodeId),properties(r.properties)] as const;}));
  return {screen:text(v.screen),theme:readTheme(v.theme),overrides,
    nodes:new Map(array(v.nodes,node).map(n=>[n.id,{...n,properties:{...n.properties,...overrides.get(n.id)}}])),
    boxes:new Map(array(v.boxes,box).map(b=>[b.objectId,b])),kinds:new Map(array(v.kinds,kind).map(k=>[k.kind,k])),
    assets:new Map(array(v.assets,item=>{const a=requiredRecord(item);return [text(a.id),a] as const;})),
    tokens:new Map(array(v.tokens,token).map(t=>[t.id,t]))};
}
