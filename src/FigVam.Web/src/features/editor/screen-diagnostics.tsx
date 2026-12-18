import { InlineError, StatusMessage } from '../../ui/Feedback';
import { createViewModel } from '../../app/view-model';
import { Button } from '../../ui/Button';
import type { components } from '../../api/schema.generated';
import type { ApiClient } from '../../api/api-client';

type Diagnostic = components['schemas']['StructureDiagnostic'];
export type Item = Pick<Diagnostic, 'code' | 'path' | 'message'> & Partial<Omit<Diagnostic, 'code' | 'path' | 'message'>>;
interface Context { isEditorVisible: boolean; documentId: string | null; screen: string | null; revision: number | null; token: string | null; navigationEpoch: number }
interface State { status: string; error: string; items: Item[]; offset: number; total: number; retry: boolean }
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

function Diagnostics({state, previous, next, reload, openLayer, openDataset}: {
  state: State; previous(): void; next(): void; reload(): void; openLayer(id: string): void; openDataset(id: string): void;
}) {
  return <>
    <h2 id="diagnostics-title">Диагностика экрана</h2>
    <StatusMessage id="diagnostics-status">{state.status}</StatusMessage>
    <InlineError id="diagnostics-error">{state.error}</InlineError>
    <Button id="diagnostics-retry" hidden={!state.retry} onClick={reload}>Повторить загрузку диагностики</Button>
    <ul id="diagnostics-list" aria-label="Диагностика выбранного экрана">{state.items.map((entry, i) => <li key={i}>
      <strong>{diagnosticReason(entry)}</strong>
      {entry.nodeName && <div>Слой: {entry.nodeName}</div>}
      {entry.datasetName && !(entry.code === 'DATA_MISSING_VALUE' && entry.dataPath) && <div>Датасет: {entry.datasetName}</div>}
      {entry.dataPath && entry.code !== 'DATA_MISSING_VALUE' && <div>Путь данных: {entry.dataPath}</div>}
      {entry.itemKey && <div>Запись: {entry.itemKey}</div>}
      {(entry.bindingProperty || entry.property) && <div>Свойство: {entry.bindingProperty || (entry.property === 'repeater' ? 'Items / Repeater' : entry.property)}</div>}
      {(entry.nodeId || entry.datasetId) && <div className="diagnostic-actions">
        {entry.nodeId && <Button onClick={() => openLayer(entry.nodeId!)}>Перейти к слою</Button>}
        {entry.datasetId && <Button onClick={() => openDataset(entry.datasetId!)}>Открыть датасет</Button>}
      </div>}
      <details><summary>Технические подробности</summary>
        <div>{[entry.code, entry.path, entry.message, entry.referenceId ? 'ID ссылки: ' + entry.referenceId : null, entry.property ? 'Свойство: ' + entry.property : null].filter(Boolean).join(' — ')}</div>
      </details>
    </li>)}</ul>
    <div role="group" aria-label="Страницы диагностики">
      <Button id="diagnostics-previous" disabled={state.offset === 0 || state.items.length === 0} onClick={previous}>Предыдущие диагностики</Button>{' '}
      <span id="diagnostics-number">{state.total ? (state.offset + 1) + '–' + (state.offset + state.items.length) + ' из ' + state.total : ''}</span>{' '}
      <Button id="diagnostics-next" disabled={state.offset + state.items.length >= state.total || !state.items.length} onClick={next}>Следующие диагностики</Button>
    </div>
  </>;
}
export function createScreenDiagnosticsModel(){return createViewModel(Diagnostics);}
export function createScreenDiagnostics({model, request, getContext, pageSize, openLayer, openDataset}: {
  model:ReturnType<typeof createScreenDiagnosticsModel>; request: ApiClient; getContext(): Context; pageSize: number;
  openLayer(id: string, current: () => boolean): void; openDataset(id: string, current: () => boolean): void;
}) {
  let controller: AbortController | null = null, generation = 0, offset = 0, total = 0, key: string | null = null;
  const initial = (): State => ({ status: 'Выберите экран.', error: '', items: [], offset: 0, total: 0, retry: false });
  let state = initial();
  function render(next: State, current = () => false) {
    state = next;
    model.publish({state,openLayer:id=>{if(current())openLayer(id,current);},openDataset:id=>{if(current())openDataset(id,current);},previous:()=>{offset=Math.max(0,offset-pageSize);void load();},
      next:()=>{if(offset+pageSize<total){offset+=pageSize;void load();}},reload:()=>void load()});
  }
  function reset() {
    controller?.abort(); controller = null; generation++; offset = total = 0; key = null; render(initial());
  }
  async function load() {
    controller?.abort();
    const operation = new AbortController(), current = ++generation;
    controller = operation;
    const { documentId: doc, screen, revision, token, navigationEpoch } = getContext(), atOffset = offset;
    if (!doc || !screen || !Number.isSafeInteger(revision)) { reset(); return; }
    key = doc + ':' + screen + ':' + revision;
    const valid = () => {
      const context = getContext();
      return !operation.signal.aborted && current === generation && doc === context.documentId &&
        screen === context.screen && revision === context.revision && token === context.token && navigationEpoch === context.navigationEpoch && context.isEditorVisible;
    };
    render({...initial(), status: 'Загрузка диагностики…'});
    try {
      const query = new URLSearchParams({ screenId: screen, revision: String(revision), offset: String(atOffset), limit: String(pageSize) });
      const result = await request('/api/v1/documents/' + encodeURIComponent(doc) + '/diagnostics?' + query, {}, operation.signal);
      if (!valid()) return;
      if (!record(result) || typeof result.documentId !== 'string' || result.documentId.toLowerCase() !== doc.toLowerCase() ||
        typeof result.screenId !== 'string' || result.screenId.toLowerCase() !== screen.toLowerCase() ||
        result.revision !== revision || result.offset !== atOffset || result.limit !== pageSize ||
        typeof result.total !== 'number' || !Number.isInteger(result.total) || result.total < 0 || !Array.isArray(result.items) || !result.items.every(item))
        throw new TypeError('Некорректный ответ');
      total = result.total;
      render({ ...initial(), status: total ? 'Диагностика выбранного экрана.' : 'Диагностик для выбранного экрана нет.', items: result.items, total, offset: atOffset }, valid);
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
