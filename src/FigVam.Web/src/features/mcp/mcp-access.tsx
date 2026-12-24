import { useEffect, useState } from 'react';
import { createViewModel } from '../../app/view-model';
import { Button } from '../../ui/Button';
import { IconButton } from '../../ui/IconButton';
import { Switch } from '@base-ui/react/switch';
import { Check, Copy } from 'lucide-react';
import { Checkbox } from '../../ui/Inputs';
import type { ApiClient } from '../../api/api-client';
import { array, requiredRecord, text, errorMessage } from '../../api/decode';
import type { components } from '../../api/schema.generated';

type Access = Omit<components['schemas']['McpAccountStatus'],'documentLimit'> & {documentLimit:number};
type DocumentChoice = { id: string; name: string };
const root = '/api/v1/account/mcp-access';
export function decodeMcpAccess(value: unknown): Access {
  const x = requiredRecord(value);
  if (typeof x.enabled !== 'boolean' || typeof x.documentLimit !== 'number') throw new TypeError('Некорректный ответ MCP.');
  return { enabled: x.enabled, endpoint: typeof x.endpoint === 'string' ? x.endpoint : null, oAuthConfigured: x.oAuthConfigured === true,
    tunnelConfigured: x.tunnelConfigured === true, documentLimit: x.documentLimit,
    documentIds: array(x.documentIds, text), connections: array(x.connections, item => {
      const c = requiredRecord(item);
      return {id: text(c.id), name: text(c.name), kind: text(c.kind), createdAt: text(c.createdAt), expiresAt: typeof c.expiresAt === 'string' ? c.expiresAt : null};
    }) };
}

