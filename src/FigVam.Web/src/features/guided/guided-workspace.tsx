import { applicationLanguage, t as translate } from "../../i18n/language";
import { useEffect, useRef, useState } from 'react';
import { ArrowDown, ArrowLeft, ArrowUp, Play, Plus, Trash2 } from 'lucide-react';
import { Button } from '../../ui/Button';
import { IconButton } from '../../ui/IconButton';
import { Checkbox, NumberInput, TextInput } from '../../ui/Inputs';
import { requestConfirmation } from '../../ui/confirmation';
import { defaultGuidedPauseMs, guidedClickKind, guidedPausesMs, guidedSpeeds, readGuidedPause, validGuidedSpeed, parseGuidedScenario, type GuidedPresentation, type GuidedMarkdown, type GuidedMode, type GuidedScenario, type GuidedStep } from '../../canvas/guided-preview';
import type { ScreenItem } from '../../api/document-queries';
import type { ScreenSourceNode } from '../../canvas/screen-source-nodes';

import { writeGuidedMarkdown } from '../../canvas/guided-markdown';
import { GuidedMarkdownEditor } from './guided-markdown-editor';
import { TransitionGraphView } from './transition-graph';
import type { TransitionGraph } from './transition-graph-model';
import type { LayoutBox } from '../../canvas/canvas-model';

export type GuideScreen=ScreenItem & {label:string;pageId?:string};
export interface GuidedActions {
  graph(signal:AbortSignal):Promise<TransitionGraph>;
  graphPreview(screen:GuideScreen,host:HTMLElement,signal:AbortSignal):Promise<string[]>;
  disposeGraph():void;
  openGraphScreen(screen:GuideScreen):void;
  read(signal:AbortSignal):Promise<GuidedScenario[]>;
  compile(scenario:GuidedScenario,source:GuidedMarkdown,signal:AbortSignal):Promise<GuidedScenario>;
  write(changes:{id:string;definition:GuidedScenario|null;addOnly?:boolean}[],expectedRevision:number):Promise<number>;
  screens(signal:AbortSignal):Promise<GuideScreen[]>;
  nodes(screenId:string,signal:AbortSignal):Promise<ScreenSourceNode[]>;
  geometry(screenId:string,signal:AbortSignal):Promise<(LayoutBox & {objectId:string})[]>;
  start(scenario:GuidedScenario,mode:GuidedMode,screen:GuideScreen,settings:GuidedPresentation):void;
  next():void;
  togglePause():void;
}
const explain=(error:unknown)=>error instanceof Error?error.message:translate("Не удалось выполнить действие.");
type PlaybackSettings=GuidedPresentation & {manual:boolean};
function settingsKey(documentId:string){return 'figvam:guide-presentation:'+documentId;}
function readPlayback(key:string):PlaybackSettings{
  try {
    const data:unknown=JSON.parse(localStorage.getItem(key)??'null');
    if(data&&typeof data==='object'&&'manual' in data&&'speed' in data)
      return {manual:data.manual===true,speed:validGuidedSpeed(data.speed)?data.speed:1,highlights:!('highlights' in data)||data.highlights!==false,pauseMs:readGuidedPause('pauseMs' in data?data.pauseMs:undefined)};
  }catch{/* Playback preferences are optional. */}
  return {manual:false,speed:1,highlights:true,pauseMs:defaultGuidedPauseMs};
}
function SpeedSelect({speed,disabled,change}:{speed:number;disabled?:boolean;change(speed:number):void}){
  return <label className="guided-speed">{translate("Скорость ")}<select aria-label={translate("Скорость показа")} disabled={disabled} value={speed}
    onChange={event=>{const speed=Number(event.currentTarget.value);if(validGuidedSpeed(speed))change(speed);}}>
    {guidedSpeeds.map(multiplier=><option key={multiplier} value={multiplier}>{String(multiplier).replace('.',',')}×</option>)}
  </select></label>;
}
async function migrationChanges(local:GuidedScenario[],saved:GuidedScenario[]){
  const existing=new Map(saved.map(guide=>[guide.id,guide]));
  const changes:{id:string;definition:GuidedScenario;addOnly:true}[]=[];
  for(const guide of local){
    const conflict=existing.get(guide.id);
    let definition=guide;
    if(conflict){
      const fingerprint=JSON.stringify(guide);
      if(fingerprint===JSON.stringify(conflict))continue;
      // Stable across retries after an accepted write whose response was lost.
      const bytes=new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(fingerprint)));
      bytes[6]=(bytes[6]!&15)|128;bytes[8]=(bytes[8]!&63)|128;
      const hex=Array.from(bytes.slice(0,16),number=>number.toString(16).padStart(2,'0')).join('');
      const id=[hex.slice(0,8),hex.slice(8,12),hex.slice(12,16),hex.slice(16,20),hex.slice(20)].join('-');
      if(existing.has(id))continue;
      definition={...guide,id,name:guide.name.slice(0,96)+translate(" (локальная копия)"),markdown:undefined};
      // Keep bindings and help text; only replace the scenario's title.
      if(guide.markdown)definition.markdown={...guide.markdown,
        text:guide.markdown.text.replace(/^# .*$/m,'# '+definition.name)};
    }
    existing.set(definition.id,definition);
    changes.push({id:definition.id,definition,addOnly:true});
  }
  return changes;
}
function ScreenChoice({label,value,options,change,optional=false}:{label:string;value:string;options:GuideScreen[];change(v:string):void;optional?:boolean}){
  return <label>{label}<select aria-label={label} value={value} onChange={event=>change(event.currentTarget.value)}>
    <option value="">{optional?translate("Не проверять экран"):translate("Выберите экран")}</option>
    {value&&!options.some(screen=>screen.id===value)&&<option value={value}>{translate("Недоступный экран")}</option>}
    {options.map(screen=><option key={screen.id} value={screen.id}>{screen.label}</option>)}
  </select></label>;
}
const newActions=[
  ['banner',translate("Показать подсказку")],['highlight',translate("Подсветить элемент")],['click',translate("Нажать элемент")],
  ['input',translate("Заполнить поле")],['require',translate("Проверить открытый экран")],
] as const;
type NewAction=(typeof newActions)[number][0];
const actionLabels:Record<GuidedStep['action'],string>={note:translate("Показать подсказку"),banner:translate("Показать подсказку"),
  highlight:translate("Подсветить элемент"),click:translate("Нажать элемент"),input:translate("Заполнить поле"),require:translate("Проверить экран")};
