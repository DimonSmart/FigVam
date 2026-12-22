import { useState } from 'react';
import { createViewModel } from '../../app/view-model';
import { Plug } from 'lucide-react';
import { Checkbox } from '../../ui/Inputs';
import { Button } from '../../ui/Button';
import { ApiError } from '../../api/api-client';
import type { ApiClient } from '../../api/api-client';

interface Tunnel { configured: boolean; enabled: boolean; occupied: boolean; workspaceAccess?: boolean; replaceSelectionId?: string; previousDocumentName?: string; previousWorkspaceAccess?: boolean }
type Access = { enabled: false; tunnel: Tunnel } | { enabled: true; endpoint: string; token: string; tunnel: Tunnel; workspaceAccess?: boolean };
interface Context { title: string; documentId: string | null; token: string | null; navigationEpoch: number; role: string | null; theme: string }
interface Operation extends Context { signal: AbortSignal }
function record(value: unknown): value is Record<string, unknown> { return typeof value === 'object' && value !== null; }
export function decodeMcpAccess(value: unknown): Access {
  if (!record(value) || typeof value.enabled !== 'boolean' || !record(value.tunnel) ||
    typeof value.tunnel.configured !== 'boolean' || typeof value.tunnel.enabled !== 'boolean' || typeof value.tunnel.occupied !== 'boolean')
    throw new TypeError('Некорректный ответ MCP-доступа.');
  const tunnel = { configured: value.tunnel.configured, enabled: value.tunnel.enabled, occupied: value.tunnel.occupied, workspaceAccess: value.tunnel.workspaceAccess === true,
    replaceSelectionId: typeof value.tunnel.replaceSelectionId === 'string' ? value.tunnel.replaceSelectionId : undefined,
    previousDocumentName: typeof value.tunnel.previousDocumentName === 'string' ? value.tunnel.previousDocumentName : undefined,
    previousWorkspaceAccess: value.tunnel.previousWorkspaceAccess === true };
  if (!value.enabled) return { enabled: false, tunnel };
  if (typeof value.endpoint !== 'string' || typeof value.token !== 'string')
    throw new TypeError('Некорректные параметры MCP-доступа.');
  return { enabled: true, endpoint: value.endpoint, token: value.token, tunnel, workspaceAccess: value.workspaceAccess === true };
}
type Method = 'GET' | 'POST' | 'DELETE';
type Load = (method?: Method, tunnel?: boolean, workspaceAccess?: boolean, replaceSelectionId?: string) => void;
function AccessSwitch({label, checked, disabled, onChange}: {label: string; checked: boolean; disabled: boolean; onChange(): void}) {
  return <Button className="mcp-access-switch" role="switch" aria-label={label}
    aria-checked={checked} disabled={disabled} onClick={onChange}><span aria-hidden="true"/></Button>;
}

