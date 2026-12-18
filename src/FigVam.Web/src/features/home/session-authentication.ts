import type { AuthPolicy } from '../../api/auth-client';
import { requiredRecord, text } from '../../api/decode';

export async function readAuthenticationMode(): Promise<{ mode: 'bearer' | 'google' | 'development'; email?: string; name?: string | null }> {
  const config = await fetch('/api/auth/config', { credentials: 'same-origin', cache: 'no-store' });
  if (!config.ok) throw new Error('Режим аутентификации недоступен.');
  const info = requiredRecord(await config.json());
  if (info.mode !== 'bearer' && info.mode !== 'google' && info.mode !== 'development')
    throw new TypeError('Некорректный режим аутентификации.');
  if (info.mode === 'development') {
    if (typeof info.email !== 'string') throw new TypeError('Некорректные данные симулируемого пользователя.');
    return { mode: 'development', email: info.email,
      name: typeof info.name === 'string' ? info.name.trim() || null : null };
  }
  return { mode: info.mode };
}

export async function restoreGoogleSession(): Promise<{ csrfToken: string; admin: boolean; email: string; name: string | null } | null> {
  const response = await fetch('/api/auth/session', { credentials: 'same-origin', cache: 'no-store' });
  if (!response.ok) throw new Error('Не удалось восстановить сессию.');
  const session = requiredRecord(await response.json());
  if (session.authenticated !== true) return null;
  return { csrfToken: text(session.csrfToken), admin: session.admin === true,
    email: text(session.email), name: typeof session.name === 'string' ? session.name.trim() || null : null };
}

export async function logoutGoogleSession(auth: AuthPolicy, signal: AbortSignal): Promise<void> {
  const response = await fetch('/api/auth/logout', { method: 'POST', signal, cache: 'no-store',
    credentials: 'same-origin', redirect: 'error', headers: auth.authHeaders('', 'POST') });
  if (!response.ok) throw new Error('Не удалось завершить серверную сессию.');
}

export function isValidBearerToken(value: string): boolean {
  return !!value && !/\s/.test(value);
}
