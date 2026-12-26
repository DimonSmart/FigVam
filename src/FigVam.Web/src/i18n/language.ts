import { messages as en } from './en';
import { messages as ru } from './ru';
import { messages as es } from './es';

export type ApplicationLanguage = 'en' | 'ru' | 'es';
const catalogs: Record<ApplicationLanguage, Readonly<Record<string, string>>> = { en, ru, es };
const storageKey = 'figvam.applicationLanguage';
const cookieName = 'figvam-language';

export function supportedLanguage(value: string | null | undefined): ApplicationLanguage | undefined {
  const language = value?.toLowerCase().split('-')[0];
  return language === 'en' || language === 'ru' || language === 'es' ? language : undefined;
}

export function readLanguage(): ApplicationLanguage {
  if (typeof window === 'undefined') return 'ru';
  try {
    const saved = supportedLanguage(window.localStorage.getItem(storageKey));
    if (saved) return saved;
  } catch { /* Browser storage is optional. */ }
  try {
    const cookie = document.cookie.split(';').map(part => part.trim()).find(part => part.startsWith(cookieName+'='));
    const saved = supportedLanguage(cookie?.slice(cookieName.length+1));
    if (saved) return saved;
  } catch { /* Cookies can be unavailable in a sandboxed renderer. */ }
  for (const language of navigator.languages ?? [navigator.language]) {
    const supported = supportedLanguage(language);
    if (supported) return supported;
  }
  return 'en';
}

// One UI locale per application lifetime: imperative canvas controllers and
// React views share the same catalog. Switching the language reloads the
// application through its ordinary navigation/unsaved-draft protection.
export const applicationLanguage = readLanguage();

export function initializeApplicationLanguage() {
  document.documentElement.lang = applicationLanguage;
  document.title = t('FigVam — документы');
}

export function chooseApplicationLanguage(language: ApplicationLanguage) {
  if (language === applicationLanguage) return;
  try { window.localStorage.setItem(storageKey,language); } catch { /* Cookie fallback. */ }
  try { document.cookie = `${cookieName}=${language}; Path=/; Max-Age=31536000; SameSite=Lax${location.protocol==='https:'?'; Secure':''}`; } catch { /* Local storage remains available. */ }
  window.location.reload();
}

/** Translate only declared application copy. Interpolated values are always
 * copied verbatim; dataset data, authored node text, IDs and API values never
 * go through the catalog. Source phrases are the stable catalog keys. */
export function translateMessage(language: ApplicationLanguage, source: string, ...args: unknown[]): string {
  const catalog = catalogs[language];
  const message = Object.hasOwn(catalog,source) ? catalog[source]! : source;
  return message.replace(/\{(\d+)\}/g,(match,index:string)=>{
    const i=Number(index);
    return i<args.length?String(args[i]):match;
  });
}
export function t(source: string, ...args: unknown[]): string {
  return translateMessage(applicationLanguage,source,...args);
}
