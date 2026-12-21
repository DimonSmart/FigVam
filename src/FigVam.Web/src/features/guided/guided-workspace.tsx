import { useEffect, useRef, useState } from 'react';
import { ArrowDown, ArrowUp, Film, ListOrdered, Play, Plus, MousePointer2, Trash2 } from 'lucide-react';
import { Button } from '../../ui/Button';
import { NumberInput, TextInput } from '../../ui/Inputs';
import { requestConfirmation } from '../../ui/confirmation';
import { guidedPresentationOnly, parseGuidedScenario, type GuidedPresentation, type GuidedMode, type GuidedScenario, type GuidedStep, type GuidedView } from '../../canvas/guided-preview';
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
const newActions=[
  ['banner','Показать подсказку'],['highlight','Подсветить элемент'],['click','Нажать кнопку'],
  ['input','Заполнить поле'],['require','Проверить открытый экран'],
] as const;
type NewAction=(typeof newActions)[number][0];
const actionLabels:Record<GuidedStep['action'],string>={note:'Показать подсказку',banner:'Показать подсказку',
  highlight:'Подсветить элемент',click:'Нажать кнопку',input:'Заполнить поле',require:'Проверить экран'};
function Duration({value,change,label}:{value:number;change(ms:number):void;label:string}){
  return <label className="guided-row-duration"><NumberInput aria-label={label} min={0.1} max={30} step={0.1} value={value/1000}
    onChange={event=>change(Math.round(Number(event.currentTarget.value)*1000))}/> с</label>;
}
function StepEditor({step,index,screens,replace,remove,move,first,last,actions,revision}:{
  step:GuidedStep;index:number;screens:GuideScreen[];replace(s:GuidedStep):void;remove():void;
  move(direction:-1|1):void;first:boolean;last:boolean;actions:GuidedActions;revision:number
}){
  const [nodes,setNodes]=useState<ScreenSourceNode[]>([]),[nodeError,setNodeError]=useState('');
  const targetAction=step.action==='click'||step.action==='input'||step.action==='highlight';
  const nodeId=step.action==='highlight'?step.highlight?.nodeId:step.nodeId;
  useEffect(()=>{
    const abort=new AbortController();setNodes([]);setNodeError('');
    if(step.screenId&&targetAction)void actions.nodes(step.screenId,abort.signal)
      .then(items=>{if(!abort.signal.aborted)setNodes(items);})
      .catch(error=>{if(!abort.signal.aborted)setNodeError(explain(error));});
    return()=>abort.abort();
  },[step.screenId,targetAction,actions,revision]);
  const targets=nodes.filter(n=>step.action==='highlight'||(step.action==='click'?n.kind==='Button':n.kind==='TextInput'));
  const selected=targets.find(n=>n.id===nodeId);
  const number=index+1;
  function selectTarget(id:string){
    if(step.action==='highlight')replace({...step,highlight:{nodeId:id,ms:step.highlight?.ms??1000}});
    else replace({...step,nodeId:id||undefined});
  }
  return <tr>
    <td>{number}</td><th scope="row">{actionLabels[step.action]}</th>
    <td><div className="guided-row-fields">
      {(step.action==='banner'||step.action==='note'||step.text!=='')&&<TextInput aria-label={'Подсказка шага '+number} placeholder="Текст подсказки"
        maxLength={500} value={step.text} onChange={e=>replace({...step,text:e.currentTarget.value})}/>}
      {step.action==='banner'&&<Duration label={'Длительность подсказки '+number} value={step.durationMs??2400} change={durationMs=>replace({...step,durationMs})}/>}
      {step.action==='require'&&<select aria-label={'Открытый экран '+number} value={step.screenId} onChange={e=>replace({...step,screenId:e.currentTarget.value})}>
        {screens.map(screen=><option key={screen.id} value={screen.id}>{screen.name||screen.label}</option>)}
        {!screens.some(screen=>screen.id===step.screenId)&&<option value={step.screenId}>Недоступный экран</option>}
      </select>}
      {targetAction&&<details className="guided-target-choice">
        <summary aria-label={'Выбрать цель шага '+number}>{selected?.name||selected?.kind||(nodeId?'Элемент недоступен':'Выбрать элемент')}</summary>
        <ScreenChoice label={'Экран цели '+number} value={step.screenId} options={screens} change={screenId=>replace({...step,screenId,nodeId:undefined,
          ...(step.action==='highlight'?{highlight:{nodeId:'',ms:step.highlight?.ms??1000}}:{})})}/>
        <label>Элемент <select aria-label={'Элемент шага '+number} value={nodeId??''} onChange={e=>selectTarget(e.currentTarget.value)}>
          <option value="">Выберите элемент</option>
          {nodeId&&!targets.some(n=>n.id===nodeId)&&<option value={nodeId}>Недоступный элемент</option>}
          {targets.map(n=><option value={n.id} key={n.id}>{n.name||n.kind+' · '+n.id.slice(0,8)}</option>)}
        </select></label>
        {nodeError&&<small role="alert">{nodeError}</small>}
      </details>}
      {step.action==='highlight'&&<Duration label={'Длительность подсветки '+number} value={step.highlight?.ms??1000}
        change={ms=>replace({...step,highlight:{nodeId:nodeId??'',ms}})}/>}
      {step.action==='input'&&<TextInput aria-label={'Пример ввода шага '+number} placeholder="Пример ввода" maxLength={1024}
        value={step.value??''} onChange={e=>replace({...step,value:e.currentTarget.value})}/>}
      {step.expect?.screenId&&<small title="Проверка из старого сценария">После шага: {screens.find(s=>s.id===step.expect?.screenId)?.name??'Недоступный экран'}</small>}
      {step.expect?.variable&&<small>Проверка переменной</small>}
    </div></td>
    <td><div className="guided-row-tools">
      <Button disabled={first} onClick={()=>move(-1)} aria-label={'Поднять шаг '+number}><ArrowUp size={14}/></Button>
      <Button disabled={last} onClick={()=>move(1)} aria-label={'Опустить шаг '+number}><ArrowDown size={14}/></Button>
      <Button onClick={remove} aria-label={'Удалить шаг '+number}><Trash2 size={14}/></Button>
    </div></td>
  </tr>;
}

