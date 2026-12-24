import { useState } from 'react';
import { InvitationsPanel, parseInvitationList, parseCreatedInvitation, type InvitationList, type CreatedInvitation } from './invitations-panel';
import { createViewModel } from '../../app/view-model';
import type { AuthPolicy } from '../../api/auth-client';
import { Button } from '../../ui/Button';
import { Checkbox } from '../../ui/Inputs';

interface User {
  id: string; email: string; name?: string | null; hasPassword: boolean; enabled: boolean; isAdmin: boolean;
}
function isUser(value: unknown): value is User {
  if (!value || typeof value !== 'object') return false;
  return 'id' in value && typeof value.id === 'string' && 'email' in value && typeof value.email === 'string'
    && (!('name' in value) || value.name === null || typeof value.name === 'string')
    && 'hasPassword' in value && typeof value.hasPassword === 'boolean'
    && 'enabled' in value && typeof value.enabled === 'boolean'
    && 'isAdmin' in value && typeof value.isAdmin === 'boolean';
}
async function call(auth: AuthPolicy, path: string, signal: AbortSignal, options: RequestInit = {}): Promise<unknown> {
  const response = await fetch(path, {
    ...options, signal, cache: 'no-store', credentials: auth.credentialsMode(), redirect: 'error',
    headers: { ...auth.authHeaders('', options.method), ...(options.body ? { 'Content-Type': 'application/json' } : {}) },
  });
  if (!response.ok) {
    const body = await response.json().catch(()=>({})) as {code?:string};
    if(body.code==='INVITATION_NOT_ACTIVE')throw new Error('Приглашение уже использовано, отозвано или истекло.');
    if(body.code==='INVALID_INVITATION_LIFETIME')throw new Error('Выберите допустимый срок действия.');
    if(body.code==='INVALID_EMAIL')throw new Error('Укажите корректный email.');
    throw new Error(response.status === 409
      ? 'Конфликт: пользователь уже существует или это последний администратор.'
      : response.status === 403 ? 'Недостаточно прав.' : 'Не удалось выполнить запрос.');
  }
  return response.json();
}
function errorMessage(error: unknown) { return error instanceof Error ? error.message : String(error); }

interface Props {
  users: User[]; feedback: string;
  invitations: InvitationList|null; created: CreatedInvitation|null; invitationFeedback:string;
  invite(email: string,lifetimeHours:number): Promise<boolean>;
  revoke(id:string):Promise<void>;
  refreshInvitations():Promise<void>;
  save(user: User, enabled: boolean, admin: boolean): Promise<void>;
}
function UserRow({ user, save }: { user: User; save: Props['save'] }) {
  const [pending, setPending] = useState(false);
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
      <span className="user-row-details">{user.name ? user.email : 'Имя не указано'}</span>
      <span className="user-row-binding">{user.hasPassword ? 'Локальный пароль настроен' : 'Локальный пароль не настроен'}</span>
    </div>
    <label>Доступ<Checkbox checked={draft?.enabled ?? user.enabled} disabled={pending}
      onChange={event => void change(event.target.checked, user.isAdmin)} /></label>
    <label>Администратор<Checkbox checked={draft?.admin ?? user.isAdmin} disabled={pending}
      onChange={event => void change(user.enabled, event.target.checked)} /></label>
  </li>;
}
function UserAdmin({ users, feedback, invitations, created, invitationFeedback, invite, revoke, refreshInvitations, save }: Props) {
  const [tab,setTab]=useState<'users'|'invitations'>('users');
  return <>
    <h2 id="user-admin-title">Пользователи FigVam</h2>
    <nav className="user-admin-tabs" aria-label="Управление пользователями">
      <Button aria-pressed={tab==='users'} onClick={()=>setTab('users')}>Пользователи</Button>
      <Button aria-pressed={tab==='invitations'} onClick={()=>{setTab('invitations');void refreshInvitations();}}>Приглашения</Button>
    </nav>
    {tab==='users'?<>
      <p id="user-admin-status" role="status">{feedback}</p>
      <ul id="user-admin-list" aria-label="Пользователи приложения">{users.map(user => <UserRow key={user.id} user={user} save={save} />)}</ul>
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
  let invitations:InvitationList|null=null, created:CreatedInvitation|null=null, invitationFeedback='';
  let epoch = 0;
  const render=()=>model.publish({visible,epoch,users,feedback,invitations,created,invitationFeedback,invite,revoke,refreshInvitations,save});
  const active = (current: AbortController) => controller === current && !current.signal.aborted;
  async function refresh(current: AbortController) {
    if (!active(current)) return;
    const value = await call(auth, '/api/users', current.signal);
    if (!active(current)) return;
    if (!value || typeof value !== 'object' || !('users' in value) || !Array.isArray(value.users) || !value.users.every(isUser))
      throw new TypeError('Некорректный список пользователей.');
    users = value.users;
    render();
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
      if (active(current)) feedback = 'Изменения сохранены.';
    } catch (error) { if (active(current)) feedback = errorMessage(error); }
    if (!active(current)) return;
    try { await refresh(current); }
    catch (error) { if (active(current)) { feedback = errorMessage(error); render(); } }
  }
  function hide() {
    controller?.abort(); controller = null; visible=false;
    users = []; feedback = ''; invitations=null;created=null;invitationFeedback='';epoch++; render();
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
