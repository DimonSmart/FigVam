import { useState } from 'react';
import { templateTargets, type LibraryEditorContext, type TemplateTarget } from './component-actions';
import { ComponentVisual } from './component-visual';
import type { ComponentVisualData, ComponentVisualLoader, VisualContext } from '../../canvas/component-visual';
import { resolveTokenValue, tokenValueText, tokenColorHex } from '../../core/tokens/token-resolution';
import { Button } from '../../ui/Button';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { Pagination } from '../../ui/Pagination';
import { displayValue, enumLabel, parameterTypes, variantKinds, type Detail, type ResourceName, type Usage } from './catalog';

export interface DetailProps {
  component: Detail | null; title: string; error: string;
  loader:ComponentVisualLoader; visualContext:VisualContext|null; editor:LibraryEditorContext; templateKind:string|null; visualKey:string; insert():void; apply(target:TemplateTarget):void;
  usages: Usage[]; usageStatus: string; usageError: string; usageVisible: boolean;
  usageOffset: number; usageTotal: number; pageSize: number;
  resourceName: ResourceName; openSource(id: string): void; retry(): void;
  showUsages(): void; moveUsage(delta: number): void;
}
export function ComponentDetail(p: DetailProps) {
  return <SelectedDetail key={p.component?.id??'loading'} {...p}/>;
}
function SelectedDetail(p: DetailProps) {
  const c = p.component;
  const [target,setTarget]=useState('');
  const [variant,setVariant]=useState<string|null>(null),[actual,setActual]=useState(false),[visualResult,setVisualResult]=useState<{key:string;data:ComponentVisualData}|null>(null);
  const visualStamp=JSON.stringify([p.visualContext?.documentId,p.visualContext?.revision,p.visualContext?.theme,c?.id,variant,p.visualKey]);
  const visual=visualResult?.key===visualStamp?visualResult.data:null;
  const targets=c&&visual?templateTargets(c,p.editor.selected,visual.contracts,p.templateKind):[];
  const chosen=targets.find(t=>t.id===target)??targets[0];
  return <section id="component-detail" className="component-detail" aria-label="Сведения о компоненте">
    <h3 id="component-title">{p.title}</h3>
    <InlineError id="component-detail-error">{p.error}</InlineError>
    {p.error && <Button onClick={p.retry}>Повторить загрузку компонента</Button>}
    {c && <>
      <p className="component-type">{p.templateKind ? 'Шаблон · ' + p.templateKind : 'Компонент'}</p>
      <p id="component-description">{c.description || 'Описание отсутствует.'}</p>
      <div className="component-preview-toolbar"><label>Вариант <select value={variant??''} onChange={e=>setVariant(e.target.value||null)}><option value="">Base</option>{c.variants.map(v=><option key={v.id} value={v.id}>{v.name}</option>)}</select></label><Button aria-pressed={!actual} onClick={()=>setActual(false)}>Fit</Button><Button aria-pressed={actual} onClick={()=>setActual(true)}>100%</Button></div>
      <ComponentVisual key={visualStamp} loader={p.loader} context={p.visualContext} id={c.id} visualKey={p.visualKey} variant={variant} actual={actual} large onData={data=>setVisualResult(data?{key:visualStamp,data}:null)}/>
      <div className="component-detail-actions">
      <Button disabled={!p.editor.canInsert} onClick={p.insert}>Вставить экземпляр</Button>
      {p.templateKind&&<>{targets.length>1&&<label>Назначение <select value={chosen?.id??''} onChange={e=>setTarget(e.target.value)}>{targets.map(t=><option key={t.id} value={t.id}>{t.label}</option>)}</select></label>}<Button disabled={!p.editor.canEdit||!chosen} onClick={()=>{if(chosen)p.apply(chosen);}}>Применить шаблон</Button>{!chosen&&<small>Выберите совместимый контрол и назначение шаблона.</small>}</>}
      {!p.editor.canEdit&&<small>{p.editor.reason}</small>}
      <Button onClick={() => p.openSource(c.rootNodeId)}>Редактировать исходный компонент</Button></div>
      <details open><summary>Параметры ({c.parameters.length})</summary>
        <dl id="component-parameters" className="component-properties">
          {c.parameters.map(parameter => {const effective=visual?.parameters[parameter.id],value=effective?.value??parameter.defaultValue;
          const token='tokenId' in value&&visual?resolveTokenValue({type:'token',tokenId:value.tokenId},visual.model.tokens,p.visualContext?.theme??'Light').value:null;
          const asset='assetId' in value?visual?.model.assets.get(value.assetId):undefined;
          const name=displayValue(value,(kind,id)=>p.resourceName(kind,id)??(kind==='asset'&&asset?'Изображение':undefined));
          return <div key={parameter.id}>
            <dt>{parameter.name} <small>{enumLabel(parameter.type, parameterTypes)}</small></dt>
            <dd>{variant&&!visual?'Загрузка значения…':name}{token&&<> · {token.type==='color'&&<span className="component-color-sample" style={{background:tokenColorHex(token)}}/>}{tokenValueText(token)}</>}
              {parameter.enumValues?.length ? <small>Допустимо: {parameter.enumValues.join(', ')}</small> : null}
              <small>{variant&&!visual?'':effective?.source==='context'?'Демонстрационный контекст':effective?.source==='variant'?(effective.variantId===variant?'Задано вариантом':'Унаследовано от '+(c.variants.find(v=>v.id===effective.variantId)?.name??'базового варианта')):'По умолчанию'}</small>
            </dd>
          </div>;})}
        </dl>{!c.parameters.length && <p>Параметров нет.</p>}
      </details>
      <details open><summary>Области содержимого ({c.slots.length})</summary>
        <ul id="component-slots">{c.slots.map(slot => <li key={slot.id}><Button onClick={() => p.openSource(slot.containerNodeId)}>{slot.name}</Button>{visual?.slotNames[slot.id]&&<small>{visual.slotNames[slot.id]}</small>}</li>)}</ul>
        {!c.slots.length && <p>Областей содержимого нет.</p>}
      </details>
      <details open><summary>Варианты ({c.variants.length})</summary>
        <ul id="component-variants">{c.variants.map(variant => <li key={variant.id}>{variant.name} <small>{enumLabel(variant.kind, variantKinds)}</small>
          {variant.baseVariantId && <small>Базовый: {c.variants.find(v => v.id === variant.baseVariantId)?.name ?? 'Недоступен'}</small>}
        </li>)}</ul>{!c.variants.length && <p>Вариантов нет.</p>}
      </details>
      <Button aria-expanded={p.usageVisible} onClick={p.showUsages}>Найти использования</Button>
      {p.usageVisible && <section aria-label="Обычные экземпляры компонента">
        <h4>Обычные экземпляры</h4>
        <StatusMessage id="component-usages-status">{p.usageStatus}</StatusMessage>
        <InlineError id="component-usages-error">{p.usageError}</InlineError>
        {p.usageError && <Button onClick={p.showUsages}>Повторить загрузку использований</Button>}
        <ul id="component-usages" aria-label="Использования компонента">{p.usages.map((u,i) => <li key={u.nodeId}>
          <Button onClick={() => p.openSource(u.nodeId)}>Экземпляр {p.usageOffset+i+1}{u.variantId ? ' · ' + (c.variants.find(v=>v.id===u.variantId)?.name ?? 'Вариант') : ''}</Button>
        </li>)}</ul>
        <Pagination label="Навигация по использованиям" prefix="usages" previousLabel="Предыдущие использования" nextLabel="Следующие использования" offset={p.usageOffset} total={p.usageTotal} pageSize={p.pageSize} previous={()=>p.moveUsage(-1)} next={()=>p.moveUsage(1)}/>
      </section>}
    </>}
  </section>;
}
