import { ApplicationLanguageSwitch } from '../ui/ApplicationLanguage';
import { t as translate } from "../i18n/language";
import { CatalogStorageUsage } from '../features/home/storage-usage';
import { GuidedBanner } from '../features/guided/guided-banner';
import { memo, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type CSSProperties } from 'react';
import { ArrowDownRight, ArrowLeft, RefreshCw, SlidersHorizontal, PanelRight, Ellipsis, X, LogOut, Folder, ChevronRight, Search } from 'lucide-react';
import { Dialog } from '@base-ui/react/dialog';
import { Menu } from '@base-ui/react/menu';
import { ImagePickerContext } from '../features/assets/image-picker';
import { Button } from '../ui/Button';
import { pathSegments, folderPath } from '../core/resource-folders';
import { ConfirmationDialog } from '../ui/ConfirmationDialog';
import { RenderFeedback } from '../features/editor/render-feedback';
import { TextInput } from '../ui/Inputs';
import { ThemeSwitch } from '../ui/ThemeSwitch';
import { ApplicationThemeProvider, ApplicationThemeSwitch } from '../ui/ApplicationTheme';
import type { ApplicationShellModel, ApplicationShellActions } from './application-shell-state';
import type { components } from '../api/schema.generated';
import type { PreviewChromeState } from '../canvas/chrome-contracts';
import { responsiveWidths, maxResponsiveWidth, type PreviewPresentationMode } from '../canvas/preview-presentation';
import type { ApplicationViews } from './application-views';
import { EditorShell, type EditorShellController } from '../features/editor/editor-shell';
import { DatasetNavigationContext } from '../features/datasets/dataset-navigation';
import { PlaygroundConfigurationPanel, PlaygroundQuickControls } from '../features/components/playground-configuration';
import { VariableEditor } from '../features/components/playground-data';
import { PreviewComparison } from '../features/editor/preview-comparison';

function ResponsiveWidthSelect({shell,preview}:{shell:EditorShellController;preview:PreviewChromeState}) {
  const width=preview.responsiveWidth??'auto';
  const custom=typeof width==='number'&&!responsiveWidths.some(preset=>preset===width);
  return <select id="preview-responsive-width" aria-label={translate("Ширина Responsive")} title={translate("Ширина логического viewport")}
    value={String(width)} onChange={event=>shell.changeResponsiveWidth?.(event.currentTarget.value==='auto'?'auto':Number(event.currentTarget.value))}>
    <option value="auto">100%</option>
    {responsiveWidths.map(preset=><option key={preset} value={preset}>{preset} px</option>)}
    {custom&&<option value={width}>{width} px</option>}
  </select>;
}

function ResponsiveWidthHandle({shell,preview}:{shell:EditorShellController;preview:PreviewChromeState}) {
  const drag=useRef<{pointer:number;x:number;width:number;available:number;moved:boolean}|null>(null);
  const width=preview.responsiveViewportWidth??1;
  function move(pointer:number,x:number){
    const start=drag.current;
    if(start?.pointer!==pointer)return;
    if(!start.moved&&x===start.x)return;
    start.moved=true;
    const rightEdge=Math.max(start.width,(start.available+start.width)/2)+x-start.x;
    shell.changeResponsiveWidth?.(rightEdge>=start.available?rightEdge:2*rightEdge-start.available);
  }
  return <div id="preview-responsive-handle" role="slider" tabIndex={0} aria-label={translate("Изменить ширину Preview")}
    aria-orientation="horizontal" aria-valuemin={1} aria-valuemax={maxResponsiveWidth} aria-valuenow={width}
    aria-valuetext={width+' px'} title={translate("Перетащите для изменения ширины. Двойной щелчок — 100%.")}
    onPointerDown={event=>{
      if(event.button!==0||!event.isPrimary)return;
      const screen=document.getElementById('preview-viewport'),host=document.getElementById('preview-presentation');
      if(!screen||!host)return;
      event.preventDefault();
      event.currentTarget.focus({preventScroll:true});
      event.currentTarget.setPointerCapture(event.pointerId);
      drag.current={pointer:event.pointerId,x:event.clientX,width:screen.offsetWidth,available:host.clientWidth,moved:false};
    }}
    onPointerMove={event=>move(event.pointerId,event.clientX)}
    onPointerUp={event=>{move(event.pointerId,event.clientX);drag.current=null;}}
    onPointerCancel={()=>{drag.current=null;}}
    onLostPointerCapture={()=>{drag.current=null;}}
    onDoubleClick={()=>shell.changeResponsiveWidth?.('auto')}
    onKeyDown={event=>{
      const delta=event.shiftKey?1:10;
      if(event.key==='ArrowLeft'||event.key==='ArrowRight'){
        event.preventDefault();shell.changeResponsiveWidth?.(width+(event.key==='ArrowLeft'?-delta:delta));
      }else if(event.key==='Home'){event.preventDefault();shell.changeResponsiveWidth?.('auto');}
    }}/>;
}

