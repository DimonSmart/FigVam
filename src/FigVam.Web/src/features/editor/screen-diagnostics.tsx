import { t as translate } from "../../i18n/language";
import { useEffect, useRef, useState, useSyncExternalStore } from 'react';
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
  DATA_MISSING_VALUE: translate("Запрошенное свойство или элемент массива отсутствует."),
  DATA_INCOMPATIBLE_TYPE: translate("Тип данных не соответствует ожидаемому."),
  DATA_INVALID_PATH: translate("Некорректный путь к данным."),
  DATA_INVALID_FIXTURE: translate("Данные имеют некорректный формат или превышают ограничения."),
  DATA_REPEATER_LIMIT: translate("Коллекция превышает допустимый объём обработки."),
  DATA_COLLECTION_VIEW: translate("Не удалось обработать представление коллекции."),
  DATASET_NOT_FOUND: translate("Связанный датасет не найден."),
  INVALID_DATA_BINDING: translate("Некорректная привязка данных."),
  INVALID_REPEATER: translate("Некорректная конфигурация коллекции."),
  INVALID_ITEM_KEY: translate("Записи должны содержать допустимый ключ."),
  DUPLICATE_ITEM_KEY: translate("Ключи записей коллекции должны быть уникальными."),
  UNKNOWN_ICON_NAME: translate("Иконка отсутствует в установленном каталоге."),
  INVALID_NODE_METADATA: translate("Некорректные метаданные слоя."),
  UNSUPPORTED_PROPERTY: translate("Свойство не поддерживается."),
  INVALID_PROPERTY_TYPE: translate("Недопустимый тип свойства."),
  INVALID_PROPERTY_VALUE: translate("Недопустимое значение свойства."),
  'empty-id': translate("Не указан идентификатор объекта."),
  'duplicate-id': translate("Объекты имеют одинаковый идентификатор."),
  'missing-reference': translate("Связанный объект не найден."),
  'wrong-reference-type': translate("Ссылка указывает на объект неподходящего типа."),
  'unknown-node-kind': translate("Тип слоя не поддерживается."),
  'children-not-allowed': translate("Этот слой не может содержать дочерние элементы."),
  'invalid-properties': translate("Некорректные свойства слоя."),
  'node-ownership': translate("Некорректная принадлежность слоя."),
  cycle: translate("Обнаружена циклическая ссылка.")
};

export function diagnosticReason(entry: Item): string {
  if (entry.code === 'DATA_MISSING_VALUE' && entry.dataPath) {
    const source = entry.datasetName ? ` ${entry.itemKey ? translate("в записи датасета") : translate("в датасете")} «${entry.datasetName}»` : entry.itemKey ? translate(" в записи") : '';
    return translate("Путь «{0}» отсутствует{1}.",entry.dataPath,source);
  }
  return Object.hasOwn(reasons, entry.code) ? reasons[entry.code]! : translate("Обнаружена проблема. Причина указана в технических подробностях.");
}

type InspectionReport = components['schemas']['DesignInspectionReport'];
type InspectionIssue = components['schemas']['DesignIssue'];
interface AuditContext { documentId: string; screenId: string; revision: number; theme: string; variantId?: string|null; breakpointId?: string|null; designWidth?: number|null; navigationEpoch: number }
type AuditRead = (context: AuditContext, mode: string, severity: string, category: string, offset: number, signal: AbortSignal) => Promise<InspectionReport>;
const auditKey = (context: AuditContext|null) => context ? JSON.stringify(context) : '';
const auditReason = (issue: InspectionIssue) => ({
  NODE_OUTSIDE_SCREEN: translate("Элемент выходит за границы экрана."),
  NODE_OUTSIDE_CONTAINER: translate("Элемент выходит за границы контейнера."),
  VISIBLE_NODE_ZERO_SIZE: translate("Видимый элемент имеет нулевой размер."),
  CONTENT_CLIPPED: translate("Элемент обрезан родительским контейнером."),
  LITERAL_COLOR_HAS_TOKEN: translate("Цвет совпадает с существующим токеном."),
  REPEATED_LITERAL_COLOR: translate("Литеральный цвет повторяется."),
  EXTERNAL_FONT_UNAVAILABLE: translate("Внешний шрифт недоступен."),
  TEXT_OVERFLOW: translate("Текст не помещается."),
  TEXT_TRUNCATED: translate("Текст сокращён."),
  LOW_TEXT_CONTRAST: translate("Низкая контрастность текста.")
} as Record<string,string>)[issue.code] ?? issue.message;

