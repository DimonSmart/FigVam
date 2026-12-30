import { applicationLanguage, t as translate } from "../../i18n/language";
import { useId, useState } from 'react';
import { ChevronDown, ChevronRight } from 'lucide-react';
import { InvitationsPanel, parseInvitationList, parseCreatedInvitation, type InvitationList, type CreatedInvitation } from './invitations-panel';
import { createViewModel } from '../../app/view-model';
import type { AuthPolicy } from '../../api/auth-client';
import { Button } from '../../ui/Button';
import { Checkbox, NumberInput } from '../../ui/Inputs';
import { formatBytes } from '../../core/format-bytes';
import { quotaState } from './storage-usage';

interface OwnedDocument { name: string | null; storageBytes: number | null; isDeleted: boolean | null }
interface User {
  id: string; email: string; name?: string | null; hasPassword: boolean; enabled: boolean; isAdmin: boolean;
  about?:string|null; createdUtc?:string|null; lastLoginUtc?:string|null; documentCount?:number|null; ownedStorageBytes?:number|null; userQuotaBytes?:number|null; documents?: OwnedDocument[] | null;
  mcpDocumentLimitOverride?:number|null; mcpDocumentLimit?:number; mcpDocumentCount?:number;
}
function isOwnedDocument(value: unknown): value is OwnedDocument {
  return !!value && typeof value === 'object' && 'name' in value && (value.name === null || typeof value.name === 'string')
    && 'storageBytes' in value && (value.storageBytes === null || (typeof value.storageBytes === 'number' && Number.isSafeInteger(value.storageBytes) && value.storageBytes >= 0))
    && 'isDeleted' in value && (value.isDeleted === null || typeof value.isDeleted === 'boolean');
}
function isUser(value: unknown): value is User {
  if (!value || typeof value !== 'object') return false;
  return 'id' in value && typeof value.id === 'string' && 'email' in value && typeof value.email === 'string'
    && (!('name' in value) || value.name === null || typeof value.name === 'string')
    && 'hasPassword' in value && typeof value.hasPassword === 'boolean'
    && 'enabled' in value && typeof value.enabled === 'boolean'
    && 'isAdmin' in value && typeof value.isAdmin === 'boolean'
    && ['about','createdUtc','lastLoginUtc'].every(key=>{const v=Reflect.get(value,key);return v==null||typeof v==='string';})
    && (!('documents' in value) || value.documents == null || (Array.isArray(value.documents) && value.documents.every(isOwnedDocument)))
    && ['documentCount','ownedStorageBytes','userQuotaBytes','mcpDocumentLimitOverride','mcpDocumentLimit','mcpDocumentCount'].every(key=>{const v=Reflect.get(value,key);return v==null||(Number.isSafeInteger(v)&&v>=0&&(key!=='userQuotaBytes'||v>0));});
}
async function call(auth: AuthPolicy, path: string, signal: AbortSignal, options: RequestInit = {}): Promise<unknown> {
  const response = await fetch(path, {
    ...options, signal, cache: 'no-store', credentials: auth.credentialsMode(), redirect: 'error',
    headers: { ...auth.authHeaders('', options.method), ...(options.body ? { 'Content-Type': 'application/json' } : {}) },
  });
  if (!response.ok) {
    const body = await response.json().catch(()=>({})) as {code?:string};
    if(body.code==='INVITATION_NOT_ACTIVE')throw new Error(translate("Приглашение уже использовано, отозвано или истекло."));
    if(body.code==='INVALID_INVITATION_LIFETIME')throw new Error(translate("Выберите допустимый срок действия."));
    if(body.code==='INVALID_MCP_DOCUMENT_LIMIT')throw new Error(translate("Укажите допустимое целое число документов."));
    if(body.code==='INVALID_EMAIL')throw new Error(translate("Укажите корректный email."));
    throw new Error(response.status === 409
      ? translate("Конфликт: пользователь уже существует или это последний администратор.")
      : response.status === 403 ? translate("Недостаточно прав.") : translate("Не удалось выполнить запрос."));
  }
  return response.json();
}
function errorMessage(error: unknown) { return error instanceof Error ? error.message : String(error); }

