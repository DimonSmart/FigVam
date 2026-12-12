import { Button } from '../../ui/Button';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { Pagination } from '../../ui/Pagination';
import { displayValue, enumLabel, parameterTypes, variantKinds, type Detail, type ResourceName, type Usage } from './catalog';

export interface DetailProps {
  component: Detail | null; title: string; error: string;
  usages: Usage[]; usageStatus: string; usageError: string; usageVisible: boolean;
  usageOffset: number; usageTotal: number; pageSize: number;
  resourceName: ResourceName; openSource(id: string): void; retry(): void;
  showUsages(): void; moveUsage(delta: number): void;
}
export function ComponentDetail(p: DetailProps) {
  const c = p.component;
  return <section id="component-detail" className="component-detail" aria-label="Сведения о компоненте">
    <h3 id="component-title">{p.title}</h3>
    <InlineError id="component-detail-error">{p.error}</InlineError>
    {p.error && <Button onClick={p.retry}>Повторить загрузку компонента</Button>}
    {c && <>
      <p className="component-type">{c.controlTemplate ? 'Шаблон · ' + c.controlTemplate.controlKind : 'Компонент'}</p>
      <p id="component-description">{c.description || 'Описание отсутствует.'}</p>
      <Button onClick={() => p.openSource(c.rootNodeId)}>Редактировать исходный компонент</Button>
      <details open><summary>Параметры ({c.parameters.length})</summary>
        <dl id="component-parameters" className="component-properties">
          {c.parameters.map(parameter => <div key={parameter.id}>
            <dt>{parameter.name} <small>{enumLabel(parameter.type, parameterTypes)}</small></dt>
            <dd>{displayValue(parameter.defaultValue, p.resourceName)}
              {parameter.enumValues?.length ? <small>Допустимо: {parameter.enumValues.join(', ')}</small> : null}
              <small>По умолчанию</small>
            </dd>
          </div>)}
        </dl>{!c.parameters.length && <p>Параметров нет.</p>}
      </details>
      <details open><summary>Области содержимого ({c.slots.length})</summary>
        <ul id="component-slots">{c.slots.map(slot => <li key={slot.id}><Button onClick={() => p.openSource(slot.containerNodeId)}>{slot.name}</Button></li>)}</ul>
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
