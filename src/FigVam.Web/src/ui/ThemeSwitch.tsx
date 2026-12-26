import { t as translate } from "../i18n/language";
import { Monitor, Moon, Sun } from 'lucide-react';
import { Button } from './Button';
import type { Theme } from '../core/tokens/token-model';

export function ThemeSwitch({id, label, theme, onChange, system, showLabels=false}:{id:string;label:string;theme:Theme;onChange(theme:Theme):void;system?:{selected:boolean;onSelect():void};showLabels?:boolean}) {
  return <div id={id} className={'theme-segments'+(showLabels?' theme-segments-labelled':'')} role="group" aria-label={label}>
    <Button type="button" data-theme="Light" aria-pressed={!system?.selected&&theme==='Light'} onClick={()=>onChange('Light')} aria-label={translate("Светлая тема")} title={translate("Светлая тема (Light)")}>
      <Sun size={18} strokeWidth={1.8} aria-hidden="true"/>{showLabels&&<span>{translate("Светлая")}</span>}
    </Button>
    <Button type="button" data-theme="Dark" aria-pressed={!system?.selected&&theme==='Dark'} onClick={()=>onChange('Dark')} aria-label={translate("Тёмная тема")} title={translate("Тёмная тема (Dark)")}>
      <Moon size={18} strokeWidth={1.8} aria-hidden="true"/>{showLabels&&<span>{translate("Тёмная")}</span>}
    </Button>
    {system&&<Button type="button" data-theme="System" aria-pressed={system.selected} onClick={system.onSelect} aria-label={translate("Системная тема")} title={translate("Системная тема")}>
      <Monitor size={18} strokeWidth={1.8} aria-hidden="true"/>{showLabels&&<span>{translate("Системная")}</span>}
    </Button>}
  </div>;
}