function AccessPanel({status, load, title, valid, pending}: {status: Access; load: Load; title: string; valid(): boolean; pending: boolean}) {
  const [reveal, setReveal] = useState(false);
  const [workspaceAccess, setWorkspaceAccess] = useState(false);
  const [feedback, setFeedback] = useState('');
  const [confirmation, setConfirmation] = useState<string>();
  const confirming = confirmation !== undefined && confirmation === status.tunnel.replaceSelectionId;
  async function copy(value: string) {
    try { await navigator.clipboard.writeText(value); if (valid()) setFeedback('Скопировано.'); }
    catch { if (valid()) setFeedback('Не удалось скопировать.'); }
  }
  function toggle(tunnel: boolean, confirmedSelection?: string) {
    const enabled = tunnel ? status.tunnel.enabled : status.enabled;
    if (tunnel && !enabled && status.tunnel.occupied && !confirmedSelection) {
      if (status.tunnel.replaceSelectionId) setConfirmation(status.tunnel.replaceSelectionId);
      return;
    }
    setConfirmation(undefined);
    setReveal(false);
    setFeedback('');
    setWorkspaceAccess(false);
    load(enabled ? 'DELETE' : 'POST', tunnel, !enabled && workspaceAccess, confirmedSelection);
  }
  return <div className="mcp-access-content" aria-busy={pending}>
    {(!status.enabled || (status.tunnel.configured && !status.tunnel.enabled && (!status.tunnel.occupied || status.tunnel.replaceSelectionId))) &&
      <div className="mcp-access-scope">
        <label className="ui-checkbox-row">
          <Checkbox checked={workspaceAccess} disabled={pending || confirming} onChange={event => setWorkspaceAccess(event.target.checked)} />
          <span>Все мои редактируемые документы</span>
        </label>
        <p className="mcp-access-hint">Область действия нового разрешения, включая создание, копирование и открытие документов. По умолчанию — только текущий документ.</p>
      </div>}
    <section className="mcp-access-panel" aria-label="Прямое MCP-подключение">
      <div className="mcp-access-heading">
        <Plug size={18} aria-hidden="true"/>
        <div>
          <strong>Прямое MCP-подключение</strong>
          <p role="status" className={status.enabled ? 'mcp-access-granted' : 'mcp-access-hint'}>{status.enabled ? 'Доступ разрешён' : 'Доступ не предоставлен'}</p>
        </div>
        <AccessSwitch label="Прямое MCP-подключение" checked={status.enabled} disabled={pending || confirming} onChange={() => toggle(false)}/>
      </div>
      <p className="mcp-access-hint">Для Codex, Claude Code и других MCP-клиентов.</p>
      {status.enabled && <div className="mcp-access-details">
        <p>{status.workspaceAccess ? 'Все доступные для редактирования документы' : title}</p>
        <label>Адрес MCP-сервера<input readOnly value={status.endpoint} /></label>
        <label>Токен доступа<input readOnly type={reveal ? 'text' : 'password'} autoComplete="off" value={status.token} /></label>
        <div className="mcp-access-actions">
          <Button disabled={pending} onClick={() => setReveal(v => !v)}>{reveal ? 'Скрыть' : 'Показать'}</Button>
          <Button disabled={pending} onClick={() => void copy(status.token)}>Копировать токен</Button>
        </div>
        <Button disabled={pending} onClick={() => void copy(JSON.stringify({mcpServers: {figvam: {type: 'http', url: status.endpoint, headers: {Authorization: 'Bearer ' + status.token}}}}, null, 2))}>Копировать конфигурацию MCP</Button>
        {feedback && <p role="status">{feedback}</p>}
      </div>}
    </section>
    {status.tunnel.configured && <section className="mcp-access-panel" aria-label="ChatGPT Tunnel">
      <div className="mcp-access-heading">
        <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M5 18a4 4 0 0 1-1-7.87A7 7 0 0 1 17.4 8.5 4.75 4.75 0 0 1 18 18H5Z"/><path d="m9 13 3-3 3 3m-3-3v6"/></svg>
        <div>
          <strong>Доступ через ChatGPT</strong>
          <p role="status" className={status.tunnel.enabled ? 'mcp-access-granted' : 'mcp-access-hint'}>{status.tunnel.enabled ? 'Доступ через ChatGPT разрешён' : status.tunnel.occupied ? (status.tunnel.replaceSelectionId ? 'Другой документ уже разрешён' : 'Доступ занят') : 'Доступ через ChatGPT не предоставлен'}</p>
        </div>
        <AccessSwitch label="Доступ через ChatGPT" checked={status.tunnel.enabled} disabled={pending || confirming || (status.tunnel.occupied && !status.tunnel.replaceSelectionId)} onChange={() => toggle(true)}/>
      </div>
      <p className="mcp-access-hint">Подключение через OpenAI Secure MCP Tunnel.</p>
      {status.tunnel.occupied && !status.tunnel.replaceSelectionId && <p>Доступ занят другим пользователем или отзывается.</p>}
      {confirming && <div role="alertdialog" aria-label="Переключить доступ ChatGPT?" aria-describedby="mcp-switch-warning" className="mcp-access-details">
        <strong>Переключить доступ ChatGPT?</strong>
        <p id="mcp-switch-warning">{status.tunnel.previousWorkspaceAccess
          ? 'Доступ ко всем редактируемым документам будет автоматически отозван.'
          : status.tunnel.previousDocumentName
            ? `Доступ к «${status.tunnel.previousDocumentName}» будет автоматически отозван.`
            : 'Доступ к предыдущему документу будет автоматически отозван.'}</p>
        <div className="mcp-access-actions">
          <Button autoFocus disabled={pending} onClick={() => setConfirmation(undefined)}>Отмена</Button>
          <Button disabled={pending} onClick={() => toggle(true, confirmation)}>Переключить доступ</Button>
        </div>
      </div>}
      {status.tunnel.enabled && <p>{status.tunnel.workspaceAccess ? 'Все доступные для редактирования документы' : title}</p>}
    </section>}
    <div className="mcp-access-footer">
      {status.tunnel.configured && <p>Запуск и остановка туннеля — в Aspire Dashboard (mcp-tunnel).</p>}
      <p>Разрешения действуют до отзыва или перезапуска FigVam.</p>
      {pending && <p role="status">Изменение разрешения…</p>}
    </div>
  </div>;
}
const errors: Record<string, string | undefined> = {
  MCP_ENDPOINT_NOT_CONFIGURED: 'Адрес MCP-сервера не настроен.',
  MCP_TUNNEL_NOT_CONFIGURED: 'Туннель ChatGPT не настроен.',
  MCP_TUNNEL_IN_USE: 'Доступ через ChatGPT уже предоставлен. Обновите состояние разрешения.',
  MCP_TUNNEL_SELECTION_CHANGED: 'Разрешение изменилось. Обновите состояние и подтвердите переключение снова.'
};
type McpViewState={kind:'loading'}|{kind:'ready';props:Parameters<typeof AccessPanel>[0]}|{kind:'error';message:string;reload():void};
function McpView({state}:{state:McpViewState}){
  if(state.kind==='loading')return <p>Загрузка MCP-доступа…</p>;
  if(state.kind==='ready')return <AccessPanel {...state.props}/>;
  return <><p role="alert">{state.message}</p><Button onClick={state.reload}>Обновить</Button></>;
}
export function createMcpAccessModel(){return createViewModel(McpView);}
interface AccessSurface {getSnapshot(): boolean; subscribe(listener:()=>void):()=>void; close():void}
export function createMcpAccess({model,request,getContext,surface}:{model:ReturnType<typeof createMcpAccessModel>;request:ApiClient;getContext():Context;surface:AccessSurface}) {
  const isOpen = surface.getSnapshot;
  let controller: AbortController | null = null, current: Operation | null = null;
  let shownStatus: Access | null = null, pending = false;
  const valid = (operation: Operation) => {
    const context = getContext();
    return isOpen() && current === operation && !operation.signal.aborted &&
      context.documentId === operation.documentId && context.token === operation.token && context.navigationEpoch === operation.navigationEpoch;
  };
  function clear() {
    controller?.abort(); controller = null; current = null;
    shownStatus = null; pending = false;
    model.clear();
  }
  function reset() { surface.close(); clear(); }
  async function load(method: Method = 'GET', tunnel = false, workspaceAccess = false, replaceSelectionId?: string) {
    if (method !== 'GET' && pending) return;
    const previous = method === 'GET' ? null : shownStatus;
    if (previous) controller?.abort(); else clear();
    const context = getContext();
    if (!context.documentId || !isOpen()) return;
    controller = new AbortController();
    const operation: Operation = {...context, signal: controller.signal}; current = operation;
    pending = method !== 'GET';
    const publishReady = (status: Access) => model.publish({state:{kind:'ready',props:{status,load,title:getContext().title,valid:()=>valid(operation),pending}}});
    if (previous) publishReady(previous); else model.publish({state:{kind:'loading'}});
    try {
      const path = '/api/v1/documents/' + encodeURIComponent(context.documentId) + '/mcp-access';
      const query = new URLSearchParams();
      if (method === 'POST' && workspaceAccess) query.set('workspaceAccess', 'true');
      if (method === 'POST' && tunnel && replaceSelectionId) query.set('replaceSelectionId', replaceSelectionId);
      const scopeQuery = query.size ? '?' + query.toString() : '';
      if (tunnel) {
        await request(path + '/tunnel' + scopeQuery, {method}, operation.signal, () => valid(operation));
        if (!valid(operation)) return;
      }
      const response = await request(path + (tunnel ? '' : scopeQuery), {method: tunnel ? 'GET' : method}, operation.signal, () => valid(operation));
      if (!valid(operation)) return;
      const status = decodeMcpAccess(response);
      shownStatus = status; pending = false;
      publishReady(status);
    } catch (error) {
      if (!valid(operation) || (error instanceof Error && error.name === 'AbortError')) return;
      shownStatus = null; pending = false;
      const message = (error instanceof ApiError && error.code ? errors[error.code] : undefined) ?? (error instanceof Error ? error.message : String(error));
      model.publish({state:{kind:'error',message,reload:()=>void load()}});
    }
  }
  const unsubscribe = surface.subscribe(() => { if (isOpen()) void load(); else clear(); });
  function dispose() { unsubscribe(); reset(); }
  return {reset, dispose};
}
