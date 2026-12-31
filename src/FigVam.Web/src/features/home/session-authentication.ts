import { t as translate } from "../../i18n/language";
import type { AuthPolicy } from '../../api/auth-client';
import { requiredRecord, text } from '../../api/decode';

export async function readAuthenticationMode(): Promise<{ mode: 'bearer' | 'google'; googleEnabled: boolean; passwordEnabled: boolean; emailDeliveryEnabled: boolean; developerAuthentication: boolean; developerUserName: string; developerUserPassword: string }> {
  const config = await fetch('/api/auth/config', { credentials: 'same-origin', cache: 'no-store' });
  if (!config.ok) throw new Error(translate("Режим аутентификации недоступен."));
  const info = requiredRecord(await config.json());
  if (info.mode !== 'bearer' && info.mode !== 'google') throw new TypeError(translate("Некорректный режим аутентификации."));
  return { mode: info.mode, googleEnabled: info.googleEnabled !== false,
    passwordEnabled: info.passwordEnabled !== false,
    emailDeliveryEnabled: info.emailDeliveryEnabled === true,
    developerAuthentication: info.developerAuthentication === true,
    developerUserName: typeof info.developerUserName === 'string' ? text(info.developerUserName) : '',
    developerUserPassword: typeof info.developerUserPassword === 'string' ? text(info.developerUserPassword) : '' };
}

export async function restoreGoogleSession(): Promise<{ csrfToken: string; admin: boolean; email: string; name: string | null } | null> {
  const response = await fetch('/api/auth/session', { credentials: 'same-origin', cache: 'no-store' });
  if (!response.ok) throw new Error(translate("Не удалось восстановить сессию."));
  const session = requiredRecord(await response.json());
  if (session.authenticated !== true) return null;
  return { csrfToken: text(session.csrfToken), admin: session.admin === true,
    email: text(session.email), name: typeof session.name === 'string' ? session.name.trim() || null : null };
}

export async function logoutGoogleSession(auth: AuthPolicy, signal: AbortSignal): Promise<void> {
  const response = await fetch('/api/auth/logout', { method: 'POST', signal, cache: 'no-store',
    credentials: 'same-origin', redirect: 'error', headers: auth.authHeaders('', 'POST') });
  if (!response.ok) throw new Error(translate("Не удалось завершить серверную сессию."));
}

export function isValidBearerToken(value: string): boolean {
  return !!value && !/\s/.test(value);
}
