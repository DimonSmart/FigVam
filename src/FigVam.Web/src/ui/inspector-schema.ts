import { t as translate } from "../i18n/language";
/** The node profile defines valid data. This catalog defines only its presentation.
 * Every field has one explicit home; no implicit appearance/other fallback. */
export interface InspectorContext {
  kind?:string;
  hasChildren?:boolean;
  templateSlot?:boolean;
  instance?:boolean;
  gridChild?:boolean;
  splitChild?:boolean;
  value(name:string):unknown;
}
interface InspectorGroup {
  id:string;
  fields:readonly string[];
  when?(context:InspectorContext):boolean;
  details?:string;
  instance?:true;
}
interface InspectorSection {id:string;title:string;groups:readonly InspectorGroup[]}
const scroll=(value:unknown)=>typeof value==='string'&&value.startsWith('Scroll');
const flow=(c:InspectorContext)=>c.value('layout')==='Horizontal'||c.value('layout')==='Vertical';
const childLayout=(c:InspectorContext)=>c.kind!=='Button'||c.hasChildren===true;
const corners=(c:InspectorContext)=>c.kind!=='Image'||c.value('imageClip')==='RoundedRectangle';
export const inspectorSections:readonly InspectorSection[]=[
  {id:'content',title:translate("Содержимое"),groups:[
    {id:'content',fields:['text','asset','iconName','options','value','minimum','maximum','step','checked','group','placeholder','inputType','allowEmpty','allowCustom','allowIndeterminate','orientation','minimumDate','maximumDate','dateFormat','minimumTime','maximumTime','minuteStep','weekStartsOn','hourCycle','showAlpha','swatches','fit','focalX','focalY','altText','imageClip','lineDirection','startArrow','endArrow']},
    {id:'plainInput',fields:['multiline','validationPattern'],when:c=>c.value('inputType')!=='Password'},
    {id:'indeterminate',fields:['indeterminate'],when:c=>c.kind!=='Checkbox'||c.value('allowIndeterminate')===true}
  ]},
  {id:'geometry',title:translate("Положение и размер"),groups:[
    {id:'xy',fields:['x','y'],instance:true,when:c=>!c.splitChild},{id:'wh',fields:['width','height'],instance:true,when:c=>!c.splitChild},
    {id:'widthMode',fields:['widthMode','widthWeight','minWidth','maxWidth'],instance:true},
    {id:'heightMode',fields:['heightMode','heightWeight','minHeight','maxHeight'],instance:true},
    {id:'placement',fields:['rotation','aspectRatioLocked','visible','editorLocked'],instance:true},
    {id:'constraints',fields:['positionMode','horizontalConstraint','verticalConstraint','rightOffset','bottomOffset'],details:translate("Привязки к родителю"),instance:true,when:c=>!c.splitChild},
    {id:'gridCell',fields:['gridRow','gridColumn','gridRowSpan','gridColumnSpan'],instance:true,when:c=>c.gridChild===true},
    {id:'sticky',fields:['transformScale','stickyHorizontal','stickyOffsetX','stickyVertical','stickyOffsetY'],details:translate("Дополнительное позиционирование"),instance:true}
  ]},
  {id:'layout',title:translate("Компоновка"),groups:[
    {id:'flow',fields:['layout','layoutWrap','lineGap','gridColumns','gridRows','gridColumnGap','gridRowGap','gridHorizontalAlignment','gridVerticalAlignment','splitOrientation','splitRatio','splitterThickness','splitterColor','mainAlignment','crossAlignment'],when:childLayout},
    {id:'padding',fields:['paddingTop','paddingRight','paddingBottom','paddingLeft'],when:childLayout},
    {id:'gap',fields:['gap'],when:c=>childLayout(c)&&flow(c)},
    {id:'overflow',fields:['overflow'],when:childLayout},
    {id:'scrollbar',fields:['scrollbarVisibility'],when:c=>childLayout(c)&&scroll(c.value('overflow'))},
    {id:'tabHeader',fields:['headerSizeMode','headerSize','headerAlignment','headerCrossAlignment','headerGap','headerPaddingTop','headerPaddingRight','headerPaddingBottom','headerPaddingLeft','headerOverflow','headerBackgroundColor','headerBorderColor','headerBorderWidth','headerScrollbarVisibility'],details:translate("Заголовки вкладок")},
    {id:'slot',fields:['controlSlot'],when:c=>c.templateSlot===true}
  ]},
  {id:'text',title:translate("Текст"),groups:[
    {id:'typography',fields:['textStyle','typography','fontFamily','fontSize','fontWeight','fontStyle','underline','strikethrough','lineHeight','letterSpacing','textColor','fontFallback']},
    {id:'textLayout',fields:['textAlignment','wrap','maxLines','textOverflow','placeholderColor']},
    {id:'advancedText',fields:['textDirection','digitWidth','breakLongWords'],details:translate("Дополнительно")}
  ]},
  {id:'fill',title:translate("Заливка"),groups:[
    {id:'fill',fields:['fills','backgroundColor','linearGradient','trackColor','tintColor']}
  ]},
  {id:'border',title:translate("Граница"),groups:[
    {id:'borderStyle',fields:['borderStyle']},
    {id:'stroke',fields:['strokeColor','strokeWidth']},
    {id:'border',fields:['borderColor','borderWidth','borderPattern','pathStrokeAlignment','cornerRadius','borderTopWidth','borderTopColor','borderRightWidth','borderRightColor','borderBottomWidth','borderBottomColor','borderLeftWidth','borderLeftColor','radiusTopLeft','radiusTopRight','radiusBottomRight','radiusBottomLeft'],when:corners}
  ]},
  {id:'effects',title:translate("Эффекты"),groups:[
    {id:'effects',fields:['effects','opacity','shadow','innerShadow']},
    {id:'advancedEffects',fields:['blendMode','layerBlur','backgroundBlur'],details:translate("Дополнительно")}
  ]},
  {id:'states',title:translate("Состояния"),groups:[
    {id:'state',fields:['enabled','invalid','designState']},
    {id:'selectedStyle',fields:['activeColor'],details:translate("Активное состояние")},
    {id:'hoverStyle',fields:['hoverBackgroundColor','hoverTextColor'],details:translate("Наведение")},
    {id:'pressedStyle',fields:['pressedBackgroundColor','pressedTextColor'],details:translate("Нажатие")},
    {id:'focusStyle',fields:['focusBorderStyle','focusBorderColor','focusBorderWidth','focusTextColor'],details:translate("Фокус")},
    {id:'disabledStyle',fields:['disabledOpacity'],details:translate("Недоступное состояние")},
    {id:'invalidStyle',fields:['invalidBorderColor'],details:translate("Ошибка")}
  ]}
];
// Compatibility field maintained in the portable model, intentionally not editable.
export const internalInspectorFields=['rotationOrigin','pathData'] as const;
export const instanceInspectorFields=new Set(inspectorSections.flatMap(s=>s.groups.filter(g=>g.instance).flatMap(g=>g.fields)));
export function inspectorCoverage(names:readonly string[]){
  const assigned=inspectorSections.flatMap(section=>section.groups.flatMap(group=>group.fields)).concat([...internalInspectorFields]);
  return {missing:[...new Set(names)].filter(n=>!assigned.includes(n)),duplicate:[...new Set(assigned.filter((name,index)=>assigned.indexOf(name)!==index))]};
}
const fieldConditions:Readonly<Record<string,(context:InspectorContext)=>boolean>>={
  backgroundColor:c=>!c.value('fills'),linearGradient:c=>!c.value('fills'),
  focusBorderColor:c=>!c.value('focusBorderStyle'),focusBorderWidth:c=>!c.value('focusBorderStyle'),
  shadow:c=>!c.value('effects'),innerShadow:c=>!c.value('effects'),layerBlur:c=>!c.value('effects'),backgroundBlur:c=>!c.value('effects'),
  focalX:c=>c.value('fit')==='Cover',focalY:c=>c.value('fit')==='Cover',
  breakLongWords:c=>c.value('wrap')!==false,
  widthWeight:c=>c.value('widthMode')==='Fill'&&!c.splitChild,
  heightWeight:c=>c.value('heightMode')==='Fill'&&!c.splitChild,
  aspectRatioLocked:c=>!c.splitChild,
  stickyOffsetX:c=>c.value('stickyHorizontal')!=='None',
  stickyOffsetY:c=>c.value('stickyVertical')!=='None',
  layoutWrap:flow,lineGap:c=>flow(c)&&c.value('layoutWrap')===true,
  mainAlignment:flow,crossAlignment:flow,
  ...Object.fromEntries(['gridColumns','gridRows','gridColumnGap','gridRowGap','gridHorizontalAlignment','gridVerticalAlignment'].map(name=>[name,(c:InspectorContext)=>c.value('layout')==='Grid'])),
  ...Object.fromEntries(['splitOrientation','splitRatio','splitterThickness','splitterColor'].map(name=>[name,(c:InspectorContext)=>c.value('layout')==='Split'])),
  headerScrollbarVisibility:c=>scroll(c.value('headerOverflow'))
};
// The catalog is the single source of field ownership. Only presentation order
// changes by the selected element; restricted instance anchors retain geometry.
const sectionPriority:Readonly<Record<string,readonly string[]>>={
  Text:['content','text','geometry'],
  Button:['content','text','fill','border','states','geometry'],
  TextInput:['content','text','fill','border','states','geometry'],
  Checkbox:['content','text','fill','border','states','geometry'],
  RadioButton:['content','text','fill','border','states','geometry'],
  Switch:['content','text','fill','border','states','geometry'],
  Frame:['fill','border','layout','geometry'],
  Line:['border','content','geometry'],
  Ellipse:['fill','border','geometry'],
  Rectangle:['fill','border','geometry'],
  Image:['content','geometry','border']
};
export function inspectorGroups(context:InspectorContext,available:ReadonlySet<string>){
  const priority=context.instance?[]:sectionPriority[context.kind??'']??[];
  const rank=(id:string)=>{const index=priority.indexOf(id);return index<0?priority.length:index;};
  const ordered=[...inspectorSections].sort((a,b)=>rank(a.id)-rank(b.id));
  return ordered.flatMap(section=>{
    const groups=section.groups.flatMap(group=>{
      if(context.instance&&!group.instance||group.when&&!group.when(context))return [];
      const fields=group.fields.filter(name=>available.has(name)&&(!fieldConditions[name]||fieldConditions[name](context)));
      return fields.length?[{...group,fields}]:[];
    });
    return groups.length?[{...section,groups}]:[];
  });
}
