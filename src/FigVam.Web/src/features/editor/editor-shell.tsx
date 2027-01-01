import { t as translate } from "../../i18n/language";
import { GuidedWorkspace, type GuidedActions } from '../guided/guided-workspace';
import { ComponentPropertyPickerContext,type ComponentPropertyPicker } from './component-property-picker';
import { ComponentInspectorContext } from '../components/component-inspector-context';
import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type KeyboardEvent as ReactKeyboardEvent, type ComponentProps, type CSSProperties } from 'react';
import { Crosshair, ChevronRight, Grid3X3, Grid2X2Check, Database, Magnet, ArrowLeftToLine, Eye, EyeOff, MoveHorizontal, MoveVertical, Minus, Plus, Scan, MousePointer2, SlidersHorizontal, Play, type LucideIcon } from 'lucide-react';
import { StyleNavigationContext } from '../styles/style-navigation';
import { FontLibrary } from '../assets/font-library';
import { ImageLibrary, type ImageLibraryContext } from '../assets/image-library';
import { IconButton } from '../../ui/IconButton';
import { DockingSurface } from '../../ui/DockableToolbar';
import type { GuideAxis, GridSettings } from '../../canvas/visual-geometry';
import { createEditorMenu, type MenuId } from '../../app/editor-menu';
import { createPanelStore } from '../../app/panel-store';
import { canEditDocument, NEW_SCREEN_MINIMUM_DIMENSION, NEW_SCREEN_DIMENSION_ERROR, parseNewScreenDimension, type DocumentShellModel, type DeletionViewModel } from '../../app/document-shell-state';
import type { ApplicationViews } from '../../app/application-views';
import { DrawingTools, type DrawingToolKind } from './drawing-tools';
import { Button } from '../../ui/Button';
import { useWorkspacePanels } from './workspace-panels';
import { WorkspaceDivider } from './workspace-divider';
import { EditorStorageIndicator, type StorageControls } from '../home/storage-usage';
import { StatusBar } from '../../ui/StatusBar';
import { SettingsWorkspace, PresenceShortcut, type SettingsSection } from './settings-workspace';
import { ScreenVariantManagementContext } from './screen-variants';
import { ThemeSwitch } from '../../ui/ThemeSwitch';
import { RenderFeedback } from './render-feedback';
import type { CanvasChrome } from '../../app/canvas-chrome';
import type { PreviewChrome } from '../../app/preview-chrome';
import type { Theme } from '../../core/tokens/token-model';
import { TextInput } from '../../ui/Inputs';
import { SizeEditorFields, SizeNumberField, SizePresetChoices, screenSizePresets } from '../../ui/SizeEditor';
import { Menu } from '@base-ui/react/menu';
import { Popover } from '@base-ui/react/popover';
import { DocumentSearchPanel, type SearchActions } from './document-search';
import { inlineRenameEvents } from '../../ui/inline-rename';
import { History, Pencil, Download, Info, Search, X, ChevronDown, ArrowLeft, CircleAlert, Check, Link2, Unlink2, Circle, Square, Trash2 } from 'lucide-react';

const libraryTabs=[['styles',translate("Стили")],['tokens',translate("Токены")],['images',translate("Изображения")],['fonts',translate("Шрифты")]] as const;
type LibraryTab=typeof libraryTabs[number][0];
export type DocumentMode = 'editor' | 'library' | 'datasets' | 'guided' | 'settings';
const documentModes = [['editor',translate("Редактор")],['library',translate("Библиотека")],['datasets',translate("Датасеты")],['guided',translate("Сценарии")],['settings',translate("Настройки")]] as const;
interface ShellActions {
  guided:GuidedActions;
  documentSearch:SearchActions;
  previewChrome:PreviewChrome;
  canvasChrome:CanvasChrome;zoomIn():void;zoomOut():void;fitCanvas():void;actualSize():void;setGrid(next:Partial<GridSettings>):void;setShowDataPreview?(next:boolean):void;setShowPresenceCursors?(value:boolean):void;addGuide(axis:GuideAxis):void;
  previewComparisonSession?():import("./preview-comparison").ComparisonSession|null;
  openPreview():void;closePreview():void;openDataset?(id:string):void;configurePlayground?(patch:Partial<import('../../api/schema.generated').components['schemas']['ComponentPlaygroundStart']>):void;restorePlayground?():void;refreshPlaygroundSource?():void;loadPlaygroundChoices?(kind:'components'|'datasets'):void;loadPlaygroundFixture?(datasetId:string):Promise<string>;clearPlaygroundJournal?():void;duplicatePlayground?():void;activateComparison?():void;closeComparison?():void;changePlaygroundEnvironment?(patch:{zoom?:number|'Fit';background?:string}):void;setPlaygroundVariable?(id:string,value:import('../../api/schema.generated').components['schemas']['PrototypeValue'],item?:import('../../api/schema.generated').components['schemas']['PreviewCollectionAddress'],surface?:string):void;setPlaygroundInspectState?(states:import('../../api/schema.generated').components['schemas']['ControlPartStateOverride'][]|null,control?:import('../../api/schema.generated').components['schemas']['ControlPartStateOverride']|null,variant?:string|null):void;selectPlaygroundRuntimeTarget?(id:string):void;selectPlaygroundSlot?(id:string):void;inspectPreview(open:boolean,surface?:string,offset?:number):void;inspectCollections(open:boolean,repeater?:string,item?:string,offset?:number):void;changeCollection(repeater:string,event:'SetCollectionView'|'SelectCollectionItem'|'SelectAllCollectionItems',value:string|null):void;changePreviewTheme(theme:Theme):void;changePreviewMode?(mode:import('../../canvas/preview-presentation').PreviewPresentationMode):void;changeResponsiveWidth?(width:import('../../canvas/preview-presentation').ResponsiveWidth):void;resetPreview():void;previewBack():void;retryRender():void;
  beforePrototypeLeave(resume:()=>void):boolean;
  navigateStyle(id:string):void;
  addTool(kind:DrawingToolKind):boolean;
  exitPathEditor():void;
  pathAction(action:import('../../canvas/path-editor').PathEditingAction):void;
  canInsertImage?():boolean;
  insertImage?(id:string):boolean;
  leaveAuthoring?():void;
  setAuthoringSample?(index:number):void;
  createPage():void;
  document:DocumentShellModel;
  deletion:DeletionViewModel;
  renameDocument(retry?:boolean):void;
  retryDeletion():void;
  createScreen():void;
  refreshPages():void;
  storage:StorageControls;
}
export function createEditorShell(actions:ShellActions) {
  const drawingTools=createPanelStore<readonly string[]>([]);
  const componentLibraryIntent=createPanelStore(0);
  const inspectorTarget=createPanelStore<'layer'|'component'>('layer');
  const assetContext=createPanelStore<ImageLibraryContext|null>(null);
  const librarySection=createPanelStore<LibraryTab>('styles');
  const settingsSection=createPanelStore<SettingsSection>('general');
  const mode=createPanelStore<DocumentMode>('editor'),rightTab=createPanelStore<RightTab>('design'),menu=createEditorMenu(),documentPanel=createPanelStore<'rename'|'history'|'details'|'search'|null>(null);
  return {...actions, componentLibraryIntent, inspectorTarget, drawingTools, assetContext, librarySection, settingsSection, mode,rightTab,menu,documentPanel, showEditor:()=>mode.publish('editor'), showDatasets:()=>mode.publish('datasets'),
    setDrawingTools(available:readonly string[]){
      const current=drawingTools.getSnapshot();
      if(current.length!==available.length||current.some((kind,index)=>kind!==available[index]))drawingTools.publish(available);
    }
  };
}
export type EditorShellController=ReturnType<typeof createEditorShell>;
const leftTabs=[['layers',translate("Слои")],['components',translate("Компоненты")]] as const;
const rightTabs=[['design',translate("Дизайн")],['prototype',translate("Взаимодействия")]] as const;
type LeftTab=typeof leftTabs[number][0];
type RightTab=typeof rightTabs[number][0];
function TabBar<K extends string>({entries,label,selected,select}:{entries:readonly (readonly [K,string])[];label:string;selected:K;select(key:K,focus?:boolean):void}){
  function onKeyDown(event:ReactKeyboardEvent<HTMLDivElement>){
    if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;
    const active=entries.findIndex(([key])=>event.target instanceof HTMLElement&&event.target.id==='tab-'+key);
    if(active<0)return;
    const next=event.key==='Home'?0:event.key==='End'?entries.length-1:(active+(event.key==='ArrowRight'?1:-1)+entries.length)%entries.length;
    const entry=entries[next];event.preventDefault();if(entry)select(entry[0],true);
  }
  return <div className="editor-tabs" role="tablist" aria-label={label} onKeyDown={onKeyDown}>
    {entries.map(([id,name])=><Button key={id} id={'tab-'+id} className="editor-tab" role="tab" aria-controls={'shell-'+id} aria-selected={id===selected} tabIndex={id===selected?0:-1} onClick={()=>select(id)}>{name}</Button>)}
  </div>;
}
function clampSplit(value:number){return Math.round(Math.min(72,Math.max(22,value)));}

