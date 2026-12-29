import { t as translate } from "../../i18n/language";
import { useEffect, useState } from 'react';
import { templateTargets, type LibraryEditorContext, type TemplateTarget } from './component-actions';
import { ComponentVisual } from './component-visual';
import type { ComponentVisualData, ComponentVisualLoader, VisualContext } from '../../canvas/component-visual';
import { resolveTokenValue, tokenValueText, normalizedTokenCategory } from '../../core/tokens/token-resolution';
import type { CSSProperties } from 'react';
import type { ResolvableValue, Theme, TokenMap } from '../../core/tokens/token-model';
import { resolveStyleSample, textStyleCss, styleType, type DesignStyle } from '../styles/style-values';
import { record } from '../../api/decode';
import { Button } from '../../ui/Button';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { ComponentUsageList } from './component-usage-list';
import { displayValue, enumLabel, variantKinds, type Detail, type ResourceName, type Usage, type UsageMode, type UsageSummary } from './catalog';

const parameterTypeLabels=[translate("Текст"),translate("Изображение"),translate("Да/нет"),translate("Число"),translate("Токен"),translate("Перечисление"),translate("Стиль")];

export interface DetailProps {
  component: Detail | null; title: string; error: string;
  loader:ComponentVisualLoader; visualContext:VisualContext|null; editor:LibraryEditorContext; templateKind:string|null; visualKey:string; insert():void; apply(target:TemplateTarget):void;
  usages: Usage[]; usageStatus: string; usageError: string; usageVisible: boolean;
  usageSummary:UsageSummary|null;usageMode:UsageMode;navigateUsage(usage:Usage):void;goBack?():void;
  resourceName: ResourceName; readOnlySource?:boolean; openSource(id: string): void; openPlayground?(id:string,variant:string|null,templateKind:string|null):void; retry(): void;
  showUsages(): void; changeUsageMode(mode:UsageMode):void;
}
export function ComponentDetail(p: DetailProps) {
  return <SelectedDetail key={p.component?.id??'loading'} {...p}/>;
}
function SelectedDetail(p: DetailProps) {
  const c = p.component;
  const [target,setTarget]=useState('');
  const [selectedVariant,setVariant]=useState<string|null>(null),[actual,setActual]=useState(false),[expanded,setExpanded]=useState(false),[visualResult,setVisualResult]=useState<{key:string;data:ComponentVisualData}|null>(null);
  const [variantNotice,setVariantNotice]=useState(false);
  const [selectedSlot,setSelectedSlot]=useState<string|null>(null);
  const variant=selectedVariant&&c?.variants.some(v=>v.id===selectedVariant)?selectedVariant:null;
  useEffect(()=>{if(c&&selectedVariant&&!variant){setVariant(null);setVariantNotice(true);}},[c,selectedVariant,variant]);
  const chooseVariant=(id:string|null)=>{setVariant(id);setVariantNotice(false);};
  const documentId=p.visualContext?.documentId,revision=p.visualContext?.revision,theme=p.visualContext?.theme,componentId=c?.id;
  const parameterKey=JSON.stringify([documentId,revision,componentId,variant]);
  type Parameters=Awaited<ReturnType<ComponentVisualLoader['readParameters']>>;
  type ResourceInfo=Awaited<ReturnType<ComponentVisualLoader['readResourceInfo']>>;
  const [parameterResult,setParameterResult]=useState<{key:string;values?:Parameters;error?:boolean}|null>(null);
  const [resourceResult,setResourceResult]=useState<{key:string;info?:ResourceInfo;error?:boolean}|null>(null);
  const [retryCount,setRetryCount]=useState(0);
  const resourceKey=JSON.stringify([documentId,revision]);
  useEffect(()=>{
    if(!documentId||revision===undefined||!theme||!componentId)return;
    const controller=new AbortController();
    void p.loader.readParameters({documentId,revision,theme},componentId,variant,controller.signal).then(values=>{if(!controller.signal.aborted)setParameterResult({key:parameterKey,values});},()=>{if(!controller.signal.aborted)setParameterResult({key:parameterKey,error:true});});
    return()=>controller.abort();
  },[p.loader,documentId,revision,theme,componentId,variant,parameterKey,retryCount]);
  useEffect(()=>{
    if(!documentId||revision===undefined||!theme)return;
    const controller=new AbortController();
    void p.loader.readResourceInfo({documentId,revision,theme},controller.signal).then(info=>{if(!controller.signal.aborted)setResourceResult({key:resourceKey,info});},()=>{if(!controller.signal.aborted)setResourceResult({key:resourceKey,error:true});});
    return()=>controller.abort();
  },[p.loader,documentId,revision,theme,resourceKey,retryCount]);
  const parameterInfo=parameterResult?.key===parameterKey?parameterResult:null;
  const resourceInfo=resourceResult?.key===resourceKey?resourceResult.info:null;
  const visualStamp=JSON.stringify([p.visualContext?.documentId,p.visualContext?.theme,c?.id,variant,p.visualKey||p.visualContext?.revision]);
  const visual=visualResult?.key===visualStamp?visualResult.data:null;
  const targets=c&&visual?templateTargets(c,p.editor.selected,visual.contracts,p.templateKind):[];
  const chosen=targets.find(t=>t.id===target)??targets[0];
  return <section id="component-detail" className="component-detail" aria-label={translate("Сведения о компоненте")}>
    <h3 id="component-title">{p.title}</h3>
    <InlineError id="component-detail-error">{p.error}</InlineError>
    {p.error && <Button onClick={p.retry}>{translate("Повторить загрузку компонента")}</Button>}
    {c && <>
      {p.templateKind&&<p className="component-type">{translate("Шаблон · ")}{p.templateKind}</p>}
      {c.description&&<p id="component-description">{c.description}</p>}
      <div className="component-preview-toolbar">
        <label className="component-variant-choice">{translate("Вариант ")}<select value={variant??''} onChange={e=>chooseVariant(e.target.value||null)}><option value="">{translate("Base")}</option>{c.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label>
        {variantNotice&&<StatusMessage>{translate("Выбранный вариант удалён. Показан Base.")}</StatusMessage>}
        <ComponentVisual expanded={expanded} loader={p.loader} context={p.visualContext} id={c.id} visualKey={p.visualKey} variant={variant} actual={actual} large compactCaption highlightedIds={selectedSlot?visual?.slotVisualNodes[selectedSlot]:undefined} onData={data=>setVisualResult(data?{key:visualStamp,data}:null)}/>
        <div className="component-preview-controls">
          <Button aria-pressed={!actual} onClick={()=>setActual(false)}>{translate("Вместить")}</Button>
          <Button aria-pressed={actual} onClick={()=>setActual(true)}>100%</Button>
          <Button aria-pressed={expanded} onClick={()=>setExpanded(v=>!v)}>{expanded?translate("Свернуть"):translate("Увеличить")}</Button>
        </div>
      </div>
      <div className="component-detail-actions">
      <Button className="primary-action" disabled={!p.editor.canInsert} onClick={p.insert}>{translate("Вставить экземпляр")}</Button>
      <div className="component-secondary-actions">
        <Button disabled={p.readOnlySource} aria-label={translate("Редактировать исходный компонент")} title={translate("Редактировать исходный компонент")} onClick={()=>p.openSource(c.rootNodeId)}>{translate("Редактировать")}</Button>
        {p.openPlayground&&<Button aria-label={translate("Открыть Playground")} title={translate("Открыть Playground")} onClick={()=>p.openPlayground?.(c.id,variant,p.templateKind)}>Playground</Button>}
      </div>
      {p.templateKind&&<>{targets.length>1&&<label>{translate("Назначение ")}<select value={chosen?.id??''} onChange={e=>setTarget(e.target.value)}>{targets.map(t=><option key={t.id} value={t.id}>{t.label}</option>)}</select></label>}<Button disabled={!p.editor.canEdit||!chosen} onClick={()=>{if(chosen)p.apply(chosen);}}>{translate("Применить шаблон")}</Button>{!chosen&&<small>{translate("Выберите совместимый контрол и назначение шаблона.")}</small>}</>}
      {!p.editor.canEdit&&<small>{p.editor.reason}</small>}
      </div>
      <details open><summary>{translate("Параметры (")}{c.parameters.length})</summary>
        <dl id="component-parameters" className="component-properties">
          {c.parameters.map(parameter => {const effective=visual?.parameters[parameter.id]??parameterInfo?.values?.[parameter.id],value=effective?.value??parameter.defaultValue;
          const tokens=visual?.model.tokens??resourceInfo?.tokens;
          const token='tokenId' in value&&tokens?resolveTokenValue({type:'token',tokenId:value.tokenId},tokens,theme??'Light').value:null;
          const asset='assetId' in value?visual?.model.assets.get(value.assetId):undefined;
          const name=displayValue(value,(kind,id)=>(kind==='asset'?resourceInfo?.assets.get(id)??(record(asset)&&typeof asset.name==='string'?asset.name:undefined):kind==='token'?tokens?.get(id)?.name:resourceInfo?.styles.get(id)?.name)??p.resourceName(kind,id)??(kind==='asset'&&(asset||resourceInfo?.assets.has(id))?translate("Изображение"):undefined));
          const pending=!!variant&&!effective&&!parameterInfo?.error;
          return <div key={parameter.id}>
            <dt>{parameter.name} <small>{enumLabel(parameter.type, parameterTypeLabels)}</small></dt>
            <dd>{pending?translate("Загрузка значения…"):variant&&!effective?translate("Значение варианта недоступно"):name}{token&&<> · <ValueSample value={token}/>{tokenValueText(token)}{'tokenId' in value&&normalizedTokenCategory(tokens?.get(value.tokenId)?.category)&&<small>{normalizedTokenCategory(tokens?.get(value.tokenId)?.category)}</small>}</>}
              {!pending&&'styleId' in value&&resourceInfo&&<StyleSample id={value.styleId} styles={resourceInfo.styles} tokens={resourceInfo.tokens} theme={theme??'Light'}/>}
              {!pending&&'assetId' in value&&p.visualContext&&<ParameterAsset loader={p.loader} context={p.visualContext} id={value.assetId}/>}
              {parameter.enumValues?.length ? <small>{translate("Допустимо: ")}{parameter.enumValues.join(', ')}</small> : null}
              <small>{variant&&!effective?'':effective?.source==='context'?translate("Демонстрационный контекст"):effective?.source==='variant'?(effective.variantId===variant?translate("Задано вариантом"):translate("Унаследовано от ")+(c.variants.find(v=>v.id===effective.variantId)?.name??translate("базового варианта"))):translate("По умолчанию")}</small>
            </dd>
          </div>;})}
        </dl>{(parameterInfo?.error||resourceInfo?.partial||resourceResult?.key===resourceKey&&resourceResult.error)&&<><small>{translate("Не удалось загрузить часть сведений.")}</small><Button onClick={()=>{setParameterResult(null);setRetryCount(v=>v+1);}}>{translate("Повторить загрузку сведений")}</Button></>}{!c.parameters.length && <p>{translate("Параметров нет.")}</p>}
      </details>
      <details><summary>{translate("Области содержимого (")}{c.slots.length})</summary>
        <ul id="component-slots">{c.slots.map(slot => <li key={slot.id}><Button aria-pressed={selectedSlot===slot.id} onClick={()=>setSelectedSlot(selectedSlot===slot.id?null:slot.id)}>{slot.name}</Button> <Button disabled={p.readOnlySource} onClick={()=>p.openSource(slot.containerNodeId)}>{translate("Перейти к контейнеру")}</Button>{visual?.slotNames[slot.id]&&<small>{visual.slotNames[slot.id]}</small>}{selectedSlot===slot.id&&visual&&!visual.slotVisualNodes[slot.id]?.length&&<small>{translate("Контейнер не виден в этом варианте")}</small>}</li>)}</ul>
        {!c.slots.length && <p>{translate("Областей содержимого нет.")}</p>}
      </details>
      <details><summary>{translate("Варианты (")}{c.variants.length})</summary>
        <ul id="component-variants" className="component-variant-list"><li><Button aria-pressed={variant===null} onClick={()=>chooseVariant(null)}><ComponentVisual loader={p.loader} context={p.visualContext} id={c.id} visualKey={p.visualKey}/>{translate("Base")}</Button></li>{c.variants.map(item => <li key={item.id}><Button aria-pressed={variant===item.id} onClick={()=>chooseVariant(item.id)}><ComponentVisual loader={p.loader} context={p.visualContext} id={c.id} visualKey={p.visualKey} priority={variant===item.id?2:1} variant={item.id}/>{item.name}</Button> <small>{enumLabel(item.kind, variantKinds)}</small>
          {item.baseVariantId && <small>{translate("Базовый: ")}{c.variants.find(v => v.id === item.baseVariantId)?.name ?? translate("Недоступен")}</small>}
        </li>)}</ul>{!c.variants.length && <p>{translate("Вариантов нет.")}</p>}
      </details>
      <Button className="component-find-usages" aria-expanded={p.usageVisible} onClick={p.showUsages}>{translate("Найти использования")}</Button>
      {p.usageVisible && <ComponentUsageList usages={p.usages} summary={p.usageSummary} mode={p.usageMode} status={p.usageStatus} error={p.usageError} changeMode={p.changeUsageMode} navigate={p.navigateUsage} retry={p.showUsages} goBack={p.goBack}/>}
    </>}
  </section>;
}

