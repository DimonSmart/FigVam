import { useEffect, useRef, useState } from 'react';
import { Film, ListOrdered, Play, Plus, MousePointer2 } from 'lucide-react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import { requestConfirmation } from '../../ui/confirmation';
import { parseGuidedScenario, type GuidedPresentation, type GuidedMode, type GuidedScenario, type GuidedStep, type GuidedView } from '../../canvas/guided-preview';
import type { ScreenItem } from '../../api/document-queries';
import type { ScreenSourceNode } from '../../canvas/screen-source-nodes';

import { compileGuidedMarkdown, readGuidedMarkdown } from '../../canvas/guided-markdown';
import { GuidedMarkdownEditor } from './guided-markdown-editor';
import type { LayoutBox } from '../../canvas/canvas-model';

export type GuideScreen=ScreenItem & {label:string};
export interface GuidedActions {
  screens(signal:AbortSignal):Promise<GuideScreen[]>;
  nodes(screenId:string,signal:AbortSignal):Promise<ScreenSourceNode[]>;
  geometry(screenId:string,signal:AbortSignal):Promise<(LayoutBox & {objectId:string})[]>;
  configure(patch:Partial<GuidedPresentation>):void;
  start(scenario:GuidedScenario,mode:GuidedMode,screen:GuideScreen):void;
  pause():void;
  next():void;
  exit():void;
}
const pretty=(value:GuidedScenario)=>JSON.stringify(value,null,2);
const explain=(error:unknown)=>error instanceof Error?error.message:'Не удалось выполнить действие.';
function load(key:string):GuidedScenario[]{
  try {
    const raw:unknown=JSON.parse(localStorage.getItem(key)??'[]');
    return Array.isArray(raw)?raw.map(item=>parseGuidedScenario(JSON.stringify(item))):[];
  }catch{return [];}
}
function ScreenChoice({label,value,options,change,optional=false}:{label:string;value:string;options:GuideScreen[];change(v:string):void;optional?:boolean}){
  return <label>{label}<select aria-label={label} value={value} onChange={event=>change(event.currentTarget.value)}>
    <option value="">{optional?'Не проверять экран':'Выберите экран'}</option>
    {value&&!options.some(screen=>screen.id===value)&&<option value={value}>Недоступный экран</option>}
    {options.map(screen=><option key={screen.id} value={screen.id}>{screen.label}</option>)}
  </select></label>;
}
function StepEditor({step,index,screens,lockedScreen,replace,remove,move,first,last,actions,revision}:{
  step:GuidedStep;index:number;screens:GuideScreen[];lockedScreen:boolean;replace(s:GuidedStep):void;remove():void;
  move(direction:-1|1):void;first:boolean;last:boolean;actions:GuidedActions;revision:number
}){
  const [nodes,setNodes]=useState<ScreenSourceNode[]>([]),[nodeError,setNodeError]=useState('');
  useEffect(()=>{
    const abort=new AbortController();setNodes([]);setNodeError('');
    if(step.screenId&&step.action!=='note')void actions.nodes(step.screenId,abort.signal)
      .then(items=>{if(!abort.signal.aborted)setNodes(items);})
      .catch(error=>{if(!abort.signal.aborted)setNodeError(explain(error));});
    return()=>abort.abort();
  },[step.screenId,step.action,actions,revision]);
  const targets=nodes.filter(n=>step.action==='click'?n.kind==='Button':n.kind==='TextInput');
  return <fieldset className="guided-step-editor">
    <legend>Шаг {index+1}</legend>
    {!lockedScreen&&<ScreenChoice label={'Экран шага '+(index+1)} value={step.screenId} options={screens}
      change={screenId=>replace({...step,screenId,nodeId:undefined})}/>}
    <label>Подсказка <TextInput aria-label={'Подсказка шага '+(index+1)} maxLength={500} value={step.text} onChange={e=>replace({...step,text:e.currentTarget.value})}/></label>
    <div className="guided-fields">
      <label>Действие <select aria-label={'Действие шага '+(index+1)} value={step.action} onChange={e=>{
        const action=e.currentTarget.value;
        if(action==='note'||action==='click'||action==='input')replace({...step,action,nodeId:undefined,value:undefined});
      }}>
        <option value="note">Показать подсказку</option><option value="click">Нажать кнопку</option><option value="input">Заполнить поле</option>
      </select></label>
      {step.action!=='note'&&<label>Элемент <select aria-label={'Элемент шага '+(index+1)} value={step.nodeId??''} onChange={e=>replace({...step,nodeId:e.currentTarget.value||undefined})}>
        <option value="">Выберите элемент</option>
        {step.nodeId&&!targets.some(n=>n.id===step.nodeId)&&<option value={step.nodeId}>Недоступный элемент</option>}
        {targets.map(n=><option value={n.id} key={n.id}>{n.name||n.kind+' · '+n.id.slice(0,8)}</option>)}
      </select></label>}
      {step.action==='input'&&<label>Пример ввода <TextInput aria-label={'Пример ввода шага '+(index+1)} maxLength={1024} value={step.value??''} onChange={e=>replace({...step,value:e.currentTarget.value})}/></label>}
    </div>
    {nodeError&&<small role="alert">{nodeError}</small>}
    <ScreenChoice label={'Ожидаемый экран после шага '+(index+1)} value={step.expect?.screenId??''}
      change={screenId=>replace({...step,expect:screenId||step.expect?.variable?{screenId:screenId||undefined,variable:step.expect?.variable}:undefined})} options={screens} optional/>
    {step.expect?.variable&&<small>Проверяется значение переменной {step.expect.variable.id.slice(0,8)}.</small>}
    <div className="guided-actions">
      <Button disabled={first} onClick={()=>move(-1)} aria-label={'Поднять шаг '+(index+1)}>↑</Button>
      <Button disabled={last} onClick={()=>move(1)} aria-label={'Опустить шаг '+(index+1)}>↓</Button>
      <Button onClick={remove} aria-label={'Удалить шаг '+(index+1)}>Удалить шаг</Button>
    </div>
  </fieldset>;
}

