import { t as translate } from "../../i18n/language";
import { PanelsTopLeft, UsersRound, Plug, UserRound } from 'lucide-react';
import { createViewModel } from '../../app/view-model';
import { Button } from '../../ui/Button';

export type HomeView = 'documents' | 'users' | 'mcp' | 'profile';

function HomeNavigation({admin, profile, selected, onSelect}:{admin:boolean;profile:boolean;selected:HomeView;onSelect:(view:HomeView)=>void}) {
  return <>
      <Button id="home-documents" aria-current={selected === 'documents' ? 'page' : 'false'} onClick={() => onSelect('documents')}>
        <PanelsTopLeft className="home-nav-icon" aria-hidden="true" />{translate("Документы")}</Button>
      <Button id="home-mcp" aria-current={selected === 'mcp' ? 'page' : 'false'} onClick={() => onSelect('mcp')}>
        <Plug className="home-nav-icon" aria-hidden="true" />{translate("MCP-доступ")}</Button>
      <Button id="home-profile" hidden={!profile} aria-current={selected === 'profile' ? 'page' : 'false'} onClick={() => onSelect('profile')}>
        <UserRound className="home-nav-icon" aria-hidden="true" />{translate("Профиль")}</Button>
      <Button id="home-users" hidden={!admin} aria-current={selected === 'users' ? 'page' : 'false'} onClick={() => onSelect('users')}>
        <UsersRound className="home-nav-icon" aria-hidden="true" />{translate("Пользователи")}</Button>
    </>;
}
export function createHomeNavigationModel(){return createViewModel(HomeNavigation);}
export function createHomeNavigation(model: ReturnType<typeof createHomeNavigationModel>, onSelect: (view: HomeView) => void) {
  let admin = false, profile = false;
  let selected: HomeView = 'documents';
  function render(){model.publish({admin,profile,selected,onSelect});}
  render();
  return {
    isAdmin: () => admin,
    setProfile: (value:boolean) => { profile=value; if(!profile&&selected==='profile')selected='documents';render(); },
    setAdmin: (value: boolean) => { admin = value; if (!admin && selected==='users') selected = 'documents'; render(); },
    select: (value: HomeView) => { selected = value; render(); },
  };
}
