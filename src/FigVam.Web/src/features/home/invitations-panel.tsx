import { useMemo, useRef, useState } from 'react';
import { Button } from '../../ui/Button';
import { invitationQr, registrationLink } from './registration-invitation';

export type Invitation = {id:string;createdUtc:string;expiresUtc:string;email:string|null;status:'active'|'used'|'expired'|'revoked';usedBy:string|null};
export type CreatedInvitation = {invitation:Invitation;code:string};
export type InvitationList = {enabled:boolean;invitations:Invitation[]};
const statuses = {active:'Действует',used:'Использовано',expired:'Истекло',revoked:'Отозвано'};
export function isInvitation(value: unknown): value is Invitation {
  if (!value || typeof value !== 'object') return false;
  const item = value as Record<string,unknown>;
  return typeof item.id === 'string' && typeof item.createdUtc === 'string' && typeof item.expiresUtc === 'string' &&
    (item.email === null || typeof item.email === 'string') && typeof item.status === 'string' && Object.hasOwn(statuses,item.status) &&
    (item.usedBy === null || typeof item.usedBy === 'string');
}
export function parseInvitationList(value:unknown):InvitationList {
  if (!value || typeof value !== 'object' || !('enabled' in value) || typeof value.enabled !== 'boolean' ||
    !('invitations' in value) || !Array.isArray(value.invitations) || !value.invitations.every(isInvitation))
    throw new TypeError('Некорректный список приглашений.');
  return {enabled:value.enabled,invitations:value.invitations};
}
export function parseCreatedInvitation(value:unknown):CreatedInvitation {
  if (!value || typeof value !== 'object' || !('invitation' in value) || !isInvitation(value.invitation) ||
    !('code' in value) || typeof value.code !== 'string' || !/^[A-Za-z0-9_-]{43}$/.test(value.code))
    throw new TypeError('Некорректное приглашение.');
  return {invitation:value.invitation,code:value.code};
}
function InvitationQr({link}:{link:string}) {
  const qr=useMemo(()=>invitationQr(link),[link]);
  return <svg className="invitation-qr" role="img" aria-label="QR-код ссылки регистрации" viewBox={'0 0 '+qr.size+' '+qr.size} shapeRendering="crispEdges">
    <rect width={qr.size} height={qr.size} fill="#fff"/><path d={qr.path} fill="#000"/>
  </svg>;
}
export function InvitationsPanel({list,created,feedback,create,revoke,refresh}:{list:InvitationList|null;created:CreatedInvitation|null;feedback:string;
  create(email:string,lifetimeHours:number):Promise<boolean>;revoke(id:string):Promise<void>;refresh():Promise<void>}) {
  const [email,setEmail]=useState(''),[lifetime,setLifetime]=useState(168),[busy,setBusy]=useState(false),[copied,setCopied]=useState('');
  const input=useRef<HTMLInputElement>(null);
  const link=created?registrationLink(location.origin,created.code):'';
  async function copy(){
    try { await navigator.clipboard.writeText(link);setCopied('Ссылка скопирована.'); }
    catch { input.current?.focus();input.current?.select();setCopied('Выделили ссылку. Скопируйте её вручную.'); }
  }
  async function run(action:()=>Promise<unknown>){
    if(busy)return;setBusy(true);setCopied('');
    try{await action();}finally{setBusy(false);}
  }
  return <section aria-label="Приглашения" className="invitations-panel">
    <h3>Ссылки для регистрации</h3>
    <p>Одно приглашение позволяет зарегистрировать один новый Google-аккаунт до истечения выбранного срока.</p>
    {list?.enabled===false?<p>Для регистрации по ссылке включите вход через Google.</p>:
      <form id="user-invite" onSubmit={event=>{event.preventDefault();void run(async()=>{if(await create(email.trim(),lifetime))setEmail('');});}}>
        <label htmlFor="user-email">Email (необязательно)<input id="user-email" type="email" autoComplete="off" maxLength={254}
          placeholder="Любой Google-аккаунт" value={email} onChange={event=>setEmail(event.target.value)}/></label>
        <label htmlFor="invitation-lifetime">Действует
          <select id="invitation-lifetime" value={lifetime} onChange={event=>setLifetime(Number(event.target.value))}>
            <option value={1}>1 час</option><option value={24}>1 день</option><option value={168}>7 дней</option><option value={720}>30 дней</option>
          </select></label>
        <Button type="submit" disabled={busy||!list}>Создать приглашение</Button>
      </form>}
    {created&&<div className="invitation-ready">
      <strong>Приглашение готово</strong>
      <p>Действует до {new Date(created.invitation.expiresUtc).toLocaleString('ru-RU',{dateStyle:'medium',timeStyle:'short'})}.</p>
      <p>Покажите QR-код другу или отправьте ссылку. Скопируйте её сейчас: повторно показать секретный код нельзя.</p>
      <InvitationQr link={link}/>
      <label htmlFor="registration-link">Ссылка регистрации</label>
      <input id="registration-link" ref={input} value={link} readOnly onFocus={event=>event.target.select()}/>
      <Button className="invitation-copy" onClick={()=>void copy()}>Копировать ссылку</Button>
      <p role="status">{copied}</p>
    </div>}
    <p id="invitation-feedback" role="status">{feedback}</p>
    <div className="invitation-list-toolbar"><h3>Последние приглашения</h3><Button disabled={busy} onClick={()=>void run(refresh)}>Обновить</Button></div>
    {list&&list.invitations.length===0&&<p>Приглашений пока нет.</p>}
    <ul className="invitation-list">{list?.invitations.map(i=><li key={i.id}>
      <div><strong>{i.email||'Любой Google-аккаунт'}</strong>
        <span>{statuses[i.status]} · до {new Date(i.expiresUtc).toLocaleString('ru-RU',{dateStyle:'medium',timeStyle:'short'})}</span></div>
      {i.status==='active'&&<Button disabled={busy} onClick={()=>void run(()=>revoke(i.id))}>Отозвать</Button>}
    </li>)}</ul>
  </section>;
}