function TokenWorkspace({active,views}:{active:boolean;views:ApplicationViews}){
  useEffect(()=>{const menu=document.getElementById('token-menu');if(!active&&menu?.matches(':popover-open'))menu.hidePopover();},[active]);
  return (
    <section id="token-workspace" className="token-workspace" aria-label={translate("Токены")} hidden={!active}>
      <views.tokens.panel.Component/>
    </section>
  );
}
function CanvasHint({shell}:{shell:EditorShellController}){const state=useSyncExternalStore(shell.canvasChrome.subscribe,shell.canvasChrome.getSnapshot);return <p id="canvas-edit-hint" role="status" title={state.hint}>{state.hint}</p>;}
function CanvasSetting({icon: Icon,label,...props}:ComponentProps<typeof Button>&{icon:LucideIcon;label:string}){
  return <Button className="canvas-setting" title={label} aria-label={label} {...props}><Icon size={15} aria-hidden="true"/>{label}</Button>;
}
function PreviewAction({shell,unavailable}:{shell:EditorShellController;unavailable?:string}){
  return <><IconButton id="open-preview" icon={Play} label="Preview" title={unavailable??translate("Предпросмотр")}
    disabled={!!unavailable} aria-describedby={unavailable?'preview-unavailable-reason':undefined} onClick={shell.openPreview}/>
    {unavailable&&<span className="visually-hidden" id="preview-unavailable-reason">{unavailable}</span>}</>;
}
function CanvasToolbar({shell,theme,previewUnavailable,active}:{shell:EditorShellController;theme:Theme;previewUnavailable?:string;active:boolean}){
  const state=useSyncExternalStore(shell.canvasChrome.subscribe,shell.canvasChrome.getSnapshot);
  return <div className="viewport-controls" role="group" aria-label={translate("Управление холстом")} aria-describedby="canvas-selection">
    <p id="canvas-selection" className="visually-hidden">{state.caption}</p>
    <div className="canvas-zoom-controls" role="group" aria-label={translate("Масштабирование")}>
      <div className="canvas-zoom-segments">
        <IconButton id="zoom-out" icon={Minus} label={translate("Уменьшить")} disabled={!state.available} onClick={shell.zoomOut}/>
        <output id="zoom-level" aria-label={translate("Масштаб")} title={state.caption?translate("Текущий масштаб · ")+state.caption:translate("Текущий масштаб")}>{state.zoomPercent+'%'}</output>
        <IconButton id="zoom-in" icon={Plus} label={translate("Увеличить")} disabled={!state.available} onClick={shell.zoomIn}/>
      </div>
      <IconButton id="fit-screen" icon={Scan} label={translate("Вместить экран")} title={translate("Вместить экран в холст")} disabled={!state.available} onClick={shell.fitCanvas}/>
      <Button id="actual-size" title={translate("Исходный масштаб (100%)")} disabled={!state.available} onClick={shell.actualSize}>100%</Button>
    </div>
    <div className="canvas-view-toggles" role="group" aria-label={translate("Сетка и привязка")}>
      <IconButton id="grid-visible" icon={Grid3X3} label={translate("Показать сетку")} aria-pressed={state.grid.visible} disabled={!state.available} onClick={()=>shell.setGrid({visible:!state.grid.visible})}/>
      <IconButton id="snap-objects" icon={Magnet} label={translate("Привязка к объектам")} aria-pressed={state.grid.snapObjects} disabled={!state.available} onClick={()=>shell.setGrid({snapObjects:!state.grid.snapObjects})}/>
      <IconButton id="snap-grid" icon={Grid2X2Check} label={translate("Привязка к сетке")} aria-pressed={state.grid.snap} disabled={!state.available} onClick={()=>shell.setGrid({snap:!state.grid.snap})}/>
    </div>
    <Popover.Root>
      <Popover.Trigger id="canvas-view-trigger" className="canvas-view-trigger" type="button" aria-label={translate("Вид")} title={translate("Настройки вида холста")}><SlidersHorizontal size={16} aria-hidden="true"/></Popover.Trigger>
      <Popover.Portal>
        <Popover.Positioner positionMethod="fixed" side="top" align="end" sideOffset={6} collisionPadding={8} className="canvas-view-positioner">
          <Popover.Popup className="canvas-view-popup" aria-label={translate("Настройки вида холста")}>
            <section aria-labelledby="canvas-grid-heading">
              <h3 id="canvas-grid-heading">{translate("Сетка")}</h3>
              <label className="canvas-setting">{translate("Шаг сетки")}<select id="grid-step" title={translate("Шаг сетки")} value={state.grid.step} disabled={!state.available} onChange={event=>shell.setGrid({step:Number(event.currentTarget.value)})}>{[5,10,20,25,50,100].map(step=><option key={step} value={step}>{step}</option>)}</select>
              </label>
            </section>
            <section role="group" aria-labelledby="canvas-snap-heading">
              <h3 id="canvas-snap-heading">{translate("Привязка")}</h3>
              <CanvasSetting id="snap-guides" icon={ArrowLeftToLine} label={translate("Привязка к направляющим")} aria-pressed={state.grid.snapGuides!==false} disabled={!state.available} onClick={()=>shell.setGrid({snapGuides:state.grid.snapGuides===false})}/>
            </section>
            <section aria-labelledby="canvas-guides-heading">
              <h3 id="canvas-guides-heading">{translate("Направляющие")}</h3>
              <CanvasSetting id="guides-visible" icon={state.grid.guidesVisible!==false?Eye:EyeOff} label={translate("Показать направляющие")} aria-pressed={state.grid.guidesVisible!==false} disabled={!state.available} onClick={()=>shell.setGrid({guidesVisible:state.grid.guidesVisible===false})}/>
              <CanvasSetting id="guide-vertical" icon={MoveHorizontal} label={translate("Добавить вертикальную направляющую")} disabled={!state.canEditGuides} onClick={()=>shell.addGuide('x')}/>
              <CanvasSetting id="guide-horizontal" icon={MoveVertical} label={translate("Добавить горизонтальную направляющую")} disabled={!state.canEditGuides} onClick={()=>shell.addGuide('y')}/>
            </section>
            <section aria-labelledby="canvas-display-heading">
              <h3 id="canvas-display-heading">{translate("Отображение")}</h3>
              <CanvasSetting id="show-data-preview" icon={Database} label={translate("Показать данные на холсте")} aria-pressed={state.showDataPreview!==false} disabled={!state.available||!!state.authoring} onClick={()=>shell.setShowDataPreview?.(state.showDataPreview===false)}/>
              <CanvasSetting id="show-presence-cursors" icon={MousePointer2} label={translate("Курсоры участников")} aria-pressed={state.showPresenceCursors!==false} onClick={()=>shell.setShowPresenceCursors?.(state.showPresenceCursors===false)}/>
              <div className="canvas-setting canvas-theme-setting">{translate("Тема документа ")}<ThemeSwitch id="design-theme" label={translate("Тема документа")} theme={theme} onChange={shell.changePreviewTheme}/></div>
            </section>
          </Popover.Popup>
        </Popover.Positioner>
      </Popover.Portal>
    </Popover.Root>
    {active&&<PreviewAction shell={shell} unavailable={previewUnavailable}/>}
  </div>;
}
export function EditorShell({shell,views,active}:{shell:EditorShellController;views:ApplicationViews;active:boolean}){
  const state=useSyncExternalStore(shell.document.subscribe,shell.document.getSnapshot);
  const authoring=useSyncExternalStore(shell.canvasChrome.subscribe,shell.canvasChrome.getSnapshot).authoring;
  const activeMenu=useSyncExternalStore(shell.menu.subscribe,shell.menu.getSnapshot);
  function menuClick(id:MenuId){return (event:React.MouseEvent)=>{event.preventDefault();shell.menu.toggle(id);};}
  const preview=useSyncExternalStore(shell.previewChrome.subscribe,shell.previewChrome.getSnapshot);
  const previewUnavailable=authoring?translate("Завершите редактирование компонента, чтобы открыть Preview.")
    : !preview.available?translate("Создайте или выберите экран, чтобы открыть Preview."):undefined;
  const documentPanel=useSyncExternalStore(shell.documentPanel.subscribe,shell.documentPanel.getSnapshot);
  function openDocumentPanel(panel:'rename'|'history'|'details'|'search'){shell.menu.publish(null);shell.documentPanel.publish(panel);}
  function closeDocumentPanel(){shell.documentPanel.publish(null);requestAnimationFrame(()=>document.getElementById('file-menu-trigger')?.focus());}
  function cancelRename(){const current=shell.document.getSnapshot();if(!current.renameBusy&&!current.renameRetry)shell.document.patch({renameName:current.title,renameError:''});closeDocumentPanel();}
  useLayoutEffect(()=>{
    const id=documentPanel==='rename'?'rename-document-name':documentPanel==='history'?'close-version-history':documentPanel==='details'?'close-document-details':documentPanel==='search'?'document-search-query':null;
    if(id)document.getElementById(id)?.focus();
  },[documentPanel]);
  useEffect(()=>{if(documentPanel==='rename'&&(!canEditDocument(state.role)||state.quotaReadOnly))shell.documentPanel.publish(null);},[documentPanel,state.role,state.quotaReadOnly,shell]);
  const canEdit=canEditDocument(state.role)&&!state.quotaReadOnly;
  const connectionLabel=state.connectionState==='connected'?translate("Подключено"):state.connectionState==='recovering'?translate("Восстановление соединения"):state.connectionState==='offline'?translate("Связь прервана"):state.connectionState==='idle'?'':translate("Соединение…");
  const documentRole=state.role==='Owner'?translate("Владелец"):state.role==='Editor'?translate("Редактор"):state.role==='Viewer'?translate("Просмотр"):state.role;
  const availableTools=useSyncExternalStore(shell.drawingTools.subscribe,shell.drawingTools.getSnapshot);
  const pathEditing=useSyncExternalStore(shell.canvasChrome.subscribe,shell.canvasChrome.getSnapshot).pathEditing;
  const [leftTab,setLeftTab]=useState<LeftTab>('layers');
  useEffect(()=>{if(authoring){setLeftTab('layers');shell.inspectorTarget.publish('layer');}},[authoring?.rootId,shell]);
  const libraryIntent=useSyncExternalStore(shell.componentLibraryIntent.subscribe,shell.componentLibraryIntent.getSnapshot);
  const inspectorTarget=useSyncExternalStore(shell.inspectorTarget.subscribe,shell.inspectorTarget.getSnapshot);
  const componentInspector=leftTab==='components'&&inspectorTarget==='component';
  const rightTab=useSyncExternalStore(shell.rightTab.subscribe,shell.rightTab.getSnapshot),setRightTab=shell.rightTab.publish;
  const mode=useSyncExternalStore(shell.mode.subscribe,shell.mode.getSnapshot);
  const settingsSection=useSyncExternalStore(shell.settingsSection.subscribe,shell.settingsSection.getSnapshot);
  const variant=useSyncExternalStore(views.screenVariants.subscribe,views.screenVariants.getSnapshot);
  const inspectorSelection=useSyncExternalStore(views.propertyFields.inspectorPanel.subscribe,()=>views.propertyFields.inspectorPanel.getSnapshot()?.selectionKey);
  const designInspector=useRef<HTMLDivElement>(null);
  useLayoutEffect(()=>{if(designInspector.current)designInspector.current.scrollTop=0;},[inspectorSelection]);
  const selectedScreenOnly=useSyncExternalStore(views.screenResize.subscribe,()=>views.screenResize.getSnapshot()?.visible===true);
  const [propertyPicker,setPropertyPicker]=useState<ComponentPropertyPicker|null>(null);
  const pickPropertyLayer=authoring&&mode==='editor'&&!preview.active?propertyPicker:null;
  useEffect(()=>{if(propertyPicker&&!pickPropertyLayer)propertyPicker.cancel();},[propertyPicker,pickPropertyLayer]);

  const librarySection=useSyncExternalStore(shell.librarySection.subscribe,shell.librarySection.getSnapshot);
  const assetContext=useSyncExternalStore(shell.assetContext.subscribe,shell.assetContext.getSnapshot);
  const panels=useWorkspacePanels();
  const {left:leftCollapsed,right:rightCollapsed}=panels.collapsed;
  const variantInInspector=state.hasScreen&&!authoring&&selectedScreenOnly&&!rightCollapsed&&rightTab==='design'&&!componentInspector;
  const setRightCollapsed=(value:boolean)=>panels.setCollapsed('right',value);
  const [split,setSplit]=useState(42);
  const dragging=useRef(false),layersPage=useRef<HTMLDivElement>(null);
  const screenWidth=useRef<HTMLInputElement>(null),screenHeight=useRef<HTMLInputElement>(null);
  const [screenSubmitAttempted,setScreenSubmitAttempted]=useState(false);
  useEffect(()=>{if(activeMenu!=='screen-create')setScreenSubmitAttempted(false);},[activeMenu]);
  const invalidScreenWidth=parseNewScreenDimension(state.screenWidth)===null,invalidScreenHeight=parseNewScreenDimension(state.screenHeight)===null;
  const showScreenDimensionError=screenSubmitAttempted&&(invalidScreenWidth||invalidScreenHeight);
  const [palettePosition,setPalettePosition]=useState<{left:number;top:number;maxHeight:number}>();
  const screenMenu=useRef<HTMLDetailsElement>(null),screenMenuBody=useRef<HTMLDivElement>(null),navigatorToolbar=useRef<HTMLDivElement>(null),paletteMenu=useRef<HTMLDetailsElement>(null),palettePopup=useRef<HTMLDivElement>(null);
  function focusTab(key:string){requestAnimationFrame(()=>document.getElementById('tab-'+key)?.focus());}
  function focusComponentInspector(select:()=>void,fromRow=true){
    const apply=()=>{
      setLeftTab('components');setRightTab('design');shell.inspectorTarget.publish('component');
      if(fromRow||!panels.drawer)setRightCollapsed(false);
      select();
    };
    if(rightTab==='prototype'&&!componentInspector&&!shell.beforePrototypeLeave(apply))return;
    apply();
  }
  useEffect(()=>{if(libraryIntent){setLeftTab('components');setRightTab('design');shell.inspectorTarget.publish('component');setRightCollapsed(false);}},[libraryIntent,shell,setRightTab]);
  function selectLeft(key:LeftTab,focus=false){
    if(key==='components'){focusComponentInspector(()=>{if(focus)focusTab(key);},false);return;}
    setLeftTab(key);shell.inspectorTarget.publish('layer');if(focus)focusTab(key);
  }
  function selectRight(key:RightTab,focus=false){
    const apply=()=>{setRightTab(key);if(focus)focusTab(key);};
    if(rightTab==='prototype'&&key!=='prototype'&&!shell.beforePrototypeLeave(apply))return;
    apply();
  }
  function selectMode(next:DocumentMode,focus=false){
    const apply=()=>{if(mode!==next)shell.menu.publish(null);shell.mode.publish(next);if(focus)requestAnimationFrame(()=>document.getElementById('document-mode-'+next)?.focus());};
    if(next!=='editor'&&mode==='editor'&&rightTab==='prototype'&&!shell.beforePrototypeLeave(apply))return;
    apply();
  }
  function openSettings(section:SettingsSection){shell.settingsSection.publish(section);selectMode('settings');}
  function modeKeyDown(event:ReactKeyboardEvent<HTMLDivElement>){
    if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;
    const index=documentModes.findIndex(([id])=>event.target instanceof HTMLElement&&event.target.id==='document-mode-'+id);
    if(index<0)return;
    const next=event.key==='Home'?0:event.key==='End'?documentModes.length-1:(index+(event.key==='ArrowRight'?1:-1)+documentModes.length)%documentModes.length;
    const entry=documentModes[next];event.preventDefault();if(entry)selectMode(entry[0],true);
  }
  function openStyleLibrary(id:string){
    const open=()=>{shell.navigateStyle(id);shell.librarySection.publish('styles');shell.mode.publish('library');requestAnimationFrame(()=>document.getElementById('styles-list')?.focus());};
    if(rightTab!=='prototype'||shell.beforePrototypeLeave(open))open();
  }
  function selectLibrarySection(section:LibraryTab){
    shell.librarySection.publish(section);
  }
  function resizeAt(y:number){const bounds=layersPage.current?.getBoundingClientRect();if(bounds?.height)setSplit(clampSplit((y-bounds.top)/bounds.height*100));}
  function positionNavigatorMenu(){
    const menu=screenMenu.current,body=screenMenuBody.current,trigger=menu?.querySelector('summary');
    if(!menu||!body||!trigger)return;
    if(!menu.open||!trigger.getClientRects().length){if(body.matches(':popover-open'))body.hidePopover();return;}
    if(!body.matches(':popover-open'))body.showPopover();
    const anchor=trigger.getBoundingClientRect(),margin=8,gap=6;
    const selectedPageRow=document.querySelector('#pages > li > .page-select[aria-pressed="true"]')?.parentElement;
    const emptyPage=selectedPageRow&&state.selectedPageEmpty;
    const lowerEdge=emptyPage?Math.max(anchor.bottom,selectedPageRow.getBoundingClientRect().bottom):anchor.bottom;
    const below=Math.max(0,window.innerHeight-lowerEdge-gap-margin),above=Math.max(0,anchor.top-gap-margin);
    body.style.maxHeight='';
    const openAbove=body.offsetHeight>below&&above>below;
    body.style.maxHeight=`${openAbove?above:below}px`;
    body.style.left=`${Math.max(margin,Math.min(anchor.left,window.innerWidth-body.offsetWidth-margin))}px`;
    body.style.top=`${openAbove?anchor.top-gap-body.offsetHeight:lowerEdge+gap}px`;
  }
  function onScreenMenuToggle(){positionNavigatorMenu();}
  function positionPalette(){
    const menu=paletteMenu.current, popup=palettePopup.current, trigger=menu?.querySelector('summary');
    if(!menu||!popup||!trigger)return;
    if(!menu.open||!trigger.getClientRects().length){if(popup.matches(':popover-open'))popup.hidePopover();return;}
    if(!popup.matches(':popover-open'))popup.showPopover();
    const anchor=trigger.getBoundingClientRect(),margin=8,gap=6;
    const below=Math.max(0,innerHeight-anchor.bottom-gap-margin),above=Math.max(0,anchor.top-gap-margin);
    const naturalHeight=popup.scrollHeight+popup.offsetHeight-popup.clientHeight;
    const openAbove=naturalHeight>below&&above>below;
    const maxHeight=openAbove?above:below;
    const left=Math.max(margin,Math.min(anchor.left,innerWidth-popup.offsetWidth-margin));
    const top=openAbove?anchor.top-gap-Math.min(naturalHeight,maxHeight):anchor.bottom+gap;
    setPalettePosition(previous=>previous?.left===left&&previous.top===top&&previous.maxHeight===maxHeight?previous:{left,top,maxHeight});
  }
  useEffect(()=>{
    positionPalette();
    if(activeMenu!=='palette')return;
    window.addEventListener('resize',positionPalette);
    window.addEventListener('scroll',positionPalette,true);
    return()=>{window.removeEventListener('resize',positionPalette);window.removeEventListener('scroll',positionPalette,true);};
  },[activeMenu]);
  function addFromToolbar(kind:DrawingToolKind){
    if(!shell.addTool(kind)&&paletteMenu.current){shell.menu.publish('palette');requestAnimationFrame(()=>{positionPalette();paletteMenu.current?.querySelector<HTMLElement>('#visual-required-properties input, #visual-required-properties select, #visual-required-properties textarea')?.focus();});}
  }
  useEffect(()=>{
    const observer=new ResizeObserver(positionNavigatorMenu);
    if(navigatorToolbar.current)observer.observe(navigatorToolbar.current);
    const resize=()=>{shell.menu.closeRows();positionNavigatorMenu();};
    window.addEventListener('resize',resize);window.addEventListener('scroll',positionNavigatorMenu,true);
    const pointer=(event:PointerEvent)=>{
      if(!(event.target instanceof Element))return;
      const clicked=event.target.closest('[data-editor-menu]');
      if(clicked?.getAttribute('data-editor-menu')!==shell.menu.getSnapshot())shell.menu.publish(null);
    };
    const key=(event:KeyboardEvent)=>{
      if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='f'&&active&&!shell.previewChrome.getSnapshot().active&&!(event.target instanceof Element&&event.target.closest('input,textarea,select,[contenteditable=true]'))){event.preventDefault();openDocumentPanel('search');return;}
      if(event.key!=='Escape'||event.defaultPrevented||(event.target instanceof Element&&event.target.closest('[role="menu"]')))return;
      const id=shell.menu.getSnapshot();if(id==='file')return;
      if(!id){const panel=shell.documentPanel.getSnapshot();if(!panel)return;const current=shell.document.getSnapshot();if(panel==='rename'&&!current.renameBusy&&!current.renameRetry)shell.document.patch({renameName:current.title,renameError:''});shell.documentPanel.publish(null);document.getElementById('file-menu-trigger')?.focus();event.preventDefault();return;}
      shell.menu.publish(null);document.querySelector<HTMLElement>('[data-editor-menu="'+CSS.escape(id)+'"] > summary')?.focus();event.preventDefault();
    };
    document.addEventListener('pointerdown',pointer);document.addEventListener('keydown',key);
    return()=>{observer.disconnect();window.removeEventListener('resize',resize);window.removeEventListener('scroll',positionNavigatorMenu,true);document.removeEventListener('pointerdown',pointer);document.removeEventListener('keydown',key);};
  },[active]);
  return (
    <div id="editor-design" className="app-shell" hidden={preview.active}>
      <header className="document-panel app-toolbar" aria-label={translate("Панель документа")}>
        <div className="document-identity">
          <a href="/" data-navigation="" className="document-back" title={translate("Вернуться к списку документов")} aria-label={translate("← Документы")}><ArrowLeft size={16} aria-hidden="true"/><span>{translate("Документы")}</span></a>
          <span className="header-separator" aria-hidden="true"/>
          <div className="editor-menu document-menu" data-editor-menu="file">
            <Menu.Root modal={false} open={activeMenu==='file'} onOpenChange={open=>open?shell.menu.publish('file'):shell.menu.close('file')}>
              <h1 className="document-heading" aria-labelledby="document-title">
                <Menu.Trigger id="file-menu-trigger" className="file-command-trigger" aria-label={translate("Меню документа ")+state.title} aria-describedby="connection-status" title={state.title}>
                  <span id="document-title">{state.title}</span><ChevronDown size={13} aria-hidden="true"/>
                  <span className="document-connection-indicator" data-state={state.connectionState} title={state.connectionStatus||connectionLabel} aria-hidden="true">
                    {state.connectionState==='offline'||state.connectionState==='recovering'?<CircleAlert size={14}/>:<span className="connection-dot"/>}
                  </span>
                </Menu.Trigger>
              </h1>
              <Menu.Portal>
                <Menu.Positioner align="start" sideOffset={6} className="file-command-positioner" data-editor-menu="file">
                  <Menu.Popup className="file-command-menu" finalFocus={documentPanel===null?undefined:false}>
                    <div className="document-menu-status">
                      <strong data-state={state.connectionState}>{connectionLabel}</strong>
                      <span>{state.revisionLabel}</span>
                    </div>
                    <Menu.Separator className="file-command-separator"/>
                    <Menu.Item disabled={!canEdit} onClick={()=>openDocumentPanel('rename')}><Pencil size={15} aria-hidden="true"/>{translate("Переименовать…")}</Menu.Item>
                    <Menu.SubmenuRoot>
                      <Menu.SubmenuTrigger><Download size={15} aria-hidden="true"/>{translate("Экспорт ")}<ChevronRight className="command-chevron" size={14} aria-hidden="true"/></Menu.SubmenuTrigger>
                      <Menu.Portal>
                        <Menu.Positioner side="right" align="start" sideOffset={4} className="file-command-positioner" data-editor-menu="file">
                          <Menu.Popup className="file-command-menu"><views.documentExport.Component/></Menu.Popup>
                        </Menu.Positioner>
                      </Menu.Portal>
                    </Menu.SubmenuRoot>
                    <Menu.Item onClick={()=>openDocumentPanel('search')}><Search size={15} aria-hidden="true"/>{translate('Поиск и замена')}</Menu.Item>
                    <Menu.Item id="open-version-history" onClick={()=>openDocumentPanel('history')}><History size={15} aria-hidden="true"/>{translate("История версий")}</Menu.Item>
                    <Menu.Item onClick={()=>openDocumentPanel('details')}><Info size={15} aria-hidden="true"/>{translate("Сведения о документе")}</Menu.Item>
                  </Menu.Popup>
                </Menu.Positioner>
              </Menu.Portal>
            </Menu.Root>
          </div>
          <IconButton icon={Search} label={translate('Поиск и замена')} onClick={()=>openDocumentPanel('search')}/>
          <span id="revision" className="visually-hidden">{state.revisionLabel}</span>
          <span id="connection-status" className="visually-hidden" role="status" aria-live="polite">{state.connectionStatus||connectionLabel}</span>
        </div>
        <div className="document-mode-switch" role="tablist" aria-label={translate("Режим документа")} onKeyDown={modeKeyDown}>
          {documentModes.map(([id,label])=><Button key={id} id={'document-mode-'+id} className="editor-tab"
            role="tab" aria-selected={mode===id} aria-controls={id==='datasets'?'dataset-workspace':id+'-workspace'} tabIndex={mode===id?0:-1}
            onClick={()=>selectMode(id)}>{label}</Button>)}
        </div>
      </header>
      {documentPanel==='search'&&<DocumentSearchPanel actions={shell.documentSearch} editable={canEdit} close={closeDocumentPanel}/>}
      <section id="document-rename-dialog" className="document-operation-panel rename-document-panel" role="dialog" aria-labelledby="rename-dialog-title" hidden={documentPanel!=='rename'||!canEdit}>
        <div className="operation-panel-header"><h2 id="rename-dialog-title">{translate("Переименовать документ")}</h2><IconButton icon={X} label={translate("Закрыть переименование")} onClick={closeDocumentPanel}/></div>
        <form id="document-rename" onSubmit={event=>{event.preventDefault();shell.renameDocument(state.renameRetry);}}>
          <label htmlFor="rename-document-name">{translate("Имя документа")}</label>
          <TextInput id="rename-document-name" value={state.renameName} onChange={event=>shell.document.patch({renameName:event.currentTarget.value,renameError:''})} readOnly={state.renameBusy||state.renameRetry} required maxLength={256} autoComplete="off" {...inlineRenameEvents(()=>{if(!shell.document.getSnapshot().renameRetry)shell.renameDocument();},cancelRename)}/>
          <p id="document-rename-error" role="alert">{state.renameError}</p>
          <Button type="submit" hidden={!state.renameRetry} disabled={state.renameBusy}>{translate("Повторить переименование")}</Button>
        </form>
      </section>
      <section id="document-details-dialog" className="document-operation-panel rename-document-panel" role="dialog" aria-labelledby="document-details-title" hidden={documentPanel!=='details'}>
        <div className="operation-panel-header"><h2 id="document-details-title">{translate("Сведения о документе")}</h2><IconButton id="close-document-details" icon={X} label={translate("Закрыть сведения")} onClick={closeDocumentPanel}/></div>
        <dl className="document-details-list">
          <dt>{translate("Название")}</dt><dd>{state.title}</dd>
          {documentRole&&<><dt>{translate("Доступ")}</dt><dd>{documentRole}</dd></>}
          <dt>{translate("Текущий черновик")}</dt><dd>{state.revisionLabel}</dd>
          <dt>{translate("Соединение")}</dt><dd>{state.connectionStatus||connectionLabel}</dd>
        </dl>
      </section>
      <aside id="version-history-panel" className="document-operation-panel version-history-panel" aria-label={translate("История версий")} hidden={documentPanel!=='history'}>
        <div className="operation-panel-header"><h2>{translate("История версий")}</h2><IconButton id="close-version-history" icon={X} label={translate("Закрыть историю версий")} onClick={closeDocumentPanel}/></div>
        <div className="version-current"><strong>{translate("Текущий черновик")}</strong><span>{state.revisionLabel} · {state.connectionStatus}</span></div>
        <views.history.form.Component/>
        <views.history.list.Component/>
      </aside>
      <ComponentPropertyPickerContext.Provider value={setPropertyPicker}>
      <div id="editor-workspace" role="tabpanel" aria-labelledby="document-mode-editor"
        className={'workspace'+(leftCollapsed?' left-collapsed':'')+(rightCollapsed?' right-collapsed':'')} hidden={mode!=='editor'}
        style={{'--workspace-left-width':panels.widths.left+'px','--workspace-right-width':panels.widths.right+'px'} as CSSProperties}
        onKeyDownCapture={event=>{
          if(pickPropertyLayer&&event.key==='Escape'&&!event.defaultPrevented&&!(event.target instanceof Element&&event.target.closest('dialog[open]'))){
            event.preventDefault();event.stopPropagation();pickPropertyLayer.cancel();
          }
        }}>
        <aside id="workspace-layers" className="layers-sidebar" aria-labelledby="tree-title">
          <h2 id="tree-title" className="visually-hidden">{translate("Страницы и слои")}</h2>
          <TabBar entries={leftTabs} label={translate("Разделы документа")} selected={leftTab} select={selectLeft}/>
          <div className="panel-stage">
            <div className="layers-page panel-page" ref={layersPage} id="shell-layers" role="tabpanel" aria-labelledby="tab-layers" hidden={leftTab!=="layers"}>
              <div className="layers-master" style={{flexBasis: split+'%'}}>
                <section className="editor-group">
                  <h3 className="editor-group-title">{translate("Страницы и экраны")}</h3>
                  <div className="navigator-toolbar" ref={navigatorToolbar}>
                    <div id="page-edit" hidden={!canEdit} inert={state.pageBusy}>
                      <Button id="page-create" type="button" className="add-page-action" aria-label={translate("Создать страницу")} title={translate("Создать страницу")} onClick={shell.createPage}>{translate("Создать страницу")}</Button>
                    </div>
                    <details className="editor-menu inline-menu screen-options" hidden={!canEdit} ref={screenMenu} onToggle={onScreenMenuToggle} data-editor-menu="screen-create" open={activeMenu==='screen-create'}>
                      <summary className="menu-trigger" onClick={menuClick('screen-create')}>{translate("+ Экран")}</summary>
                      <div className="screen-options-body" popover="manual" ref={screenMenuBody}>
                        <form id="screen-create" hidden={!canEdit} inert={state.pageBusy} noValidate
                          onReset={event=>{event.preventDefault();setScreenSubmitAttempted(false);shell.document.resetScreenForm();}}
                          onSubmit={event=>{
                            event.preventDefault();
                            if(invalidScreenWidth||invalidScreenHeight){
                              setScreenSubmitAttempted(true);
                              requestAnimationFrame(()=>{(invalidScreenWidth?screenWidth:screenHeight).current?.focus();});
                              return;
                            }
                            shell.createScreen();
                          }}>
                          <SizeEditorFields disabled={!state.hasPage}
                            onSwap={()=>{shell.document.setScreenDimension('screenWidth',state.screenHeight);shell.document.setScreenDimension('screenHeight',state.screenWidth);}}
                            width={<SizeNumberField label={translate("Ширина")} aria-label={translate("Ширина экрана")} id="screen-width" min={NEW_SCREEN_MINIMUM_DIMENSION} required value={state.screenWidth} ref={screenWidth} disabled={!state.hasPage}
                              aria-invalid={screenSubmitAttempted&&invalidScreenWidth||undefined} aria-describedby={showScreenDimensionError?'screen-create-error':undefined}
                              onChange={event=>shell.document.setScreenDimension('screenWidth',event.currentTarget.value)}/>}
                            height={<SizeNumberField label={translate("Высота")} aria-label={translate("Высота экрана")} id="screen-height" min={NEW_SCREEN_MINIMUM_DIMENSION} required value={state.screenHeight} ref={screenHeight} disabled={!state.hasPage}
                              aria-invalid={screenSubmitAttempted&&invalidScreenHeight||undefined} aria-describedby={showScreenDimensionError?'screen-create-error':undefined}
                              onChange={event=>shell.document.setScreenDimension('screenHeight',event.currentTarget.value)}/>}/>
                          {showScreenDimensionError&&<p id="screen-create-error" role="alert">{NEW_SCREEN_DIMENSION_ERROR}</p>}
                          <SizePresetChoices disabled={!state.hasPage} preset={{id:'screen-preset',label:translate("Типовой размер экрана"),value:state.screenPreset,options:screenSizePresets,onChange:shell.document.setScreenPreset}}/>
                          <Button type="submit" disabled={!state.hasPage}>{translate("Создать экран")}</Button>
                        </form>
                      </div>
                    </details>
                    <Button id="page-refresh" type="button" title={translate("Обновить страницы")} onClick={shell.refreshPages}>{translate("Обновить страницы")}</Button>
                  </div>
                  <div className="navigator-tree-host"><views.navigator.Component/></div>
                  <p id="page-access">{state.role==='Viewer'?translate("Только просмотр страниц."):state.role?'':translate("Права на редактирование не определены. Обновите страницу.")}</p>
                </section>
              </div>
              <div className="layers-splitter" role="separator" tabIndex={0} aria-label={translate("Изменить высоту навигации и дерева слоёв")} aria-orientation="horizontal" aria-valuemin={22} aria-valuemax={72} aria-valuenow={split}
          onPointerDown={event=>{if(event.button!==0)return;dragging.current=true;event.currentTarget.setPointerCapture(event.pointerId);resizeAt(event.clientY);event.preventDefault();}}
          onPointerMove={event=>{if(dragging.current)resizeAt(event.clientY);}} onPointerUp={()=>{dragging.current=false;}} onPointerCancel={()=>{dragging.current=false;}} onLostPointerCapture={()=>{dragging.current=false;}}
          onKeyDown={event=>{if(event.key!=='ArrowUp'&&event.key!=='ArrowDown')return;event.preventDefault();setSplit(value=>clampSplit(value+(event.key==='ArrowDown'?5:-5)));}}/>
              <div className="layers-detail">
                <section aria-labelledby="layers-title" className="layer-tree-group">
                  <h2 id="layers-title">{state.layersTitle}</h2>
                  <views.layers.status.Component/>
                  <div id="layers" className={state.layerMoveEnabled ? "layer-move-enabled" : undefined} role="tree" aria-multiselectable="true" aria-label={translate("Слои экрана")} aria-description={translate("Стрелки перемещают выбор, Enter выбирает слой.")} title={translate("Стрелки перемещают выбор, Enter выбирает слой.")}
                    onClickCapture={event=>{
                      if(!pickPropertyLayer||!(event.target instanceof Element)||event.target.closest('button'))return;
                      const row=event.target.closest<HTMLElement>('[role=treeitem]');if(!row?.dataset.id)return;
                      event.preventDefault();event.stopPropagation();pickPropertyLayer.pick(row.dataset.id);
                    }}
                    onKeyDownCapture={event=>{
                      if(!pickPropertyLayer||!['Enter',' '].includes(event.key)||!(event.target instanceof Element)||event.target.closest('button'))return;
                      const row=event.target.closest<HTMLElement>('[role=treeitem]');if(!row?.dataset.id)return;
                      event.preventDefault();event.stopPropagation();pickPropertyLayer.pick(row.dataset.id);
                    }}><views.layers.Component/></div>
                  <views.layers.order.Component/>
                </section>
              </div>
            </div>
            <div className="components-page panel-page" id="shell-components" role="tabpanel" aria-labelledby="tab-components" hidden={leftTab!=="components"}>
              <section aria-labelledby="components-title"><ComponentInspectorContext.Provider value={focusComponentInspector}><views.components.Component/></ComponentInspectorContext.Provider></section>
            </div>
          </div>
        </aside>
        <WorkspaceDivider side="left" collapsed={leftCollapsed} drawer={panels.drawer} width={panels.widths.left} min={panels.min.left} max={panels.max.left}
          resize={width=>panels.resize('left',width)} toggle={()=>panels.setCollapsed('left',value=>!value)}/>
        <section className="canvas design-canvas" aria-labelledby="canvas-title">
          {authoring&&<div className="component-authoring-bar"><Button type="button" onClick={shell.leaveAuthoring}>{translate("← Назад")}</Button> <strong>{authoring.sampleIndex!==undefined?translate("Collection template / "):translate("Components / ")}{authoring.name}</strong> {authoring.sampleIndex!==undefined?<label>{translate("Sample record ")}<input aria-label={translate("Sample record")} type="number" min={1} max={1000} value={authoring.sampleIndex+1} onChange={e=>shell.setAuthoringSample?.(Math.min(999,Math.max(0,Math.floor(Number(e.target.value)||1)-1)))}/></label>:<small>{translate("Исходное определение · ")}{authoring.depth>1?translate("Уровень ")+authoring.depth+' · ':''}{authoring.variantName??translate("Base")}</small>}</div>}
          {pickPropertyLayer&&<div className="component-property-picker-banner" role="status">
            <Crosshair size={16} aria-hidden="true"/>{pickPropertyLayer.message}
            <Button onClick={pickPropertyLayer.cancel}>{translate("Отмена")}</Button>
          </div>}
          <h2 id="canvas-title" className="visually-hidden">{translate("Холст")}</h2>
          <p id="canvas-help" className="visually-hidden">{translate("Перетащите слой для перемещения или его нижний правый угол для изменения размера. Стрелки перемещают выбранный слой, Shift со стрелками меняет размер, Delete удаляет. Для панорамирования перетащите фон, удерживайте Alt или нажмите среднюю кнопку мыши. Alt со стрелками панорамирует с клавиатуры. Колесо меняет масштаб. Shift при изменении размера сохраняет пропорции. Ctrl или Command временно отключает привязку.")}</p>
          <RenderFeedback model={shell.previewChrome.design} mode="design" retry={shell.retryRender} includeDiagnostics={!!authoring}/>
          <DockingSurface toolbars={[
            {id:'drawing-tools',label:translate("Панель рисования"),initialPlacement:{mode:'docked',edge:'top',position:0},toolbar:<div className="drawing-toolbar">
            <div className="drawing-tools">
              {mode==='editor'&&<div className="document-history-tools" role="group" aria-label={translate("История действий")}><views.history.toolbar.Component/></div>}
              <DrawingTools available={availableTools} penActive={pathEditing?.mode==='draw'} onSelect={()=>{shell.exitPathEditor();document.getElementById('viewport')?.focus();}} onAdd={addFromToolbar}/>
              {pathEditing?.mode==='selected'&&<Button type="button" onClick={()=>shell.pathAction('edit')}>{translate("Редактировать контур")}</Button>}
              {pathEditing&&pathEditing.mode!=='selected'&&<div className="path-editor-actions" role="group" aria-label={translate("Редактирование контура")}>
                <IconButton type="button" className="drawing-tool" icon={Check} label={translate("Завершить")} disabled={!pathEditing.canFinish} onClick={()=>shell.pathAction('finish')}/>
                <IconButton type="button" className="drawing-tool" icon={pathEditing.closed?Unlink2:Link2} label={pathEditing.closed?translate("Разомкнуть"):translate("Замкнуть")} disabled={!pathEditing.closed&&!pathEditing.canClose} onClick={()=>shell.pathAction('close')}/>
                {pathEditing.mode==='edit'&&<><IconButton type="button" className="drawing-tool" icon={pathEditing.smooth?Square:Circle} label={pathEditing.smooth?translate("Угловая точка"):translate("Гладкая точка")} disabled={!pathEditing.selected} onClick={()=>shell.pathAction('smooth')}/>
                <IconButton type="button" className="drawing-tool" icon={Trash2} label={translate("Удалить точку")} disabled={!pathEditing.canDelete} onClick={()=>shell.pathAction('delete')}/></>}
                {pathEditing.mode==='draw'&&<IconButton type="button" className="drawing-tool" icon={X} label={translate("Отмена")} onClick={()=>shell.pathAction('cancel')}/>}
              </div>}
              <details className="editor-menu palette-options" ref={paletteMenu} data-editor-menu="palette" open={activeMenu==='palette'} onToggle={positionPalette}>
                <summary className="menu-trigger palette-add" aria-label={translate("Добавить элемент")} title={translate("Добавить элемент")} onClick={menuClick('palette')}><Plus size={16} aria-hidden="true"/></summary>
                <div ref={palettePopup} className="drawing-palette-popup" popover="manual" style={palettePosition}><views.propertyFields.palette.Component/></div>
              </details>
            </div>
          </div>},
            {id:'canvas-controls',label:translate("Панель управления холстом"),initialPlacement:{mode:'docked',edge:'top',position:1},toolbar:<CanvasToolbar shell={shell} theme={preview.theme} previewUnavailable={previewUnavailable} active={mode==='editor'}/>}
          ]}>
          <div className="canvas-blank" id="canvas-empty" hidden={state.hasScreen || state.structureLoading}>
            <h2>{state.hasPage?translate("На странице нет экранов"):translate("В документе нет страниц")}</h2>
            {canEdit&&<Button type="button" disabled={state.pageBusy} onClick={()=>{
              if(!state.hasPage){shell.createPage();return;}
              panels.setCollapsed('left',false);selectLeft('layers');shell.menu.publish('screen-create');
              requestAnimationFrame(()=>{positionNavigatorMenu();screenWidth.current?.focus();});
            }}>{state.hasPage?translate("Добавить первый экран"):translate("Добавить первую страницу")}</Button>}
          </div>
          <div id="viewport" tabIndex={0} role="region" aria-label={translate("Область холста")} aria-describedby="canvas-help"
            onPointerDownCapture={event=>{if(pickPropertyLayer&&event.button===0){event.preventDefault();event.stopPropagation();}}}
            onClickCapture={event=>{
              if(event.button!==0||!(event.target instanceof Element))return;
              if(!pickPropertyLayer){shell.inspectorTarget.publish('layer');return;}
              event.preventDefault();event.stopPropagation();
              pickPropertyLayer.pick(event.target.closest<HTMLElement>('[data-visual-node]')?.dataset.visualNode??'');
            }}>
            <div id="screen-boundary" hidden/><div id="canvas-grid-overlay" hidden><div id="canvas-manual-guides"/><span id="canvas-snap-x" hidden/><span id="canvas-snap-y" hidden/></div>
            <div id="presence-markers" aria-hidden="true"><views.presence.markers.Component/></div>
          </div>
          <views.propertyFields.canvasFeedback.Component/>
          </DockingSurface>
        </section>
        <WorkspaceDivider side="right" collapsed={rightCollapsed} drawer={panels.drawer} width={panels.widths.right} min={panels.min.right} max={panels.max.right}
          resize={width=>panels.resize('right',width)} toggle={()=>panels.setCollapsed('right',value=>!value)}/>
        <aside id="workspace-inspector" className="properties-sidebar" aria-labelledby={componentInspector?'component-inspector-title':'inspector-title'}>
          {!componentInspector&&<TabBar entries={rightTabs} label={translate("Разделы инспектора")} selected={rightTab} select={selectRight}/>}
          <div className="component-inspector" hidden={!componentInspector}>
            <h2 id="component-inspector-title">{translate("Компонент")}</h2>
            <div className="component-inspector-content"><views.components.InspectorComponent/></div>
          </div>
          <div className="panel-stage" hidden={componentInspector}>
            <div ref={designInspector} className="inspector-page panel-page" id="shell-design" role="tabpanel" aria-labelledby="tab-design" hidden={rightTab!=="design"}>
              <h2 id="inspector-title">{selectedScreenOnly&&state.screenName?translate("Экран: {0}",state.screenName):translate("Инспектор")}</h2>
              {variantInInspector&&<views.screenVariants.Component/>}
              <div className="inspector-selection-header">
                <views.layers.caption.Component/>
                <views.propertyFields.visualActions.Component/>
              </div>
              <views.layers.deletion.Component/>
              <StyleNavigationContext.Provider value={openStyleLibrary}><views.propertyFields.inspectorPanel.Component/></StyleNavigationContext.Provider>
              <views.propertyFields.commonProperties.Component/>
              <views.layers.metadata.Component/>
              <views.layers.intent.Component/>
              {!authoring&&<views.screenResize.Component/>}
            </div>
            <div className="prototype-page panel-page" id="shell-prototype" role="tabpanel" aria-labelledby="tab-prototype" hidden={rightTab!=="prototype"}>
              <views.scenarios.panel.Component/>
            </div>
          </div>
        </aside>
        {mode==='editor'&&!preview.active&&!documentPanel&&<views.propertyFields.visualActions.MenuComponent/>}
      </div>
      </ComponentPropertyPickerContext.Provider>
      {mode==='editor'?<StatusBar start={<>{!authoring&&state.hasScreen&&<views.diagnostics.Component/>}<PresenceShortcut views={views} open={()=>openSettings('collaboration')}/><EditorStorageIndicator active={active} controls={shell.storage}/></>}
        middle={<CanvasHint shell={shell}/>}
        end={authoring?<span>{authoring.name}</span>:state.hasScreen?
          <><span className="screen-status-context" title={state.screenName}>{state.screenName||translate("Экран")} ·</span>
            {variantInInspector?<strong data-variant-active={!!variant?.selected}>{variant?.selected?variant.selectedName||translate("Сохранённый вариант"):translate("Базовый")}</strong>:
              <ScreenVariantManagementContext.Provider value={false}><views.screenVariants.Component/></ScreenVariantManagementContext.Provider>}</>:<span>{translate("Экран не выбран")}</span>}/>
        :<><StatusBar start={<EditorStorageIndicator active={active} controls={shell.storage}/>}/>{mode!=='settings'&&<div className="workspace-command-bar" role="group" aria-label={translate("Действия документа")}><views.history.toolbar.Component/><PreviewAction shell={shell} unavailable={previewUnavailable}/></div>}</>}
      <section id="library-workspace" className="document-library" role="tabpanel" aria-labelledby="document-mode-library" hidden={mode!=='library'}>
        <nav className="document-library-nav" aria-label={translate("Разделы библиотеки")}>
          <h2>{translate("Библиотека")}</h2>
          {libraryTabs.map(([key,label])=><Button key={key} id={'library-'+key} aria-pressed={librarySection===key} aria-controls={'library-panel-'+key} onClick={()=>selectLibrarySection(key)}>{label}</Button>)}
          <Button id="library-components" onClick={()=>{selectMode('editor');panels.setCollapsed('left',false);selectLeft('components');}}>{translate("Компоненты")}</Button>
        </nav>
        <div id="library-panel-styles" className="document-library-panel library-styles" hidden={librarySection!=='styles'} aria-labelledby="library-styles"><views.styles.panel.Component key={assetContext?.scope}/></div>
        <div id="library-panel-tokens" className="document-library-panel" hidden={librarySection!=='tokens'} aria-labelledby="library-tokens"><TokenWorkspace active={mode==='library'&&librarySection==='tokens'} views={views}/></div>
        <div id="library-panel-images" className="document-library-panel" hidden={librarySection!=='images'} aria-labelledby="library-images">
          {assetContext&&<ImageLibrary key={assetContext.scope} context={assetContext} active={mode==='library'&&librarySection==='images'} canEdit={canEdit} canInsert={shell.canInsertImage?.()===true} insert={shell.insertImage}/>}
        </div>
        <div id="library-panel-fonts" className="document-library-panel" hidden={librarySection!=='fonts'} aria-labelledby="library-fonts">
          {assetContext&&<FontLibrary key={assetContext.scope} context={assetContext} active={mode==='library'&&librarySection==='fonts'} canEdit={canEdit}/>}
        </div>
      </section>
      {assetContext&&<GuidedWorkspace key={assetContext.scope} documentId={assetContext.documentId} revision={assetContext.revision}
        actions={shell.guided} active={mode==='guided'} editable={canEdit} title={state.title}/>}
      <section id="dataset-workspace" className="dataset-workspace" role="tabpanel" aria-labelledby="document-mode-datasets" hidden={mode!=='datasets'}><views.datasets.Component/></section>
      <SettingsWorkspace active={mode==='settings'} selected={settingsSection} select={shell.settingsSection.publish} views={views}
        assetContext={assetContext} canEdit={canEdit}/>
    </div>
  );
}
