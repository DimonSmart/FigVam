import { t as translate } from "../i18n/language";
import { requiredRecord } from '../api/decode';
import type { ControlInteraction } from './preview-session-controller';

export type GuidedMode = 'watch' | 'manual' | 'try';
export const guidedSpeeds = Array.from({length:20},(_,index)=>(index+1)/4);
export function validGuidedSpeed(speed:unknown):speed is number {
  return typeof speed==='number'&&guidedSpeeds.includes(speed);
}
export const defaultGuidedPauseMs = 2000;
export const guidedPausesMs = [0,500,1000,1500,2000,3000,4000,5000,8000,10000] as const;
export function readGuidedPause(value:unknown):number {
  return guidedPausesMs.find(ms=>ms===value)??defaultGuidedPauseMs;
}
export interface GuidedPresentation {speed: number; highlights: boolean; pauseMs: number}
export interface GuidedBinding {screenId: string; nodeId?: string; targetOccurrenceId?:string}
export interface GuidedMarkdown {text: string; bindings: Record<string, GuidedBinding>}
export const guidedAlias = /^[a-z][a-z0-9_-]{0,63}$/;
export function guidedStepDelay(steps:readonly GuidedStep[], index:number, settings:GuidedPresentation){
  const step=steps[index];
  if(!step||step.action==='require')return 0;
  if(step.highlight)return step.highlight.ms/settings.speed/(settings.highlights?1:2);
  if(step.durationMs!==undefined)return step.durationMs/settings.speed;
  if(step.action==='click'||step.action==='input'){
    // An explicitly timed presentation immediately before the action already provides the pause.
    let prior=index-1;
    while(steps[prior]?.action==='require')prior--;
    const previous=steps[prior];
    if(previous&&guidedPresentationOnly(previous.action)&&(previous.highlight||previous.durationMs!==undefined))return 0;
  }
  return settings.pauseMs/settings.speed;
}
type ExpectedValue = string | number | boolean;
export interface GuidedExpectation {
  screenId?: string;
  variable?: {id:string;value:ExpectedValue};
}
export interface GuidedStep {
  text: string;
  heading?: string;
  highlight?: {nodeId:string; ms:number};
  screenId: string;
  action: 'note' | 'banner' | 'highlight' | 'require' | 'click' | 'input';
  durationMs?: number;
  nodeId?: string;
  actionNodeId?: string;
  value?: string;
  expect?: GuidedExpectation;
}
export function guidedPresentationOnly(action:GuidedStep['action']){
  return action==='note'||action==='banner'||action==='highlight';
}
export function guidedClickKind(kind:string){
  return ['Button','Checkbox','Switch','RadioButton'].includes(kind);
}
export function guidedNeedsScreen(step:GuidedStep){
  return step.action!=='banner';
}
export function validGuidedDuration(value:unknown):value is number {
  return typeof value==='number'&&Number.isInteger(value)&&value>=100&&value<=30_000;
}
export interface GuidedScenario {
  id: string;
  name: string;
  startScreenId: string;
  steps: readonly GuidedStep[];
  markdown?: GuidedMarkdown;
  implicitHighlights?: boolean;
}
export interface GuidedView {
  mode: GuidedMode;
  name: string;
  index: number;
  total: number;
  text: string;
  phase: 'loading' | 'step' | 'complete' | 'blocked';
  action?: GuidedStep['action'];
  message?: string;
  heading?: string;
  busy: boolean;
  paused: boolean;
}

const guid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
function id(value:unknown, label:string) {
  if(typeof value!=='string'||!guid.test(value))throw new Error(label+translate(": нужен ID объекта FigVam."));
  return value.toLowerCase();
}
function title(value:unknown, label:string, max:number){
  if(typeof value!=='string'||!value.trim()||value.trim().length>max)throw new Error(label+translate(": от 1 до ")+max+translate(" символов."));
  return value.trim();
}
function readExpectation(value:unknown, label:string):GuidedExpectation|undefined{
  if(value===undefined)return undefined;
  const e=requiredRecord(value);
  const screenId=e.screenId===undefined?undefined:id(e.screenId,label+translate(" · ожидаемый экран"));
  let variable:GuidedExpectation['variable'];
  if(e.variable!==undefined){
    const v=requiredRecord(e.variable);
    const item=v.value;
    if(typeof item!=='string'&&typeof item!=='boolean'&&(typeof item!=='number'||!Number.isFinite(item)))throw new Error(label+translate(": ожидаемое значение переменной должно быть строкой, числом или флагом."));
    variable={id:id(v.id,label+translate(" · переменная")),value:item};
  }
  if(!screenId&&!variable)throw new Error(label+translate(": укажите экран или значение переменной."));
  return {...(screenId?{screenId}:{}),...(variable?{variable}:{})};
}