interface Props {
  users: User[]; feedback: string; defaultMcpDocumentLimit:number; maxMcpDocumentLimit:number;
  saveMcpLimit(userId:string|null, limit:number|null):Promise<void>;
  invitations: InvitationList|null; created: CreatedInvitation|null; invitationFeedback:string;
  invite(email: string,lifetimeHours:number): Promise<boolean>;
  revoke(id:string):Promise<void>;
  refreshInvitations():Promise<void>;
  refreshUsers():Promise<void>;
  save(user: User, enabled: boolean, admin: boolean): Promise<void>;
}
function localDate(value?:string|null){
  if(!value)return '—';
  const date=new Date(value);
  return Number.isNaN(date.getTime())?'—':date.toLocaleString(applicationLanguage,{dateStyle:'short',timeStyle:'short'});
}
function UserUsage({user}:{user:User}){
  const used=user.ownedStorageBytes??null,quota=user.userQuotaBytes??null;
  const percent=used!==null&&quota!==null&&quota>0?used/quota*100:null;
  return <div className="user-row-usage" data-severity={quotaState({ownedStorageBytes:used,userQuotaBytes:quota})}>
    <strong>{user.documentCount==null?'—':user.documentCount}{translate(" док.")}</strong>
    <span>{used===null?translate("Размер недоступен"):formatBytes(used)}{quota!==null?' / '+formatBytes(quota):''}{percent!==null?' · '+Math.floor(percent)+'%':''}</span>
    {percent!==null&&<progress aria-label={translate("Использование квоты ")+(user.name||user.email)} max={100} value={Math.min(100,percent)}/>}
  </div>;
}
function McpLimitEditor({value,defaultLimit,maxLimit,userId,save}:{value:number|null;defaultLimit:number;maxLimit:number;userId:string|null;save:Props['saveMcpLimit']}) {
  const [draft,setDraft]=useState(value===null?'':String(value));
  const [pending,setPending]=useState(false);
  const number=draft.trim()===''?null:Number(draft);
  const valid=number===null?userId!==null:Number.isSafeInteger(number)&&number>=0&&number<=maxLimit;
  const label=userId===null?translate("Лимит MCP по умолчанию"):translate("Личный лимит MCP");
  async function submit(){
    if(!valid||pending)return;
    setPending(true);
    try{await save(userId,number);}finally{setPending(false);}
  }
  return <div className="mcp-limit-editor">
    <label>{label}<NumberInput min={0} max={maxLimit} step={1} aria-label={label} value={draft}
      placeholder={userId===null?undefined:String(defaultLimit)} disabled={pending} onChange={event=>setDraft(event.currentTarget.value)}/></label>
    <Button disabled={!valid||pending||number===value} onClick={()=>void submit()}>{translate("Сохранить")}</Button>
    {userId!==null&&<span>{value===null?translate("Наследуется общий лимит"):translate("Пустое поле — наследовать общий лимит")}</span>}
  </div>;
}
function UserRow({ user, save, defaultLimit, maxLimit, saveMcpLimit }: { user: User; save: Props['save']; defaultLimit:number;maxLimit:number;saveMcpLimit:Props['saveMcpLimit'] }) {
  const [pending, setPending] = useState(false);
  const [expanded, setExpanded] = useState(false);
  const detailsId = useId();
  const [draft, setDraft] = useState<{enabled: boolean; admin: boolean} | null>(null);
  async function change(enabled: boolean, admin: boolean) {
    if (pending) return;
    setPending(true); setDraft({enabled, admin});
    try { await save(user, enabled, admin); }
    finally { setPending(false); setDraft(null); }
  }
  return <li>
    <div className="user-row-label">
      <strong>{user.name || user.email}</strong>
      <span className="user-row-details">{user.name ? user.email : translate("Имя не указано")}</span>
      <span className="user-row-binding">{user.hasPassword ? translate("Локальный пароль настроен") : translate("Локальный пароль не настроен")}</span>
      {user.about&&<span className="user-row-details">{user.about}</span>}
    </div>
    <UserUsage user={user}/>
    <div className="user-row-mcp-limit">
      <strong>{translate("MCP: {0} / {1}",user.mcpDocumentCount??0,user.mcpDocumentLimit??defaultLimit)}</strong>
      <McpLimitEditor key={user.mcpDocumentLimitOverride??'inherit'} value={user.mcpDocumentLimitOverride??null} defaultLimit={defaultLimit} maxLimit={maxLimit} userId={user.id} save={saveMcpLimit}/>
    </div>
    <Button aria-expanded={expanded} aria-controls={detailsId} onClick={()=>setExpanded(!expanded)}>
      {expanded?<ChevronDown size={14}/>:<ChevronRight size={14}/>} {translate("Документы по размеру")}
    </Button>
    <div className="user-row-dates"><span>{translate("Регистрация: ")}{localDate(user.createdUtc)}</span><span>{translate("Последний вход: ")}{localDate(user.lastLoginUtc)}</span></div>
    <label>{translate("Доступ")}<Checkbox checked={draft?.enabled ?? user.enabled} disabled={pending}
      onChange={event => void change(event.target.checked, user.isAdmin)} /></label>
    <label>{translate("Администратор")}<Checkbox checked={draft?.admin ?? user.isAdmin} disabled={pending}
      onChange={event => void change(user.enabled, event.target.checked)} /></label>
    <div id={detailsId} className="user-row-projects" hidden={!expanded}>
      {user.documents == null ? <p>{translate("Разбивка недоступна")}</p> : user.documents.length === 0 ? <p>{translate("Нет документов")}</p> :
        <dl>{user.documents.map((document,index)=><div className="user-row-project" key={index}>
          <dt>{document.isDeleted === true ? translate("Удалённый документ (сохранённые данные)") : document.name ?? translate("Имя документа недоступно")}</dt>
          <dd>{document.storageBytes === null ? translate("Размер недоступен") : formatBytes(document.storageBytes)}</dd>
        </div>)}</dl>}
    </div>
  </li>;
}
function UserAdmin({ users, feedback, invitations, created, invitationFeedback, invite, revoke, refreshInvitations, refreshUsers, save, defaultMcpDocumentLimit, maxMcpDocumentLimit, saveMcpLimit }: Props) {
  const [tab,setTab]=useState<'users'|'invitations'>('users');
  return <>
    <h2 id="user-admin-title">{translate("Пользователи FigVam")}</h2>
    <nav className="user-admin-tabs" aria-label={translate("Управление пользователями")}>
      <Button aria-pressed={tab==='users'} onClick={()=>{setTab('users');void refreshUsers();}}>{translate("Пользователи")}</Button>
      <Button aria-pressed={tab==='invitations'} onClick={()=>{setTab('invitations');void refreshInvitations();}}>{translate("Приглашения")}</Button>
    </nav>
    {tab==='users'?<>
      <div className="user-list-toolbar"><p id="user-admin-status" role="status">{feedback||translate("Документы и объём учитываются по владельцу хранилища.")}</p><Button onClick={()=>void refreshUsers()}>{translate("Обновить")}</Button></div>
      <div className="mcp-default-limit">
        <McpLimitEditor key={defaultMcpDocumentLimit} value={defaultMcpDocumentLimit} defaultLimit={defaultMcpDocumentLimit} maxLimit={maxMcpDocumentLimit} userId={null} save={saveMcpLimit}/>
        <p>{translate("Применяется к новым пользователям и ко всем пользователям без личного лимита. При уменьшении лимита ранее выбранные документы сохраняются, но новые недоступны до освобождения места.")}</p>
      </div>
      <ul id="user-admin-list" aria-label={translate("Пользователи приложения")}>{users.map(user => <UserRow key={user.id} user={user} save={save} defaultLimit={defaultMcpDocumentLimit} maxLimit={maxMcpDocumentLimit} saveMcpLimit={saveMcpLimit}/>)}</ul>
    </>:<InvitationsPanel list={invitations} created={created} feedback={invitationFeedback} create={invite} revoke={revoke} refresh={refreshInvitations}/>}
  </>;
}