export function GuidedWorkspace({documentId,revision,active,editable,actions}:{documentId:string;revision:number;active:boolean;editable:boolean;actions:GuidedActions}){
  const key='figvam:guided:v1:'+documentId;
  const [items,setItems]=useState(()=>load(key)),[draft,setDraft]=useState<GuidedScenario|null>(null);
  const [checking,setChecking]=useState(false);
  const check=useRef<AbortController|null>(null);
  useEffect(()=>()=>{check.current?.abort();check.current=null;},[documentId,revision,active]);
  const [addOpen,setAddOpen]=useState(false);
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
  function edit(data:GuidedScenario){setDraft(data);setError('');setAddOpen(false);}
  function newScenario(markdown=false){
    const screenId=screens[0]?.id??'';
    edit({id:crypto.randomUUID(),name:'',startScreenId:screenId,steps:[],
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
        if(cmd.kind!=='banner'&&Object.hasOwn(source.bindings,cmd.alias)){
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
    if(draft)setDraft({...draft,steps});
  }
  function addStep(action:NewAction){
    if(!draft||draft.steps.length>=50)return;
    const previous=draft.steps.filter(step=>step.action!=='banner').at(-1);
    const screenId=previous?.expect?.screenId??previous?.screenId??draft.startScreenId;
    updateSteps([...draft.steps,{action,text:'',screenId,...(action==='banner'?{durationMs:2400}:{}),
      ...(action==='highlight'?{highlight:{nodeId:'',ms:1000}}:{})}]);
    setAddOpen(false);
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
      {draft.markdown?<><ScreenChoice label="Стартовый экран" value={draft.startScreenId} options={screens} change={startScreenId=>setDraft({...draft,startScreenId})}/>
        <GuidedMarkdownEditor source={draft.markdown} onChange={markdown=>setDraft({...draft,markdown})}
          screens={screens} startScreenId={draft.startScreenId} actions={actions} revision={revision}/></>:<>
        <table className="guided-step-table" aria-label="Шаги сценария"><thead><tr><th>№</th><th>Действие</th><th>Параметры</th><th aria-label="Управление"/></tr></thead><tbody>
          <tr><td>0</td><th scope="row">Открыть экран в начале</th><td><select aria-label="Стартовый экран" value={draft.startScreenId}
            onChange={e=>setDraft({...draft,startScreenId:e.currentTarget.value})}>
            {screens.map(screen=><option key={screen.id} value={screen.id}>{screen.name||screen.label}</option>)}
            {!screens.some(screen=>screen.id===draft.startScreenId)&&<option value={draft.startScreenId}>Недоступный экран</option>}
          </select></td><td/></tr>
          {draft.steps.map((step,index)=><StepEditor key={index} actions={actions} revision={revision} step={step} index={index} screens={screens}
            first={index===0} last={index===draft.steps.length-1}
            replace={s=>updateSteps(draft.steps.map((x,n)=>n===index?s:x))}
            remove={()=>updateSteps(draft.steps.filter((_,n)=>n!==index))}
            move={direction=>{const steps=[...draft.steps],other=steps[index+direction];if(other){steps[index]=other;steps[index+direction]=step;updateSteps(steps);}}}/>)}
        </tbody></table>
        <div className="guided-actions">
          <Button aria-expanded={addOpen} disabled={draft.steps.length>=50} onClick={()=>setAddOpen(open=>!open)}><Plus size={14}/> Добавить шаг</Button>
          {addOpen&&<div className="guided-actions" role="group" aria-label="Тип шага">{newActions.map(([action,label])=><Button key={action} onClick={()=>addStep(action)}>{label}</Button>)}</div>}
        </div>
      </>}
      <div className="guided-actions">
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
      {view.phase==='step'&&(view.mode==='manual'||view.mode==='try'&&view.action!==undefined&&guidedPresentationOnly(view.action))&&<Button disabled={view.busy} onClick={actions.next}>Дальше</Button>}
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
