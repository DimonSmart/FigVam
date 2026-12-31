import { t as translate } from "../../i18n/language";
import { InlineError } from '../../ui/Feedback';
import { useEffect, useState } from 'react';
import { createViewModel } from '../../app/view-model';
import type { AuthMode } from '../../api/auth-client';
import { Button } from '../../ui/Button';
import { consumeRegistrationCode } from './registration-invitation';

interface AuthenticationState {
  visible: boolean;
  mode: AuthMode | null;
  error: string;
  reset: number;
  googleEnabled: boolean;
  passwordEnabled: boolean;
  emailDeliveryEnabled: boolean;
  resetPassword: {userId:string;token:string}|null;
  developerAuthentication: boolean;
  developerUserName: string;
  developerUserPassword: string;
  invitationCode:string|null;
}

function Authentication({ state, submit }: {
  state: AuthenticationState;
  submit: (token: string) => void;
}) {
  const [draft, setDraft] = useState('');
  const [password, setPassword] = useState('');
  const [csrfToken, setCsrfToken] = useState('');
  const [confirmationEmail, setConfirmationEmail] = useState('');
  const [confirmationStatus, setConfirmationStatus] = useState('');
  const [registering,setRegistering]=useState(false),[registrationError,setRegistrationError]=useState('');
  const [localName,setLocalName]=useState(''),[localEmail,setLocalEmail]=useState(''),[localPassword,setLocalPassword]=useState('');
  const [registered,setRegistered]=useState(false),[confirmationSent,setConfirmationSent]=useState(false);
  const [recovering,setRecovering]=useState(false),[resetEmail,setResetEmail]=useState(''),[resetStatus,setResetStatus]=useState('');
  const [newPassword,setNewPassword]=useState(''),[repeatPassword,setRepeatPassword]=useState('');
  const resetByLink=state.resetPassword!==null&&state.mode==='google'&&state.passwordEnabled;
  const registeringByLink=state.invitationCode!==null&&state.mode==='google'&&!registered&&!resetByLink;
  useEffect(() => {
    if (state.developerAuthentication && state.developerUserName && state.developerUserPassword) {
      setDraft(state.developerUserName);
      setPassword(state.developerUserPassword);
    } else if (!state.developerAuthentication) {
      setDraft('');
      setPassword('');
    }
  }, [state.developerAuthentication, state.developerUserName, state.developerUserPassword]);
  async function getLoginCsrf(): Promise<string> {
    if (csrfToken) return csrfToken;
    const response = await fetch('/api/auth/session', { credentials: 'same-origin', cache: 'no-store' });
    if (!response.ok) throw new Error(translate("Не удалось получить токен защиты формы."));
    const value = await response.json() as { csrfToken?: string };
    if (!value.csrfToken) throw new Error(translate("Не удалось получить токен защиты формы."));
    setCsrfToken(value.csrfToken);
    return value.csrfToken;
  }
  async function register(){
    if(registering||state.invitationCode===null||!state.googleEnabled)return;
    setRegistering(true);setRegistrationError('');
    try{
      const csrf=await getLoginCsrf();
      const response=await fetch('/api/auth/prepare-registration',{method:'POST',credentials:'same-origin',cache:'no-store',redirect:'error',
        headers:{'Content-Type':'application/json','X-CSRF-TOKEN':csrf},body:JSON.stringify({code:state.invitationCode})});
      if(!response.ok){
        const body=await response.json().catch(()=>({})) as {code?:string};
        if(body.code==='INVALID_CSRF')setCsrfToken('');
        setRegistrationError(body.code==='INVALID_CSRF'?translate("Не удалось проверить защиту формы. Повторите регистрацию."):
          body.code==='INVALID_INVITATION'?translate("Приглашение недействительно, уже использовано или истекло. Запросите новую ссылку."):translate("Не удалось начать регистрацию. Повторите попытку."));
        return;
      }
      location.assign('/api/auth/login?register=true');
    }catch{setRegistrationError(translate("Не удалось подключиться к серверу входа."));}
    finally{setRegistering(false);}
  }
  async function postAuth(path:string,body:object) {
    const response=await fetch('/api/auth/'+path,{method:'POST',credentials:'same-origin',cache:'no-store',redirect:'error',
      headers:{'Content-Type':'application/json','X-CSRF-TOKEN':await getLoginCsrf()},body:JSON.stringify(body)});
    const result=await response.json().catch(()=>({})) as {code?:string;confirmationSent?:boolean;errors?:string[]};
    if(result.code==='INVALID_CSRF')setCsrfToken('');
    return {ok:response.ok,result};
  }
  async function registerLocal(){
    if(registering||!state.invitationCode)return;
    setRegistering(true);setRegistrationError('');
    try{
      const {ok,result}=await postAuth('register-password',{code:state.invitationCode,email:localEmail.trim(),name:localName.trim(),password:localPassword});
      if(ok){setConfirmationEmail(localEmail.trim());setConfirmationSent(result.confirmationSent===true);setRegistered(true);setLocalPassword('');}
      else setRegistrationError(result.code==='PASSWORD_CHANGE_FAILED'?translate("Пароль должен содержать не менее 8 символов, буквы разного регистра и цифру."):
        result.code==='INVALID_INVITATION'?translate("Приглашение недействительно, уже использовано или истекло. Запросите новую ссылку."):
        translate("Не удалось завершить регистрацию. Проверьте данные."));
    }catch{setRegistrationError(translate("Не удалось подключиться к серверу входа."));}
    finally{setRegistering(false);}
  }
  async function reset(){
    if(registering||!state.resetPassword)return;
    if(newPassword!==repeatPassword){setResetStatus(translate("Пароли не совпадают."));return;}
    setRegistering(true);setResetStatus('');
    try{
      const {ok,result}=await postAuth('reset-password',{...state.resetPassword,newPassword});
      if(ok){location.replace('/?password_reset=true');return;}
      setResetStatus(result.errors?.some(x=>x.startsWith('Password'))?translate("Пароль должен содержать не менее 8 символов, буквы разного регистра и цифру."):
        translate("Ссылка восстановления недействительна или истекла. Запросите новую."));
    }catch{setResetStatus(translate("Не удалось подключиться к серверу входа."));}
    finally{setRegistering(false);}
  }
  return <section id="authentication" aria-labelledby="authentication-title" hidden={!state.visible}>
    <h1 id="authentication-title">{resetByLink?translate("Восстановление пароля"):registeringByLink?translate("Регистрация по приглашению"):translate("Вход")}</h1>
    <p id="authentication-help">{resetByLink?translate("Установите новый пароль."):registeringByLink?translate("Вас пригласили в FigVam. Выберите способ регистрации."):state.mode === 'bearer'
      ? translate("Для API-режима введите выданный Bearer-токен. Вход через Google настроен отдельно.")
      : state.developerAuthentication && state.passwordEnabled
        ? state.googleEnabled
          ? translate("Войдите с помощью Google или имени пользователя и пароля. Данные тестового пользователя уже подставлены.")
          : translate("Войдите с помощью имени пользователя и пароля. Данные тестового пользователя уже подставлены.")
      : state.googleEnabled && state.passwordEnabled
        ? translate("Войдите с помощью Google или имени пользователя и пароля.")
        : state.googleEnabled ? translate("Войдите с помощью Google.") : translate("Войдите с помощью имени пользователя и пароля.")}</p>
    <InlineError id="authentication-error">{state.error}</InlineError>
    {new URLSearchParams(location.search).has('email_confirmed')&&<p role="status">{translate("Email подтверждён. Теперь можно войти.")}</p>}
    {new URLSearchParams(location.search).has('email_changed')&&<p role="status">{translate("Email изменён. Войдите снова.")}</p>}
    {new URLSearchParams(location.search).has('password_reset')&&<p role="status">{translate("Пароль сохранён. Теперь можно войти по email и паролю.")}</p>}
    {registered&&<p role="status">{confirmationSent?translate("Проверьте почту и подтвердите email перед входом."):translate("Аккаунт создан, но письмо не отправлено. Запросите подтверждение повторно.")}</p>}
    {resetByLink&&<form id="reset-password-form" onSubmit={e=>{e.preventDefault();void reset();}}>
      <label htmlFor="reset-new-password">{translate("Новый пароль")}</label>
      <input id="reset-new-password" type="password" autoComplete="new-password" minLength={8} required value={newPassword} onChange={e=>setNewPassword(e.target.value)}/>
      <label htmlFor="reset-repeat-password">{translate("Повторите пароль")}</label>
      <input id="reset-repeat-password" type="password" autoComplete="new-password" minLength={8} required value={repeatPassword} onChange={e=>setRepeatPassword(e.target.value)}/>
      <Button type="submit" disabled={registering}>{translate("Сохранить пароль")}</Button>
      <p role="status">{resetStatus}</p>
      <a href="/">{translate("Вернуться ко входу")}</a>
    </form>}
    {registeringByLink&&<div className="registration-actions">
      {state.googleEnabled&&<Button type="button" className="registration-primary" disabled={registering} onClick={()=>void register()}>{translate("Зарегистрироваться через Google")}</Button>}
      {state.passwordEnabled&&state.emailDeliveryEnabled&&<form id="register-password-form" onSubmit={e=>{e.preventDefault();void registerLocal();}}>
        <label htmlFor="register-name">{translate("Отображаемое имя")}</label>
        <input id="register-name" autoComplete="name" required maxLength={100} value={localName} onChange={e=>setLocalName(e.target.value)}/>
        <label htmlFor="register-email">{translate("Email")}</label>
        <input id="register-email" type="email" autoComplete="email" required maxLength={254} value={localEmail} onChange={e=>setLocalEmail(e.target.value)}/>
        <label htmlFor="register-password">{translate("Пароль")}</label>
        <input id="register-password" type="password" autoComplete="new-password" minLength={8} required value={localPassword} onChange={e=>setLocalPassword(e.target.value)}/>
        <Button type="submit" disabled={registering}>{translate("Зарегистрироваться по email")}</Button>
      </form>}
      {!state.googleEnabled&&!(state.passwordEnabled&&state.emailDeliveryEnabled)&&<p role="alert">{translate("Регистрация недоступна. Обратитесь к администратору.")}</p>}
      <a href="/">{translate("Уже есть аккаунт? Войти")}</a>
      <InlineError>{registrationError}</InlineError>
    </div>}
    <a id="google-login" href="/api/auth/login" hidden={state.mode !== 'google' || !state.googleEnabled || resetByLink}>{registeringByLink?translate("Уже есть аккаунт? Войти через Google"):translate("Войти через Google")}</a>
    <form id="local-login-form" hidden={state.mode !== 'google' || !state.passwordEnabled || registeringByLink || resetByLink} onSubmit={async event => {
      event.preventDefault();
      try {
        const csrf = await getLoginCsrf();
        const response = await fetch('/api/auth/password-login', { method: 'POST', credentials: 'same-origin',
          headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
          body: JSON.stringify({userName:draft, password}) });
        if (response.ok) { location.reload(); return; }
        if (response.status === 400) setCsrfToken('');
        document.getElementById('authentication-error')!.textContent = response.status === 400
          ? translate("Не удалось проверить защиту формы. Повторите вход.") : translate("Неверное имя пользователя или пароль.");
      } catch {
        document.getElementById('authentication-error')!.textContent = translate("Не удалось подключиться к серверу входа.");
      }
    }}>
      <label htmlFor="login-name">{translate("Email или имя пользователя")}</label>
      <input id="login-name" autoComplete="username" value={draft} required onChange={event => setDraft(event.target.value)} />
      <label htmlFor="login-password">{translate("Пароль")}</label>
      <input id="login-password" type="password" autoComplete="current-password" value={password} required onChange={event => setPassword(event.target.value)} />
      <Button type="submit">{translate("Войти")}</Button>
    </form>
    {state.mode==='google'&&state.passwordEnabled&&state.emailDeliveryEnabled&&!registeringByLink&&!resetByLink&&
      <div className="password-recovery">
        <Button aria-expanded={recovering} onClick={()=>setRecovering(!recovering)}>{translate("Забыли пароль?")}</Button>
        {recovering&&<form id="forgot-password-form" onSubmit={async e=>{
          e.preventDefault();setResetStatus('');
          try{const {ok}=await postAuth('request-password-reset',{email:resetEmail.trim()});
            setResetStatus(ok?translate("Если email подтверждён, письмо восстановления будет отправлено."):translate("Не удалось отправить запрос. Повторите попытку."));
          }catch{setResetStatus(translate("Не удалось подключиться к серверу входа."));}
        }}>
          <label htmlFor="reset-email">{translate("Email")}</label>
          <input id="reset-email" type="email" autoComplete="email" required value={resetEmail} onChange={e=>setResetEmail(e.target.value)}/>
          <Button type="submit">{translate("Отправить письмо")}</Button><p role="status">{resetStatus}</p>
        </form>}
      </div>}
    <form id="resend-confirmation-form" hidden={state.mode !== 'google' || !state.passwordEnabled || !state.emailDeliveryEnabled || registeringByLink || resetByLink}
      onSubmit={async event => {
        event.preventDefault();
        setConfirmationStatus('');
        try {
          const csrf = await getLoginCsrf();
          const response = await fetch('/api/auth/resend-confirmation', {
            method: 'POST', credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
            body: JSON.stringify({ email: confirmationEmail.trim() })
          });
          if (response.status === 400) setCsrfToken('');
          setConfirmationStatus(response.ok
            ? translate("Если адрес зарегистрирован и ожидает подтверждения, письмо будет отправлено.")
            : translate("Не удалось отправить запрос. Повторите попытку."));
        } catch {
          setConfirmationStatus(translate("Не удалось подключиться к серверу входа."));
        }
      }}>
      <label htmlFor="confirmation-email">{translate("Повторно отправить письмо подтверждения")}</label>
      <input id="confirmation-email" type="email" autoComplete="email" required
        value={confirmationEmail} onChange={event => setConfirmationEmail(event.target.value)} />
      <Button type="submit">{translate("Отправить письмо")}</Button>
      <p role="status" aria-live="polite">{confirmationStatus}</p>
    </form>
    <form id="authentication-form" autoComplete="off" hidden={state.mode !== 'bearer'} onSubmit={event => {
      event.preventDefault();
      submit(draft.trim());
    }}>
      <label htmlFor="token">{translate("Bearer-токен")}</label>
      <input id="token" type="password" required autoComplete="off" spellCheck={false}
        aria-describedby="token-help" value={draft} onChange={event => setDraft(event.target.value)} />
      <p id="token-help">{translate("Без префикса Bearer. Получение токена находится вне FigVam.")}</p>
      <Button type="submit">{translate("Продолжить")}</Button>
    </form>
  </section>;
}

