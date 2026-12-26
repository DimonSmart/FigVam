import { Languages } from 'lucide-react';
import { applicationLanguage, chooseApplicationLanguage, t, type ApplicationLanguage } from '../i18n/language';

export function ApplicationLanguageSwitch({ id }: { id: string }) {
  return <label className="application-language" title={t('Язык интерфейса')}>
    <Languages size={17} aria-hidden="true"/>
    <select id={id} aria-label={t('Язык интерфейса')} value={applicationLanguage}
      onChange={event=>chooseApplicationLanguage(event.currentTarget.value as ApplicationLanguage)}>
      <option value="en" lang="en">English</option>
      <option value="ru" lang="ru">Русский</option>
      <option value="es" lang="es">Español</option>
    </select>
  </label>;
}
