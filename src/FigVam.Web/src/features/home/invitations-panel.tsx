import { applicationLanguage, t as translate } from "../../i18n/language";
import { useMemo, useRef, useState } from 'react';
import { Button } from '../../ui/Button';
import { invitationQr, registrationLink } from './registration-invitation';

export type Invitation = {id:string;createdUtc:string;expiresUtc:string;email:string|null;status:'active'|'used'|'expired'|'revoked';usedBy:string|null};
export type CreatedInvitation = {invitation:Invitation;code:string};
export type InvitationList = {enabled:boolean;invitations:Invitation[]};
const statuses = {active:translate("Действует"),used:translate("Использовано"),expired:translate("Истекло"),revoked:translate("Отозвано")};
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
    throw new TypeError(translate("Некорректный список приглашений."));
  return {enabled:value.enabled,invitations:value.invitations};
}
export function parseCreatedInvitation(value:unknown):CreatedInvitation {
  if (!value || typeof value !== 'object' || !('invitation' in value) || !isInvitation(value.invitation) ||
    !('code' in value) || typeof value.code !== 'string' || !/^[A-Za-z0-9_-]{43}$/.test(value.code))
    throw new TypeError(translate("Некорректное приглашение."));
  return {invitation:value.invitation,code:value.code};
}
function InvitationQr({link}:{link:string}) {
  const qr=useMemo(()=>invitationQr(link),[link]);
  return <svg className="invitation-qr" role="img" aria-label={translate("QR-код ссылки регистрации")} viewBox={'0 0 '+qr.size+' '+qr.size} shapeRendering="crispEdges">
    <rect width={qr.size} height={qr.size} fill="#fff"/><path d={qr.path} fill="#000"/>
  </svg>;
}
export function InvitationsPanel({list,created,feedback,create,revoke,refresh}:{list:InvitationList|null;created:CreatedInvitation|null;feedback:string;
  create(email:string,lifetimeHours:number):Promise<boolean>;revoke(id:string):Promise<void>;refresh():Promise<void>}) {
  const [email,setEmail]=useState(''),[lifetime,setLifetime]=useState(168),[busy,setBusy]=useState(false),[copied,setCopied]=useState('');
  const input=useRef<HTMLInputElement>(null);
  const link=created?registrationLink(location.origin,created.code):'';
  async function copy(){
    try { await navigator.clipboard.writeText(link);setCopied(translate("Ссылка скопирована.")); }
    catch { input.current?.focus();input.current?.select();setCopied(translate("Выделили ссылку. Скопируйте её вручную.")); }
  }
  async function run(action:()=>Promise<unknown>){
    if(busy)return;setBusy(true);setCopied('');
    try{await action();}finally{setBusy(false);}
  }
  return <section aria-label={translate("Приглашения")} className="invitations-panel">
    <h3>{translate("Ссылки для регистрации")}</h3>
    <p>{translate("Одно приглашение позволяет зарегистрировать один новый аккаунт до истечения выбранного срока.")}</p>
    {list?.enabled===false?<p>{translate("Для регистрации по ссылке включите Google или парольный вход с доставкой писем.")}</p>:
      <form id="user-invite" onSubmit={event=>{event.preventDefault();void run(async()=>{if(await create(email.trim(),lifetime))setEmail('');});}}>
        <label htmlFor="user-email">{translate("Email (необязательно)")}<input id="user-email" type="email" autoComplete="off" maxLength={254}
          placeholder={translate("Любой email")} value={email} onChange={event=>setEmail(event.target.value)}/></label>
        <label htmlFor="invitation-lifetime">{translate("Действует")}<select id="invitation-lifetime" value={lifetime} onChange={event=>setLifetime(Number(event.target.value))}>
            <option value={1}>{translate("1 час")}</option><option value={24}>{translate("1 день")}</option><option value={168}>{translate("7 дней")}</option><option value={720}>{translate("30 дней")}</option>
          </select></label>
        <Button type="submit" disabled={busy||!list}>{translate("Создать приглашение")}</Button>
      </form>}
    {created&&<div className="invitation-ready">
      <strong>{translate("Приглашение готово")}</strong>
      <p>{translate("Действует до ")}{new Date(created.invitation.expiresUtc).toLocaleString(applicationLanguage,{dateStyle:'medium',timeStyle:'short'})}.</p>
      <p>{translate("Покажите QR-код другу или отправьте ссылку. Скопируйте её сейчас: повторно показать секретный код нельзя.")}</p>
      <InvitationQr link={link}/>
      <label htmlFor="registration-link">{translate("Ссылка регистрации")}</label>
      <input id="registration-link" ref={input} value={link} readOnly onFocus={event=>event.target.select()}/>
      <Button className="invitation-copy" onClick={()=>void copy()}>{translate("Копировать ссылку")}</Button>
      <p role="status">{copied}</p>
    </div>}
    <p id="invitation-feedback" role="status">{feedback}</p>
    <div className="invitation-list-toolbar"><h3>{translate("Последние приглашения")}</h3><Button disabled={busy} onClick={()=>void run(refresh)}>{translate("Обновить")}</Button></div>
    {list&&list.invitations.length===0&&<p>{translate("Приглашений пока нет.")}</p>}
    <ul className="invitation-list">{list?.invitations.map(i=><li key={i.id}>
      <div><strong>{i.email||translate("Любой email")}</strong>
        <span>{statuses[i.status]}{translate(" · до ")}{new Date(i.expiresUtc).toLocaleString(applicationLanguage,{dateStyle:'medium',timeStyle:'short'})}</span></div>
      {i.status==='active'&&<Button disabled={busy} onClick={()=>void run(()=>revoke(i.id))}>{translate("Отозвать")}</Button>}
    </li>)}</ul>
  </section>;
}
