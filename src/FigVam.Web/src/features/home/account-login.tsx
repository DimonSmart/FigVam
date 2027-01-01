import { t as translate } from "../../i18n/language";
import { useEffect, useState } from 'react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import type { ApiClient } from '../../api/api-client';
import { errorMessage, requiredRecord, text } from '../../api/decode';

type LoginAccount = {
  email:string; emailConfirmed:boolean; hasPassword:boolean; googleLinked:boolean;
  passwordEnabled:boolean; googleEnabled:boolean; emailDeliveryEnabled:boolean; csrfToken:string;
  canUnlinkGoogle:boolean; canRemovePassword:boolean;
};
function decode(value:unknown):LoginAccount {
  const item=requiredRecord(value);
  return {email:text(item.email),emailConfirmed:item.emailConfirmed===true,
    hasPassword:item.hasPassword===true,googleLinked:item.googleLinked===true,
    passwordEnabled:item.passwordEnabled===true,googleEnabled:item.googleEnabled===true,
    emailDeliveryEnabled:item.emailDeliveryEnabled===true,csrfToken:text(item.csrfToken),
    canUnlinkGoogle:item.canUnlinkGoogle===true,canRemovePassword:item.canRemovePassword===true};
}
function initialStatus():string {
  const url = new URL(location.href);
  const status=url.searchParams.get('account_status');
  if(status) {
    url.searchParams.delete('account_status');
    history.replaceState(history.state,'',url.pathname+url.search+url.hash);
  }
  return status==='google_linked'?translate("Google подключён."):
    status==='google_link_failed'?translate("Не удалось подключить Google. Этот аккаунт может быть уже связан с другим пользователем."):'';
}
export function AccountLogin({request,signal}:{request:ApiClient;signal:AbortSignal}) {
  const [account,setAccount]=useState<LoginAccount|null>(null);
  const [email,setEmail]=useState(''),[currentPassword,setCurrentPassword]=useState('');
  const [newPassword,setNewPassword]=useState(''),[confirmPassword,setConfirmPassword]=useState('');
  const [unlinkPassword,setUnlinkPassword]=useState(''),[removePassword,setRemovePassword]=useState('');
  const [pending,setPending]=useState(false),[error,setError]=useState(''),[status,setStatus]=useState(initialStatus);
  type LoginAction='email'|'password'|'remove'|'unlink';
  const [action,setAction]=useState<LoginAction|null>(null);
  function clearAction(){
    setAction(null);setEmail('');setCurrentPassword('');setNewPassword('');setConfirmPassword('');setUnlinkPassword('');setRemovePassword('');
  }
  function toggleAction(next:LoginAction){
    if(pending)return;
    clearAction();setError('');
    if(action!==next)setAction(next);
  }
  async function load(){
    const current=decode(await request('/api/auth/account',{},signal));
    if(!signal.aborted)setAccount(current);
  }
  useEffect(()=>{void load().catch(e=>{if(!signal.aborted)setError(errorMessage(e));});},[signal]);
  async function mutation(path:string, body:object, message:string, reload=true){
    if(pending)return false;
    setPending(true);setError('');setStatus('');
    try {
      await request('/api/auth/'+path,{method:'POST',body:JSON.stringify(body)},signal);
      if(!signal.aborted){if(reload)await load();setStatus(message);}
      return true;
    } catch(e){if(!signal.aborted)setError(errorMessage(e));return false;}
    finally{if(!signal.aborted)setPending(false);}
  }
  if(!account)return <section className="account-login-settings"><h2>{translate("Способы входа")}</h2>
    {error?<><p role="alert">{error}</p><Button onClick={()=>void load().catch(e=>setError(errorMessage(e)))}>{translate("Повторить")}</Button></>:<p>{translate("Загрузка профиля…")}</p>}</section>;
  return <section className="account-login-settings" aria-label={translate("Способы входа")}>
    <h2>{translate("Способы входа")}</h2>
    <div><strong>{translate("Email для входа")}</strong><p>{account.email} · {account.emailConfirmed?translate("Подтверждён"):translate("Не подтверждён")}</p></div>
    {!account.emailDeliveryEnabled&&<p className="account-login-note">{translate("Отправка писем на сервере не настроена. Смена email и восстановление пароля недоступны.")}</p>}
    {!account.emailConfirmed&&<Button disabled={pending||!account.emailDeliveryEnabled} onClick={()=>void mutation('request-email-confirmation',{},translate("Письмо подтверждения отправлено."),false)}>{translate("Подтвердить email")}</Button>}
    <Button className="account-login-action" aria-expanded={action==='email'} disabled={pending||!account.emailDeliveryEnabled} onClick={()=>toggleAction('email')}>{translate("Изменить email")}</Button>
    {action==='email'&&<form className="account-login-fields" onSubmit={async e=>{e.preventDefault();if(await mutation('request-email-change',{newEmail:email.trim()},translate("Письмо отправлено на новый адрес. После подтверждения войдите снова с новым email."),false))clearAction();}}>
      <label htmlFor="account-new-email">{translate("Новый email")}</label>
      <TextInput id="account-new-email" type="email" autoComplete="email" required maxLength={254} value={email} onChange={e=>setEmail(e.currentTarget.value)} disabled={pending||!account.emailDeliveryEnabled}/>
      <Button type="submit" disabled={pending||!account.emailDeliveryEnabled||!email.trim()}>{translate("Отправить подтверждение")}</Button>
    </form>}
    <h3>{translate("Пароль")}</h3>
    <p>{account.hasPassword?translate("Локальный пароль настроен"):translate("Локальный пароль не настроен")}</p>
    {!account.passwordEnabled?<p>{translate("Вход по паролю отключён администратором.")}</p>:
      !account.hasPassword&&!account.emailConfirmed?<p>{translate("Сначала подтвердите email.")}</p>:
      <><Button className="account-login-action" aria-expanded={action==='password'} disabled={pending} onClick={()=>toggleAction('password')}>{account.hasPassword?translate("Сменить пароль"):translate("Установить пароль")}</Button>
      {action==='password'&&<form className="account-login-fields" onSubmit={async e=>{
        e.preventDefault();
        if(newPassword!==confirmPassword){setError(translate("Пароли не совпадают."));return;}
        if(await mutation('change-password',{currentPassword:currentPassword||null,newPassword},translate("Пароль сохранён. Теперь можно войти по email и паролю."))){
          clearAction();
        }
      }}>
        {account.hasPassword&&<><label htmlFor="account-current-password">{translate("Текущий пароль")}</label>
          <TextInput id="account-current-password" type="password" autoComplete="current-password" required value={currentPassword} onChange={e=>setCurrentPassword(e.currentTarget.value)} disabled={pending}/></>}
        <label htmlFor="account-new-password">{translate("Новый пароль")}</label>
        <TextInput id="account-new-password" type="password" autoComplete="new-password" minLength={8} required value={newPassword} onChange={e=>setNewPassword(e.currentTarget.value)} disabled={pending}/>
        <label htmlFor="account-confirm-password">{translate("Повторите пароль")}</label>
        <TextInput id="account-confirm-password" type="password" autoComplete="new-password" minLength={8} required value={confirmPassword} onChange={e=>setConfirmPassword(e.currentTarget.value)} disabled={pending}/>
        <Button type="submit" disabled={pending}>{translate("Сохранить пароль")}</Button>
      </form>}</>}
    {account.canRemovePassword&&<><Button className="account-login-action" aria-expanded={action==='remove'} disabled={pending} onClick={()=>toggleAction('remove')}>{translate("Удалить пароль")}</Button>
    {action==='remove'&&<form className="account-login-fields" onSubmit={async e=>{
      e.preventDefault();if(await mutation('remove-password',{currentPassword:removePassword},translate("Пароль удалён. Вход через Google остаётся доступен.")))clearAction();
    }}>
      <label htmlFor="account-remove-password">{translate("Текущий пароль для удаления")}</label>
      <TextInput id="account-remove-password" type="password" autoComplete="current-password" required value={removePassword} onChange={e=>setRemovePassword(e.currentTarget.value)} disabled={pending}/>
      <Button type="submit" disabled={pending}>{translate("Подтвердить удаление")}</Button>
    </form>}</>}
    <h3>{translate("Google")}</h3>
    <p>{account.googleLinked?translate("Google подключён."):translate("Google не подключён.")}</p>
    {!account.googleEnabled&&<p>{translate("Вход через Google отключён администратором.")}</p>}
    {account.googleLinked?
      account.canUnlinkGoogle?
        <><Button className="account-login-action" aria-expanded={action==='unlink'} disabled={pending} onClick={()=>toggleAction('unlink')}>{translate("Отключить Google")}</Button>
        {action==='unlink'&&<form className="account-login-fields" onSubmit={async e=>{e.preventDefault();if(await mutation('unlink-google',{currentPassword:unlinkPassword},translate("Google отключён. Вход по email и паролю остаётся доступен.")))clearAction();}}>
          <label htmlFor="account-unlink-password">{translate("Текущий пароль")}</label>
          <TextInput id="account-unlink-password" type="password" autoComplete="current-password" required value={unlinkPassword} onChange={e=>setUnlinkPassword(e.currentTarget.value)} disabled={pending}/>
          <Button type="submit" disabled={pending}>{translate("Подтвердить отключение")}</Button>
        </form>}</>:<p>{translate("Чтобы отключить Google, сначала настройте вход по паролю.")}</p>:
      account.googleEnabled&&<form method="post" action="/api/auth/link-google">
        <input type="hidden" name="__RequestVerificationToken" value={account.csrfToken}/>
        <Button type="submit" disabled={pending}>{translate("Подключить Google")}</Button>
      </form>}
    {status&&<p role="status">{status}</p>}{error&&<p role="alert">{error}</p>}
  </section>;
}
