import { useState, useSyncExternalStore } from 'react';
import { Popover } from '@base-ui/react/popover';
import { AlertCircle, CheckCircle2 } from 'lucide-react';
import type { RenderFeedback } from '../../app/preview-chrome';
import { InlineError, StatusMessage } from '../../ui/Feedback';
import { createViewModel } from '../../app/view-model';
import { Button } from '../../ui/Button';
import type { components } from '../../api/schema.generated';
import type { ApiClient } from '../../api/api-client';

type Diagnostic = components['schemas']['StructureDiagnostic'];
export type Item = Pick<Diagnostic, 'code' | 'path' | 'message'> & Partial<Omit<Diagnostic, 'code' | 'path' | 'message'>>;
interface Context { isEditorVisible: boolean; documentId: string | null; screen: string | null; revision: number | null; token: string | null; navigationEpoch: number }
interface State { status: string; error: string; items: Item[]; total: number; retry: boolean }
function record(value: unknown): value is Record<string, unknown> { return typeof value === 'object' && value !== null; }
function item(value: unknown): value is Item {
  return record(value) && typeof value.code === 'string' && typeof value.path === 'string' && typeof value.message === 'string' &&
    ['property', 'referenceId', 'nodeId', 'nodeName', 'datasetId', 'datasetName', 'dataPath', 'itemKey', 'bindingProperty']
      .every(key => value[key] == null || typeof value[key] === 'string');
}
const reasons: Readonly<Record<string, string>> = {
  DATA_MISSING_VALUE: 'Запрошенное свойство или элемент массива отсутствует.',
  DATA_INCOMPATIBLE_TYPE: 'Тип данных не соответствует ожидаемому.',
  DATA_INVALID_PATH: 'Некорректный путь к данным.',
  DATA_INVALID_FIXTURE: 'Данные имеют некорректный формат или превышают ограничения.',
  DATA_REPEATER_LIMIT: 'Коллекция превышает допустимый объём обработки.',
  DATA_COLLECTION_VIEW: 'Не удалось обработать представление коллекции.',
  DATASET_NOT_FOUND: 'Связанный датасет не найден.',
  INVALID_DATA_BINDING: 'Некорректная привязка данных.',
  INVALID_REPEATER: 'Некорректная конфигурация коллекции.',
  INVALID_ITEM_KEY: 'Записи должны содержать допустимый ключ.',
  DUPLICATE_ITEM_KEY: 'Ключи записей коллекции должны быть уникальными.',
  UNKNOWN_ICON_NAME: 'Иконка отсутствует в установленном каталоге.',
  INVALID_NODE_METADATA: 'Некорректные метаданные слоя.',
  UNSUPPORTED_PROPERTY: 'Свойство не поддерживается.',
  INVALID_PROPERTY_TYPE: 'Недопустимый тип свойства.',
  INVALID_PROPERTY_VALUE: 'Недопустимое значение свойства.',
  'empty-id': 'Не указан идентификатор объекта.',
  'duplicate-id': 'Объекты имеют одинаковый идентификатор.',
  'missing-reference': 'Связанный объект не найден.',
  'wrong-reference-type': 'Ссылка указывает на объект неподходящего типа.',
  'unknown-node-kind': 'Тип слоя не поддерживается.',
  'children-not-allowed': 'Этот слой не может содержать дочерние элементы.',
  'invalid-properties': 'Некорректные свойства слоя.',
  'node-ownership': 'Некорректная принадлежность слоя.',
  cycle: 'Обнаружена циклическая ссылка.'
};

export function diagnosticReason(entry: Item): string {
  if (entry.code === 'DATA_MISSING_VALUE' && entry.dataPath) {
    const source = entry.datasetName ? ` ${entry.itemKey ? 'в записи датасета' : 'в датасете'} «${entry.datasetName}»` : entry.itemKey ? ' в записи' : '';
    return `Путь «${entry.dataPath}» отсутствует${source}.`;
  }
  return Object.hasOwn(reasons, entry.code) ? reasons[entry.code]! : 'Обнаружена проблема. Причина указана в технических подробностях.';
}

