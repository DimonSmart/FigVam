import { useState,useEffect,type ReactNode } from 'react';
import { RotateCcw } from 'lucide-react';
import { ThemeSwitch } from '../../ui/ThemeSwitch';
import type { Theme } from '../../core/tokens/token-model';
import { OpenDatasetButton } from '../datasets/dataset-navigation';
import { ColorPicker } from '../../ui/ColorPicker';
import { Button } from '../../ui/Button';
import { SizeEditor, SizeEditorFields, SizeNumberField, sizeSummary } from '../../ui/SizeEditor';
import { ValueEditor } from '../editor/component-source-editor';
import { PlaygroundSlotsPanel } from './playground-slots';
import { ContextField, PlaygroundContextPanel } from './playground-context';
import { PlaygroundFixtureEditor, PlaygroundVariablesPanel } from './playground-data';
import type { PlaygroundChromeState } from '../../canvas/chrome-contracts';
import type { components } from '../../api/schema.generated';
type S=components['schemas'];
type Settings=S['ComponentPlaygroundStart'];
type RuntimePropertyOrigin={kind:string;sourceId?:string;name?:string;parameterId?:string;variantId?:string;detail?:string;relatedIds?:readonly string[]};
function inspectText(value:unknown):string{
  if(typeof value==='string')return value;
  if(value&&typeof value==='object'){
    const record=value as Record<string,unknown>;
    if(Object.hasOwn(record,'value')&&(Object.hasOwn(record,'type')||Object.keys(record).length===1))return inspectText(record.value);
  }
  return JSON.stringify(value)??String(value);
}
function originText(origin:RuntimePropertyOrigin|undefined){
  if(!origin)return 'Источник не указан';
  const identity=origin.name??origin.sourceId??'';
  const labels:Record<string,string>={authored:'Исходное свойство',componentParameter:'Параметр компонента',controlTemplateParameter:'Параметр control template',controlContext:'Контекст контрола',screenVariant:'Вариант экрана',designStyle:'Стиль',designToken:'Токен',inlineTypography:'Встроенная типографика',dataBinding:'Привязка данных',collectionItemBinding:'Привязка записи коллекции',prototypeBinding:'Prototype binding',runtimeVariable:'Runtime variable',runtimeInteraction:'Runtime interaction',runtimeControl:'Состояние контрола',inspectState:'Inspect State',controlTemplateVariant:'Вариант control template',layoutOverride:'Временное layout-переопределение',nodeProperty:'Свойство узла'};
  return [labels[origin.kind]??origin.kind,identity,origin.parameterId&&`parameterId=${origin.parameterId}`,origin.variantId&&`variantId=${origin.variantId}`,origin.detail].filter(Boolean).join(' · ');
}

const viewportPresets=[
  {width:320,height:240},{width:640,height:480},{width:768,height:1024},
  {width:1280,height:720},{width:1440,height:900}
];
const viewportKey=(viewport:Settings['viewport'])=>viewport.width+'×'+viewport.height;

export function PlaygroundQuickControls({state,theme,configure,changeTheme,reset,goBack}:{
  state:PlaygroundChromeState;theme:Theme;configure(patch:Partial<Settings>):void;
  changeTheme(theme:Theme):void;reset():void;goBack?:()=>void;
}){
  const c=state.configuration,d=state.definition;
  return <div className="playground-quick-controls" role="group" aria-label="Быстрые настройки Playground">
    {(!state.templateKind||!!state.diagnostics?.length)&&<label className="playground-quick-field">Вариант
      <select aria-label="Вариант" value={c.variantId??''} onChange={event=>configure({variantId:event.currentTarget.value||null})}>
        <option value="">Базовый</option>{d.variants.map(item=><option key={item.id} value={item.id}>{item.name}</option>)}
      </select>
    </label>}
    <div className="playground-quick-field"><span id="preview-theme-label">Тема</span>
      <ThemeSwitch id="preview-theme" label="Тема эксперимента" theme={theme} onChange={changeTheme}/>
    </div>
    {goBack&&<Button id="preview-back" onClick={goBack}>Назад по сценарию</Button>}
    <Button id="preview-reset" title="Сбросить состояние взаимодействий, сохранив настройки" onClick={reset}>
      <RotateCcw size={16} aria-hidden="true"/>Сбросить
    </Button>
  </div>;
}