function DesignInspectorPanel({context, read, openLayer, openDataset, fitText}: {context:AuditContext|null;read:AuditRead;
  openLayer(id:string):void;openDataset(id:string):void;fitText(issue:InspectionIssue,apply:boolean):boolean}) {
  const [report,setReport]=useState<InspectionReport|null>(null);
  const [reportKey,setReportKey]=useState(''), [busy,setBusy]=useState(false),[error,setError]=useState('');
  const [mode,setMode]=useState('layout'), [severity,setSeverity]=useState(''), [category,setCategory]=useState('');
  const controller=useRef<AbortController|null>(null);
  const key=auditKey(context);
  const fresh=report!==null&&key===reportKey&&key!=='';
  useEffect(()=>{
    setBusy(false);setError('');
    return ()=>{controller.current?.abort();controller.current=null;};
  },[key]);
  const analyze=async(nextMode=mode,nextSeverity=severity,nextCategory=category,offset=0)=>{
    if(!context)return;
    controller.current?.abort();
    const operation=new AbortController();controller.current=operation;
    setMode(nextMode);setSeverity(nextSeverity);setCategory(nextCategory);setBusy(true);setError('');
    try {
      const result=await read(context,nextMode,nextSeverity,nextCategory,offset,operation.signal);
      if(operation.signal.aborted)return;
      setReport(result);setReportKey(key);
    } catch(e) {
      if(!operation.signal.aborted)setError(e instanceof Error?e.message:translate("Не удалось загрузить диагностику."));
    } finally {if(!operation.signal.aborted)setBusy(false);}
  };
  return <section className="design-inspector" aria-label={translate("Инспектор макета")}>
    <h3>{translate("Инспектор макета")}</h3>
    <div className="design-inspector-actions">
      <Button disabled={!context||busy} onClick={()=>void analyze('layout')}>{translate("Анализ макета")}</Button>
      <Button disabled={!context||busy} onClick={()=>void analyze('rendered')}>{translate("Проверить рендер")}</Button>
    </div>
    {!context&&<small>{translate("Выберите обычный экран для анализа.")}</small>}
    {busy&&<StatusMessage>{translate("Проверка…")}</StatusMessage>}
    {error&&<InlineError>{error}</InlineError>}
    {report&&!fresh&&<StatusMessage>{translate("Результат устарел. Повторите анализ.")}</StatusMessage>}
    {report&&fresh&&<>
      <div className="design-inspector-summary" aria-live="polite">
        {translate("Ошибки: {0} · Предупреждения: {1} · Советы: {2}",report.summary.errors,report.summary.warnings,report.summary.suggestions)}
        <small>{[report.theme,report.viewportWidth+" × "+report.viewportHeight,"r"+report.revision].join(" · ")}</small>
      </div>
      <div className="design-inspector-actions">
        <select aria-label={translate("Серьёзность")} value={severity} disabled={busy} onChange={event=>void analyze(mode,event.target.value,category)}>
          <option value="">{translate("Все уровни")}</option>
          <option value="Error">{translate("Ошибки")}</option>
          <option value="Warning">{translate("Предупреждения")}</option>
          <option value="Suggestion">{translate("Советы")}</option>
        </select>
        <select aria-label={translate("Категория")} value={category} disabled={busy} onChange={event=>void analyze(mode,severity,event.target.value)}>
          <option value="">{translate("Все категории")}</option>
          {['Structure','Layout','Typography','DesignSystem','Accessibility'].map(c=><option key={c} value={c}>{c}</option>)}
        </select>
      </div>
      {report.items.length===0&&<StatusMessage>{translate("Нет замечаний среди выполненных проверок.")}</StatusMessage>}
      <ul className="design-inspector-list">{report.items.map((issue,i)=><li key={issue.code+':'+issue.nodeId+':'+i}>
        <strong className={'design-inspector-severity '+issue.severity.toLowerCase()}>{issue.severity}: </strong>
        {issue.nodeId?<Button className="diagnostic-link" disabled={busy} onClick={()=>openLayer(issue.nodeId!)}>{auditReason(issue)}</Button>:auditReason(issue)}
        {issue.nodeName&&<div>{issue.nodeName}{issue.property?' · '+issue.property:''}</div>}
        {issue.evidence&&<div className="design-inspector-evidence">
          {([['L',issue.evidence.outsideLeft],['T',issue.evidence.outsideTop],['R',issue.evidence.outsideRight],['B',issue.evidence.outsideBottom],
            ['ΔW',issue.evidence.extraWidth],['ΔH',issue.evidence.extraHeight]] as const).filter(([,v])=>v!=null&&Number(v)>0).map(([k,v])=>k+': '+Number(v).toFixed(1)).join(' · ')}
          {issue.evidence.color&&' '+issue.evidence.color}
          {issue.evidence.fontFamily&&' '+issue.evidence.fontFamily}
          {issue.evidence.affectedCount!=null&&' ×'+issue.evidence.affectedCount}
          {issue.evidence.contrastRatio!=null&&' '+Number(issue.evidence.contrastRatio).toFixed(2)+':1 / '+issue.evidence.contrastThreshold+':1'}
        </div>}
        {issue.code==='TEXT_OVERFLOW'&&fitText(issue,false)&&<Button disabled={busy} onClick={()=>{if(fitText(issue,true))setReport(null);}}>{translate("Fit to text")}</Button>}
        {issue.datasetId&&<Button className="diagnostic-dataset-link" disabled={busy} onClick={()=>openDataset(issue.datasetId!)}>{translate("Открыть датасет")}</Button>}
        <details><summary>{translate("Технические подробности")}</summary><div>{issue.code} — {issue.message}</div>
          {issue.evidence?.candidateTokenIds?.map(id=><div key={id}>{id}</div>)}
        </details>
      </li>)}</ul>
      <div className="design-inspector-actions">
        {Number(report.offset)>0&&<Button disabled={busy} onClick={()=>void analyze(mode,severity,category,Math.max(0,Number(report.offset)-Number(report.limit)))}>{translate("Назад")}</Button>}
        {report.hasMore&&<Button disabled={busy} onClick={()=>void analyze(mode,severity,category,Number(report.offset)+Number(report.limit))}>{translate("Далее")}</Button>}
      </div>
      {report.coverage.length>0&&<details><summary>{translate("Ограничения проверки")} ({report.coverage.length})</summary>
        <ul>{report.coverage.map(c=><li key={c.rule}>{c.rule}: {c.status} — {c.reason}</li>)}</ul></details>}
    </>}
  </section>;
}