function PlaygroundResizeHandle({shell,state}:{shell:EditorShellController;state:NonNullable<PreviewChromeState['playground']>}){
  const drag=useRef<{x:number;y:number;width:number;height:number;scale:number;pointer:number}|null>(null);
  const [size,setSize]=useState<{width:number;height:number}|null>(null);
  const dimensions=(dx:number,dy:number)=>{
    const start=drag.current;if(!start)return null;
    return {width:Math.min(10000,Math.max(1,Math.round(start.width+dx/start.scale))),height:Math.min(10000,Math.max(1,Math.round(start.height+dy/start.scale)))};
  };
  return <div className="playground-resize-row">
    <button type="button" aria-label={translate("Изменить размер контейнера перетаскиванием")} disabled={state.busy}
      title={translate("Перетащите для изменения ширины и высоты; клавиши со стрелками изменяют размер на 10 px.")}
      className="playground-resize-button"
      onPointerDown={e=>{
        if(e.button!==0||state.busy)return;
        const viewport=document.getElementById('preview-viewport');if(!viewport)return;
        const width=Number(state.configuration.viewport.width),height=Number(state.configuration.viewport.height);
        const scale=viewport.getBoundingClientRect().width/width;
        if(!Number.isFinite(scale)||scale<=0)return;
        e.currentTarget.setPointerCapture(e.pointerId);
        drag.current={x:e.clientX,y:e.clientY,width,height,scale,pointer:e.pointerId};
        setSize({width,height});
      }}
      onPointerMove={e=>{const start=drag.current;if(start?.pointer!==e.pointerId)return;setSize(dimensions(e.clientX-start.x,e.clientY-start.y));}}
      onPointerUp={e=>{
        const start=drag.current;if(start?.pointer!==e.pointerId)return;
        const next=dimensions(e.clientX-start.x,e.clientY-start.y);
        drag.current=null;setSize(null);
        if(next)shell.configurePlayground?.({viewport:next});
      }}
      onPointerCancel={()=>{drag.current=null;setSize(null);}}
      onLostPointerCapture={()=>{drag.current=null;setSize(null);}}
      onKeyDown={e=>{
        const delta=e.shiftKey?1:10;
        const dx=e.key==='ArrowRight'?delta:e.key==='ArrowLeft'?-delta:0,dy=e.key==='ArrowDown'?delta:e.key==='ArrowUp'?-delta:0;
        if(!dx&&!dy)return;e.preventDefault();
        shell.configurePlayground?.({viewport:{width:Math.min(10000,Math.max(1,Number(state.configuration.viewport.width)+dx)),
          height:Math.min(10000,Math.max(1,Number(state.configuration.viewport.height)+dy))}});
      }}><span role={size?'status':undefined}>{size?.width??state.configuration.viewport.width} × {size?.height??state.configuration.viewport.height}</span>
      <ArrowDownRight size={14} aria-hidden="true"/>
    </button>
  </div>;
}

function CollectionInspector({shell,preview}:{shell:EditorShellController;preview:PreviewChromeState}){
  const [open,setOpen]=useState(false);
  const [search,setSearch]=useState<string|undefined>();
  const data=preview.collectionInspection,collection=data?.collection;
  const view:components['schemas']['CollectionView']=data?.view??{};
  const changeView=(changes:Partial<components['schemas']['CollectionView']>)=>{
    if(collection?.keyed)shell.changeCollection(collection.repeaterId,'SetCollectionView',JSON.stringify({...view,...changes}));
  };
  const page=(offset:number)=>shell.inspectCollections(true,preview.collectionRepeater,preview.collectionItem,offset);
  const format=(value:components['schemas']['PrototypeValue'])=>value.string??value.number??(value.boolean==null?'null':String(value.boolean));
  return <details id="preview-collection-inspector" onToggle={event=>{if(event.target!==event.currentTarget)return;const next=event.currentTarget.open;setOpen(next);shell.inspectCollections(next);}}>
    <summary>{translate("Collections")}</summary>
    {open&&<>
      {preview.collectionLoading&&<small role="status">{translate("Updating…")}</small>}
      {preview.collectionError&&<p role="alert">{preview.collectionError}</p>}
      {preview.collectionRepeater&&<Button type="button" onClick={()=>{setSearch(undefined);shell.inspectCollections(true);}}>{translate("All collections")}</Button>}
      {data&&!collection&&<>
        {data.collections.map(c=><p key={c.repeaterId}><Button type="button" onClick={()=>{setSearch(undefined);shell.inspectCollections(true,c.repeaterId);}}>{c.name}</Button> {c.visibleCount} / {c.sourceCount}</p>)}
        {Number(data.total)===0&&<small>{translate("No collections on this surface")}</small>}
      </>}
      {data&&collection&&<>
        <p><strong>{collection.name}</strong> · {collection.visibleCount}{translate(" visible / ")}{collection.filteredCount}{translate(" filtered / ")}{collection.sourceCount}{translate(" source · ")}{collection.selectedCount}{translate(" selected")}</p>
        {collection.diagnostic&&<p role="alert">{collection.diagnostic.message}</p>}
        {collection.keyed&&!preview.collectionItem&&<>
          {!!view.searchFields?.length&&<div><label>{translate("Search ")}<input aria-label={translate("Collection search")} value={search??view.searchText??''} onChange={event=>setSearch(event.target.value)}/></label>
            <Button type="button" disabled={preview.collectionLoading} onClick={()=>{changeView({searchText:search??view.searchText??'',pageIndex:0});setSearch(undefined);}}>{translate("Apply search")}</Button></div>}
          {!!view.sort?.length&&<Button type="button" disabled={preview.collectionLoading} onClick={()=>changeView({sort:view.sort?.map((s,i)=>i===0?{...s,descending:!s.descending}:s),pageIndex:0})}>{translate("Reverse sort")}</Button>}
          {collection.pageSize!=null&&<div className="behavior-pagination">
            <Button type="button" disabled={preview.collectionLoading||Number(collection.pageIndex)===0} onClick={()=>changeView({pageIndex:Number(collection.pageIndex)-1})}>{translate("Previous data page")}</Button>
            <span>{translate("Page ")}{Number(collection.pageIndex)+1}</span>
            <Button type="button" disabled={preview.collectionLoading||(Number(collection.pageIndex)+1)*Number(collection.pageSize)>=Number(collection.filteredCount)} onClick={()=>changeView({pageIndex:Number(collection.pageIndex)+1})}>{translate("Next data page")}</Button>
          </div>}
          {collection.selectionMode===2&&<Button type="button" onClick={()=>shell.changeCollection(collection.repeaterId,'SelectAllCollectionItems',null)}>{translate("Select all filtered")}</Button>}
          {collection.selectionMode!==0&&<Button type="button" onClick={()=>shell.changeCollection(collection.repeaterId,'SelectCollectionItem',null)}>{translate("Clear selection")}</Button>}
          <Button type="button" onClick={()=>{setSearch(undefined);shell.changeCollection(collection.repeaterId,'SetCollectionView',null);}}>{translate("Restore authored view")}</Button>
        </>}
        {preview.collectionItem!==undefined&&<Button type="button" onClick={()=>shell.inspectCollections(true,collection.repeaterId)}>{translate("Back to records")}</Button>}
        <table><thead><tr><th>{translate("Record key")}</th><th>{translate("Selection")}</th></tr></thead><tbody>
          {data.records.map(r=><tr key={r.key}><td><Button type="button" onClick={()=>shell.inspectCollections(true,collection.repeaterId,r.key)}>{r.key}</Button></td>
            <td>{collection.keyed&&collection.selectionMode!==0?<input type="checkbox" aria-label={translate("Select ")+r.key} checked={r.selected} onChange={()=>shell.changeCollection(collection.repeaterId,'SelectCollectionItem',r.key)}/>:r.selected?translate("Selected"):'—'}</td></tr>)}
        </tbody></table>
        {preview.collectionItem!==undefined&&<>
          <strong>{translate("Occurrence state")}</strong>
          <table><thead><tr><th>{translate("Control")}</th><th>{translate("Value")}</th><th>{translate("Expanded")}</th></tr></thead><tbody>
            {data.controls.map(c=><tr key={c.occurrenceId}><td>{c.name}</td><td>{c.value??'—'}</td><td>{c.expanded?translate("Yes"):translate("No")}</td></tr>)}
          </tbody></table>
          {Object.entries(data.itemVariables).map(([id,v])=>{
            const variable=preview.playground?.variables?.find(x=>x.id===id&&x.scope===1);
            const occurrence=data.controls[0],itemKey=preview.collectionItem;
            return variable&&occurrence&&itemKey!==undefined?<fieldset key={id+':'+collection.repeaterId+':'+itemKey}
              disabled={preview.collectionLoading||preview.playground?.busy||preview.playground?.inspecting}>
              <VariableEditor variable={variable} value={v} label={translate("Текущее значение записи")}
                apply={value=>shell.setPlaygroundVariable?.(id,value,{repeaterId:collection.repeaterId,itemKey,nodeId:occurrence.occurrenceId},data.surfaceId)}/>
            </fieldset>:<p key={id}>{variable?.name??id}: {format(v)}</p>;
          })}
        </>}
      </>}
      {data&&Number(data.total)>Number(data.limit)&&<div className="behavior-pagination">
        <Button type="button" disabled={preview.collectionLoading||Number(data.offset)===0} onClick={()=>page(Number(data.offset)-Number(data.limit))}>{translate("Previous")}</Button>
        <span>{Number(data.offset)+1}–{Math.min(Number(data.total),Number(data.offset)+Number(data.limit))} / {data.total}</span>
        <Button type="button" disabled={preview.collectionLoading||Number(data.offset)+Number(data.limit)>=Number(data.total)} onClick={()=>page(Number(data.offset)+Number(data.limit))}>{translate("Next")}</Button>
      </div>}
    </>}
  </details>;
}