function Duration({value,change,label}:{value:number;change(ms:number):void;label:string}){
  return <label className="guided-row-duration"><NumberInput aria-label={label} min={0.1} max={30} step={0.1} value={value/1000}
    onChange={event=>change(Math.round(Number(event.currentTarget.value)*1000))}/>{translate(" с")}</label>;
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
  const targets=nodes.filter(n=>step.action==='highlight'||n.componentInstance===true||(step.action==='click'?guidedClickKind(n.kind):n.kind==='TextInput'));
  const selected=targets.find(n=>n.id===nodeId);
  const number=index+1;
  function selectTarget(id:string){
    if(step.action==='highlight')replace({...step,highlight:{nodeId:id,ms:step.highlight?.ms??1000}});
    else replace({...step,nodeId:id||undefined,actionNodeId:undefined});
  }
  return <tr>
    <td>{number}</td><th scope="row">{actionLabels[step.action]}</th>
    <td><div className="guided-row-fields">
      {(step.action==='banner'||step.action==='note'||step.text!=='')&&<TextInput aria-label={translate("Подсказка шага ")+number} placeholder={translate("Текст подсказки")}
        maxLength={500} value={step.text} onChange={e=>replace({...step,text:e.currentTarget.value})}/>}
      {step.action==='banner'&&<Duration label={translate("Длительность подсказки ")+number} value={step.durationMs??2400} change={durationMs=>replace({...step,durationMs})}/>}
      {step.action==='require'&&<select aria-label={translate("Открытый экран ")+number} value={step.screenId} onChange={e=>replace({...step,screenId:e.currentTarget.value})}>
        {screens.map(screen=><option key={screen.id} value={screen.id}>{screen.name||screen.label}</option>)}
        {!screens.some(screen=>screen.id===step.screenId)&&<option value={step.screenId}>{translate("Недоступный экран")}</option>}
      </select>}
      {targetAction&&<details className="guided-target-choice">
        <summary aria-label={translate("Выбрать цель шага ")+number}>{selected?.name||selected?.kind||(nodeId?translate("Элемент недоступен"):translate("Выбрать элемент"))}</summary>
        <ScreenChoice label={translate("Экран цели ")+number} value={step.screenId} options={screens} change={screenId=>replace({...step,screenId,nodeId:undefined,actionNodeId:undefined,
          ...(step.action==='highlight'?{highlight:{nodeId:'',ms:step.highlight?.ms??1000}}:{})})}/>
        <label>{translate("Элемент ")}<select aria-label={translate("Элемент шага ")+number} value={nodeId??''} onChange={e=>selectTarget(e.currentTarget.value)}>
          <option value="">{translate("Выберите элемент")}</option>
          {nodeId&&!targets.some(n=>n.id===nodeId)&&<option value={nodeId}>{translate("Недоступный элемент")}</option>}
          {targets.map(n=><option value={n.id} key={n.id}>{n.name||n.kind+' · '+n.id.slice(0,8)}</option>)}
        </select></label>
        {nodeError&&<small role="alert">{nodeError}</small>}
      </details>}
      {step.action==='highlight'&&<Duration label={translate("Длительность подсветки ")+number} value={step.highlight?.ms??1000}
        change={ms=>replace({...step,highlight:{nodeId:nodeId??'',ms}})}/>}
      {step.action==='input'&&<TextInput aria-label={translate("Пример ввода шага ")+number} placeholder={translate("Пример ввода")} maxLength={1024}
        value={step.value??''} onChange={e=>replace({...step,value:e.currentTarget.value})}/>}
      {step.expect?.screenId&&<small title={translate("Проверка из старого сценария")}>{translate("После шага: ")}{screens.find(s=>s.id===step.expect?.screenId)?.name??translate("Недоступный экран")}</small>}
      {step.expect?.variable&&<small>{translate("Проверка переменной")}</small>}
    </div></td>
    <td><div className="guided-row-tools">
      <Button disabled={first} onClick={()=>move(-1)} aria-label={translate("Поднять шаг ")+number}><ArrowUp size={14}/></Button>
      <Button disabled={last} onClick={()=>move(1)} aria-label={translate("Опустить шаг ")+number}><ArrowDown size={14}/></Button>
      <Button onClick={remove} aria-label={translate("Удалить шаг ")+number}><Trash2 size={14}/></Button>
    </div></td>
  </tr>;
}