function UserAdminView({visible,epoch,...props}:{visible:boolean;epoch:number}&Parameters<typeof UserAdmin>[0]){
  return <section id="user-admin" hidden={!visible} aria-labelledby="user-admin-title"><UserAdmin key={epoch} {...props}/></section>;
}
export function createUserAdminModel(){return createViewModel(UserAdminView);}
export function createUserAdmin(model:ReturnType<typeof createUserAdminModel>, auth: AuthPolicy) {
  let visible=false;
  let controller: AbortController | null = null;
  let users: User[] = [], feedback = '';
  let defaultMcpDocumentLimit=8,maxMcpDocumentLimit=1000;
  let invitations:InvitationList|null=null, created:CreatedInvitation|null=null, invitationFeedback='';
  let epoch = 0;
  const render=()=>model.publish({visible,epoch,users,feedback,invitations,created,invitationFeedback,invite,revoke,refreshInvitations,refreshUsers,save,defaultMcpDocumentLimit,maxMcpDocumentLimit,saveMcpLimit});
  const active = (current: AbortController) => controller === current && !current.signal.aborted;
  async function refresh(current: AbortController) {
    if (!active(current)) return;
    const value = await call(auth, '/api/users', current.signal);
    if (!active(current)) return;
    if (!value || typeof value !== 'object' || !('users' in value) || !Array.isArray(value.users) || !value.users.every(isUser))
      throw new TypeError(translate("Некорректный список пользователей."));
    const defaultLimit=Reflect.get(value,'defaultMcpDocumentLimit'), maxLimit=Reflect.get(value,'maxMcpDocumentLimit');
    if(Number.isSafeInteger(maxLimit)&&maxLimit>=0)maxMcpDocumentLimit=maxLimit;
    if(Number.isSafeInteger(defaultLimit)&&defaultLimit>=0&&defaultLimit<=maxMcpDocumentLimit)defaultMcpDocumentLimit=defaultLimit;
    users = value.users;
    render();
  }
  async function refreshUsers(){
    const current=controller;if(!current)return;
    try{await refresh(current);}catch(error){if(active(current)){feedback=errorMessage(error);render();}}
  }
  async function refreshInvitations() {
    const current=controller;if(!current)return;
    try{
      const value=parseInvitationList(await call(auth,'/api/users/invitations',current.signal));
      if(!active(current))return;
      invitations=value;
      if(created&&value.invitations.some(i=>i.id===created?.invitation.id&&i.status!=='active'))created=null;
      invitationFeedback='';render();
    }catch(error){if(active(current)){invitationFeedback=errorMessage(error);render();}}
  }
  async function invite(email: string,lifetimeHours:number): Promise<boolean> {
    const current = controller;
    if (!current) return false;
    try {
      const result=parseCreatedInvitation(await call(auth, '/api/users/invitations', current.signal, { method: 'POST', body: JSON.stringify({ email:email||null,lifetimeHours }) }));
      if (!active(current)) return false;
      created=result;invitationFeedback='';render();
      await refreshInvitations();
      return active(current);
    } catch (error) {
      if (active(current)) { invitationFeedback = errorMessage(error); render(); }
      return false;
    }
  }
  async function revoke(id:string){
    const current=controller;if(!current)return;
    try{
      await call(auth,'/api/users/invitations/'+encodeURIComponent(id),current.signal,{method:'DELETE'});
      if(!active(current))return;
      if(created?.invitation.id===id)created=null;
      await refreshInvitations();
    }catch(error){if(active(current)){invitationFeedback=errorMessage(error);render();}}
  }
  async function save(user: User, enabled: boolean, admin: boolean) {
    const current = controller;
    if (!current) return;
    try {
      await call(auth, '/api/users/' + encodeURIComponent(user.id), current.signal,
        { method: 'PUT', body: JSON.stringify({ enabled, admin }) });
      if (active(current)) feedback = translate("Изменения сохранены.");
    } catch (error) { if (active(current)) feedback = errorMessage(error); }
    if (!active(current)) return;
    try { await refresh(current); }
    catch (error) { if (active(current)) { feedback = errorMessage(error); render(); } }
  }
  async function saveMcpLimit(userId:string|null,limit:number|null) {
    const current=controller;if(!current)return;
    try{
      const path='/api/users/'+(userId===null?'':encodeURIComponent(userId)+'/')+'mcp-document-limit';
      await call(auth,path,current.signal,{method:'PUT',body:JSON.stringify({limit})});
      if(active(current))feedback=translate("Изменения сохранены.");
    }catch(error){if(active(current))feedback=errorMessage(error);}
    if(!active(current))return;
    try{await refresh(current);}catch(error){if(active(current)){feedback=errorMessage(error);render();}}
  }
  function hide() {
    controller?.abort(); controller = null; visible=false;
    users = []; feedback = ''; defaultMcpDocumentLimit=8;maxMcpDocumentLimit=1000; invitations=null;created=null;invitationFeedback='';epoch++; render();
  }
  render();
  return {
    async show(isAdmin: boolean) {
      hide();
      if (!isAdmin) return;
      visible=true;render();
      const current = new AbortController(); controller = current;
      try { await refresh(current); }
      catch (error) { if (active(current)) { feedback = errorMessage(error); render(); } }
    },
    hide,
  };
}