export function PlaygroundConfigurationPanel({state,configure,restore,refreshSource,retry,environment,inspectState,inspectTarget,highlightSlot,loadChoices,loadFixture,setRuntime,advanced,comparison,extra}:{state:PlaygroundChromeState;
  advanced:boolean;comparison:ReactNode;extra:ReactNode;
  configure(patch:Partial<Settings>):void;restore():void;refreshSource():void;retry():void;environment(patch:{zoom?:number|'Fit';background?:string}):void;inspectState(states:S['ControlPartStateOverride'][]|null,control?:S['ControlPartStateOverride']|null,variant?:string|null):void;inspectTarget(id:string):void;highlightSlot(id:string):void;loadChoices(kind:'components'|'datasets'):void;loadFixture(id:string):Promise<string>;setRuntime(id:string,value:S['PrototypeValue']):void}){
  const c=state.configuration,d=state.definition;
  const [targetId,setTargetId]=useState('');
  const [confirmRefresh,setConfirmRefresh]=useState(false);
  const [runtimePage,setRuntimePage]=useState(0);
  const runtimeTargets=state.runtimeTargets??[];
  const runtimePageSize=100;
  const lastRuntimePage=Math.max(0,Math.ceil(runtimeTargets.length/runtimePageSize)-1);
  const currentRuntimePage=Math.min(runtimePage,lastRuntimePage);
  const pageTargets=runtimeTargets.slice(currentRuntimePage*runtimePageSize,(currentRuntimePage+1)*runtimePageSize);
  const selectedRuntimeTarget=runtimeTargets.find(t=>t.id===state.runtimeSelected);
  const inspected=state.runtimeInspection;
  const inspectedProperties=(inspected?.effectiveProperties??{}) as Record<string,unknown>;
  const inspectedProvenance=(inspected?.propertyProvenance??{}) as Record<string,{effectiveSource?:RuntimePropertyOrigin;sources?:RuntimePropertyOrigin[]}>;
  const runtimeAddress=(inspected?.runtimeAddress??{}) as Record<string,unknown>;
  useEffect(()=>{setRuntimePage(0);},[state.anchorId,state.side,d.id]);
  const runtimeOption=(t:typeof runtimeTargets[number])=><option key={t.id} value={t.id}>{t.label} · {t.visualNodeId.slice(0,8)}</option>;
  const [inspectPage,setInspectPage]=useState(0);
  const inspectTargets=state.inspectTargets??[];
  const lastInspectPage=Math.max(0,Math.ceil(inspectTargets.length/runtimePageSize)-1);
  const currentInspectPage=Math.min(inspectPage,lastInspectPage);
  const pageInspectTargets=inspectTargets.slice(currentInspectPage*runtimePageSize,(currentInspectPage+1)*runtimePageSize);
  useEffect(()=>{setInspectPage(0);setTargetId('');},[state.anchorId,state.side,d.id]);
  const target=inspectTargets.find(t=>t.id===targetId)??inspectTargets[0];
  const inspectOption=(t:typeof inspectTargets[number])=><option key={t.id} value={t.id}>{t.label}</option>;
  const forced=target?state.forcedStates?.find(s=>s.nodeId===target.address.nodeId&&s.role===target.address.role&&
    (s.tabId??null)===(target.address.tabId??null)&&(s.partKey??null)===(target.address.partKey??null)&&
    (s.surfaceId??'00000000-0000-0000-0000-000000000000')===(target.address.surfaceId??'00000000-0000-0000-0000-000000000000')):undefined;
  const flags=forced?.state.split(',').map(s=>s.trim())??[];
  function setFlag(name:string,enabled:boolean){
    if(!target)return;
    const next=target.flags.filter(flag=>flag===name?enabled:flags.includes(flag));
    inspectState([{...target.address,state:next.join(', ')||'Default'}],state.inspectControl,state.inspectVariant);
  }
  const [width,setWidth]=useState(String(c.viewport.width)),[height,setHeight]=useState(String(c.viewport.height));
  useEffect(()=>{setWidth(String(c.viewport.width));setHeight(String(c.viewport.height));},[c.viewport.width,c.viewport.height]);
  const dimensions=(w:string,h:string)=>{
    const x=Number(w),y=Number(h);if(w.trim()&&h.trim()&&Number.isFinite(x)&&Number.isFinite(y)&&x>0&&y>0&&x<=10000&&y<=10000)
      configure({viewport:{width:x,height:y}});
  };
  const roles=state.templateKind==='TabControl'?['Header','IndividualHeader']:['Full',...new Set(Object.values(d.controlTemplate?.roles??{}))];
  const override=(id:string,value:S['ComponentValue']|null)=>{
    const overrides={...c.overrides};if(value)overrides[id]=value;else delete overrides[id];
    configure({overrides});
  };
  function instanceDimension(axis:'width'|'height'){
    const value=(name:string)=>c.rootSize?.[name]??state.sizeFields?.find(field=>field.name===name)?.value;
    const mode=value(axis+'Mode');
    if(mode&&'value' in mode&&typeof mode.value==='string'&&mode.value!=='Fixed')return mode.value;
    const dimension=value(axis);
    return dimension&&'value' in dimension&&typeof dimension.value==='number'?dimension.value:null;
  }
  function sizeField(name:string,label:string){
    const field=state.sizeFields?.find(item=>item.name===name);
    if(!field)return null;
    return <ContextField key={field.name} field={field} displayLabel={label} value={c.rootSize?.[field.name]??field.value}
      save={value=>configure({rootSize:{...c.rootSize,[field.name]:value}})}
      clear={Object.hasOwn(c.rootSize??{},field.name)?()=>{const fields={...c.rootSize};delete fields[field.name];configure({rootSize:fields});}:undefined}/>;
  }
  return <div className="playground-configuration">
    {state.sourceChanged&&<section aria-label="Обновление источника"><p role="status">Источник изменился. Эксперимент остаётся на ревизии {state.revision}.</p>{confirmRefresh?<><p>Обновление сбросит тестовые настройки и runtime обеих конфигураций. Вторая конфигурация будет закрыта.</p><Button disabled={state.busy} onClick={()=>{setConfirmRefresh(false);refreshSource();}}>Подтвердить обновление</Button><Button onClick={()=>setConfirmRefresh(false)}>Отмена</Button></>:<Button disabled={state.busy||state.comparison?.busy} onClick={()=>setConfirmRefresh(true)}>Обновить источник</Button>}</section>}
    {state.busy&&<p role="status">Обновление Playground…</p>}
    {state.error&&<><p role="alert">{state.error}</p><Button onClick={retry}>Повторить</Button></>}
    {!!state.diagnostics?.length&&<section aria-label="Диагностика шаблона" role="status">
      <strong>Незавершённый шаблон · только визуализация</strong>
      <p>Показано авторское определение, а не стандартный контрол. Для исправления ролей вернитесь к исходному компоненту.</p>
      {state.diagnostics.map((diagnostic,i)=><p key={i}>{diagnostic.code}: {diagnostic.message}</p>)}
    </section>}
    <fieldset className="playground-public-parameters"><legend className="visually-hidden">Параметры ({d.parameters.length})</legend>
      {!d.parameters.length&&<p>Публичных параметров нет.</p>}
      {!!d.parameters.length&&!state.resources&&<p>Загрузка ресурсов…</p>}
      {state.resources&&d.parameters.map(p=>{
        const effective=state.effective?.[p.id],temporary=c.overrides?.[p.id],saved=!c.ignoreSourceOverrides?(state.sourceInstance?.parameterOverrides[p.id]??state.sourceTemplate?.overrides?.[p.id]):undefined;
        const contextBinding=state.contextBindings?.[p.id]??state.sourceTemplate?.assignment.contextBindings[p.id];
        if(contextBinding)return <p key={p.id}>{p.name} · Контекст: {contextBinding} (только чтение)</p>;
        const value=temporary??saved??(effective?.source==='override'?p.defaultValue:effective?.value??p.defaultValue);
        return <ValueEditor key={p.id} parameter={p} value={value} source={temporary?'Изменено':saved?'Значение экземпляра':effective?.source==='variant'?'Вариант: '+(d.variants.find(v=>v.id===effective.variantId)?.name??''):'Базовое значение'}
          resources={state.resources!} bindings={d.bindings?.filter(b=>b.parameterId===p.id).map(b=>b.property)??[]}
          compact autoApply save={v=>override(p.id,v)} clear={temporary?()=>override(p.id,null):undefined}/>;
      })}
      {!!d.parameters.length&&<Button disabled={!Object.keys(c.overrides??{}).length} onClick={()=>configure({overrides:{}})}>Сбросить изменения</Button>}
    </fieldset>
    <fieldset className="playground-size-section"><legend className="visually-hidden">Размер контейнера</legend>
      <SizeEditor label="Размер контейнера" summary={sizeSummary(width,height)} preset={{label:'Стандартный размер Playground',value:viewportKey(c.viewport),
        options:viewportPresets.map(size=>({value:viewportKey(size),label:size.width+' × '+size.height})),
        onChange:value=>{const size=viewportPresets.find(item=>viewportKey(item)===value);if(size)configure({viewport:size});}}}
        onSwap={()=>{setWidth(height);setHeight(width);dimensions(height,width);}}
        width={<SizeNumberField id="playground-viewport-width" label="Ширина" aria-label="Ширина Playground" min={1} max={10000} value={width} onChange={e=>{setWidth(e.target.value);dimensions(e.target.value,height);}}/>}
        height={<SizeNumberField label="Высота" aria-label="Высота Playground" min={1} max={10000} value={height} onChange={e=>{setHeight(e.target.value);dimensions(width,e.target.value);}}/>}/>
    </fieldset>
    {!!state.sizeFields?.length&&<fieldset className="playground-size-section"><legend className="visually-hidden">Размер экземпляра</legend>
      <SizeEditor label="Размер экземпляра" summary={sizeSummary(instanceDimension('width'),instanceDimension('height'))}
        width={<>{sizeField('widthMode','Режим ширины')}{sizeField('width','Ширина')}</>}
        height={<>{sizeField('heightMode','Режим высоты')}{sizeField('height','Высота')}</>}>
        {!!state.sizeFields.some(field=>/^min|^max/.test(field.name))&&<details className="playground-size-limits"><summary>Ограничения размеров</summary>
          <SizeEditorFields width={<>{sizeField('minWidth','Мин. ширина')}{sizeField('maxWidth','Макс. ширина')}</>}
            height={<>{sizeField('minHeight','Мин. высота')}{sizeField('maxHeight','Макс. высота')}</>}/>
        </details>}
        {!!Object.keys(c.rootSize??{}).length&&<Button onClick={()=>configure({rootSize:null})}>Восстановить размер экземпляра</Button>}
      </SizeEditor>
    </fieldset>}
    <div className="playground-advanced" id="playground-advanced" hidden={!advanced}>
      {comparison}
    <p>{state.sourceInstance?'Экземпляр компонента':state.sourceTemplate?'Исходный контрол · '+state.sourceTemplate.role:state.templateKind?'Шаблон · '+state.templateKind:'Определение компонента'} · rev {state.revision}</p>
    <small>Параметры и варианты перезапускают взаимодействия; тема и размеры сохраняют состояние взаимодействий.</small>
      <Button onClick={()=>configure({variantId:null,overrides:{},...(state.sourceInstance||state.sourceTemplate?{ignoreSourceOverrides:true}:{})})}>Восстановить базовые параметры</Button>
      {(state.sourceInstance||state.sourceTemplate)&&<label>Учитывать значения экземпляра<input type="checkbox" checked={!c.ignoreSourceOverrides} onChange={e=>configure({ignoreSourceOverrides:!e.target.checked})}/></label>}
    {state.templateKind&&<fieldset><legend>Назначение шаблона</legend>
      {!state.diagnostics?.length&&<small>Обычная проверка использует штатные сопоставления состояний. Ручной вариант доступен в режиме проверки состояний.</small>}
      <label>Назначение шаблона<select disabled={!!state.sourceTemplate} value={c.templateRole??''} onChange={e=>configure({templateRole:e.target.value||null})}>
        <option value="">Автоматически (если однозначно)</option>{roles.map(role=><option key={role} value={role}>{role}</option>)}
      </select></label>
    </fieldset>}
    <fieldset disabled={state.busy||!!state.diagnostics?.length}><legend>Режим</legend>
      <label>Проверка<select aria-label="Режим Playground" value={state.inspecting?'Inspect State':'Interactive'} onChange={e=>inspectState(e.target.value==='Inspect State'?[]:null)}>
        <option>Interactive</option><option>Inspect State</option>
      </select></label>
      {state.inspecting&&<>
        <small>Действия на холсте отключены. Принудительные состояния используют отдельный временный снимок. При выходе возвращаются исходные runtime-значения.</small>
        {state.controlContext&&<label>Вариант шаблона<select aria-label="Вариант шаблона Inspect State" value={state.inspectVariant??''}
          onChange={e=>inspectState([...state.forcedStates??[]],state.inspectControl,e.target.value||null)}>
          <option value="">По state mappings</option><option value="Base">Base</option>
          {d.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}
        </select></label>}
        <label>Функциональная часть<select aria-label="Функциональная часть Playground" value={target?.id??''} onChange={e=>{setTargetId(e.target.value);inspectState([],null,state.inspectVariant);}}>
          {target&&!pageInspectTargets.some(t=>t.id===target.id)&&inspectOption(target)}
          {pageInspectTargets.map(inspectOption)}
        </select></label>
        {inspectTargets.length>runtimePageSize&&<div aria-label="Страницы Inspect State">
          <Button disabled={currentInspectPage===0} onClick={()=>setInspectPage(currentInspectPage-1)}>Предыдущие части</Button>
          <span role="status">{currentInspectPage*runtimePageSize+1}–{Math.min((currentInspectPage+1)*runtimePageSize,inspectTargets.length)} / {inspectTargets.length}</span>
          <Button disabled={currentInspectPage===lastInspectPage} onClick={()=>setInspectPage(currentInspectPage+1)}>Следующие части</Button>
        </div>}
        {!target&&<p>Нет доступных функциональных частей.</p>}
        {!!target?.derived.length&&<label>Производное состояние<select aria-label="Производное состояние Playground" value={state.inspectControl?.state??''}
          onChange={e=>inspectState(flags.length?[{...target.address,state:flags.join(', ')}]:[],e.target.value?{...target.address,state:e.target.value}:null,state.inspectVariant)}>
          <option value="">Runtime</option>{target.derived.map(flag=><option key={flag}>{flag}</option>)}</select></label>}
        {target?.flags.map(flag=><label key={flag}><input type="checkbox" checked={flags.includes(flag)} onChange={e=>setFlag(flag,e.target.checked)}/>{flag}</label>)}
        <Button onClick={()=>inspectState([],null,state.inspectVariant)}>Снять фиксацию</Button>
      </>}
    </fieldset>
    <fieldset><legend>Окружение</legend>
      <label>Масштаб<select aria-label="Масштаб Playground" value={state.zoom??'Fit'} onChange={e=>environment({zoom:e.target.value==='Fit'?'Fit':Number(e.target.value)})}><option>Fit</option>{[25,50,75,100,125,150,200].map(n=><option key={n} value={n}>{n}%</option>)}</select></label>
      <label>Фон<select aria-label="Фон Playground" value={['Default','Light','Dark','Checker'].includes(state.background??'Default')?state.background??'Default':'Custom'} onChange={e=>environment({background:e.target.value==='Custom'?'#e0e0e0':e.target.value})}><option value="Default">Стандартный</option><option value="Light">Светлый</option><option value="Dark">Тёмный</option><option value="Checker">Шахматный</option><option value="Custom">Цвет</option></select></label>
      {state.background?.startsWith('#')&&<div>Цвет фона <ColorPicker label="Цвет фона Playground" value={state.background} onCommit={background=>environment({background})}/></div>}
    </fieldset>
    {state.controlContext&&<PlaygroundContextPanel state={state} configure={configure}/>}
    {(!!state.datasets?.length||state.datasetLoading||state.datasetError)&&<fieldset><legend>Данные</legend><label>Dataset<select aria-label="Dataset Playground" value={c.datasetId??''} onChange={e=>configure({datasetId:e.target.value||null,datasetFixtureJson:null})}>
      <option value="">По умолчанию</option>{state.datasets?.map(dataset=><option key={dataset.id} value={dataset.id}>{dataset.name}</option>)}
    </select></label>
      {state.datasetError&&<small role="alert">{state.datasetError}</small>}
      {state.datasetLoading&&<small role="status">Загрузка Dataset…</small>}
      {(state.datasetError||state.datasetTotal!==undefined&&state.datasetTotal>(state.datasets?.length??0))&&<Button disabled={state.datasetLoading} onClick={()=>loadChoices('datasets')}>Загрузить ещё Dataset</Button>}
      <OpenDatasetButton id={c.datasetId}/>{c.datasetId&&<PlaygroundFixtureEditor key={c.datasetId} datasetId={c.datasetId} value={c.datasetFixtureJson??null} load={loadFixture} apply={value=>configure({datasetFixtureJson:value})}/>}
    </fieldset>}
    {!!state.variables?.length&&<PlaygroundVariablesPanel state={state} configure={configure} setRuntime={setRuntime}/>}
    {!state.templateKind&&d.slots.length>0&&<PlaygroundSlotsPanel state={state} configure={configure} highlightSlot={highlightSlot} loadMore={()=>loadChoices('components')}/>}
    {state.templateContract&&<fieldset><legend>Контракт ролей {state.templateRole??state.templateKind}</legend>
      <small>Требования к полному контролу и фактические вхождения в текущей проекции. Динамические роли могут отсутствовать до открытия контрола.</small>
      {state.templateContract.parts.map(part=>{const targets=state.runtimeTargets?.filter(t=>t.occurrenceId===state.anchorId&&t.role===part.name)??[];return <div key={part.name}>
        <p>{part.name} · {Number(part.minimumCount)>0?'обязательная':'необязательная'} · {part.isFunctional===false?'визуальная':'функциональная'}{part.isDynamic?' · динамическая':''}</p>
        {targets.map(t=><Button key={t.id} onClick={()=>inspectTarget(t.id)}>{t.label}</Button>)}
      </div>;})}
    </fieldset>}
    <fieldset><legend>Runtime Inspector</legend>
      <label>Вхождение<select aria-label="Runtime Inspector" value={state.runtimeSelected??''} onChange={e=>inspectTarget(e.target.value)}>
        <option value="">Выберите элемент</option>
        {selectedRuntimeTarget&&!pageTargets.some(t=>t.id===selectedRuntimeTarget.id)&&runtimeOption(selectedRuntimeTarget)}
        {pageTargets.map(runtimeOption)}
      </select></label>
      {runtimeTargets.length>runtimePageSize&&<div aria-label="Страницы Runtime Inspector">
        <Button type="button" disabled={currentRuntimePage===0} onClick={()=>setRuntimePage(currentRuntimePage-1)}>Предыдущие вхождения</Button>
        <span role="status">{currentRuntimePage*runtimePageSize+1}–{Math.min((currentRuntimePage+1)*runtimePageSize,runtimeTargets.length)} / {runtimeTargets.length}</span>
        <Button type="button" disabled={currentRuntimePage===lastRuntimePage} onClick={()=>setRuntimePage(currentRuntimePage+1)}>Следующие вхождения</Button>
      </div>}
      {selectedRuntimeTarget&&<dl>
        <dt>Геометрия</dt><dd>{selectedRuntimeTarget.bounds.width.toFixed(1)} × {selectedRuntimeTarget.bounds.height.toFixed(1)}; x={selectedRuntimeTarget.bounds.x.toFixed(1)}, y={selectedRuntimeTarget.bounds.y.toFixed(1)}</dd>
        <dt>Визуальный узел</dt><dd>{selectedRuntimeTarget.visualNodeId}</dd>
        <dt>Runtime occurrence</dt><dd>{selectedRuntimeTarget.occurrenceId}</dd>
        <dt>Runtime surface</dt><dd>{selectedRuntimeTarget.surfaceId}</dd>
        <dt>Visual surface</dt><dd>{selectedRuntimeTarget.visualSurfaceId}</dd>
        {selectedRuntimeTarget.role&&<><dt>Роль</dt><dd>{selectedRuntimeTarget.role}</dd></>}
        {selectedRuntimeTarget.tabId&&<><dt>Tab ID</dt><dd>{selectedRuntimeTarget.tabId}</dd></>}
        {selectedRuntimeTarget.partKey&&<><dt>Dynamic part key</dt><dd>{selectedRuntimeTarget.partKey}</dd></>}
      </dl>}
      {state.runtimeInspectionLoading&&<small role="status">Чтение runtime…</small>}
      {state.runtimeInspectionError&&<p role="alert">{state.runtimeInspectionError}</p>}
      {state.runtimeInspection&&<>
        <dl aria-label="Runtime source address">{Object.entries(runtimeAddress).map(([key,value])=><div key={key}><dt>{key}</dt><dd>{inspectText(value)}</dd></div>)}</dl>
        <dl aria-label="Effective properties">{Object.entries(inspectedProperties).map(([property,value])=>{
          const provenance=inspectedProvenance[property];
          return <div key={property}><dt>{property}</dt><dd>{inspectText(value)}</dd><dd>{originText(provenance?.effectiveSource)}</dd>
            {!!provenance?.sources&&provenance.sources.length>1&&<details><summary>Вся цепочка источников ({provenance.sources.length})</summary>
              <ol>{provenance.sources.map((origin,index)=><li key={index}>{originText(origin)}</li>)}</ol></details>}
          </div>;
        })}</dl>
      </>}
    </fieldset>
    <Button disabled={state.busy} onClick={restore}>Восстановить начальную конфигурацию</Button>
      {extra}
    </div>
  </div>;
}