function PreviewStateInspector({shell,preview,close}:{shell:EditorShellController;preview:PreviewChromeState;close?:()=>void}){
  const body=<div className="preview-inspector-body">
      {preview.behavior?.length?<table><thead><tr><th>{translate("Variable")}</th><th>{translate("Initial")}</th><th>{translate("Current")}</th></tr></thead><tbody>
        {preview.behavior.map(v=><tr key={v.id}><td>{v.name}</td><td>{v.initial}</td><td className={v.changed?'behavior-changed':undefined}>{v.current}</td></tr>)}
      </tbody></table>:<p>{translate("No prototype variables")}</p>}
      <label>{translate("Surface ")}<select aria-label={translate("Inspect surface")} value={preview.inspectionSurface??''} onChange={event=>shell.inspectPreview(true,event.currentTarget.value,0)}>
        {(preview.inspectionSurfaces??[]).map(s=><option key={s.id} value={s.id}>{s.name}</option>)}
      </select></label>
      <CollectionInspector shell={shell} preview={preview}/>
      <strong>{translate("Effective bindings")}</strong>
      {preview.inspectionLoading&&<small role="status">{translate("Updating…")}</small>}
      {preview.inspectionError&&<p role="alert">{preview.inspectionError}</p>}
      {preview.inspection&&<>
        <table><thead><tr><th>{translate("Element")}</th><th>{translate("Property")}</th><th>{translate("Current")}</th></tr></thead><tbody>
          {preview.inspection.items.map(row=><tr key={row.nodeId+':'+row.property}><td>{row.name}</td><td>{row.property}</td><td>{row.value}</td></tr>)}
        </tbody></table>
        {preview.inspection.total===0&&<small>{translate("No bindings on this surface")}</small>}
        {preview.inspection.total>preview.inspection.limit&&<div className="behavior-pagination">
          <Button type="button" disabled={preview.inspectionLoading||preview.inspection.offset===0} onClick={()=>shell.inspectPreview(true,preview.inspection?.surfaceId,(preview.inspection?.offset??0)-32)}>{translate("Previous")}</Button>
          <span>{preview.inspection.offset+1}–{Math.min(preview.inspection.total,preview.inspection.offset+preview.inspection.limit)} / {preview.inspection.total}</span>
          <Button type="button" disabled={preview.inspectionLoading||preview.inspection.offset+preview.inspection.limit>=preview.inspection.total} onClick={()=>shell.inspectPreview(true,preview.inspection?.surfaceId,(preview.inspection?.offset??0)+32)}>{translate("Next")}</Button>
        </div>}
        {preview.inspection.lastActions.length>0&&<><strong>{translate("Last executed actions")}</strong><ol>{preview.inspection.lastActions.map((action,i)=><li key={i}>{action}</li>)}</ol></>}
      </>}
      {preview.playground&&<section aria-label={translate("Журнал Playground")}>
        <strong>{translate("Журнал взаимодействий")}</strong>
        <Button type="button" disabled={preview.playground.busy||!preview.playground.journal?.length} onClick={()=>shell.clearPlaygroundJournal?.()}>{translate("Очистить журнал")}</Button>
        {!preview.playground.journal?.length?<p>{translate("Нет событий")}</p>:<ol>{preview.playground.journal.map((event,index)=><li key={String(event.version)+':'+index}>{event.event}{event.role?' · '+event.role:''} · {event.result==='Completed'?translate("Выполнено"):translate("Отклонено")}</li>)}</ol>}
      </section>}
      {preview.lastAction&&<small>{translate("Last event: ")}{preview.lastAction}</small>}
      {preview.behaviorError&&<p role="alert">{preview.behaviorError}</p>}
    </div>;
  if(close)return <aside id="preview-state-inspector" className="preview-behavior-inspector preview-inspector-panel" aria-label={translate("Инспектор состояния")}
    onKeyDown={event=>{if(event.key==='Escape'&&!event.defaultPrevented&&!(event.target instanceof Element&&event.target.closest('dialog[open]'))){event.preventDefault();event.stopPropagation();close();}}}>
    <header className="preview-inspector-heading"><strong>{translate("Инспектор состояния")}</strong><Button aria-label={translate("Закрыть инспектор состояния")} title={translate("Закрыть")} onClick={close}><X size={15} aria-hidden="true"/></Button></header>
    {body}
  </aside>;
  return <details className="preview-behavior-inspector" id="preview-state-inspector" onToggle={event=>{if(event.target===event.currentTarget)shell.inspectPreview(event.currentTarget.open);}}>
    <summary>{translate("Состояние и журнал")}</summary>{body}
  </details>;
}