export function parseGuidedScenario(text:string):GuidedScenario{
  if(text.length>200_000)throw new Error(translate("Сценарий слишком большой."));
  const raw=requiredRecord(JSON.parse(text));
  const startScreenId=id(raw.startScreenId,translate("Стартовый экран"));
  if(!Array.isArray(raw.steps)||!raw.steps.length||raw.steps.length>50)throw new Error(translate("Нужно от 1 до 50 шагов."));
  const steps=raw.steps.map((value,index):GuidedStep=>{
    const s=requiredRecord(value), label=translate("Шаг ")+(index+1);
    const action=s.action;
    if(action!=='note'&&action!=='banner'&&action!=='highlight'&&action!=='require'&&action!=='click'&&action!=='input')throw new Error(label+translate(": неизвестное действие."));
    const nodeId=s.nodeId!==undefined?id(s.nodeId,label+translate(" · элемент")):undefined;
    const actionNodeId=s.actionNodeId!==undefined?id(s.actionNodeId,label+translate(" · элемент")):undefined;
    if(actionNodeId&&action!=='click'&&action!=='input')throw new Error(label+translate(": неизвестное действие."));
    if((action==='click'||action==='input')&&!nodeId)throw new Error(label+translate(": укажите элемент."));
    const input=s.value;
    if(action==='input'&&(typeof input!=='string'||!input.trim()||input.length>1024))throw new Error(label+translate(": нужен демонстрационный ввод (до 1024 символов)."));
    const heading=s.heading===undefined?undefined:title(s.heading,label+translate(" · заголовок"),120);
    let highlight:GuidedStep['highlight'];
    if(s.highlight!==undefined){
      const h=requiredRecord(s.highlight), ms=h.ms;
      if(!validGuidedDuration(ms))throw new Error(label+translate(": длительность подсветки от 0,1 до 30 секунд."));
      highlight={nodeId:id(h.nodeId,label+translate(" · подсвечиваемый элемент")),ms};
    }
    const expect=readExpectation(s.expect,label);
    if(action==='highlight'&&!highlight)throw new Error(label+translate(": укажите цель подсветки."));
    const durationMs=s.durationMs;
    if(durationMs!==undefined&&(action!=='banner'||!validGuidedDuration(durationMs)))throw new Error(label+translate(": длительность подсказки от 0,1 до 30 секунд."));
    const text=action==='note'||action==='banner'||s.text!==''?title(s.text,label+translate(" · подсказка"),500):'';
    return {text,screenId:id(s.screenId,label+translate(" · экран")),action,...(typeof durationMs==='number'?{durationMs}:{}),
      ...(nodeId?{nodeId}:{}),...(actionNodeId?{actionNodeId}:{}),...(action==='input'&&typeof input==='string'?{value:input}:{}),...(expect?{expect}:{}),...(heading?{heading}:{}),...(highlight?{highlight}:{})};
  });
  if(steps[0]&&guidedNeedsScreen(steps[0])&&steps[0].screenId!==startScreenId)throw new Error(translate("Первый шаг должен начинаться на стартовом экране."));
  let markdown:GuidedMarkdown|undefined;
  if(raw.markdown!==undefined){
    const value=requiredRecord(raw.markdown), source=value.text;
    if(typeof source!=='string'||!source.trim()||source.length>50_000)throw new Error(translate("Markdown: от 1 до 50 000 символов."));
    const entries=Object.entries(requiredRecord(value.bindings));
    if(entries.length>150)throw new Error(translate("Слишком много привязок Markdown."));
    for(const [alias] of entries)if(!guidedAlias.test(alias))throw new Error(translate("Недопустимый псевдоним @")+alias+'.');
    markdown={text:source,bindings:Object.fromEntries(entries.map(([alias, item])=>{
      const binding=requiredRecord(item);
      return [alias,{screenId:id(binding.screenId,translate("Экран @")+alias),...(binding.nodeId===undefined?{}:{nodeId:id(binding.nodeId,translate("Элемент @")+alias)}),...(binding.targetOccurrenceId===undefined?{}:{targetOccurrenceId:id(binding.targetOccurrenceId,translate("Элемент @")+alias)})}];
    }))};
  }
  return {id:id(raw.id,translate("Сценарий")),name:title(raw.name,translate("Название"),120),startScreenId,steps,...(markdown?{markdown}:{}),...(typeof raw.implicitHighlights==='boolean'?{implicitHighlights:raw.implicitHighlights}:{})};
}

export function matchesGuidedAction(step:GuidedStep, actual:ControlInteraction){
  if((step.actionNodeId??step.nodeId)!==actual.nodeId)return false;
  return step.action==='click'?actual.event==='Click':step.action==='input'&&actual.event==='Change'&&
    actual.hasValue===true&&typeof actual.value==='string'&&actual.value.trim().length>0;
}

export function guidedExpectationError(step:GuidedStep, screenId:string, values:Record<string,unknown>):string|undefined{
  if(step.expect?.screenId&&step.expect.screenId!==screenId)return translate("Ожидаемый экран не открылся.");
  const variable=step.expect?.variable;
  if(variable) {
    const actual=values[variable.id];
    const field=typeof variable.value==='boolean'?'boolean':typeof variable.value==='number'?'number':'string';
    if(typeof actual!=='object'||actual===null||!(field in actual)||Reflect.get(actual,field)!==variable.value)
      return translate("Ожидаемое состояние прототипа не наступило.");
  }
  return undefined;
}