function Diagnostics({state, feedback, reload, openLayer, openDataset, auditContext, readAudit, openAuditLayer, openAuditDataset, fitText}: {
  state: State; feedback: RenderFeedback; reload(): void; openLayer(id: string): void; openDataset(id: string): void;
  auditContext: AuditContext|null; readAudit: AuditRead; openAuditLayer(id:string):void;openAuditDataset(id:string):void;fitText(issue:InspectionIssue,apply:boolean):boolean;
}) {
  const [open,setOpen]=useState(false);
  const render=useSyncExternalStore(feedback.subscribe,feedback.getSnapshot);
  // Layout reports may also be returned as structured screen diagnostics.
  // Keep the actionable entry and preserve genuinely separate renderer failures.
  const duplicates=new Set(state.items.map(entry=>
    `${entry.nodeName || entry.nodeId} · ${entry.property}: ${entry.message} (${entry.code})`));
  const other=render.diagnostics.filter(message=>!duplicates.has(message));
  const count=state.total+other.length;
  const ready=!state.retry&&(state.status===translate("Диагностик для выбранного экрана нет.")||state.status===translate("Диагностика выбранного экрана."));
  const label=state.retry?translate("Проверка недоступна"):count?translate("Ошибки экрана: ")+count:ready?translate("Ошибок нет"):translate("Проверка…");
  const go=(action:(id:string)=>void,id:string)=>{setOpen(false);action(id);};
  return <div className="screen-diagnostic-indicator">
    <Popover.Root open={open} onOpenChange={setOpen}>
      <Popover.Trigger id="diagnostics-trigger" type="button" className={count||state.retry?'diagnostic-has-errors':ready?'diagnostic-ok':''}
        aria-label={label} title={label}>
        {count||state.retry?<AlertCircle size={16} aria-hidden="true"/>:ready?<CheckCircle2 size={16} aria-hidden="true"/>:null}
        {label}
      </Popover.Trigger>
      <Popover.Portal>
        <Popover.Positioner positionMethod="fixed" side="top" align="start" sideOffset={6} collisionPadding={8} className="diagnostic-positioner">
          <Popover.Popup className="diagnostic-popup" aria-label={translate("Ошибки экрана")}>
            <h2>{translate("Ошибки экрана")}</h2>
            <DesignInspectorPanel context={auditContext} read={readAudit} openLayer={id=>go(openAuditLayer,id)} openDataset={id=>go(openAuditDataset,id)} fitText={fitText}/>
            <StatusMessage id="diagnostics-status">{ready&&other.length&&!state.total?translate("Проблемы отображения экрана."):state.status}</StatusMessage>
            <InlineError id="diagnostics-error">{state.error}</InlineError>
            {state.retry&&<Button id="diagnostics-retry" onClick={reload}>{translate("Повторить загрузку диагностики")}</Button>}
            <ul id="diagnostics-list" aria-label={translate("Диагностика выбранного экрана")}>{state.items.map((entry,i)=><li key={i}>
              {entry.nodeId?<Button className="diagnostic-link" aria-label={translate("Перейти к слою")} onClick={()=>go(openLayer,entry.nodeId!)}>{diagnosticReason(entry)}</Button>
                :entry.datasetId?<Button className="diagnostic-link" aria-label={translate("Открыть датасет")} onClick={()=>go(openDataset,entry.datasetId!)}>{diagnosticReason(entry)}</Button>
                :<strong>{diagnosticReason(entry)}</strong>}
              {entry.nodeName&&<div>{translate("Слой: ")}{entry.nodeName}</div>}
              {entry.datasetName&&!(entry.code==='DATA_MISSING_VALUE'&&entry.dataPath)&&<div>{translate("Датасет: ")}{entry.datasetName}</div>}
              {entry.dataPath&&entry.code!=='DATA_MISSING_VALUE'&&<div>{translate("Путь данных: ")}{entry.dataPath}</div>}
              {entry.itemKey&&<div>{translate("Запись: ")}{entry.itemKey}</div>}
              {(entry.bindingProperty||entry.property)&&<div>{translate("Свойство: ")}{entry.bindingProperty||(entry.property==='repeater'?translate("Items / Repeater"):entry.property)}</div>}
              {entry.nodeId&&entry.datasetId&&<Button className="diagnostic-dataset-link" onClick={()=>go(openDataset,entry.datasetId!)}>{translate("Открыть датасет")}</Button>}
              <details><summary>{translate("Технические подробности")}</summary>
                <div>{[entry.code,entry.path,entry.message,entry.referenceId?translate("ID ссылки: ")+entry.referenceId:null,entry.property?translate("Свойство: ")+entry.property:null].filter(Boolean).join(' — ')}</div>
              </details>
            </li>)}</ul>
            {other.length>0&&<><h3>{translate("Отображение экрана")}</h3><ul id="design-render-diagnostics" aria-label={translate("Диагностика отображения")}>{other.map(message=><li key={message}>{message}</li>)}</ul></>}
          </Popover.Popup>
        </Popover.Positioner>
      </Popover.Portal>
    </Popover.Root>
  </div>;
}
export function createScreenDiagnosticsModel(){return createViewModel(Diagnostics);}
export function createScreenDiagnostics({model, request, getContext, pageSize, feedback, openLayer, openDataset, getAuditContext, fitText}: {
  model:ReturnType<typeof createScreenDiagnosticsModel>; request: ApiClient; getContext(): Context; pageSize: number; feedback: RenderFeedback;
  getAuditContext?(): AuditContext|null;
  fitText?(issue:InspectionIssue,apply:boolean):boolean;
  openLayer(id: string, current: () => boolean): void; openDataset(id: string, current: () => boolean): void;
}) {
  let controller: AbortController | null = null, generation = 0, key: string | null = null;
  const initial = (): State => ({ status: translate("Выберите экран."), error: '', items: [], total: 0, retry: false });
  let auditContext:AuditContext|null=null;
  let lastState=initial(), lastValid=()=>false;
  const readAudit:AuditRead=async(context,mode,severity,category,offset,signal)=>{
    const params=new URLSearchParams({screenId:context.screenId,revision:String(context.revision),theme:context.theme,mode,offset:String(offset),limit:'20'});
    if(context.variantId)params.set('variantId',context.variantId);
    if(context.breakpointId)params.set('breakpointId',context.breakpointId);
    if(context.designWidth!=null)params.set('designWidth',String(context.designWidth));
    if(severity)params.set('severity',severity);
    if(category)params.set('category',category);
    const result=await request('/api/v1/documents/'+encodeURIComponent(context.documentId)+'/design-inspection?'+params,{},signal);
    if(signal.aborted||auditKey(getAuditContext?.()??null)!==auditKey(context))throw new DOMException('Stale inspection','AbortError');
    if(!record(result)||result.documentId!==context.documentId||result.screenId!==context.screenId||result.revision!==context.revision||
      result.theme!==context.theme||result.mode!==mode||result.offset!==offset||result.limit!==20||
      (context.variantId??null)!==(result.variantId??null)||(context.breakpointId??null)!==(result.activeBreakpointId??null)||
      context.designWidth!=null&&result.viewportWidth!==context.designWidth||
      !Array.isArray(result.items)||!result.items.every(i=>record(i)&&typeof i.code==='string'&&typeof i.message==='string'&&
        typeof i.severity==='string'&&typeof i.category==='string'&&(i.nodeId==null||typeof i.nodeId==='string')&&(i.evidence==null||record(i.evidence)))||
      !Array.isArray(result.coverage)||!result.coverage.every(c=>record(c)&&typeof c.rule==='string'&&typeof c.status==='string'&&typeof c.reason==='string')||
      !record(result.summary))
      throw new TypeError(translate("Некорректный ответ"));
    return result as InspectionReport;
  };
  function render(next: State, current = () => false) {
    lastState=next;lastValid=current;
    const captured=auditKey(auditContext);
    const auditValid=()=>captured!==''&&captured===auditKey(getAuditContext?.()??null);
    model.publish({state:next,feedback,auditContext,readAudit,fitText:(issue,apply)=>auditValid()&&!!fitText?.(issue,apply),
      openLayer:id=>{if(current())openLayer(id,current);},
      openDataset:id=>{if(current())openDataset(id,current);},
      openAuditLayer:id=>{if(auditValid())openLayer(id,auditValid);},
      openAuditDataset:id=>{if(auditValid())openDataset(id,auditValid);},reload:()=>void load()});
  }
  function reset() {
    controller?.abort(); controller = null; generation++; key = null; auditContext=null; render(initial());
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
    render({...initial(), status: translate("Загрузка диагностики…")});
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
          throw new TypeError(translate("Некорректный ответ"));
        total=result.total;
        items.push(...result.items);
      } while(items.length<total);
      render({ ...initial(), status: total ? translate("Диагностика выбранного экрана.") : translate("Диагностик для выбранного экрана нет."), items, total }, valid);
    } catch (error) {
      if (!valid() || (error instanceof Error && error.name === 'AbortError')) return;
      render({...initial(), status: translate("Не удалось загрузить диагностику."), retry: true,
        error: error instanceof TypeError ? translate("Не удалось получить корректный ответ сервера.") : error instanceof Error ? error.message : String(error)});
    }
  }
  function refresh() {
    const {documentId, screen, revision, isEditorVisible} = getContext();
    // Opening the document can select a screen before the editor is visible.
    // Do not consume the request or its key until that context is active.
    if (!isEditorVisible) { if (key !== null) reset(); return; }
    const next = screen ? documentId + ':' + screen + ':' + revision : null;
    const nextAudit=getAuditContext?.()??null;
    const changed=auditKey(nextAudit)!==auditKey(auditContext);
    if (key !== next) {reset();auditContext=nextAudit; if (screen) void load();}
    else if(changed){auditContext=nextAudit;render(lastState,lastValid);}
  }
  render(initial()); return {reset, refresh};
}
