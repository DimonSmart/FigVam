import { t as translate } from "../i18n/language";
import { createContext, useContext, useState, useSyncExternalStore, type ReactNode } from 'react';
import { ThemeSwitch } from './ThemeSwitch';
import type { Theme } from '../core/tokens/token-model';

export type ApplicationThemePreference = 'Light' | 'Dark' | 'System';
const storageKey = 'figvam.applicationTheme';
const darkQuery = '(prefers-color-scheme: dark)';

function readPreference(): ApplicationThemePreference {
  try {
    const value = window.localStorage.getItem(storageKey);
    if (value === 'Light' || value === 'Dark' || value === 'System') return value;
  } catch { /* Storage may be disabled. */ }
  return 'System';
}

function subscribeSystem(onChange: () => void) {
  const media = window.matchMedia(darkQuery);
  media.addEventListener('change', onChange);
  return () => media.removeEventListener('change', onChange);
}
function systemIsDark() { return window.matchMedia(darkQuery).matches; }

const ThemeContext = createContext<{
  preference: ApplicationThemePreference;
  effective: Theme;
  change: (value: ApplicationThemePreference) => void;
} | null>(null);

export function ApplicationThemeProvider({ children }: { children: ReactNode }) {
  const [preference, setPreference] = useState(readPreference);
  const dark = useSyncExternalStore(subscribeSystem, systemIsDark);
  const effective = preference === 'System' ? (dark ? 'Dark' : 'Light') : preference;
  function change(value: ApplicationThemePreference) {
    setPreference(value);
    try { window.localStorage.setItem(storageKey, value); } catch { /* Keep the session choice. */ }
  }
  return <ThemeContext.Provider value={{ preference, effective, change }}>
    <span id="application-theme-state" data-theme={effective} hidden/>
    {children}
  </ThemeContext.Provider>;
}

export function ApplicationThemeSwitch({ id, showLabels=false }: { id: string; showLabels?:boolean }) {
  const theme = useContext(ThemeContext);
  if (!theme) throw new Error('Missing application theme provider');
  return <ThemeSwitch id={id} label={translate("Тема приложения")} theme={theme.effective} onChange={theme.change} showLabels={showLabels} system={{selected:theme.preference==='System',onSelect:()=>theme.change('System')}} />;
}