function AuthenticationView(props: Parameters<typeof Authentication>[0]) {
  return <Authentication key={props.state.reset} {...props}/>;
}
export function createAuthenticationModel() { return createViewModel(AuthenticationView); }

function consumePasswordReset():AuthenticationState['resetPassword'] {
  const params=new URLSearchParams(location.hash.slice(1));
  const userId=params.get('resetUser'), token=params.get('resetToken');
  if(!userId||!token)return null;
  history.replaceState(history.state,'',location.pathname+location.search);
  return {userId,token};
}

export function createAuthenticationView(model: ReturnType<typeof createAuthenticationModel>, submit: (token: string) => void) {
  let state: AuthenticationState = { visible: true, mode: null, error: '', reset: 0,
    googleEnabled: true, passwordEnabled: true, emailDeliveryEnabled: false, developerAuthentication: false,
    resetPassword: consumePasswordReset(),
    developerUserName: '', developerUserPassword: '', invitationCode: consumeRegistrationCode() };
  function update(patch: Partial<AuthenticationState>) {
    state = { ...state, ...patch };
    model.publish({ state, submit });
  }
  update({});
  window.addEventListener('hashchange',()=>{
    const resetParams=new URLSearchParams(location.hash.slice(1));
    if(resetParams.has('resetUser')&&resetParams.has('resetToken')){location.reload();return;}
    const code=consumeRegistrationCode();
    if(code!==null&&state.visible)update({invitationCode:code,error:'',reset:state.reset+1});
  });
  return {
    setMode: (mode: AuthMode) => update({ mode }),
    setMethods: (googleEnabled: boolean, passwordEnabled: boolean, developerAuthentication: boolean,
      developerUserName = '', developerUserPassword = '', emailDeliveryEnabled = false) =>
      update({ googleEnabled, passwordEnabled, developerAuthentication, developerUserName, developerUserPassword, emailDeliveryEnabled }),
    hasPendingReset: () => state.resetPassword!==null,
    setVisible: (visible: boolean) => update(visible ? {visible} : {visible,invitationCode:null,resetPassword:null}),
    setError: (error: string) => update({ error }),
    clearToken: () => update({ reset: state.reset + 1 }),
    focusToken: () => requestAnimationFrame(() => document.getElementById('token')?.focus()),
  };
}