function Diagnostics({state, feedback, reload, openLayer, openDataset}: {
  state: State; feedback: RenderFeedback; reload(): void; openLayer(id: string): void; openDataset(id: string): void;
}) {
  const [open,setOpen]=useState(false);
  const render=useSyncExternalStore(feedback.subscribe,feedback.getSnapshot);
  // Layout reports may also be returned as structured screen diagnostics.
  // Keep the actionable entry and preserve genuinely separate renderer failures.
  const duplicates=new Set(state.items.map(entry=>
    `${entry.nodeName || entry.nodeId} · ${entry.property}: ${entry.message} (${entry.code})`));
  const other=render.diagnostics.filter(message=>!duplicates.has(message));
  const count=state.total+other.length;
  const ready=!state.retry&&(state.status==='Диагностик для выбранного экрана нет.'||state.status==='Диагностика выбранного экрана.');
  const label=state.retry?'Проверка недоступна':count?'Ошибки экрана: '+count:ready?'Ошибок нет':'Проверка…';
  const go=(action:(id:string)=>void,id:string)=>{setOpen(false);action(id);};
  return <div className="screen-diagnostic-indicator">
    <Popover.Root open={open} onOpenChange={setOpen}>
      <Popover.Trigger id="diagnostics-trigger" type="button" className={count||state.retry?'diagnostic-has-errors':ready?'diagnostic-ok':''}
        aria-label={label} title={label}>
        {count||state.retry?<AlertCircle size={16} aria-hidden="true"/>:ready?<CheckCircle2 size={16} aria-hidden="true"/>:null}
        {count||state.retry||!ready?label:<span className="visually-hidden">{label}</span>}
      </Popover.Trigger>
      <Popover.Portal>
        <Popover.Positioner positionMethod="fixed" side="bottom" align="end" sideOffset={6} collisionPadding={8} className="diagnostic-positioner">
          <Popover.Popup className="diagnostic-popup" aria-label="Ошибки экрана">
            <h2>Ошибки экрана</h2>
            <StatusMessage id="diagnostics-status">{ready&&other.length&&!state.total?'Проблемы отображения экрана.':state.status}</StatusMessage>
            <InlineError id="diagnostics-error">{state.error}</InlineError>
            {state.retry&&<Button id="diagnostics-retry" onClick={reload}>Повторить загрузку диагностики</Button>}
            <ul id="diagnostics-list" aria-label="Диагностика выбранного экрана">{state.items.map((entry,i)=><li key={i}>
              {entry.nodeId?<Button className="diagnostic-link" aria-label="Перейти к слою" onClick={()=>go(openLayer,entry.nodeId!)}>{diagnosticReason(entry)}</Button>
                :entry.datasetId?<Button className="diagnostic-link" aria-label="Открыть датасет" onClick={()=>go(openDataset,entry.datasetId!)}>{diagnosticReason(entry)}</Button>
                :<strong>{diagnosticReason(entry)}</strong>}
              {entry.nodeName&&<div>Слой: {entry.nodeName}</div>}
              {entry.datasetName&&!(entry.code==='DATA_MISSING_VALUE'&&entry.dataPath)&&<div>Датасет: {entry.datasetName}</div>}
              {entry.dataPath&&entry.code!=='DATA_MISSING_VALUE'&&<div>Путь данных: {entry.dataPath}</div>}
              {entry.itemKey&&<div>Запись: {entry.itemKey}</div>}
              {(entry.bindingProperty||entry.property)&&<div>Свойство: {entry.bindingProperty||(entry.property==='repeater'?'Items / Repeater':entry.property)}</div>}
              {entry.nodeId&&entry.datasetId&&<Button className="diagnostic-dataset-link" onClick={()=>go(openDataset,entry.datasetId!)}>Открыть датасет</Button>}
              <details><summary>Технические подробности</summary>
                <div>{[entry.code,entry.path,entry.message,entry.referenceId?'ID ссылки: '+entry.referenceId:null,entry.property?'Свойство: '+entry.property:null].filter(Boolean).join(' — ')}</div>
              </details>
            </li>)}</ul>
            {other.length>0&&<><h3>Отображение экрана</h3><ul id="design-render-diagnostics" aria-label="Диагностика отображения">{other.map(message=><li key={message}>{message}</li>)}</ul></>}
          </Popover.Popup>
        </Popover.Positioner>
      </Popover.Portal>
    </Popover.Root>
  </div>;
}
export function createScreenDiagnosticsModel(){return createViewModel(Diagnostics);}
export function createScreenDiagnostics({model, request, getContext, pageSize, feedback, openLayer, openDataset}: {
  model:ReturnType<typeof createScreenDiagnosticsModel>; request: ApiClient; getContext(): Context; pageSize: number; feedback: RenderFeedback;
  openLayer(id: string, current: () => boolean): void; openDataset(id: string, current: () => boolean): void;
}) {
  let controller: AbortController | null = null, generation = 0, key: string | null = null;
  const initial = (): State => ({ status: 'Выберите экран.', error: '', items: [], total: 0, retry: false });
  function render(next: State, current = () => false) {
    model.publish({state:next,feedback,openLayer:id=>{if(current())openLayer(id,current);},
      openDataset:id=>{if(current())openDataset(id,current);},reload:()=>void load()});
  }
  function reset() {
    controller?.abort(); controller = null; generation++; key = null; render(initial());
  }
  async function load() {
    controller?.abort();
    const operation = new AbortController(), current = ++generation;
    controller = operation;
    const { documentId: doc, screen, revision, token, navigationEpoch } = getContext();
    if (!doc || !screen || !Number.isSafeInteger(revision)) { reset(); return; }
    key = doc + ':' + screen + ':' + revision;
    const valid = () => {
      const context = getContext();
      return !operation.signal.aborted && current === generation && doc === context.documentId &&
        screen === context.screen && revision === context.revision && token === context.token && navigationEpoch === context.navigationEpoch && context.isEditorVisible;
    };
    render({...initial(), status: 'Загрузка диагностики…'});
    try {
      const items:Item[]=[];
      let total:number|undefined;
      do {
        const atOffset=items.length;
        const query = new URLSearchParams({ screenId: screen, revision: String(revision), offset: String(atOffset), limit: String(pageSize) });
        const result = await request('/api/v1/documents/' + encodeURIComponent(doc) + '/diagnostics?' + query, {}, operation.signal);
        if (!valid()) return;
        if (!record(result) || typeof result.documentId !== 'string' || result.documentId.toLowerCase() !== doc.toLowerCase() ||
          typeof result.screenId !== 'string' || result.screenId.toLowerCase() !== screen.toLowerCase() ||
          result.revision !== revision || result.offset !== atOffset || result.limit !== pageSize ||
          typeof result.total !== 'number' || !Number.isSafeInteger(result.total) || result.total < 0 ||
          (total!==undefined&&total!==result.total) || !Array.isArray(result.items) || !result.items.every(item) ||
          result.items.length>pageSize || atOffset+result.items.length>result.total || (!result.items.length&&atOffset<result.total))
          throw new TypeError('Некорректный ответ');
        total=result.total;
        items.push(...result.items);
      } while(items.length<total);
      render({ ...initial(), status: total ? 'Диагностика выбранного экрана.' : 'Диагностик для выбранного экрана нет.', items, total }, valid);
    } catch (error) {
      if (!valid() || (error instanceof Error && error.name === 'AbortError')) return;
      render({...initial(), status: 'Не удалось загрузить диагностику.', retry: true,
        error: error instanceof TypeError ? 'Не удалось получить корректный ответ сервера.' : error instanceof Error ? error.message : String(error)});
    }
  }
  function refresh() {
    const {documentId, screen, revision, isEditorVisible} = getContext();
    // Opening the document can select a screen before the editor is visible.
    // Do not consume the request or its key until that context is active.
    if (!isEditorVisible) { if (key !== null) reset(); return; }
    const next = screen ? documentId + ':' + screen + ':' + revision : null;
    if (key !== next) {reset(); if (screen) void load();}
  }
  render(initial()); return {reset, refresh};
}