function McpView({request, signal}: {request: ApiClient; signal: AbortSignal}) {
  const [status,setStatus] = useState<Access|null>(null);
  const [documents,setDocuments] = useState<DocumentChoice[]>([]);
  const [pending,setPending] = useState(true);
  const [error,setError] = useState('');
  const [secret,setSecret] = useState('');
  const [name,setName] = useState('API Token');
  const [search,setSearch] = useState('');
  const [copied,setCopied] = useState(false);
  const [addressCopied,setAddressCopied] = useState(false);
  const [revealed,setRevealed] = useState(false);
  async function load() {
    setPending(true); setError('');
    try {
      const state = decodeMcpAccess(await request(root, {}, signal));
      const all: DocumentChoice[] = [];
      let cursor: string | null = null;
      do {
        const path: string = '/api/v1/documents?limit=100' + (cursor ? '&cursor=' + encodeURIComponent(cursor) : '');
        const page = requiredRecord(await request(path, {}, signal));
        for (const raw of array(page.items, requiredRecord)) {
          if (raw.role === 'Owner' || raw.role === 'Editor') all.push({id:text(raw.documentId),name:text(raw.name)});
        }
        cursor = typeof page.nextCursor === 'string' ? page.nextCursor : null;
      } while (cursor && !signal.aborted);
      if (!signal.aborted) {setStatus(state);setDocuments(all);}
    } catch (e) {if (!signal.aborted) setError(errorMessage(e));}
    finally {if (!signal.aborted) setPending(false);}
  }
  useEffect(() => {void load();}, [signal]);
  async function change(path:string, method:string, body?:unknown, token=false) {
    if (pending) return;
    setPending(true);setError('');setCopied(false);
    try {
      const result = await request(root+path, {method, ...(body===undefined?{}:{headers:{'Content-Type':'application/json'},body:JSON.stringify(body)})}, signal);
      if (signal.aborted) return;
      if (token) {
        setSecret(text(requiredRecord(result).token));setRevealed(false);
        setStatus(decodeMcpAccess(await request(root, {}, signal)));
      } else {
        const updated=decodeMcpAccess(result);
        setStatus(updated);
        if (!updated.enabled || path.startsWith('/connections')) setSecret('');
      }
    } catch(e) {if (!signal.aborted)setError(errorMessage(e));}
    finally {if (!signal.aborted)setPending(false);}
  }
  if (!status) return <div>{error?<><p role="alert">{error}</p><Button onClick={()=>void load()}>Повторить</Button></>:<p>Загрузка MCP-доступа…</p>}</div>;
  const chosen = new Set(status.documentIds);
  const shown = documents.filter(d=>chosen.has(d.id)||d.name.toLocaleLowerCase().includes(search.toLocaleLowerCase()));
  function toggleDocument(id:string) {
    void change('/documents/'+encodeURIComponent(id),'PUT',{enabled:!chosen.has(id)});
  }
  return <div className="mcp-access-content" aria-busy={pending}>
    <section className="mcp-access-panel">
      <div className="mcp-access-heading"><div><strong>Разрешить MCP-доступ</strong><p className="mcp-access-hint">Общий доступ к выбранным документам для всех подключений аккаунта.</p></div>
        <Switch.Root className="mcp-access-switch" aria-label="Разрешить MCP-доступ" checked={status.enabled}
          disabled={pending||(!status.endpoint&&!status.enabled)} onCheckedChange={enabled=>void change('','PUT',{enabled})}>
          <span aria-hidden="true">{status.enabled?'Включён':'Выключен'}</span>
          <span className="mcp-access-switch-track" aria-hidden="true"><Switch.Thumb className="mcp-access-switch-thumb"/></span>
        </Switch.Root>
      </div>
      {!status.enabled&&<p>При отключении все подключения отозваны. Выбранные документы сохраняются.</p>}
      {!status.endpoint&&<p>Адрес MCP-сервера не настроен.</p>}
      {status.endpoint&&<div className="mcp-access-actions"><input aria-label="Адрес MCP-сервера" readOnly value={status.endpoint}/>
        <IconButton className="mcp-access-copy" icon={addressCopied?Check:Copy} iconSize={18} label="Копировать адрес"
          title={addressCopied?'Скопировано':'Копировать адрес'} onBlur={()=>setAddressCopied(false)}
          onClick={async()=>{try{await navigator.clipboard.writeText(status.endpoint!);setAddressCopied(true);}catch(e){setError(errorMessage(e));}}}/></div>}
    </section>
    <section className="mcp-access-panel">
      <div className="mcp-access-heading"><strong>Разрешённые документы</strong><span>{chosen.size} / {status.documentLimit}</span></div>
      <p className="mcp-access-hint">Агент может создавать новые документы, даже если список пуст. Созданные через MCP документы добавляются сюда автоматически.</p>
      <input type="search" aria-label="Найти документ" placeholder="Найти документ" value={search} onChange={e=>setSearch(e.currentTarget.value)}/>
      {!documents.length&&<p>Нет редактируемых документов.</p>}
      <div className="mcp-account-documents">
        {shown.map(d=><label key={d.id}><Checkbox data-document-id={d.id} checked={chosen.has(d.id)} disabled={pending||(!chosen.has(d.id)&&chosen.size>=status.documentLimit)}
          onChange={()=>toggleDocument(d.id)}/><span>{d.name}</span></label>)}
      </div>
      {status.documentIds.some(id=>!documents.some(d=>d.id===id))&&<p>Список документов изменился. Нажмите «Обновить», чтобы увидеть новые документы.</p>}
      {chosen.size>=status.documentLimit&&<p>Освободите одно место, чтобы создать или разрешить ещё один документ.</p>}
    </section>
    <section className="mcp-access-panel">
      <strong>Подключения</strong>
      {status.oAuthConfigured&&<p>Для ChatGPT и других OAuth-клиентов используйте адрес MCP выше и подтвердите доступ через аккаунт FigVam.</p>}
      {status.enabled&&<div className="mcp-access-actions"><input aria-label="Имя токена" maxLength={80} value={name} onChange={e=>setName(e.currentTarget.value)}/>
        <Button disabled={pending||!name.trim()} onClick={()=>void change('/tokens','POST',{name},true)}>Создать API-токен</Button></div>}
      {secret&&<div className="mcp-access-details"><p>Скопируйте токен сейчас. Позже он не будет показан.</p><input readOnly type={revealed?'text':'password'} aria-label="Новый API-токен" value={secret}/>
        <Button onClick={async()=>{await navigator.clipboard.writeText(secret);setCopied(true);}}>{copied?'Скопировано':'Копировать токен'}</Button>
        <Button onClick={()=>setRevealed(!revealed)}>{revealed?'Скрыть':'Показать'}</Button>
        <Button onClick={()=>void navigator.clipboard.writeText(JSON.stringify({mcpServers:{figvam:{type:'http',url:status.endpoint,headers:{Authorization:'Bearer '+secret}}}},null,2))}>Копировать конфигурацию MCP</Button>
        <Button onClick={()=>setSecret('')}>Готово</Button></div>}
      {status.enabled&&status.tunnelConfigured&&!status.connections.some(c=>c.kind==='tunnel')&&
        <Button disabled={pending} onClick={()=>void change('/tunnel','POST')}>Подключить локальный туннель ChatGPT</Button>}
      {!status.connections.length&&<p>Нет подключений.</p>}
      {status.connections.map(c=><div className="mcp-access-heading" key={c.id}><div><strong>{c.name}</strong>
        <p className="mcp-access-hint">{c.kind==='tunnel'?'Локальная разработка':new Date(c.createdAt).toLocaleDateString()}{c.expiresAt?' · до '+new Date(c.expiresAt).toLocaleDateString():''}</p></div>
        <Button disabled={pending} onClick={()=>void change('/connections/'+encodeURIComponent(c.id),'DELETE')}>Отозвать</Button></div>)}
      {!!status.connections.length&&<Button disabled={pending} onClick={()=>void change('/connections','DELETE')}>Отозвать все подключения</Button>}
    </section>
    {error&&<p role="alert">{error}</p>}
    <Button disabled={pending} onClick={()=>void load()}>Обновить</Button>
  </div>;
}
export function createMcpAccessModel(){return createViewModel(McpView);}
export function createMcpAccess(model: ReturnType<typeof createMcpAccessModel>, request: ApiClient) {
  let controller: AbortController | null = null;
  function reset() {controller?.abort();controller=null;model.clear();}
  return {reset,dispose:reset,show(){reset();controller=new AbortController();model.publish({request,signal:controller.signal});}};
}