function DocumentPreview({shell,preview}:{shell:EditorShellController;preview:PreviewChromeState}){
  const playground=preview.playground;
  const [settings,setSettings]=useState(false),[panelOpen,setPanelOpen]=useState(false);
  const [inspectorOpen,setInspectorOpen]=useState(false);
  const ordinaryPreview=preview.active&&!playground&&!preview.guided;
  useEffect(()=>{if(!ordinaryPreview)setInspectorOpen(false);},[ordinaryPreview]);
  function closeInspector(){
    shell.inspectCollections(false);
    shell.inspectPreview(false);
    setInspectorOpen(false);
    document.getElementById('preview-more')?.focus();
  }
  function toggleInspector(){
    if(inspectorOpen){closeInspector();return;}
    setInspectorOpen(true);
    shell.inspectPreview(true);
  }
  const settingsButton=useRef<HTMLButtonElement>(null),panelButton=useRef<HTMLButtonElement>(null);
  // Initialize the responsive panel before the new Playground can be painted or clicked.
  useLayoutEffect(()=>{
    setSettings(false);
    setPanelOpen(!!(preview.active&&playground&&matchMedia('(min-width: 851px)').matches));
  },[preview.active,playground?.definition.id]);
  const guidedActive=preview.active&&!!preview.guided;
  useEffect(()=>{
    if(!guidedActive)return;
    const escape=(event:KeyboardEvent)=>{
      if(event.key!=='Escape'||event.defaultPrevented||
        (event.target instanceof Element&&event.target.closest('dialog[open]')))return;
      event.preventDefault();shell.closePreview();
    };
    document.addEventListener('keydown',escape);
    return()=>document.removeEventListener('keydown',escape);
  },[guidedActive,shell]);
  function openSettings(anchor?:string){
    setPanelOpen(true);setSettings(true);
    requestAnimationFrame(()=>{(anchor?document.getElementById(anchor):settingsButton.current)?.focus();});
  }
  function hideSettings(){
    const inspector=document.getElementById('preview-state-inspector');
    if(inspector instanceof HTMLDetailsElement&&inspector.open)inspector.open=false;
    setSettings(false);
    settingsButton.current?.focus();
  }
  function hidePanel(){
    hideSettings();setPanelOpen(false);requestAnimationFrame(()=>panelButton.current?.focus());
  }
  const guided=preview.guided;
  return <section id="editor-preview" className={guided?'guided-preview-mode':playground?'playground-mode':preview.presentationMode==='responsive'?'responsive-mode':undefined}
    aria-labelledby={guided?undefined:'preview-title'} aria-label={guided?translate("Показ сценария"):undefined} hidden={!preview.active}>
    {!guided&&(playground?<header className="document-panel playground-header">
      <Button id="close-preview" aria-label={translate("Вернуться в редактор")} onClick={shell.closePreview}><ArrowLeft size={17} aria-hidden="true"/><span>{translate("Редактор")}</span></Button>
      <h1 id="preview-title" aria-label={translate("Component Playground · ")+playground.definition.name} title={playground.definition.name}>Playground / {playground.definition.name}</h1>
      <Button id="playground-panel-toggle" ref={panelButton} aria-expanded={panelOpen} aria-controls="playground-settings"
        onClick={()=>panelOpen?hidePanel():setPanelOpen(true)}><PanelRight size={17} aria-hidden="true"/>{translate("Параметры")}</Button>
    </header>:<header className="document-panel preview-header">
      <div className="preview-header-start">
        <Button id="close-preview" aria-label={translate("Вернуться в редактор")} title={translate("Вернуться в редактор")} onClick={shell.closePreview}><ArrowLeft size={16} aria-hidden="true"/>{translate("Редактор")}</Button>
        <h1 id="preview-title" title={preview.screenName}>Preview{preview.screenName?' / '+preview.screenName:''}</h1>
      </div>
      <div className="preview-header-controls">
        <Button id="preview-back" disabled={!preview.canGoBack} title={translate("Назад по истории переходов")} onClick={shell.previewBack}><ArrowLeft size={16} aria-hidden="true"/>{translate("Назад")}</Button>
        <Button id="preview-reset" title={translate("Сбросить состояние Preview")} onClick={shell.resetPreview}><RefreshCw size={16} aria-hidden="true"/>{translate("Сбросить")}</Button>
        <div className="preview-presentation-controls">
          <select id="preview-presentation-mode" aria-label={translate("Режим Preview")}
            value={preview.presentationMode??'fit'} onChange={event=>shell.changePreviewMode?.(event.currentTarget.value as PreviewPresentationMode)}>
            <option value="fit">{translate("По размеру окна")}</option><option value="actual">100%</option><option value="responsive">{translate("Адаптивный")}</option>
          </select>
          {preview.presentationMode==='responsive'&&<ResponsiveWidthSelect shell={shell} preview={preview}/>}
        </div>
      </div>
      <div className="preview-header-end">
        <PreviewComparison shell={shell} active={ordinaryPreview}/>
        <div className="preview-theme-control"><span id="preview-theme-label">{translate("Тема документа")}</span>
          <ThemeSwitch id="preview-theme" label={translate("Тема документа")} theme={preview.theme} onChange={shell.changePreviewTheme}/>
        </div>
        <Menu.Root modal={false}>
          <Menu.Trigger id="preview-more" className="preview-more-button" aria-label={translate("Дополнительные действия Preview")} title={translate("Дополнительные действия")}><Ellipsis size={17} aria-hidden="true"/></Menu.Trigger>
          <Menu.Portal><Menu.Positioner align="end" sideOffset={4} className="file-command-positioner">
            <Menu.Popup className="file-command-menu">
              <Menu.Item aria-label={inspectorOpen?translate("Скрыть инспектор состояния"):translate("Инспектор состояния")} onClick={toggleInspector}>
                <PanelRight size={15} aria-hidden="true"/><span>{inspectorOpen?translate("Скрыть инспектор состояния"):translate("Инспектор состояния")}<small className="preview-menu-description">{translate("Переменные, привязки и журнал")}</small></span>
              </Menu.Item>
            </Menu.Popup>
          </Menu.Positioner></Menu.Portal>
        </Menu.Root>
      </div>
    </header>)}
    {playground&&<PlaygroundQuickControls state={playground} theme={preview.theme} configure={patch=>shell.configurePlayground?.(patch)}
      changeTheme={shell.changePreviewTheme} reset={shell.resetPreview}
      goBack={preview.canGoBack?shell.previewBack:undefined}/>}
    {!guided&&<RenderFeedback model={shell.previewChrome.preview} mode="preview" retry={shell.retryRender}/>}
    {playground&&(playground.inspecting||!panelOpen&&(playground.sourceChanged||playground.error||!!playground.diagnostics?.length)||!settings&&!!playground.comparison?.error)&&
      <div className="playground-chrome-feedback" role="status">
        {playground.inspecting&&<span>{translate("Проверка состояний: взаимодействия на холсте отключены.")}<Button disabled={playground.busy} onClick={()=>shell.setPlaygroundInspectState?.(null)}>{translate("Продолжить взаимодействие")}</Button>
        </span>}
        {!panelOpen&&playground.sourceChanged&&<span>{translate("Источник изменился. Открыта ревизия ")}{playground.revision}.</span>}
        {!panelOpen&&!!playground.diagnostics?.length&&<span>{translate("Незавершённый шаблон: только визуализация.")}</span>}
        {(!panelOpen&&playground.error||!settings&&playground.comparison?.error)&&<span>{playground.error??playground.comparison?.error}</span>}
        {(!panelOpen||!settings&&playground.comparison?.error)&&<Button onClick={()=>openSettings()}>{translate("Подробнее в настройках")}</Button>}
      </div>}
    <div className={'preview-layout'+(playground&&panelOpen?' playground-settings-open':'')}>
      <div className="preview-stage">
        <div className={playground?'playground-experiments'+(playground.comparison?' playground-comparison-grid':''):undefined}>
          <div id="preview-presentation" className={playground?'playground-comparison-cell':undefined}
            style={playground?{'--playground-preview-width':Number(playground.configuration.viewport.width)*(typeof playground.zoom==='number'?playground.zoom/100:1)+'px'} as CSSProperties:undefined}>
            {playground?.comparison&&<strong>{translate("Конфигурация ")}{playground.side??'A'}{translate(" · активная")}</strong>}
            <div id="preview-display"><div id="preview-viewport" role="region" aria-label={translate("Экран Preview")}/>
              {!guided&&!playground&&preview.presentationMode==='responsive'&&<ResponsiveWidthHandle shell={shell} preview={preview}/>}
            </div>
            {playground&&<PlaygroundResizeHandle key={playground.side} shell={shell} state={playground}/>}
          </div>
          <div className="playground-comparison-cell" hidden={!playground?.comparison}>
            {playground?.comparison&&<strong>{translate("Конфигурация ")}{playground.comparison.other}{translate(" · сохранённое состояние")}</strong>}
            <div id="playground-compare-viewport" role="region" aria-label={translate("Вторая конфигурация Playground")}/>
          </div>
        </div>
      </div>
      {playground?<aside id="playground-settings" aria-label={translate("Конфигурация Playground")} hidden={!panelOpen}
        onKeyDown={event=>{if(event.key==='Escape'&&!event.defaultPrevented&&!(event.target instanceof Element&&event.target.closest('dialog[open]'))){event.preventDefault();if(settings)hideSettings();else hidePanel();}}}>
        <div className="playground-settings-header"><h2>{translate("Параметры компонента")}{playground.comparison?' · '+(playground.side??'A'):''}</h2>
          <Button id="playground-settings-toggle" ref={settingsButton} aria-expanded={settings} aria-controls="playground-advanced"
            onClick={()=>settings?hideSettings():openSettings()}><SlidersHorizontal size={14} aria-hidden="true"/>{translate("Дополнительно")}</Button>
        </div>
        <div className="playground-settings-body">
          <PlaygroundConfigurationPanel key={playground.definition.id+':'+playground.side} state={playground} advanced={settings} comparison={<section aria-label={translate("Сравнение конфигураций")} className="playground-comparison-tools">
            {!playground.comparison?<Button disabled={playground.busy} onClick={()=>shell.duplicatePlayground?.()}>{translate("Дублировать конфигурацию")}</Button>:<>
              <Button disabled={playground.busy||playground.comparison.busy} onClick={()=>shell.activateComparison?.()}>{translate("Активировать ")}{playground.comparison.other}</Button>
              <Button disabled={playground.comparison.busy} onClick={()=>shell.closeComparison?.()}>{translate("Закрыть ")}{playground.comparison.other}</Button>
              <small>{translate("Дубликат начинает взаимодействия с начального состояния. Активная сторона редактируется; вторая показывает подтверждённое состояние.")}</small>
              {playground.comparison.error&&<p role="alert">{playground.comparison.error}</p>}
            </>}
          </section>}
            extra={<><PreviewStateInspector shell={shell} preview={preview}/></>}
            configure={patch=>shell.configurePlayground?.(patch)} restore={()=>shell.restorePlayground?.()} refreshSource={()=>shell.refreshPlaygroundSource?.()} retry={shell.retryRender}
            environment={patch=>shell.changePlaygroundEnvironment?.(patch)} inspectState={(states,control,variant)=>shell.setPlaygroundInspectState?.(states,control,variant)}
            inspectTarget={id=>shell.selectPlaygroundRuntimeTarget?.(id)} highlightSlot={id=>shell.selectPlaygroundSlot?.(id)} loadChoices={kind=>shell.loadPlaygroundChoices?.(kind)}
            setRuntime={(id,value)=>shell.setPlaygroundVariable?.(id,value)} loadFixture={id=>shell.loadPlaygroundFixture?.(id)??Promise.reject(new Error(translate("Dataset недоступен.")))}/>
        </div>
      </aside>:ordinaryPreview&&inspectorOpen&&<PreviewStateInspector shell={shell} preview={preview} close={closeInspector}/>}
    </div>
    {guided&&<GuidedBanner view={guided} next={shell.guided.next} togglePause={shell.guided.togglePause} close={shell.closePreview}/>}
  </section>;
}

