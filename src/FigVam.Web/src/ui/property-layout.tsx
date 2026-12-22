import { useSyncExternalStore, useRef, type KeyboardEvent, type ReactNode } from 'react';
import { parseTracks, type GridAxis, type TrackChange } from '../canvas/grid-edit';
import { Button } from './Button';
import { RotateCcw, Link2, ChevronDown } from 'lucide-react';
import { Popover } from '@base-ui/react/popover';
import { TypographyEditor, TypographyToggle, formatting, typographyProperties, type TypographyProperty, type FormattingProperty } from './typography-editor';
import { BorderEditor, borderProperties, borderCorners, borderNumber, borderRadius, isBorderProperty, type BorderProperty, type BorderValues } from './border-editor';
import { rawArray } from './property-control-contract';
import type { RawValue } from './property-control-contract';
import type { ResolvableValue } from '../core/tokens/token-model';
import { toggleAnchorEdge, type Anchor, type ConstraintField } from '../canvas/parent-constraints';
import { FieldValue } from './property-value-editor';
import { isGeometryField, propertyLabel, type ValueField } from './property-value';
import { createViewModel } from '../app/view-model';
import { createVisualEditorViews } from '../features/editor/visual-editor-views';

const sides=[['top','paddingTop','Сверху','Отступ сверху'],['right','paddingRight','Справа','Отступ справа'],['bottom','paddingBottom','Снизу','Отступ снизу'],['left','paddingLeft','Слева','Отступ слева']] as const;
export const paddingProperties=sides.map(([,name])=>name);
export interface FieldPresentation {
  name:string;field:ValueField;inheritedFrom?:string;variantOverride?:boolean;styleOverride?:boolean;componentParameter?:string;componentVariantOnly?:boolean;
  resetVariant?():void;resetStyle?():void;resetLocal?():void;onLeave?():void;onKey?(event:KeyboardEvent<HTMLDivElement>):void;
  shadow?:{active:boolean;toggle?:()=>void};
  gradient?:{active:boolean;toggle?:()=>void};
}
function PropertyRow({entry,displayLabel,placeholder,compact=false,compactValue=false,typographyFormat}:{entry:FieldPresentation;displayLabel?:string;placeholder?:string;compact?:boolean;compactValue?:boolean;typographyFormat?:FormattingProperty}){
  const {field,name}=entry,state=useSyncExternalStore(field.store.subscribe,field.store.getSnapshot);
  const feedbackId=field.id+'-validation';
  const row=<div className={'node-property'+(field.spec.kind==='reference'?' node-property--token':'')+(isGeometryField(name,field.spec)?' node-property--geometry':'')}
      data-variant-override={entry.variantOverride===undefined?undefined:String(entry.variantOverride)}
      data-style-override={entry.styleOverride===undefined?undefined:String(entry.styleOverride)}
      hidden={entry.shadow?!entry.shadow.active:entry.gradient?!entry.gradient.active:undefined}
      onBlur={event=>{if(!(event.relatedTarget instanceof Node)||!event.currentTarget.contains(event.relatedTarget))entry.onLeave?.();}}
      onKeyDown={entry.onKey}>
    {typographyFormat?<InspectorFormatting entry={entry} name={typographyFormat}/>:<FieldValue field={field} displayLabel={displayLabel} describedBy={feedbackId} placeholder={placeholder} compact={compactValue} inheritedFrom={entry.inheritedFrom}/>}
    {entry.inheritedFrom&&!typographyFormat&&field.spec.kind!=='reference'&&<span className="typography-inherited-source" title={'Наследуется: '+entry.inheritedFrom} aria-label={'Наследуется: '+entry.inheritedFrom}><Link2 size={12}/></span>}
    {entry.componentParameter&&<small className="component-parameter-indicator">Параметр: {entry.componentParameter}</small>}
    {entry.componentVariantOnly&&<small>Только Base</small>}
    <p className="node-property-error" id={feedbackId} aria-live="polite">{state.validation.error??''}</p>
    {entry.resetStyle&&<Button className="style-override-reset" aria-label={'Сбросить к стилю: '+propertyLabel(name)} disabled={state.actionsDisabled} onClick={entry.resetStyle} title="Сбросить к стилю">{compact?<RotateCcw size={12}/>:'Сбросить к стилю'}</Button>}
    {entry.resetLocal&&<Button className="style-override-reset" aria-label={'Сбросить свойство: '+propertyLabel(name)} disabled={state.actionsDisabled} onClick={entry.resetLocal} title="Сбросить">{compact?<RotateCcw size={12}/>:'Сбросить'}</Button>}
    {entry.resetVariant&&<Button className="variant-override-reset" disabled={state.actionsDisabled} onClick={entry.resetVariant} aria-label="Reset Override" title="Reset Override">{compact?<RotateCcw size={12}/>:'Reset Override'}</Button>}
  </div>;
  if(entry.gradient)return <section className="gradient-effects"><strong>Заливка</strong>{row}<Button type="button" hidden={!entry.gradient.toggle} disabled={state.actionsDisabled} onClick={entry.gradient.toggle}>{entry.gradient.active?'Удалить градиент':'Добавить градиент'}</Button></section>;
  return entry.shadow?<section className="shadow-effects"><strong>Effects</strong>{row}<Button className="shadow-action" hidden={!entry.shadow.toggle} disabled={state.actionsDisabled} onClick={entry.shadow.toggle}>{entry.shadow.active?'Remove drop shadow':'Add drop shadow'}</Button></section>:row;
}
export function PaddingEditor({fields}:{fields:ReadonlyMap<string,FieldPresentation>}){
  const root=useRef<HTMLElement>(null);
  function focusSide(side:string){
    const slot=root.current?.querySelector<HTMLElement>('.padding-editor-field[data-side="'+side+'"]');
    const linked=slot?.querySelector('.token-value-layout.is-linked');
    const input=slot?.querySelector<HTMLInputElement>('input[type=number]:not(:disabled)');
    const target=!linked&&input&&!input.closest('[hidden]')?input:slot?.querySelector<HTMLElement>('.token-value-link:not(:disabled)');
    target?.focus({preventScroll:true});
  }
  return <section ref={root} className="padding-editor" aria-label="Внутренние отступы">
    <strong className="padding-editor-heading">Отступы</strong>
    <div className="padding-editor-grid">
      {sides.map(([side,name,short])=>{const entry=fields.get(name);return <div key={side} className="padding-editor-field" data-side={side}>{entry&&<PropertyRow entry={entry} displayLabel={short}/>}</div>;})}
      <div className="padding-editor-diagram"><span className="padding-editor-content" aria-hidden="true"/>
        {sides.map(([side,,,label])=><Button key={side} className="padding-editor-side" data-side={side} title={label} aria-label={'Перейти к полю: '+label} onClick={()=>focusSide(side)}/>)}
      </div>
    </div>
  </section>;
}
function resolveFieldValue(field:ValueField,raw:RawValue):ResolvableValue|null{
  const spec=field.spec;
  if(spec.kind==='reference'){
    const [mode,literal,id]=rawArray(raw);
    if(mode==='token'){
      const resolution=spec.resolve(String(id??''));
      return resolution.error?null:resolution.value;
    }
    const value=spec.direct.validate(literal??null);
    return value.error?null:value.value??null;
  }
  const value=spec.validate(raw);
  return value.error?null:value.value??null;
}
function InspectorFormatting({entry,name}:{entry:FieldPresentation;name:FormattingProperty}){
  const {field}=entry,state=useSyncExternalStore(field.store.subscribe,field.store.getSnapshot);
  const value=resolveFieldValue(field,state.raw);
  const current=value&&'value' in value?String(value.value):'';
  const display=name==='fontWeight'?String(({Normal:400,Medium:500,Semibold:600,Bold:700} as Record<string,number>)[current]??current):current;
  const {enabled,values}=formatting.find(item=>item.field===name)!;
  const on=enabled(display),label=name==='fontWeight'?'Жирный':name==='fontStyle'?'Курсив':propertyLabel(name);
  function toggle(){
    const next=values[on?0:1];
    const raw:RawValue=name==='fontWeight'?[on?'Normal':'Bold',next]:name==='fontStyle'?next:next==='true';
    field.edit(field.spec.kind==='reference'?[field.spec.mode,raw,'']:raw,'discrete');
  }
  const token=field.spec.kind==='reference'&&rawArray(state.raw)[0]==='token'?field.spec.getToken(String(rawArray(state.raw)[2]??'')):undefined;
  const weightOptions=name==='fontWeight'?<Popover.Root>
    <Popover.Trigger type="button" className="typography-weight-trigger" aria-label="Толщина шрифта — параметры" title={token?'Токен: '+token.name:entry.inheritedFrom?'Наследуется: '+entry.inheritedFrom:'Толщина шрифта — параметры'}>{token||entry.inheritedFrom?<Link2 size={12}/>:<ChevronDown size={12}/>} </Popover.Trigger>
    <Popover.Portal container={document.querySelector<HTMLElement>('.app-shell')??undefined}><Popover.Positioner positionMethod="fixed" side="bottom" align="end" sideOffset={4} collisionPadding={8}>
      <Popover.Popup className="style-source-popup inspector-weight-popup" aria-label="Толщина шрифта — параметры">
        <FieldValue field={field} compact inlineTokenPopup/>
      </Popover.Popup>
    </Popover.Positioner></Popover.Portal>
  </Popover.Root>:entry.inheritedFrom?<span className="typography-inherited-source" title={'Наследуется: '+entry.inheritedFrom} aria-label={'Наследуется: '+entry.inheritedFrom}><Link2 size={12}/></span>:null;
  return <TypographyToggle field={name} id={name==='fontWeight'?field.id+'-toggle':field.id} label={label} on={on}
    inherited={!!entry.inheritedFrom} disabled={state.disabled} onToggle={toggle} source={weightOptions}/>;
}
function InspectorTypography({fields}:{fields:ReadonlyMap<string,FieldPresentation>}){
  const supported=typographyProperties.filter(name=>fields.has(name));
  const style=fields.get('textStyle'),legacy=fields.get('typography');
  const labels:Partial<Record<TypographyProperty,string>>={fontFamily:'Шрифт',fontSize:'Размер',lineHeight:'Строки',letterSpacing:'Буквы',textColor:'Цвет текста',fontFallback:'Запасной шрифт'};
  return <TypographyEditor supported={supported} inspector
    heading={<><strong className="typography-editor-heading">Текст</strong>{style&&<PropertyRow entry={style} compact compactValue/>}</>}
    renderField={(name,unit,Icon)=>{
      const entry=fields.get(name)!;
      return <div className={'inspector-typography-field inspector-typography-field--'+name} title={propertyLabel(name)}>
        {Icon&&<Icon className="typography-field-icon" size={14} aria-hidden="true"/>}
        <PropertyRow entry={entry} displayLabel={labels[name]} placeholder={name==='lineHeight'?'Авто':undefined} compact compactValue/>
        {unit&&<span className="typography-unit" aria-hidden="true">{unit}</span>}
      </div>;
    }}
    renderFormatting={name=><PropertyRow key={name} entry={fields.get(name)!} compact typographyFormat={name}/>}
    advanced={legacy&&<PropertyRow entry={legacy} compact/>}/>;
}
function InspectorBorder({fields}:{fields:ReadonlyMap<string,FieldPresentation>}){
  const entries=borderProperties.flatMap(name=>{const entry=fields.get(name);return entry?[entry]:[];});
  // Subscribe to exactly the existing field stores: the diagram follows live
  // drafts, token changes and Undo without creating a second editing state.
  useSyncExternalStore(listener=>{
    const unsub=entries.map(e=>e.field.store.subscribe(listener));
    return ()=>unsub.forEach(fn=>fn());
  },()=>JSON.stringify(entries.map(e=>[e.name,e.field.store.getSnapshot()])));
  const values:BorderValues=Object.fromEntries(entries.map(({name,field})=>[name,
    resolveFieldValue(field,field.read())??resolveFieldValue(field,field.readBaseline())]));
  const labels:Partial<Record<BorderProperty,string>>={borderColor:'Цвет',borderWidth:'Толщина',borderPattern:'Линия',cornerRadius:'Радиус'};
  return <BorderEditor values={values} supported={entries.map(e=>e.name).filter(isBorderProperty)}
    hasIndividual={borderCorners.some(([name])=>borderNumber(values[name])!==undefined)}
    renderField={name=>{
      const entry=fields.get(name);if(!entry)return null;
      const corner=borderCorners.some(([field])=>field===name);
      return <PropertyRow entry={entry} displayLabel={labels[name]} compact
        placeholder={corner?String(borderRadius(values,name as typeof borderCorners[number][0])):undefined}/>;
    }}/>;
}
function GapRow({entry,flow}:{entry:FieldPresentation;flow?:FieldPresentation}){
  const mode=useSyncExternalStore(flow?.field.store.subscribe??(()=>()=>{}),flow?.field.store.getSnapshot??(()=>null));
  if(mode?.raw==='Split')return null;
  return <div className="padding-gap-row"><span className="padding-gap-icon" aria-hidden="true"><i/><i/></span><PropertyRow entry={entry}/></div>;
}
function SizeModeFields({mode,weight,minimum,maximum}:{mode:FieldPresentation;weight?:FieldPresentation;minimum?:FieldPresentation;maximum?:FieldPresentation}){
  const state=useSyncExternalStore(mode.field.store.subscribe,mode.field.store.getSnapshot);
  return <section className="size-mode-fields" aria-label={propertyLabel(mode.name)}>
    <PropertyRow entry={mode}/>
    {state.raw==='Fill'&&weight&&<PropertyRow entry={weight}/>}
    {state.raw!=='Fixed'&&<small>{mode.name==='widthMode'?'W':'H'} — сохранённый Fixed-размер. Текущий размер вычисляется автоматически.</small>}
    <details><summary>{mode.name==='widthMode'?'Ограничения ширины':'Ограничения высоты'}</summary>
      {minimum&&<PropertyRow entry={minimum}/>}
      {maximum&&<PropertyRow entry={maximum}/>}
    </details>
  </section>;
}
interface GridEditorActions {
  rowCount:number;
  columnCount:number;
  rowSizes:number[];
  columnSizes:number[];
  change(axis:GridAxis,change:TrackChange):boolean;
  canChange(axis:GridAxis,change:TrackChange):boolean;
  resetCell():void;
}
function GridAutoButton({entry,actions}:{entry:FieldPresentation;actions?:GridEditorActions}){
  const state=useSyncExternalStore(entry.field.store.subscribe,entry.field.store.getSnapshot);
  return <Button type="button" disabled={!actions||state.actionsDisabled} onClick={()=>actions?.resetCell()}>Автоматическое размещение</Button>;
}
function GridTrackEditor({entry,axis,actions}:{entry:FieldPresentation;axis:GridAxis;actions:GridEditorActions|undefined}){
  const state=useSyncExternalStore(entry.field.store.subscribe,entry.field.store.getSnapshot);
  const tracks=parseTracks(state.raw),declared=tracks.length;
  const count=Math.max(declared,axis==='row'?actions?.rowCount??0:actions?.columnCount??0);
  const disabled=state.actionsDisabled||!actions;
  const title=axis==='row'?'Строки Grid':'Столбцы Grid';
  return <section aria-label={title}><strong>{title}</strong>
    {Array.from({length:Math.min(count,128)},(_,index)=>{
      const track=tracks[index]??{mode:'Content' as const,value:0};
      return <div key={index} data-grid-track={axis+'-'+index}>
        <small>{index+1}{index>=declared?' (авто)':''}</small>
        <select aria-label={title+' '+(index+1)+' режим'} value={track.mode} disabled={disabled}
          onChange={event=>{const mode=event.currentTarget.value as typeof track.mode;actions?.change(axis,{kind:'set',index,track:{mode,value:mode==='Fixed'?Math.min(1000000,(axis==='row'?actions?.rowSizes:actions?.columnSizes)?.[index]??100):mode==='Fill'?1:0}});}}>
          <option value="Fixed">Fixed</option><option value="Content">Content</option><option value="Fill">Fill</option>
        </select>
        {track.mode!=='Content'&&<input key={track.value} type="number" aria-label={title+' '+(index+1)+' размер/вес'} defaultValue={track.value} min={0} max={1000000} step="any" disabled={disabled}
          onKeyDown={event=>{if(event.key==='Enter')event.currentTarget.blur();}}
          onBlur={event=>{const value=event.currentTarget.valueAsNumber;if(value!==track.value&&!actions?.change(axis,{kind:'set',index,track:{...track,value}}))event.currentTarget.value=String(track.value);}}/>}
        {index>=declared&&<Button type="button" disabled={disabled||!actions?.canChange(axis,{kind:'set',index,track})} onClick={()=>actions?.change(axis,{kind:'set',index,track})}>Объявить</Button>}
        <Button type="button" aria-label={title+' вставить после '+(index+1)} disabled={disabled||!actions?.canChange(axis,{kind:'insert',index:index+1})} onClick={()=>actions?.change(axis,{kind:'insert',index:index+1})}>+</Button>
        <Button type="button" aria-label={title+' удалить '+(index+1)} disabled={disabled||!actions?.canChange(axis,{kind:'delete',index})} onClick={()=>actions?.change(axis,{kind:'delete',index})}>−</Button>
      </div>;
    })}
    <Button type="button" disabled={disabled||!actions?.canChange(axis,{kind:'insert',index:0})} onClick={()=>actions?.change(axis,{kind:'insert',index:0})}>Добавить в начало</Button>
  </section>;
}
const splitFields=['splitOrientation','splitRatio','splitterThickness','splitterColor'] as const;
const gridFields=['gridColumns','gridRows','gridColumnGap','gridRowGap','gridHorizontalAlignment','gridVerticalAlignment'] as const;
// The visual profile describes valid properties, not their order in the inspector.
const primaryFields=[
  'text','asset','iconName','options','value','minimum','maximum','step','checked',
  'group','placeholder','inputType','multiline','allowEmpty','allowCustom','allowIndeterminate',
  'indeterminate','orientation','minimumDate','maximumDate','minimumTime','maximumTime','minuteStep',
  'weekStartsOn','hourCycle','showAlpha','swatches','fit','altText','lineDirection','startArrow','endArrow',
  'enabled','validationPattern','invalid','designState'
] as const;
const advancedFields=['stickyHorizontal','stickyOffsetX','stickyVertical','stickyOffsetY','controlSlot'] as const;
const layoutFields=new Set(['layout','mainAlignment','crossAlignment','overflow','scrollbarVisibility','aspectRatioLocked','rotation','transformScale']);
interface SplitEditorActions {count:number;addPanels():void}
function WrapLayoutFields({layout,wrap,lineGap,fields,gridActions,splitActions}:{layout:FieldPresentation;wrap:FieldPresentation;lineGap:FieldPresentation;fields:ReadonlyMap<string,FieldPresentation>;gridActions?:GridEditorActions;splitActions?:SplitEditorActions}){
  const flow=useSyncExternalStore(layout.field.store.subscribe,layout.field.store.getSnapshot);
  const wrapped=useSyncExternalStore(wrap.field.store.subscribe,wrap.field.store.getSnapshot);
  return <><PropertyRow entry={layout}/>
    {(flow.raw==='Horizontal'||flow.raw==='Vertical')&&<><PropertyRow entry={wrap}/>
      {wrapped.raw===true&&<PropertyRow entry={lineGap}/>}</>}
    {flow.raw==='Grid'&&<section aria-label="Grid Layout">
      {(['column','row'] as const).map(axis=>{const entry=fields.get(axis==='row'?'gridRows':'gridColumns');return entry&&<GridTrackEditor key={axis} entry={entry} axis={axis} actions={gridActions}/>;})}
      {gridFields.slice(2).map(name=>{const entry=fields.get(name);return entry&&<PropertyRow key={name} entry={entry}/>;})}
      <small>Количество записей определяет число дорожек. Дополнительные строки создаются автоматически.</small>
    </section>}
    {flow.raw==='Split'&&<section aria-label="Split Layout">
      {splitFields.map(name=>{const entry=fields.get(name);return entry&&<PropertyRow key={name} entry={entry}/>;})}
      <small>Добавьте две дочерние панели Frame. Их размеры управляются разделителем.</small>
      {splitActions&&splitActions.count<2&&<Button type="button" disabled={flow.actionsDisabled} onClick={splitActions.addPanels}>Добавить недостающие панели</Button>}
    </section>}
    {flow.raw!=='Grid'&&flow.raw!=='Split'&&['mainAlignment','crossAlignment'].map(name=>{const entry=fields.get(name);return entry&&<PropertyRow key={name} entry={entry}/>;})}
  </>;
}
interface ConstraintActions {
  automaticParent:boolean;positioned:boolean;absolute:boolean;horizontal:Anchor;vertical:Anchor;group:boolean;groupParent:boolean;
  change(field:ConstraintField,value:string):boolean;
}
const constraintChoices={
  horizontalConstraint:[['Start','Слева'],['Center','По центру'],['End','Справа'],['Stretch','К обоим краям']],
  verticalConstraint:[['Start','Сверху'],['Center','По центру'],['End','Снизу'],['Stretch','К обоим краям']]
} as const;
const constraintEdges=[
  ['left','horizontalConstraint','Start','Слева'],
  ['right','horizontalConstraint','End','Справа'],
  ['top','verticalConstraint','Start','Сверху'],
  ['bottom','verticalConstraint','End','Снизу']
] as const;
function ConstraintTies({horizontal,vertical}:{horizontal:Anchor;vertical:Anchor}){
  const ties:string[]=[];
  if(horizontal==='Start'||horizontal==='Stretch')ties.push('h-start');
  if(horizontal==='End'||horizontal==='Stretch')ties.push('h-end');
  if(horizontal==='Center')ties.push('h-center');
  if(vertical==='Start'||vertical==='Stretch')ties.push('v-start');
  if(vertical==='End'||vertical==='Stretch')ties.push('v-end');
  if(vertical==='Center')ties.push('v-center');
  return <>{ties.map(tie=><span key={tie} className={'constraint-tie constraint-tie--'+tie} aria-hidden="true"/>)}</>;
}
function ConstraintEditor({fields,actions}:{fields:ReadonlyMap<string,FieldPresentation>;actions:ConstraintActions}){
  const entry=fields.get('positionMode')!;
  const state=useSyncExternalStore(entry.field.store.subscribe,entry.field.store.getSnapshot);
  const disabled=state.actionsDisabled;
  const unavailable=(value:Anchor)=>actions.group&&value==='Stretch'||actions.groupParent&&value!=='Start';
  const axis=(field:'horizontalConstraint'|'verticalConstraint',active:Anchor)=>{
    const horizontal=field==='horizontalConstraint',choices=constraintChoices[field];
    return <label className="constraint-axis-select"><span>{horizontal?'Горизонталь':'Вертикаль'}</span>
      <select aria-label={horizontal?'Горизонталь':'Вертикаль'} value={active} disabled={disabled} onChange={event=>actions.change(field,event.currentTarget.value)}>
        {choices.map(([value,label])=><option key={value} value={value} disabled={unavailable(value)}>{label}</option>)}
      </select>
    </label>;
  };
  return <section aria-label="Привязки к родителю" className="parent-constraints">
    <div className="constraint-mode-row"><strong>Позиционирование</strong>
      {actions.automaticParent&&<div className="constraint-mode-toggle" role="group" aria-label="Режим позиционирования">
        {(['Auto','Absolute'] as const).map(value=><Button key={value} aria-pressed={actions.absolute===(value==='Absolute')} disabled={disabled} onClick={()=>actions.change('positionMode',value)}>{value}</Button>)}
      </div>}
    </div>
    {actions.positioned&&<>
      <div className="constraint-diagram" role="group" aria-label="Схема привязок к родителю">
        <span className="constraint-parent-shape" aria-hidden="true"/><span className="constraint-child-shape" aria-hidden="true"/>
        <ConstraintTies horizontal={actions.horizontal} vertical={actions.vertical}/>
        {constraintEdges.map(([side,field,edge,label])=>{
          const active=field==='horizontalConstraint'?actions.horizontal:actions.vertical;
          const pressed=active===edge||active==='Stretch';
          const next=toggleAnchorEdge(active,edge);
          const nextLabel=constraintChoices[field].find(([value])=>value===next)?.[1];
          return <Button key={side} className={'constraint-edge constraint-edge--'+side}
            aria-label={label} aria-pressed={pressed} title={label+' · '+(pressed?'Отключить':'Включить')+' привязку → '+nextLabel}
            disabled={disabled||unavailable(next)} onClick={()=>actions.change(field,next)}/>;
        })}
      </div>
      <div className="constraint-axis-selects">{axis('horizontalConstraint',actions.horizontal)}{axis('verticalConstraint',actions.vertical)}</div>
      {actions.horizontal==='Stretch'&&fields.get('rightOffset')&&<PropertyRow entry={fields.get('rightOffset')!}/>}
      {actions.vertical==='Stretch'&&fields.get('bottomOffset')&&<PropertyRow entry={fields.get('bottomOffset')!}/>}
    </>}
  </section>;
}
export function PropertyFields({entries,inspector,borderScope,gridChild=false,splitChild=false,gridActions,constraintActions,splitActions}:{entries:FieldPresentation[];inspector:boolean;borderScope?:string;gridChild?:boolean;splitChild?:boolean;gridActions?:GridEditorActions;constraintActions?:ConstraintActions;splitActions?:SplitEditorActions}){
  if(!inspector)return <>{entries.map(entry=><PropertyRow key={entry.name} entry={entry}/>)}</>;
  const fields=new Map(entries.map(entry=>[entry.name,entry])),grouped=new Set<string>();
  const primary:ReactNode[]=[],layout:ReactNode[]=[],appearance:ReactNode[]=[],advanced:ReactNode[]=[];
  for(const name of primaryFields){
    const entry=fields.get(name);
    if(entry){grouped.add(name);primary.push(<PropertyRow key={name} entry={entry}/>);}
  }
  for(const name of advancedFields){
    const entry=fields.get(name);
    if(entry){grouped.add(name);advanced.push(<PropertyRow key={name} entry={entry}/>);}
  }
  if((constraintActions||splitChild)&&fields.has('positionMode')){
    ['positionMode','horizontalConstraint','verticalConstraint','rightOffset','bottomOffset'].forEach(name=>grouped.add(name));
    if(!splitChild&&constraintActions)layout.push(<ConstraintEditor key="constraints" fields={fields} actions={constraintActions}/>);
  }
  if(splitChild)for(const name of ['x','y','width','height','aspectRatioLocked'])grouped.add(name);
  for(const names of [['x','y'],['width','height']] as const){
    const geometry=names.map(name=>fields.get(name)).filter((entry):entry is FieldPresentation=>!!entry&&isGeometryField(entry.name,entry.field.spec));
    if(geometry.length){geometry.forEach(entry=>grouped.add(entry.name));if(splitChild)continue;layout.push(<div key={names[0]} className="node-geometry-row" data-geometry-group={names[0]}>{geometry.map(entry=><PropertyRow key={entry.name} entry={entry} displayLabel={entry.name==='x'&&constraintActions?.positioned&&constraintActions.horizontal==='End'?'Right':entry.name==='y'&&constraintActions?.positioned&&constraintActions.vertical==='End'?'Bottom':entry.name==='x'&&constraintActions?.positioned&&constraintActions.horizontal==='Center'?'Center X':entry.name==='y'&&constraintActions?.positioned&&constraintActions.vertical==='Center'?'Center Y':undefined}/>)}</div>);}
  }
  for(const axis of ['width','height'] as const){
    const mode=fields.get(axis+'Mode');
    if(!mode)continue;
    const suffix=axis==='width'?'Width':'Height',weight=fields.get(axis+'Weight'),minimum=fields.get('min'+suffix),maximum=fields.get('max'+suffix);
    for(const field of [mode,weight,minimum,maximum])if(field)grouped.add(field.name);
    if(splitChild)layout.push(<details key={mode.name}><summary>{axis==='width'?'Ограничения ширины':'Ограничения высоты'}</summary>
      {minimum&&<PropertyRow entry={minimum}/>}
      {maximum&&<PropertyRow entry={maximum}/>}
    </details>);
    else layout.push(<SizeModeFields key={mode.name} mode={mode} weight={weight} minimum={minimum} maximum={maximum}/>);
  }
  const hasPadding=paddingProperties.every(name=>fields.has(name));
  const firstPadding=hasPadding?entries.find(entry=>paddingProperties.some(name=>name===entry.name))?.name:null;
  const firstTypography=entries.find(entry=>typographyProperties.some(name=>name===entry.name))?.name;
  if(firstTypography)for(const name of [...typographyProperties,'textStyle','typography'])grouped.add(name);
  const hasBorder=fields.has('borderColor')&&fields.has('borderWidth')&&fields.has('cornerRadius');
  const firstBorder=hasBorder?entries.find(entry=>isBorderProperty(entry.name))?.name:null;
  if(hasBorder)borderProperties.forEach(name=>grouped.add(name));
  if(hasPadding){paddingProperties.forEach(name=>grouped.add(name));if(fields.has('gap'))grouped.add('gap');}
  const flow=fields.get('layout'),wrap=fields.get('layoutWrap'),lineGap=fields.get('lineGap');
  if(flow&&wrap&&lineGap){grouped.add(flow.name);grouped.add(wrap.name);grouped.add(lineGap.name);
    for(const name of [...gridFields,...splitFields,'mainAlignment','crossAlignment'])grouped.add(name);
  }
  const gridRow=fields.get('gridRow'),gridColumn=fields.get('gridColumn');
  if(gridRow&&gridColumn){
    grouped.add('gridRow');grouped.add('gridColumn');grouped.add('gridRowSpan');grouped.add('gridColumnSpan');
    if(gridChild)layout.push(<details key="grid-cell" open><summary>Ячейка Grid</summary><small>0 — автоматически. Используется, если родитель имеет компоновку Grid.</small>
      <PropertyRow entry={gridRow}/><PropertyRow entry={gridColumn}/>
      {['gridRowSpan','gridColumnSpan'].map(name=>{const entry=fields.get(name);return entry&&<PropertyRow key={name} entry={entry}/>;})}
      <GridAutoButton entry={gridRow} actions={gridActions}/>
    </details>);
  }
  for(const entry of entries){
    if(entry.name==='layout'&&flow&&wrap&&lineGap)layout.push(<WrapLayoutFields key="layout" layout={flow} wrap={wrap} lineGap={lineGap} fields={fields} gridActions={gridActions} splitActions={splitActions}/>);
    if(entry.name===firstTypography)appearance.push(<InspectorTypography key={'typography:'+borderScope} fields={fields}/>);
    if(entry.name===firstBorder)appearance.push(<InspectorBorder key={'border:'+borderScope} fields={fields}/>);
    if(entry.name===firstPadding){layout.push(<PaddingEditor key="padding" fields={fields}/>);const gap=fields.get('gap');if(gap)layout.push(<GapRow key="gap" entry={gap} flow={flow}/>);}
    if(!grouped.has(entry.name)){
      const section=layoutFields.has(entry.name)?layout:appearance;
      section.push(<PropertyRow key={entry.name} entry={entry}/>);
    }
  }
  return <>
    {primary.length>0&&<><strong>Основное</strong>{primary}</>}
    {layout.length>0&&<><strong>Компоновка</strong>{layout}</>}
    {appearance.length>0&&<><strong>Оформление</strong>{appearance}</>}
    {advanced.length>0&&<details><summary>Дополнительно</summary>{advanced}</details>}
  </>;
}
export function createPropertyFieldModels(){return {...createVisualEditorViews(),required:createViewModel(PropertyFields),optional:createViewModel(PropertyFields),inspector:createViewModel(PropertyFields)};}