function ParameterAsset({loader,context,id}:{loader:ComponentVisualLoader;context:VisualContext;id:string}){
  const {documentId,revision,theme}=context;
  const [sample,setSample]=useState<{key:string;url:string}|null>(null);
  const key=JSON.stringify([documentId,revision,id]);
  useEffect(()=>{
    const controller=new AbortController();let url:string|undefined;
    void loader.readAsset({documentId,revision,theme},id,controller.signal).then(blob=>{
      if(controller.signal.aborted)return;
      url=URL.createObjectURL(blob);setSample({key,url});
    },()=>{});
    return()=>{controller.abort();if(url)URL.revokeObjectURL(url);};
  },[loader,documentId,revision,theme,id,key]);
  return sample?.key===key?<img src={sample.url} alt={translate("Образец изображения")} width={48} height={36} style={{objectFit:'contain',verticalAlign:'middle'}}/>:null;
}

function rgba(value:ResolvableValue|null|undefined){return value?.type==='color'?'rgba('+value.red+','+value.green+','+value.blue+','+value.alpha/255+')':undefined;}
function typographyCss(value:ResolvableValue|null|undefined):CSSProperties{
  return value?.type==='typography'&&'fontFamily' in value?{fontFamily:value.fontFamily,fontSize:Math.min(value.fontSize,32),fontWeight:value.fontWeight,lineHeight:value.lineHeight,letterSpacing:value.letterSpacing}:{};
}
function ValueSample({value}:{value:ResolvableValue}){
  if(value.type==='color')return <span className="component-color-sample" style={{background:rgba(value)}}/>;
  if(value.type==='typography'&&'fontFamily' in value)return <span style={typographyCss(value)}>Aa </span>;
  return null;
}
function StyleSample({id,styles,tokens,theme}:{id:string;styles:ReadonlyMap<string,DesignStyle>;tokens:TokenMap;theme:Theme}){
  const style=styles.get(id);if(!style)return null;
  const fields=resolveStyleSample(style,styles,tokens,theme),get=(key:string)=>fields[key]?.value;
  const scalar=(key:string)=>{const v=get(key);return v&&'value' in v?v.value:undefined;};
  const number=(key:string)=>{const v=scalar(key);return typeof v==='number'?v:undefined;};
  const errors=Object.values(fields).flatMap(f=>f.error?[f.error]:[]);
  const css:CSSProperties=styleType(style)==='TextStyle'?{...textStyleCss(fields),fontSize:Math.min(Number(textStyleCss(fields).fontSize),32)}:{display:'inline-block',padding:'4px 8px',borderStyle:scalar('borderPattern')==='Dashed'?'dashed':scalar('borderPattern')==='Dotted'?'dotted':'solid',borderColor:rgba(get('borderColor')),borderWidth:Math.min(number('borderWidth')??1,12),borderRadius:number('cornerRadius'),borderTopLeftRadius:number('radiusTopLeft'),borderTopRightRadius:number('radiusTopRight'),borderBottomRightRadius:number('radiusBottomRight'),borderBottomLeftRadius:number('radiusBottomLeft')};
  return <><span style={css}>Aa</span>{errors.length>0&&<small>{errors.join('; ')}</small>}</>;
}