/** The application shell is mounted once. Feature views are declared directly;
 * the shell never reparents DOM elements. */
const StableEditorShell = memo(EditorShell);
const RenameFeedback = memo(function RenameFeedback({shell}:{shell:EditorShellController}){
  const state=useSyncExternalStore(shell.document.subscribe,shell.document.getSnapshot);
  const panel=useSyncExternalStore(shell.documentPanel.subscribe,shell.documentPanel.getSnapshot);
  return <><p id="document-rename-status" role="status">{state.renameStatus}</p>{panel!=='rename'&&state.renameError&&<><p role="alert">{state.renameError}</p><Button onClick={()=>shell.documentPanel.publish('rename')}>{translate("Открыть переименование")}</Button></>}</>;
});
export function ApplicationShell({shell,views,model,actions}:{shell:EditorShellController;views:ApplicationViews;model:ApplicationShellModel;actions:ApplicationShellActions}){
  const state=useSyncExternalStore(model.subscribe,model.getSnapshot);
  const catalog=state.catalog;
  const quotaFull=!!catalog&&catalog.ownedStorageBytes!==null&&catalog.userQuotaBytes!==null&&catalog.ownedStorageBytes>=catalog.userQuotaBytes;
  const preview=useSyncExternalStore(shell.previewChrome.subscribe,shell.previewChrome.getSnapshot);
  const deletion=useSyncExternalStore(shell.deletion.subscribe,shell.deletion.getSnapshot);
  const assetContext=useSyncExternalStore(shell.assetContext.subscribe,shell.assetContext.getSnapshot);
  const [homeDialog,setHomeDialog]=useState<'create'|'import'|null>(null);
  const [createAttempted,setCreateAttempted]=useState(false);
  const [catalogSearch,setCatalogSearch]=useState('');
  useEffect(()=>{if(catalog)setCatalogSearch(catalog.search);},[catalog?.search]);
  const onHome=state.authenticated&&state.view==='documents';
  const homeActive=onHome&&state.homeView==='documents';
  const catalogStatus=onHome&&(state.status===translate("Документов на странице: {0}",catalog?.count)||state.homeView!=='documents'&&state.status===translate("Доступных документов нет. Создайте документ или запросите права у владельца."));
  const createOpen=homeActive&&homeDialog==='create', importOpen=homeActive&&homeDialog==='import';
  function openCreate(){setCreateAttempted(false);if(catalog?.folder&&!catalog.search&&!state.documentName)actions.changeDocumentName(catalog.folder+'/');setHomeDialog('create');}
  const nameInput=useRef<HTMLInputElement>(null),fileInput=useRef<HTMLInputElement>(null);
  useEffect(()=>{if(!homeActive)setHomeDialog(null);},[homeActive]);
  return <ApplicationThemeProvider><ImagePickerContext.Provider value={assetContext}><DatasetNavigationContext.Provider value={shell.openDataset}>
    <a className="skip" href="#content" hidden={!!preview.guided}>{translate("К содержимому")}</a>
    <header className="brand">
      <a className="brand-mark" href="/" data-navigation="">
        <span className="brand-symbol" aria-hidden="true">{"F"}</span>
        {"FigVam"}
      </a>
      {!state.authenticated&&<><ApplicationThemeSwitch id="application-theme-root"/><ApplicationLanguageSwitch id="application-language-root"/></>}
    </header>
    <div id="authentication-root"><views.authentication.Component/></div>
    <main id="content" tabIndex={-1} hidden={!state.authenticated} aria-busy={state.busy}>
      <section id="delete-result" hidden={deletion.status==='idle'} aria-label={translate("Удаление документа")}>
        <p id="delete-message" role="alert">{deletion.message}</p>
        <Button id="delete-retry" type="button" hidden={deletion.status!=='uncertain'} onClick={shell.retryDeletion}>{translate("Повторить проверку удаления")}</Button>
      </section>
      <div id="documents-view" hidden={state.view !== 'documents'}>
        <div className="home-layout">
          <aside className="home-sidebar" aria-label={translate("Основные разделы")}>
            <nav id="home-navigation" className="home-navigation" aria-label={translate("Навигация")}><views.homeNavigation.Component/></nav>
          </aside>
          <div className="home-main">
            <section id="home-documents-content" aria-labelledby="home-documents-title" hidden={state.homeView !== 'documents'}>
              <div className="home-heading">
                <div className="home-heading-title">
                  <h1 id="home-documents-title">{translate("Документы")}</h1>
                  <span className="home-count" id="home-count" title={translate("Документов на странице")} aria-label={translate("Документов на странице")}>{catalog?.count ?? ''}</span>
                  {!!catalog?.folders.length&&<span className="home-count">{translate("Папок: {0}",catalog.folders.length)}</span>}
                </div>
                <div className="home-toolbar" aria-label={translate("Действия с документами")} role="group">
                  <Button id="refresh" className="home-refresh" aria-label={translate("Обновить список")} title={translate("Обновить список")} onClick={actions.refresh}><RefreshCw size={17} aria-hidden="true"/></Button>
                  <Dialog.Root open={importOpen} onOpenChange={open=>setHomeDialog(open?'import':null)}>
                    <Dialog.Trigger render={<Button id="open-import-document" disabled={quotaFull}/>}>{translate("Импорт…")}</Dialog.Trigger>
                    <Dialog.Portal keepMounted>
                      <Dialog.Backdrop className="home-dialog-backdrop"/>
                      <Dialog.Popup className="home-dialog" initialFocus={fileInput}>
                        <Dialog.Title className="home-dialog-title">{translate("Импорт документа")}</Dialog.Title>
                        <Dialog.Description id="import-help">{translate("Повторный импорт того же документа не создаёт копию.")}</Dialog.Description>
                        <form id="import-form" onSubmit={event => { event.preventDefault(); actions.importDocument(); }}>
                          <label id="import-file-label" htmlFor="import-file">{translate("Файл документа (document.json или .figvam)")}</label>
                          <div className="home-file-picker">
                            <input ref={fileInput} key={state.importReset} onChange={event => actions.chooseImportFile(event.currentTarget.files?.[0] ?? null)} id="import-file" className="home-file-input" type="file" accept=".json,.figvam,application/json,application/zip" aria-labelledby="import-file-label" aria-describedby="import-help" required disabled={state.importBusy}/>
                            <span className="home-file-trigger" aria-hidden="true">{translate("Выбрать файл")}</span>
                            <span id="import-file-name" className="home-file-name" aria-live="polite">{state.importFile?.name || translate("Файл не выбран")}</span>
                          </div>
                          <p id="import-status" role="status" aria-live="polite">{state.importStatus}</p>
                          <p id="import-error" role="alert">{state.importError}</p>
                          <ul id="import-diagnostics" aria-label={translate("Диагностика импорта")}>{state.importDiagnostics.map((diagnostic,index)=><li key={index}>{diagnostic}</li>)}</ul>
                          <div className="home-dialog-actions">
                            <Dialog.Close render={<Button/>}>{state.importBusy?translate("Закрыть"):translate("Отмена")}</Dialog.Close>
                            <Button type="submit" className="home-primary" disabled={state.importBusy}>{translate("Импортировать документ")}</Button>
                          </div>
                        </form>
                      </Dialog.Popup>
                    </Dialog.Portal>
                  </Dialog.Root>
                  <Dialog.Root open={createOpen} onOpenChange={open=>open?openCreate():setHomeDialog(null)}>
                    <Dialog.Trigger render={<Button id="open-create-document" className="home-primary" disabled={quotaFull}/>}>{translate("+ Новый документ")}</Dialog.Trigger>
                    <Dialog.Portal>
                      <Dialog.Backdrop className="home-dialog-backdrop"/>
                      <Dialog.Popup className="home-dialog" initialFocus={nameInput}>
                        <Dialog.Title className="home-dialog-title">{translate("Новый документ")}</Dialog.Title>
                        <form id="create-form" onSubmit={event=>{event.preventDefault();setCreateAttempted(true);actions.createDocument();}}>
                          <label htmlFor="document-name">{translate("Имя нового документа")}</label>
                          <TextInput id="document-name" ref={nameInput} value={state.documentName} onChange={event=>actions.changeDocumentName(event.currentTarget.value)} required maxLength={256} autoComplete="off" placeholder={translate("Например, Новый проект")}/>
                          <p className="home-create-feedback" role="status">{createAttempted&&state.busy?state.status:''}</p>
                          <p className="home-create-feedback" role="alert">{createAttempted?state.error:''}</p>
                          <div className="home-dialog-actions">
                            <Dialog.Close render={<Button/>}>{translate("Отмена")}</Dialog.Close>
                            <Button type="submit" className="home-primary" disabled={state.controlsDisabled}>{translate("Создать документ")}</Button>
                          </div>
                        </form>
                      </Dialog.Popup>
                    </Dialog.Portal>
                  </Dialog.Root>
                </div>
              </div>
              {!importOpen&&(state.importStatus||state.importError)&&<div className="home-import-feedback" role="status">{state.importError||state.importStatus} <Button onClick={()=>setHomeDialog('import')}>{translate("Открыть импорт")}</Button></div>}
              {catalog && <CatalogStorageUsage usage={catalog}/>}
              <section className="home-projects" aria-label={translate("Все документы")}>
                <div className="catalog-navigation">
                  <nav className="catalog-breadcrumbs" aria-label={translate("Папки документов")}>
                    <Button disabled={state.controlsDisabled} onClick={()=>actions.openFolder('')}>{translate("Все документы")}</Button>
                    {!catalog?.search&&pathSegments(catalog?.folder??'').map((part,index,parts)=><span key={index}>
                      <ChevronRight size={14} aria-hidden="true"/><Button disabled={state.controlsDisabled} onClick={()=>actions.openFolder(folderPath(parts.slice(0,index+1)))}>{part}</Button>
                    </span>)}
                  </nav>
                  <form className="catalog-search" onSubmit={event=>{event.preventDefault();actions.searchDocuments(catalogSearch);}}>
                    <TextInput type="search" maxLength={256} aria-label={translate("Поиск документов")} placeholder={translate("Поиск документов")} value={catalogSearch} onChange={event=>setCatalogSearch(event.currentTarget.value)}/>
                    <Button type="submit" disabled={state.controlsDisabled} aria-label={translate("Найти")}><Search size={16} aria-hidden="true"/></Button>
                    {!!catalog?.search&&<Button type="button" disabled={state.controlsDisabled} aria-label={translate("Очистить поиск")} onClick={()=>{setCatalogSearch('');actions.searchDocuments('');}}><X size={16} aria-hidden="true"/></Button>}
                  </form>
                </div>
                <ul id="document-list" aria-label={translate("Доступные документы")}>
                  {catalog?.folders.map(folder=><li key={'folder:'+folder}><button type="button" className="catalog-folder-card" onClick={()=>actions.openFolder(folderPath([...pathSegments(catalog.folder),folder]))}>
                    <span className="document-art"><Folder size={72} aria-hidden="true"/></span><span className="document-card-meta">{folder}</span>
                  </button></li>)}
                  <views.documentList.Component/>
                </ul>
                <div id="home-empty" className="home-empty" hidden={!catalog || catalog.count > 0 || catalog.folders.length > 0 || catalog.index > 0}>
                  <strong>{catalog?.search ? translate("Ничего не найдено") : translate("Пока нет документов")}</strong>
                  {!catalog?.search&&<Button disabled={quotaFull||state.controlsDisabled} onClick={openCreate}>{translate("Создать первый документ")}</Button>}
                </div>
                <nav id="home-pagination" className="pagination home-pagination" aria-label={translate("Страницы списка")} hidden={!catalog || (catalog.index === 0 && !catalog.canGoForward)}>
                  <Button id="previous" type="button" disabled={state.controlsDisabled || !catalog?.canGoBack} onClick={actions.previous}>{translate("Предыдущая")}</Button>
                  <span id="page-number">{catalog ? translate("Страница {0}",catalog.index + 1) : ''}</span>
                  <Button id="next" type="button" disabled={state.controlsDisabled || !catalog?.canGoForward} onClick={actions.next}>{translate("Следующая")}</Button>
                </nav>
              </section>
            </section>
            <section id="home-mcp-content" aria-label={translate("MCP-доступ")} hidden={state.homeView !== 'mcp'}>
              {state.authenticated&&state.homeView==='mcp'&&state.view==='documents'&&<views.mcp.Component/>}
            </section>
            <section id="home-settings-content" aria-labelledby="home-settings-title" hidden={state.homeView !== 'settings'}>
              <div className="home-heading"><h1 id="home-settings-title">{translate("Настройки приложения")}</h1></div>
              {state.authenticated&&state.homeView==='settings'&&state.view==='documents'&&<div className="home-settings-card">
                <section className="home-settings-block" aria-labelledby="home-theme-title">
                  <h2 id="home-theme-title">{translate("Тема приложения")}</h2>
                  <ApplicationThemeSwitch id="application-theme-settings" showLabels/>
                </section>
                <section className="home-settings-block" aria-labelledby="home-language-title">
                  <h2 id="home-language-title">{translate("Язык интерфейса")}</h2>
                  <ApplicationLanguageSwitch id="application-language-settings"/>
                  <small>{translate("При смене языка приложение перезагрузится.")}</small>
                </section>
              </div>}
            </section>
            <section id="home-profile-content" aria-labelledby="home-profile-title" hidden={state.homeView !== 'profile'}>
              <h1 id="home-profile-title">{translate("Мой профиль")}</h1>
              {state.authenticated&&state.homeView==='profile'&&state.view==='documents'&&<>
                {state.authenticationMode==='google'&&<views.accountProfile.Component/>}
                <div className={state.authenticationMode==='bearer'?'account-session':'account-signout'}>
                  {state.authenticationMode==='bearer'&&<p>{translate("Локальный доступ (Bearer)")}</p>}
                  <Button id="profile-signout" onClick={actions.signOut}><LogOut size={16} aria-hidden="true"/>
                    {state.authenticationMode==='bearer'?translate("Забыть токен"):translate("Выйти из аккаунта")}</Button>
                </div>
              </>}
            </section>
            <section id="home-admin-content" aria-labelledby="home-admin-title" hidden={state.homeView !== 'users'}>
              <div className="home-heading">
                <div>
                  <p className="eyebrow">{translate("Настройки пространства")}</p>
                  <h1 id="home-admin-title">{translate("Пользователи")}</h1>
                  <p className="home-description">{translate("Управление доступом к FigVam")}</p>
                </div>
              </div>
              <views.userAdmin.Component/>
            </section>
          </div>
        </div>
      </div>
      <div id="editor-view" hidden={state.view !== 'editor'}>
        <StableEditorShell shell={shell} views={views} active={state.authenticated&&state.view==='editor'}/>
        <DocumentPreview shell={shell} preview={preview}/>
      </div>
    </main>
    <div className="feedback" hidden={!!preview.guided}>
      {state.view==='editor'&&<><views.documentExport.Feedback/><views.history.feedback.Component/><RenameFeedback shell={shell}/></>}
      <p id="status" className={catalogStatus?'visually-hidden':undefined} role="status" aria-live="polite">{state.status}</p>
      <p id="error" role="alert">{state.error}</p>
      <Button id="retry" hidden={!state.error || !state.canRetry} onClick={actions.retry}>{translate("Повторить запрос")}</Button>
    </div>
  </DatasetNavigationContext.Provider></ImagePickerContext.Provider><ConfirmationDialog/></ApplicationThemeProvider>;
}
