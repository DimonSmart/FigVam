import { t as translate } from "../i18n/language";
import { Moon, Sun } from 'lucide-react';
import { Button } from './Button';
import type { Theme } from '../core/tokens/token-model';

export function ThemeSwitch({id, label, theme, onChange}:{id:string;label:string;theme:Theme;onChange(theme:Theme):void}) {
  return <div id={id} className="theme-segments" role="group" aria-label={label}>
    <Button type="button" data-theme="Light" aria-pressed={theme==='Light'} onClick={()=>onChange('Light')} aria-label={translate("Светлая тема")} title={translate("Светлая тема (Light)")}>
      <Sun size={18} strokeWidth={1.8} aria-hidden="true"/>
    </Button>
    <Button type="button" data-theme="Dark" aria-pressed={theme==='Dark'} onClick={()=>onChange('Dark')} aria-label={translate("Тёмная тема")} title={translate("Тёмная тема (Dark)")}>
      <Moon size={18} strokeWidth={1.8} aria-hidden="true"/>
    </Button>
  </div>;
}