export function GuidedWorkspace({documentId,revision,active,editable,actions,title}:{documentId:string;revision:number;active:boolean;editable:boolean;actions:GuidedActions;title?:string}){
  const [showGraph,setShowGraph]=useState(false);
  const playbackKey=settingsKey(documentId);
  const [settings,setSettings]=useState(()=>readPlayback(playbackKey));
  function updatePlayback(patch:Partial<PlaybackSettings>){
    const value={...settings,...patch};setSettings(value);
    try{localStorage.setItem(playbackKey,JSON.stringify(value));}catch{/* Preferences are still available in this tab. */}
  }
  const key='figvam:guided:v1:'+documentId;
  const [items,setItems]=useState<GuidedScenario[]>([]),[draft,setDraft]=useState<GuidedScenario|null>(null);
  const [source,setSource]=useState<GuidedMarkdown|null>(null),[sourceEdited,setSourceEdited]=useState(false);
  const [mode,setMode]=useState<'visual'|'markdown'>('visual'),[base,setBase]=useState<GuidedScenario|null>(null);
  const [baseRevision,setBaseRevision]=useState(revision),[addOpen,setAddOpen]=useState(false);
  const [checking,setChecking]=useState(false),[screens,setScreens]=useState<GuideScreen[]>([]);
  const [loading,setLoading]=useState(true),[error,setError]=useState(''),[catalogError,setCatalogError]=useState(''),[refresh,setRefresh]=useState(0);
  const migration=useRef(false), busy=useRef(false);
  useEffect(()=>{
    if(!active)return;
    const abort=new AbortController();setLoading(true);setCatalogError('');
    void Promise.all([actions.screens(abort.signal),actions.read(abort.signal)]).then(async ([screens,guides])=>{
      if(abort.signal.aborted)return;
      setScreens(screens);setItems(guides);
      if(!editable||migration.current)return;
      const raw=localStorage.getItem(key);
      if(!raw)return;
      const parsed:unknown=JSON.parse(raw);
      if(!Array.isArray(parsed))throw new Error(translate("Локальные сценарии не прочитались. Исходные данные сохранены."));
      const local=parsed.map(item=>parseGuidedScenario(JSON.stringify(item)));
      const changes=await migrationChanges(local,guides);
      if(abort.signal.aborted)return;
      if(changes.length){
        migration.current=true;
        try{
          await actions.write(changes,revision);
          // Keep the original until the server confirms the revision. Another
          // browser tab may have changed this key while the write was pending.
          if(localStorage.getItem(key)===raw)localStorage.removeItem(key);
          if(!abort.signal.aborted)setItems([...guides,...changes.map(x=>x.definition)]);
        }finally{migration.current=false;}
      }else if(localStorage.getItem(key)===raw)localStorage.removeItem(key);
    }).catch(error=>{if(!abort.signal.aborted)setCatalogError(explain(error));})
      .finally(()=>{if(!abort.signal.aborted)setLoading(false);});
    return()=>abort.abort();
  },[active,revision,actions,refresh,editable,key]);
  const dirty=!!draft&&(draft!==base||sourceEdited);
  function open(data:GuidedScenario){
    setDraft(data);setBase(data);setBaseRevision(revision);setSource(data.markdown??null);setSourceEdited(false);
    setMode('visual');setError('');setAddOpen(false);
  }
  function newScenario(){
    open({id:crypto.randomUUID(),name:'',startScreenId:screens[0]?.id??'',steps:[],implicitHighlights:false});
    setBase(null);
  }
  function changeVisual(value:GuidedScenario){
    setDraft({...value,markdown:undefined});
  }
  function updateSteps(steps:GuidedStep[]){
    if(draft)changeVisual({...draft,steps});
  }
  async function catalog(screenIds:Iterable<string>){
    const screensById=new Set(screens.map(s=>s.id));
    const signal=AbortSignal.timeout(20_000);
    const nodes=await Promise.all([...new Set(screenIds)].filter(id=>screensById.has(id)).map(async id=>[id,await actions.nodes(id,signal)] as const));
    return {screens:screensById,nodes:new Map(nodes)};
  }
  async function compile(scenario:GuidedScenario,input:GuidedMarkdown){
    const result=await actions.compile(scenario,input,AbortSignal.timeout(20_000));
    return {...result,implicitHighlights:scenario.implicitHighlights??!scenario.markdown};
  }
  async function format(scenario:GuidedScenario){
    if(scenario.markdown)return scenario.markdown;
    const {nodes}=await catalog(scenario.steps.filter(s=>s.nodeId||s.highlight).map(s=>s.screenId));
    const names=new Map(screens.map(s=>[s.id,s.name||s.label]));
    for(const screenNodes of nodes.values())for(const node of screenNodes)names.set(node.id,node.tag||node.name||node.kind);
    return writeGuidedMarkdown({...scenario,markdown:source??undefined},names);
  }
  async function operation(action:()=>Promise<void>){
    if(busy.current)return;
    busy.current=true;setChecking(true);setError('');
    try{await action();}catch(error){setError(explain(error));}
    finally{busy.current=false;setChecking(false);}
  }
  function switchMode(next:'visual'|'markdown'){
    if(!draft||next===mode)return;
    void operation(async()=>{
      if(next==='markdown'){
        const formatted=await format(draft);
        setSource(formatted);setSourceEdited(false);
      }else if(source&&sourceEdited){
        const compiled=await compile(draft,source);
        setDraft(compiled);setSource(compiled.markdown??null);setSourceEdited(false);
      }
      setMode(next);
    });
  }
  function run(scenario:GuidedScenario,settings:PlaybackSettings){
    const screen=screens.find(s=>s.id===scenario.startScreenId);
    if(!screen)throw new Error(translate("Стартовый экран не найден."));
    actions.start(scenario,settings.manual?'manual':'watch',screen,{speed:settings.speed,highlights:settings.highlights,pauseMs:settings.pauseMs});
  }
  function save(){
    if(!draft)return;
    void operation(async()=>{
      let result:GuidedScenario;
      if(mode==='markdown'&&source&&sourceEdited)result=await compile(draft,source);
      else {
        const validated=parseGuidedScenario(JSON.stringify(draft));
        const markup=await format({...validated,markdown:draft.markdown});
        result={...validated,markdown:markup,implicitHighlights:validated.implicitHighlights??!validated.markdown};
      }
      const accepted=await actions.write([{id:result.id,definition:result}],baseRevision);
      setBaseRevision(accepted);setBase(result);setDraft(result);setSource(result.markdown??null);setSourceEdited(false);
      setItems(prior=>prior.some(item=>item.id===result.id)?prior.map(item=>item.id===result.id?result:item):[...prior,result]);
    });
  }
  function leave(){
    void operation(async()=>{
      if(dirty&&!await requestConfirmation(translate("Уйти без сохранения изменений?"),{action:translate("Не сохранять"),destructive:true}))return;
      setDraft(null);setSource(null);setBase(null);setSourceEdited(false);
    });
  }
  function removeGuide(){
    if(!draft)return;
    void operation(async()=>{
      if(!await requestConfirmation(translate("Удалить сценарий «")+(base?.name??draft.name)+'»?',{action:translate("Удалить"),destructive:true}))return;
      await actions.write([{id:draft.id,definition:null}],baseRevision);
      setItems(prior=>prior.filter(item=>item.id!==draft.id));setDraft(null);setBase(null);setSource(null);setSourceEdited(false);
    });
  }
  function addStep(action:NewAction){
    if(!draft||draft.steps.length>=50)return;
    const previous=draft.steps.filter(step=>step.action!=='banner').at(-1);
    const screenId=previous?.expect?.screenId??previous?.screenId??draft.startScreenId;
    updateSteps([...draft.steps,{action,text:'',screenId,...(action==='banner'?{durationMs:2400}:{}),
      ...(action==='highlight'?{highlight:{nodeId:'',ms:1000}}:{})}]);
    setAddOpen(false);
  }
  return <section id="guided-workspace" className="guided-workspace" role="tabpanel" aria-labelledby="document-mode-guided" hidden={!active}>
    {catalogError&&<p role="alert">{catalogError} <Button onClick={()=>setRefresh(n=>n+1)}>{translate("Обновить список")}</Button></p>}
    {error&&<p role="alert">{error}</p>}
    {!draft&&<>
      <div className="guided-list-toolbar"><Button aria-pressed={showGraph} onClick={()=>setShowGraph(value=>!value)}>{translate("Transition graph")}</Button></div>
      <div className={'guided-catalog-layout'+(showGraph?' with-transition-graph':'')}><div className="guided-catalog-pane">
      <fieldset className="guided-show-settings">
        <legend>{translate("Параметры показа")}</legend>
        <label><Checkbox checked={settings.manual} onChange={e=>updatePlayback({manual:e.currentTarget.checked})}/>{translate(" По щелчку")}</label>
        <SpeedSelect speed={settings.speed} disabled={settings.manual} change={speed=>updatePlayback({speed})}/>
        <label>{translate("Пауза по умолчанию ")}<select aria-label={translate("Пауза по умолчанию")} disabled={settings.manual} value={settings.pauseMs}
          onChange={event=>updatePlayback({pauseMs:readGuidedPause(Number(event.currentTarget.value))})}>
          {guidedPausesMs.map(ms=><option key={ms} value={ms}>{ms===0?translate("Без паузы"):(ms/1000).toLocaleString(applicationLanguage)+translate(" с")}</option>)}
        </select></label>
        <label><Checkbox checked={settings.highlights} onChange={e=>updatePlayback({highlights:e.currentTarget.checked})}/>{translate(" Подсветка")}</label>
      </fieldset>
      {loading&&items.length===0?<p>{translate("Загружаются сценарии…")}</p>:items.length===0?<p>{translate("Сценариев пока нет")}</p>:
        <table className="guided-step-table guided-catalog" aria-label={translate("Список сценариев")}>
          <thead><tr><th className="guided-catalog-name">{translate("Название")}</th><th>{translate("Стартовый экран")}</th></tr></thead>
          <tbody>{items.map(data=>{
            const screen=screens.find(s=>s.id===data.startScreenId);
            return <tr key={data.id}><td><div className="guided-catalog-entry">
              <IconButton className="guided-launch" icon={Play} iconSize={15} label={translate("Пуск")} title={translate("Запустить сценарий")}
                disabled={loading||checking||!screen} onClick={()=>{void operation(async()=>run(data,settings));}}/>
              <Button className="guided-scenario-name" onClick={()=>open(data)}>{data.name}</Button>
            </div></td><td>{screen?.label??translate("Экран недоступен")}</td></tr>;
          })}</tbody>
        </table>}
      {editable&&<div className="guided-list-toolbar"><Button disabled={checking||loading||!screens.length} onClick={newScenario}>
        <Plus size={16} aria-hidden="true"/>{translate(" Новый сценарий")}</Button></div>}
      </div>{showGraph&&active&&<TransitionGraphView actions={actions} revision={revision} title={title} startScreenId={items[0]?.startScreenId}/>}</div>
    </>}
    {draft&&<section className="guided-form guided-open" aria-label={translate("Редактор сценария")}>
      <header className="guided-open-heading">
        <Button disabled={checking} onClick={leave}><ArrowLeft size={16}/>{translate(" К списку")}</Button>
        {mode==='visual'&&editable?<TextInput aria-label={translate("Название сценария")} placeholder={translate("Название сценария")} maxLength={120} value={draft.name}
          disabled={checking} onChange={e=>changeVisual({...draft,name:e.currentTarget.value})}/>:<strong>{draft.name||translate("Новый сценарий")}</strong>}
        {editable&&<div className="guided-actions" aria-label={translate("Вид редактора")}>
          <Button aria-pressed={mode==='visual'} disabled={checking} onClick={()=>switchMode('visual')}>{translate("Визуально")}</Button>
          <Button aria-pressed={mode==='markdown'} disabled={checking} onClick={()=>switchMode('markdown')}>Markdown</Button>
        </div>}
      </header>
      <fieldset className="guided-authoring-fields" disabled={checking||!editable}>
      {mode==='markdown'&&source?<><ScreenChoice label={translate("Стартовый экран")} value={draft.startScreenId} options={screens} change={startScreenId=>{
        setDraft({...draft,startScreenId});setSourceEdited(true);
      }}/>
        <GuidedMarkdownEditor source={source} onChange={next=>{setSource(next);setSourceEdited(true);}}
          screens={screens} startScreenId={draft.startScreenId} actions={actions} revision={revision}/></>:<>
        <table className="guided-step-table" aria-label={translate("Шаги сценария")}><thead><tr><th>№</th><th>{translate("Действие")}</th><th>{translate("Параметры")}</th><th aria-label={translate("Управление")}/></tr></thead><tbody>
          <tr><td>0</td><th scope="row">{translate("Открыть экран в начале")}</th><td><select aria-label={translate("Стартовый экран")} value={draft.startScreenId}
            onChange={e=>changeVisual({...draft,startScreenId:e.currentTarget.value})}>
            {screens.map(screen=><option key={screen.id} value={screen.id}>{screen.name||screen.label}</option>)}
            {!screens.some(screen=>screen.id===draft.startScreenId)&&<option value={draft.startScreenId}>{translate("Недоступный экран")}</option>}
          </select></td><td/></tr>
          {draft.steps.map((step,index)=><StepEditor key={index} actions={actions} revision={revision} step={step} index={index} screens={screens}
            first={index===0} last={index===draft.steps.length-1}
            replace={s=>updateSteps(draft.steps.map((x,n)=>n===index?s:x))}
            remove={()=>updateSteps(draft.steps.filter((_,n)=>n!==index))}
            move={direction=>{const steps=[...draft.steps],other=steps[index+direction];if(other){steps[index]=other;steps[index+direction]=step;updateSteps(steps);}}}/>)}
        </tbody></table>
        <div className="guided-actions">
          <Button aria-expanded={addOpen} disabled={draft.steps.length>=50} onClick={()=>setAddOpen(open=>!open)}><Plus size={14}/>{translate(" Добавить шаг")}</Button>
          {addOpen&&<div className="guided-actions" role="group" aria-label={translate("Тип шага")}>{newActions.map(([action,label])=><Button key={action} onClick={()=>addStep(action)}>{label}</Button>)}</div>}
        </div>
      </>}
      {editable&&<div className="guided-actions">
        <Button disabled={!dirty} onClick={()=>save()}>{translate("Сохранить сценарий")}</Button>
        {base&&<Button onClick={removeGuide}>{translate("Удалить сценарий")}</Button>}
      </div>}
      </fieldset>
    </section>}
  </section>;
}