export function GuidedWorkspace({documentId,revision,active,editable,actions}:{documentId:string;revision:number;active:boolean;editable:boolean;actions:GuidedActions}){
  const key='figvam:guided:v1:'+documentId;
  const [items,setItems]=useState(()=>load(key)),[draft,setDraft]=useState<GuidedScenario|null>(null);
  const [checking,setChecking]=useState(false);
  const check=useRef<AbortController|null>(null);
  useEffect(()=>()=>{check.current?.abort();check.current=null;},[documentId,revision,active]);
  const [importText,setImportText]=useState(''),[screens,setScreens]=useState<GuideScreen[]>([]);
  const [loading,setLoading]=useState(true),[error,setError]=useState(''),[catalogError,setCatalogError]=useState(''),[refresh,setRefresh]=useState(0);
  useEffect(()=>{
    if(!active)return;
    const abort=new AbortController();setLoading(true);setCatalogError('');
    void actions.screens(abort.signal).then(result=>{if(!abort.signal.aborted)setScreens(result);})
      .catch(error=>{if(!abort.signal.aborted)setCatalogError(explain(error));})
      .finally(()=>{if(!abort.signal.aborted)setLoading(false);});
    return()=>abort.abort();
  },[active,revision,actions,refresh]);
  function persist(next:GuidedScenario[]){
    try {localStorage.setItem(key,JSON.stringify(next));setItems(next);setError('');return true;}
    catch(error){setError(explain(error));return false;}
  }
  function save(raw:string,importing=false){
    try{
      const parsed=parseGuidedScenario(raw);
      const data=importing&&items.some(i=>i.id===parsed.id)?{...parsed,id:crypto.randomUUID()}:parsed;
      const old=items.findIndex(i=>i.id===data.id);
      if(old<0&&items.length>=50)throw new Error('В одном документе можно сохранить до 50 сценариев.');
      if(persist(old<0?[...items,data]:items.map((i,n)=>n===old?data:i))){
        setDraft(null);setImportText('');
      }
    }catch(error){setError(explain(error));}
  }
  function edit(data:GuidedScenario){setDraft(data);setError('');}
  function newScenario(markdown=false){
    const screenId=screens[0]?.id??'';
    edit({id:crypto.randomUUID(),name:'',startScreenId:screenId,steps:[{text:'',screenId,action:'note'}],
      ...(markdown?{markdown:{text:'# Завести карточку клиента\n\n## Указать имя\nВведите имя клиента.\n',bindings:{}}}:{})});
  }
  async function checked(scenario:GuidedScenario,apply:(compiled:GuidedScenario)=>void){
    if(!scenario.markdown){apply(scenario);return;}
    const source=scenario.markdown;
    check.current?.abort();
    const abort=new AbortController();check.current=abort;setChecking(true);
    try{
      const {sections}=readGuidedMarkdown(source.text);
      const screenIds=new Set(screens.map(s=>s.id));
      const needed=new Set([scenario.startScreenId]);
      for(const section of sections)for(const cmd of section.commands){
        if(cmd.kind==='expect'&&Object.hasOwn(source.bindings,cmd.alias)){
          const id=source.bindings[cmd.alias]?.screenId;
          if(id&&screenIds.has(id))needed.add(id);
        }
      }
      const nodes=await Promise.all([...needed].filter(id=>screenIds.has(id)).map(async id=>[id,await actions.nodes(id,abort.signal)] as const));
      if(!abort.signal.aborted)apply(compileGuidedMarkdown(scenario.id,scenario.startScreenId,source,{screens:screenIds,nodes:new Map(nodes)}));
    }catch(error){if(!abort.signal.aborted)setError(explain(error));}
    finally{if(!check.current||check.current===abort){check.current=null;setChecking(false);}}
  }
  function run(scenario:GuidedScenario,mode:GuidedMode){
    setError('');
    void checked(scenario,data=>{
      try{
        const screen=screens.find(s=>s.id===data.startScreenId);
        if(!screen)throw new Error('Стартовый экран не найден.');
        actions.start(data,mode,screen);
      }catch(error){setError(explain(error));}
    });
  }
  function updateSteps(steps:GuidedStep[]){
    if(draft)setDraft({...draft,steps:steps.map((step,n)=>n===0&&step.screenId!==draft.startScreenId?{...step,screenId:draft.startScreenId,nodeId:undefined}:step)});
  }
  return <section className="guided-workspace" aria-label="Сценарии демонстрации" hidden={!active}>
    <header className="guided-heading">
      <div><h2><ListOrdered size={20} aria-hidden="true"/> Сценарии</h2><p>Покажите, как пройти путь через несколько экранов, или предложите пройти его самостоятельно.</p></div>
      {editable&&<div className="guided-actions">
        <Button disabled={checking||loading||!screens.length} onClick={()=>newScenario()}><Plus size={16} aria-hidden="true"/> Новый сценарий</Button>
        <Button disabled={checking||loading||!screens.length} onClick={()=>newScenario(true)}>Новый Markdown-сценарий</Button>
      </div>}
    </header>
    <p className="guided-muted">Сценарии этой версии хранятся в текущем браузере. Чтобы перенести их, скопируйте JSON. Используйте только демонстрационные данные.</p>
    {catalogError&&<p role="alert">{catalogError} <Button onClick={()=>setRefresh(n=>n+1)}>Загрузить экраны снова</Button></p>}
    {error&&<p role="alert">{error}</p>}
    {!items.length&&!draft&&<div className="guided-empty"><Film size={26} aria-hidden="true"/><strong>Сценариев пока нет</strong><span>Начните с одного пути: объясните шаг, укажите кнопку или поле и добавьте ожидаемый экран.</span></div>}
    {items.length>0&&<ul className="guided-list">{items.map(scenario=>{
      const start=screens.find(s=>s.id===scenario.startScreenId);
      return <li key={scenario.id}>
        <div><strong>{scenario.name}</strong><small>Шагов: {scenario.steps.length} · {start?.label??'Стартовый экран недоступен'}</small></div>
        <div className="guided-actions">
          <Button disabled={checking||loading||!start||!!catalogError} onClick={()=>run(scenario,'watch')}><Play size={15} aria-hidden="true"/> Смотреть</Button>
          <Button disabled={checking||loading||!start||!!catalogError} onClick={()=>run(scenario,'try')}><MousePointer2 size={15} aria-hidden="true"/> Попробовать</Button>
          <Button disabled={checking||loading||!start||!!catalogError} onClick={()=>run(scenario,'manual')}>По щелчку</Button>
          {editable&&<Button disabled={checking} onClick={()=>edit(scenario)}>Изменить</Button>}
          <Button onClick={()=>{void navigator.clipboard.writeText(pretty(scenario)).catch(e=>setError(explain(e)));}}>Копировать JSON</Button>
        </div>
      </li>;
    })}</ul>}
    {draft&&editable&&<section className="guided-form" aria-label="Редактор сценария">
      <h3>{items.some(i=>i.id===draft.id)?'Изменить сценарий':'Новый сценарий'}</h3>
      <fieldset className="guided-authoring-fields" disabled={checking}>
      {!draft.markdown&&<label>Название <TextInput aria-label="Название сценария" maxLength={120} value={draft.name} onChange={e=>setDraft({...draft,name:e.currentTarget.value})}/></label>}
      <ScreenChoice label="Стартовый экран" value={draft.startScreenId} options={screens} change={startScreenId=>setDraft({...draft,startScreenId,steps:draft.steps.map((s,n)=>n===0?{...s,screenId:startScreenId,nodeId:undefined}:s)})}/>
      {draft.markdown?<GuidedMarkdownEditor source={draft.markdown} onChange={markdown=>setDraft({...draft,markdown})}
        screens={screens} startScreenId={draft.startScreenId} actions={actions} revision={revision}/>:draft.steps.map((step,index)=><StepEditor key={index} actions={actions} revision={revision} step={step} index={index} screens={screens}
        lockedScreen={index===0} first={index===0} last={index===draft.steps.length-1}
        replace={s=>updateSteps(draft.steps.map((x,n)=>n===index?s:x))}
        remove={()=>updateSteps(draft.steps.filter((_,n)=>n!==index))}
        move={direction=>{const steps=[...draft.steps],other=steps[index+direction];if(other){steps[index]=other;steps[index+direction]=step;updateSteps(steps);}}}/>)}
      <div className="guided-actions">
        {!draft.markdown&&<Button disabled={draft.steps.length>=50} onClick={()=>{const last=draft.steps.at(-1);updateSteps([...draft.steps,{action:'note',text:'',screenId:last?.expect?.screenId??last?.screenId??draft.startScreenId}]);}}>Добавить шаг</Button>}
        <Button onClick={()=>{setError('');void checked(draft,data=>save(pretty(data)));}}>Сохранить сценарий</Button>
        <Button onClick={()=>{setDraft(null);setError('');}}>Отмена</Button>
        {items.some(i=>i.id===draft.id)&&<Button onClick={async()=>{if(await requestConfirmation('Удалить сценарий «'+draft.name+'»?',{action:'Удалить',destructive:true})&&persist(items.filter(i=>i.id!==draft.id)))setDraft(null);}}>Удалить сценарий</Button>}
      </div>
      </fieldset>
    </section>}
    {editable&&<details className="guided-import"><summary>Импорт сценария из JSON</summary>
      <textarea aria-label="JSON сценария" maxLength={200_000} value={importText} onChange={e=>setImportText(e.currentTarget.value)}/>
      <Button disabled={!importText.trim()} onClick={()=>save(importText,true)}>Импортировать сценарий</Button>
    </details>}
  </section>;
}
export function GuidedBanner({view,actions}:{view:GuidedView;actions:GuidedActions}){
  return <aside className="guided-banner" aria-label="Ход сценария">
    <div aria-live="polite">
      <small>{view.mode==='watch'?'Смотреть':view.mode==='manual'?'По щелчку':'Попробовать'} · {view.name} · Шаг {view.index} из {view.total}</small>
      <strong>{view.phase==='complete'?'Сценарий завершён':view.heading??view.text}</strong>
      {view.phase!=='complete'&&view.heading&&view.text!==view.heading&&<span className="guided-prose">{view.text}</span>}
      {view.phase==='loading'&&<span>Открывается экран…</span>}
      {view.phase==='step'&&view.mode==='try'&&view.action==='input'&&<span>Введите текст и выйдите из поля, чтобы завершить шаг.</span>}
      {view.phase==='blocked'&&<span role="alert">{view.message}</span>}
    </div>
    <div className="guided-actions">
      {view.phase==='step'&&(view.mode==='manual'||view.mode==='try'&&view.action==='note')&&<Button disabled={view.busy} onClick={actions.next}>Дальше</Button>}
      {view.mode==='watch'&&<label>Скорость <select aria-label="Скорость показа" value={view.presentation.speed} onChange={e=>{
        const speed=Number(e.currentTarget.value);
        if(speed===0.5||speed===1||speed===2)actions.configure({speed});
      }}><option value={0.5}>0,5×</option><option value={1}>1×</option><option value={2}>2×</option></select></label>}
      <label><input type="checkbox" checked={view.presentation.highlights} onChange={e=>actions.configure({highlights:e.currentTarget.checked})}/> Подсветка</label>
      {view.mode==='watch'&&(view.phase==='step'||view.phase==='loading')&&<Button onClick={actions.pause}>{view.paused?'Продолжить показ':'Пауза'}</Button>}
      <Button onClick={actions.exit}>Продолжить без подсказок</Button>
    </div>
  </aside>;
}
