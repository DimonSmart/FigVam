import { memo, useLayoutEffect, useRef, useSyncExternalStore } from 'react';
import type { MouseEvent, ReactNode } from 'react';
import type { EditorMenu, MenuId } from '../../app/editor-menu';
import { createViewModel } from '../../app/view-model';
import { flushSync } from 'react-dom';
import { Ellipsis, Pencil } from 'lucide-react';
import { Button } from '../../ui/Button';
import { TextInput } from '../../ui/Inputs';
import { inlineRenameEvents } from '../../ui/inline-rename';
import { IconButton } from '../../ui/IconButton';
import type { PageItem, ScreenItem } from '../../api/document-queries';

export type NavigatorKind = 'page' | 'screen';
export interface RenameDraft { id: string; value: string; original?: string }
interface RowAction { label: string; accessibleLabel: string; destructive?: boolean; run(): void }
interface NavigatorState {
  pages: PageItem[]; screens: ScreenItem[]; selectedPage: string | null; selectedScreen: string | null;
  pageExpanded: boolean; screensOffset: number; canEdit: boolean;
  editingPageName: RenameDraft | null; editingScreenName: RenameDraft | null;
}
interface NavigatorActions {
  menu:EditorMenu;
  isBusy(): boolean;
  selectPage(id: string): void; selectScreen(id: string): void;
  startRename(kind: NavigatorKind, id: string, name: string): void;
  changeDraft(kind: NavigatorKind, value: string): void;
  discardRename(kind: NavigatorKind, id: string): void;
  saveRename(kind: NavigatorKind, id: string, previousName: string, name: string, restoreFocus: boolean): void;
  deletePage(item: PageItem): void; deleteScreen(item: ScreenItem): void; duplicateScreen(item: ScreenItem): void;
}

function RenameForm({ kind, draft, name, actions }: {kind: NavigatorKind; draft: RenameDraft; name: string; actions: NavigatorActions}) {
  const input = useRef<HTMLInputElement>(null);
  const noun = kind === 'page' ? 'страницы' : 'экрана';
  useLayoutEffect(() => { input.current?.focus({ preventScroll: true }); input.current?.select(); }, []);
  const value = draft.value === draft.original ? name : draft.value;
  const discard = () => actions.discardRename(kind, draft.id);
  const commit = (restoreFocus: boolean) => {
    if (actions.isBusy() || !input.current) return;
    const newName = value.trim();
    if (!newName || /[\u0000-\u001f\u007f-\u009f]/.test(newName)) {
      input.current.setCustomValidity('Укажите непустое имя без управляющих символов.');
      input.current.reportValidity();
      return;
    }
    actions.saveRename(kind, draft.id, name, newName, restoreFocus);
  };
  return <form className="navigator-rename-form" onSubmit={event => {event.preventDefault(); commit(true);}}>
    <TextInput ref={input} id={kind + '-name-input'} type="text" required maxLength={256} autoComplete="off"
      aria-label={'Имя ' + noun} value={value} onChange={event => {
        const next = event.currentTarget.value;
        event.currentTarget.setCustomValidity(''); actions.changeDraft(kind, next);
      }} {...inlineRenameEvents(commit, discard)}/>
  </form>;
}

function NavigatorRow({ kind, id, name, canEdit, selected, expanded, label, draft, actions, menuActions, children }: {
  kind: NavigatorKind; id: string; name: string; canEdit: boolean; selected: boolean;
  expanded?: boolean; label: string; draft: RenameDraft | null; actions: NavigatorActions;
  menuActions: RowAction[]; children?: ReactNode;
}) {
  const activeMenu=useSyncExternalStore(actions.menu.subscribe,actions.menu.getSnapshot);
  const menuId:MenuId=`${kind}:${id}`;
  const active=activeMenu===menuId;
  const menu = useRef<HTMLDetailsElement>(null), trigger = useRef<HTMLElement>(null), body = useRef<HTMLDivElement>(null);
  const noun = kind === 'page' ? 'страницу' : 'экран';
  const triggerLabel = kind === 'page' ? 'Действия со страницей' : 'Действия с экраном';
  function position() {
    const m = menu.current, t = trigger.current, b = body.current;
    if (!m?.open || !m.isConnected || !t || !b) return;
    if (!b.matches(':popover-open')) b.showPopover();
    const anchor = t.getBoundingClientRect(), margin = 8, gap = 4;
    const below = Math.max(0, innerHeight - anchor.bottom - gap - margin);
    const above = Math.max(0, anchor.top - gap - margin);
    b.style.maxHeight = '';
    const openAbove = b.offsetHeight > below && above > below;
    b.style.maxHeight = (openAbove ? above : below) + 'px';
    b.style.left = Math.max(margin, Math.min(anchor.right - b.offsetWidth, innerWidth - b.offsetWidth - margin)) + 'px';
    b.style.top = (openAbove ? anchor.top - gap - b.offsetHeight : anchor.bottom + gap) + 'px';
  }
  function hide() {
    const b = body.current;
    if (b?.matches(':popover-open')) b.hidePopover();
  }
  useLayoutEffect(()=>{
    if(!active){hide();return;}
    if(actions.isBusy()||!trigger.current?.getClientRects().length){actions.menu.close(menuId);return;}
    position();
    return hide;
  },[active]);
  function context(event: MouseEvent<HTMLLIElement>) {
    if (!canEdit || !menu.current || !(event.target instanceof Element)
      || event.target.closest('.page-tree-item, .screen-row') !== event.currentTarget
      || event.target.closest('input, summary, .navigator-context-body') || actions.isBusy()) return;
    event.preventDefault(); actions.menu.publish(menuId);
    requestAnimationFrame(()=>body.current?.querySelector<HTMLElement>('input')?.focus({ preventScroll: true }));
  }
  return <li className={kind === 'page' ? 'page-tree-item' : 'screen-row'} onContextMenu={context}>
    {draft?.id === id ? <RenameForm kind={kind} draft={draft} name={name} actions={actions}/> : <>
      <Button className={kind + '-select'} data-page-id={kind === 'page' ? id : undefined}
        data-screen-id={kind === 'screen' ? id : undefined} title={kind === 'screen' ? name : undefined}
        aria-pressed={selected} aria-expanded={kind === 'page' ? expanded : undefined}
        onClick={() => kind === 'page' ? actions.selectPage(id) : actions.selectScreen(id)}>{label}</Button>
      {canEdit && <>
        <IconButton className="navigator-rename-action" icon={Pencil} iconSize={14}
          data-page-rename-id={kind === 'page' ? id : undefined} data-screen-rename-id={kind === 'screen' ? id : undefined}
          title={'Переименовать ' + noun} label={'Переименовать ' + noun + ' «' + name + '»'}
          onClick={() => { if (!actions.isBusy()) actions.startRename(kind, id, name); }}/>
        <details className="navigator-context-menu" ref={menu} data-editor-menu={menuId} open={active}>
          <summary ref={trigger} onClick={event=>{event.preventDefault();if(!actions.isBusy())actions.menu.toggle(menuId);}} title={triggerLabel} aria-label={triggerLabel + ' «' + name + '»'}><Ellipsis size={16} aria-hidden="true"/></summary>
          <div ref={body} className="navigator-context-body" popover="manual">
            {menuActions.map(action => <input key={action.label} type="button" value={action.label}
              aria-label={action.accessibleLabel} className={action.destructive ? 'navigator-danger-action' : undefined}
              onClick={() => { actions.menu.close(menuId); if (!actions.isBusy()) action.run(); }}/>)}
          </div>
        </details>
      </>}
    </>}
    {children}
  </li>;
}

