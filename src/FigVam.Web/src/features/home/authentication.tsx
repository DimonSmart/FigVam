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
  const registeringByLink=state.invitationCode!==null&&state.mode==='google';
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
  return <section id="authentication" aria-labelledby="authentication-title" hidden={!state.visible}>
    <h1 id="authentication-title">{registeringByLink?translate("Регистрация по приглашению"):translate("Вход")}</h1>
    <p id="authentication-help">{registeringByLink?translate("Вас пригласили в FigVam. Для регистрации выберите Google-аккаунт."):state.mode === 'bearer'
      ? translate("Для API-режима введите выданный Bearer-токен. Вход через Google настроен отдельно.")
      : state.developerAuthentication && state.passwordEnabled
        ? state.googleEnabled
          ? translate("Войдите с помощью Google или имени пользователя и пароля. Данные тестового пользователя уже подставлены.")
          : translate("Войдите с помощью имени пользователя и пароля. Данные тестового пользователя уже подставлены.")
      : state.googleEnabled && state.passwordEnabled
        ? translate("Войдите с помощью Google или имени пользователя и пароля.")
        : state.googleEnabled ? translate("Войдите с помощью Google.") : translate("Войдите с помощью имени пользователя и пароля.")}</p>
    <InlineError id="authentication-error">{state.error}</InlineError>
    {registeringByLink&&<div className="registration-actions">
      <Button type="button" className="registration-primary" disabled={registering||!state.googleEnabled} onClick={()=>void register()}>{translate("Зарегистрироваться через Google")}</Button>
      {!state.googleEnabled&&<p role="alert">{translate("Регистрация через Google недоступна на этом сервере.")}</p>}
      <InlineError>{registrationError}</InlineError>
    </div>}
    <a id="google-login" href="/api/auth/login" hidden={state.mode !== 'google' || !state.googleEnabled}>{registeringByLink?translate("Уже есть аккаунт? Войти через Google"):translate("Войти через Google")}</a>
    <form id="local-login-form" hidden={state.mode !== 'google' || !state.passwordEnabled || registeringByLink} onSubmit={async event => {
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
      <label htmlFor="login-name">{translate("Имя пользователя")}</label>
      <input id="login-name" autoComplete="username" value={draft} required onChange={event => setDraft(event.target.value)} />
      <label htmlFor="login-password">{translate("Пароль")}</label>
      <input id="login-password" type="password" autoComplete="current-password" value={password} required onChange={event => setPassword(event.target.value)} />
      <Button type="submit">{translate("Войти")}</Button>
    </form>
    <form id="resend-confirmation-form" hidden={state.mode !== 'google' || !state.passwordEnabled || registeringByLink}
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

export function createAuthenticationView(model: ReturnType<typeof createAuthenticationModel>, submit: (token: string) => void) {
  let state: AuthenticationState = { visible: true, mode: null, error: '', reset: 0,
    googleEnabled: true, passwordEnabled: true, developerAuthentication: false,
    developerUserName: '', developerUserPassword: '', invitationCode: consumeRegistrationCode() };
  function update(patch: Partial<AuthenticationState>) {
    state = { ...state, ...patch };
    model.publish({ state, submit });
  }
  update({});
  window.addEventListener('hashchange',()=>{
    const code=consumeRegistrationCode();
    if(code!==null&&state.visible)update({invitationCode:code,error:'',reset:state.reset+1});
  });
  return {
    setMode: (mode: AuthMode) => update({ mode }),
    setMethods: (googleEnabled: boolean, passwordEnabled: boolean, developerAuthentication: boolean,
      developerUserName = '', developerUserPassword = '') =>
      update({ googleEnabled, passwordEnabled, developerAuthentication, developerUserName, developerUserPassword }),
    setVisible: (visible: boolean) => update(visible ? {visible} : {visible,invitationCode:null}),
    setError: (error: string) => update({ error }),
    clearToken: () => update({ reset: state.reset + 1 }),
    focusToken: () => requestAnimationFrame(() => document.getElementById('token')?.focus()),
  };
}
