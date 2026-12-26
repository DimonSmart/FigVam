import { t as translate } from "../../i18n/language";
import { useEffect, useRef, useState } from 'react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import type { Bounds } from '../../canvas/canvas-model';
import { guidedAlias, type GuidedBinding, type GuidedMarkdown } from '../../canvas/guided-preview';
import { suggestedGuidedAlias } from '../../canvas/guided-markdown';
import type { ScreenSourceNode } from '../../canvas/screen-source-nodes';
import type { GuideScreen, GuidedActions } from './guided-workspace';

const labelFor=(node:ScreenSourceNode)=>node.name||node.kind;
type Geometry={objectId:string;bounds:Bounds;clip?:Bounds|null};
function visibleBounds(box:Geometry):Bounds{
  const {bounds:b,clip:c}=box;
  if(!c)return b;
  const x=Math.max(b.x,c.x),y=Math.max(b.y,c.y);
  return {x,y,width:Math.min(b.x+b.width,c.x+c.width)-x,height:Math.min(b.y+b.height,c.y+c.height)-y};
}

export function GuidedMarkdownEditor({source,onChange,screens,startScreenId,actions,revision}:{
  source:GuidedMarkdown;onChange(source:GuidedMarkdown):void;screens:GuideScreen[];startScreenId:string;actions:GuidedActions;revision:number;
}){
  const area=useRef<HTMLTextAreaElement>(null);
  const [picker,setPicker]=useState(false),[selected,setSelected]=useState(''),[alias,setAlias]=useState('');
  const [rebinding,setRebinding]=useState(false);
  const [screenOverride,setScreenOverride]=useState<string|null>(null);
  const screenId=screenOverride??startScreenId;
  const screen=screens.find(s=>s.id===screenId);
  const [view,setView]=useState<{screenId:string;nodes:ScreenSourceNode[];geometry:Geometry[];layoutError:boolean}>();
  const [error,setError]=useState('');
  useEffect(()=>{
    if(!picker||!screenId)return;
    const abort=new AbortController();
    void Promise.allSettled([actions.nodes(screenId,abort.signal),actions.geometry(screenId,abort.signal)]).then(([nodes,geometry])=>{
      if(abort.signal.aborted)return;
      if(nodes.status==='rejected'){
        setError(nodes.reason instanceof Error?nodes.reason.message:translate("Не удалось загрузить элементы."));
        return;
      }
      setView({screenId,nodes:nodes.value,geometry:geometry.status==='fulfilled'?geometry.value:[],layoutError:geometry.status==='rejected'});
    });
    return()=>abort.abort();
  },[picker,screenId,actions,revision]);

  const nodes=view?.screenId===screenId?view.nodes:[];
  const geometry=view?.screenId===screenId?view.geometry:[];
  const root=geometry.find(b=>b.objectId===screenId)?.bounds;
  const boundsById=new Map(geometry.map(b=>[b.objectId,b]));
  const target=nodes.find(n=>n.id===selected);
  function choose(node?:ScreenSourceNode){
    if(!screen)return;
    const binding={screenId,...(node?{nodeId:node.id}:{})};
    setSelected(node?.id??'');
    if(!rebinding)setAlias(suggestedGuidedAlias(node?.tag||node?.name||screen.name||'',source.bindings,binding));
    setError('');
  }
  function bind(insert:boolean){
    if(!screen||!guidedAlias.test(alias)||selected&&!target)return;
    const binding:GuidedBinding={screenId,...(target?{nodeId:target.id}:{})};
    const existing=Object.hasOwn(source.bindings,alias)?source.bindings[alias]:undefined;
    if(insert&&existing&&(existing.screenId!==screenId||existing.nodeId!==binding.nodeId)){
      setError('@'+alias+translate(" уже привязан. Выберите другое имя или явно обновите привязку."));return;
    }
    const input=area.current,pos=input?.selectionStart??source.text.length;
    const text=insert?source.text.slice(0,pos)+'@'+alias+source.text.slice(input?.selectionEnd??pos):source.text;
    onChange({text,bindings:{...source.bindings,[alias]:binding}});
    setPicker(false);
    if(insert)requestAnimationFrame(()=>{area.current?.focus();area.current?.setSelectionRange(pos+alias.length+1,pos+alias.length+1);});
  }
  return <>
    <label>{translate("Markdown сценария")}<textarea className="guided-markdown-source" aria-label={translate("Markdown сценария")} spellCheck={false} ref={area} maxLength={50_000}
        value={source.text} onChange={event=>onChange({...source,text:event.currentTarget.value})}/>
    </label>
    <details><summary>{translate("Синтаксис Markdown")}</summary>
      <p>{translate("Название начинается с ")}<code>#</code>{translate(", шаг с ")}<code>##</code>{translate(". Пояснение под шагом появляется в баннере. Команды идут в блоке ")}<code>figvam</code>.</p>
      <pre>{['```figvam','require screen @customer','banner 2s','highlight @client-name 1s','fill @client-name "Анна"','```'].join('\n')}</pre>
      <small>{translate("require screen проверяет экран перед действием; banner задаёт паузу для пояснения. Обе команды необязательны. После них можно подсветить элемент, нажать кнопку или флажок (click) либо заполнить текстовое поле (fill).")}</small>
    </details>
    <div className="guided-actions"><Button type="button" aria-expanded={picker} onClick={()=>{
      if(!picker){setRebinding(false);setSelected('');setAlias('');}
      setPicker(!picker);setError('');
    }}>{translate("Выбрать на форме")}</Button></div>
    {picker&&<fieldset className="guided-step-editor">
      <legend>{translate("Привязка цели")}</legend>
      <label>{translate("Экран цели ")}<select value={screenId} onChange={e=>{
        setScreenOverride(e.currentTarget.value);setSelected('');if(!rebinding)setAlias('');setView(undefined);setError('');
      }}>{screens.map(s=><option key={s.id} value={s.id}>{s.label}</option>)}</select></label>
      {view?.screenId!==screenId&&!error&&<small>{translate("Загружается форма…")}</small>}
      {view?.layoutError&&<small>{translate("Компоновка недоступна. Выберите элемент из списка.")}</small>}
      {root&&root.width>0&&root.height>0&&<div className="guided-target-map" aria-label={translate("Схема формы")} style={{aspectRatio:root.width+'/'+root.height}}>
        {nodes.map(node=>{
          const box=boundsById.get(node.id), display=box&&visibleBounds(box);
          if(!display||display.width<=0||display.height<=0)return null;
          return <button type="button" aria-label={translate("Выбрать ")+labelFor(node)} title={labelFor(node)}
            aria-pressed={selected===node.id} key={node.id} onClick={()=>choose(node)} style={{
              left:100*(display.x-root.x)/root.width+'%',top:100*(display.y-root.y)/root.height+'%',
              width:100*display.width/root.width+'%',height:100*display.height/root.height+'%',
            }}>{labelFor(node)}</button>;
        })}
      </div>}
      <label>{translate("Элемент цели ")}<select value={selected} onChange={e=>choose(nodes.find(n=>n.id===e.currentTarget.value))}>
        <option value="">{translate("Сам экран")}</option>
        {nodes.map(n=><option value={n.id} key={n.id}>{labelFor(n)}{n.tag?' · '+n.tag:''}</option>)}
      </select></label>
      <label>{translate("Имя ссылки (без @) ")}<TextInput value={alias} maxLength={64} placeholder="client-name" onChange={e=>setAlias(e.currentTarget.value)}/></label>
      {error&&<small role="alert">{error}</small>}
      <div className="guided-actions">
        <Button onClick={()=>choose()} disabled={!screen}>{translate("Выбрать сам экран")}</Button>
        <Button onClick={()=>bind(true)} disabled={rebinding||!guidedAlias.test(alias)||!screen}>{translate("Вставить ссылку")}</Button>
        <Button onClick={()=>bind(false)} disabled={!guidedAlias.test(alias)||!screen}>{translate("Сохранить привязку")}</Button>
      </div>
    </fieldset>}
    {Object.keys(source.bindings).length>0&&<details><summary>{translate("Привязки (")}{Object.keys(source.bindings).length})</summary>
      <ul>{Object.entries(source.bindings).map(([name,binding])=><li key={name}>
        <code>@{name}</code> · {screens.find(s=>s.id===binding.screenId)?.label??translate("Экран недоступен")}
        {' '}<Button onClick={()=>{setPicker(true);setRebinding(true);setScreenOverride(binding.screenId);setSelected(binding.nodeId??'');setAlias(name);setError('');}}>{translate("Изменить @")}{name}</Button>
      </li>)}</ul>
    </details>}
  </>;
}