function ScreenList({state, actions, hidden = false}: {state: NavigatorState; actions: NavigatorActions; hidden?: boolean}) {
  return <ul id="screens" aria-label="Экраны выбранной страницы" hidden={hidden}>
    {state.screens.map((item, index) => {
      const name = item.name ?? 'Экран ' + (state.screensOffset + index + 1);
      return <NavigatorRow key={item.id} kind="screen" id={item.id} name={name}
        canEdit={state.canEdit} selected={item.id === state.selectedScreen} draft={state.editingScreenName} actions={actions}
        label={name + ' · ' + item.dimensions.width + ' × ' + item.dimensions.height}
        menuActions={[
          {label:'Переименовать', accessibleLabel:'Переименовать экран', run:()=>actions.startRename('screen', item.id, name)},
          {label:'Дублировать', accessibleLabel:'Дублировать экран «' + name + '»', run:()=>actions.duplicateScreen(item)},
          {label:'Удалить экран', accessibleLabel:'Удалить экран', destructive:true, run:()=>actions.deleteScreen(item)}]}/>;
    })}
  </ul>;
}

const PageRow = memo(function PageRow({item, canEdit, selected, expanded, draft, actions, children}: {
  item: PageItem; canEdit: boolean; selected: boolean; expanded: boolean; draft: RenameDraft | null;
  actions: NavigatorActions; children?: ReactNode;
}) {
  return <NavigatorRow kind="page" id={item.id} name={item.name} label={item.name}
    canEdit={canEdit} selected={selected} expanded={expanded} draft={draft} actions={actions}
    menuActions={[
      {label:'Переименовать', accessibleLabel:'Переименовать страницу', run:()=>actions.startRename('page', item.id, item.name)},
      {label:'Удалить страницу', accessibleLabel:'Удалить страницу', destructive:true, run:()=>actions.deletePage(item)}]}>
    {children}
  </NavigatorRow>;
});

function NavigatorView({state, actions}: {state: NavigatorState; actions: NavigatorActions}) {
  const pages=useRef<HTMLUListElement>(null);
  const menu=useSyncExternalStore(actions.menu.subscribe,actions.menu.getSnapshot);
  const openedAt=useRef(0);
  useLayoutEffect(()=>{openedAt.current=pages.current?.scrollTop??0;},[menu]);
  const nested = state.pageExpanded && state.pages.some(item => item.id === state.selectedPage);
  return <>
    <ul ref={pages} id="pages" aria-label="Страницы и экраны" onScroll={event=>{
      if(event.currentTarget.scrollTop!==openedAt.current)actions.menu.closeRows();
    }}>
      {state.pages.map(item => {
        const selected = item.id === state.selectedPage;
        return <PageRow key={item.id} item={item} canEdit={state.canEdit} selected={selected}
          expanded={selected && state.pageExpanded} draft={state.editingPageName?.id === item.id ? state.editingPageName : null}
          actions={actions}>
          {selected && nested && <ScreenList state={state} actions={actions}/>}
        </PageRow>;
      })}
    </ul>
    {!nested && <ScreenList state={state} actions={actions} hidden/>}
  </>;
}

/** The navigator owns both lists, including the selected page's nested screens. */
export function createDocumentNavigatorModel() { return createViewModel(NavigatorView); }

export function createDocumentNavigator(model: ReturnType<typeof createDocumentNavigatorModel>, actions: NavigatorActions) {
  return {
    // Only explicit immediate focus restoration needs synchronous rendering.
    render(state: NavigatorState, synchronous=false) { const publish=()=>model.publish({state,actions}); if(synchronous)flushSync(publish);else publish(); },
    dispose() { model.clear(); },
  };
}
