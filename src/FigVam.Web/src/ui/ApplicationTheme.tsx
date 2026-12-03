import { createContext, useContext, useState, useSyncExternalStore, type ReactNode } from 'react';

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
  return <ThemeContext.Provider value={{ preference, change }}>
    <span id="application-theme-state" data-theme={effective} hidden/>
    {children}
  </ThemeContext.Provider>;
}

export function ApplicationThemeSelect() {
  const theme = useContext(ThemeContext);
  if (!theme) throw new Error('Missing application theme provider');
  return <label className="application-theme-select">
    <span>Тема приложения</span>
    <select value={theme.preference} onChange={event => {
      const value = event.currentTarget.value;
      if (value === 'Light' || value === 'Dark' || value === 'System') theme.change(value);
    }}>
      <option value="System">Системная</option>
      <option value="Light">Светлая</option>
      <option value="Dark">Тёмная</option>
    </select>
  </label>;
}
