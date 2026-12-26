import { ApplicationLanguageSwitch } from '../../ui/ApplicationLanguage';
import { t as translate } from "../../i18n/language";
import { useSyncExternalStore } from 'react';
import { DocumentCoverSettings } from './document-cover-settings';
import type { ImageLibraryContext } from '../assets/image-library';
import { UsersRound } from 'lucide-react';
import type { ApplicationViews } from '../../app/application-views';
import { ApplicationThemeSwitch } from '../../ui/ApplicationTheme';
import { Button } from '../../ui/Button';

const documentSections=[['general',translate("Общие")],['collaboration',translate("Совместная работа")]] as const;
const applicationSections=[['appearance',translate("Интерфейс")],['account',translate("Учётная запись")]] as const;
export type SettingsSection=(typeof documentSections|typeof applicationSections)[number][0];
export type AccountIdentity={email:string;name:string|null}|'bearer'|null;

export function PresenceShortcut({views,open}:{views:ApplicationViews;open():void}){
  // Cursor updates may arrive frequently. Only the participant count affects this button.
  const count=useSyncExternalStore(views.presence.badge.subscribe,()=>views.presence.badge.getSnapshot()?.participants.length??0);
  if(count<=1)return null;
  return <Button id="status-participants" aria-label={translate("Участников: ")+count} title={translate("Совместная работа")} onClick={open}>
    <UsersRound size={14} aria-hidden="true"/><views.presence.badge.Component/>
  </Button>;
}

export function SettingsWorkspace({active,selected,select,views,accountIdentity,signoutLabel,signOut,assetContext,canEdit}:{
  active:boolean;selected:SettingsSection;select(section:SettingsSection):void;
  views:ApplicationViews;accountIdentity:AccountIdentity;signoutLabel:string;signOut():void;
  assetContext:ImageLibraryContext|null;canEdit:boolean;
}){
  const sections=(entries:readonly (readonly [SettingsSection,string])[])=>entries.map(([key,label])=>
    <Button key={key} id={'settings-section-'+key} aria-pressed={selected===key}
      aria-controls={'settings-panel-'+key} onClick={()=>select(key)}>{label}</Button>);
  return <section id="settings-workspace" className="settings-workspace" role="tabpanel"
      aria-labelledby="document-mode-settings" hidden={!active}>
    <nav className="settings-nav" aria-label={translate("Разделы настроек")}>
      <div className="settings-nav-group"><h2>{translate("Документ")}</h2>{sections(documentSections)}</div>
      <div className="settings-nav-group"><h2>{translate("Приложение")}</h2>{sections(applicationSections)}</div>
    </nav>
    <section id="settings-panel-general" className="settings-panel" aria-labelledby="settings-section-general" hidden={selected!=='general'}>
      <div className="settings-panel-inner">
        {active&&selected==='general'&&assetContext&&<DocumentCoverSettings key={assetContext.scope} context={assetContext} canEdit={canEdit}/>}
      </div>
    </section>
    <section id="settings-panel-collaboration" className="settings-panel" aria-labelledby="settings-section-collaboration" hidden={selected!=='collaboration'}>
      <div className="settings-panel-inner">
        {active&&selected==='collaboration'&&<views.members.Component/>}
        <section className="settings-block" aria-labelledby="presence-title">
          <h2 id="presence-title">{translate("Участники онлайн")}</h2>
          <ul id="presence-list" aria-label={translate("Присутствующие участники")} className="presence-members"><views.presence.list.Component/></ul>
        </section>
        <section className="settings-block" aria-labelledby="presence-preferences-title">
          <h2 id="presence-preferences-title">{translate("Моё присутствие")}</h2>
          <div className="settings-presence-form"><views.presence.settings.Component/></div>
        </section>
      </div>
    </section>
    <section id="settings-panel-appearance" className="settings-panel" aria-labelledby="settings-section-appearance" hidden={selected!=='appearance'}>
      <div className="settings-panel-inner"><section className="settings-block settings-theme" aria-label={translate("Тема приложения")}>
        <h2>{translate("Тема приложения")}</h2>
        <ApplicationThemeSwitch id="application-theme-settings"/>
      </section><section className="settings-block settings-theme" aria-label={translate("Язык интерфейса")}>
        <h2>{translate("Язык интерфейса")}</h2>
        <ApplicationLanguageSwitch id="application-language-settings"/>
        <small>{translate("При смене языка приложение перезагрузится.")}</small>
      </section></div>
    </section>
    <section id="settings-panel-account" className="settings-panel" aria-labelledby="settings-section-account" hidden={selected!=='account'}>
      <div className="settings-panel-inner"><section className="settings-block" aria-label={translate("Учётная запись")}>
        {accountIdentity&&<div className="account-identity">
          {accountIdentity==='bearer'?<span>{translate("Локальный доступ (Bearer)")}</span>:<>
            {accountIdentity.name&&<strong>{accountIdentity.name}</strong>}
            <span>{accountIdentity.email}</span>
          </>}
        </div>}
        <Button id="editor-signout" type="button" onClick={signOut}>{signoutLabel}</Button>
      </section></div>
    </section>
  </section>;
}
