import { createDocumentCommand } from '../api/document-commands';
import type { SearchActions, SearchResponse } from '../features/editor/document-search';
import { initializeApplicationLanguage } from '../i18n/language';
import { t as translate } from "../i18n/language";
import { confirmation, requestConfirmation } from '../ui/confirmation';
import { createComponentCreation } from '../features/components/component-creation';
import { createGuidedDocumentController } from '../features/guided/guided-document';
import { createComponentNavigation } from './component-navigation';
import { planComponentPlacement } from '../canvas/component-placement';
import type { LibraryEditorContext } from '../features/components/component-actions';
import { createAuthContext } from '../api/auth-client';
import { createAccountProfile } from '../features/home/account-profile';
import type { HomeView } from '../features/home/navigation';
import { createDocumentCreation } from '../features/home/document-creation';
import { ApiError, createApiClient, type ApiClient } from '../api/api-client';
import { createDocumentQueries } from '../api/document-queries';
import { createAuthenticationView, createDocumentListView, createHomeNavigation, createUserAdmin, createMcpAccess, createScreenDiagnostics, createComponents, createPresence, createMembers, createScreenVariants, createDatasets, createDocumentHistory, createEditorShell } from '../features/home/index';
import { createDocumentCollaboration } from '../features/collaboration/document-collaboration';
import { createCanvasViewport } from '../canvas/canvas-viewport';
import { createVisualScreens } from '../canvas/visual-screen';
import { createCanvasNodeEditor } from '../canvas/canvas-node-editor';
import { createVisualNodeEditor } from '../features/editor/visual-node-editor';
import { createLayers } from '../features/editor/layers';
import { createDocumentExport } from '../features/documents/document-export';
import { createScenarios } from '../features/interactions/scenarios';
import { createScreenResize } from '../features/editor/screen-resize';
import { createTokens } from '../features/tokens/tokens';
import { createStyles } from '../features/styles/styles';
import { createSessionLifecycle } from '../core/session';

import { element } from './dom';
import { createElement } from 'react';
import { flushSync } from 'react-dom';
import { createCanvasChrome } from './canvas-chrome';
import { createPreviewChrome } from './preview-chrome';
import { disposeApplicationRoot, mountApplicationRoot } from './application-root';
import { ApplicationShell } from './application-shell';
import { createDocumentShellModel, createDeletionViewModel, canEditDocument, NEW_SCREEN_DIMENSION_ERROR, parseNewScreenDimension } from './document-shell-state';
import { createApplicationShellState } from './application-shell-state';
import { createApplicationViews } from './application-views';
import { aborted, errorMessage } from '../api/decode';
import { parseUserStorageUsage, type DocumentListItem } from '../api/document-list';
import type { DeleteCatalogCommand } from '../features/home/document-list';
import { createDocumentMutations } from './document-mutations';
import { createPageCommands } from './page-commands';

import { createRequestRunner } from './request-runner';
import { createDocumentCatalog } from './document-catalog';
import { createNavigation } from './navigation';
import { createWorkspaceNavigation } from './workspace-navigation';
import { createDocumentWorkspace } from './document-workspace';
import { createDocumentSync } from './document-sync';
import { isValidBearerToken, logoutGoogleSession, readAuthenticationMode, restoreGoogleSession } from '../features/home/session-authentication';
import { createDocumentNavigator, type NavigatorKind, type RenameDraft } from '../features/editor/document-navigator';
const sessionState = createSessionLifecycle();
const auth = createAuthContext();
const { setToken } = sessionState;
// Synchronization reads must not supersede unrelated foreground work.
const startSynchronization = () => ({signal:sessionState.navigationSignal,current:sessionState.navigationEpoch});
const catalog = createDocumentCatalog();
const shellState = createApplicationShellState();
const documentShell = createDocumentShellModel();
const deletionView = createDeletionViewModel();
const getDocumentRole = () => documentShell.getSnapshot().quotaReadOnly ? "Viewer" : documentShell.getSnapshot().role;
const isEditorVisible = () => shellState.getSnapshot().view === 'editor';
const requestRunner = createRequestRunner(sessionState, {
  message,
  setBusy: busy => shellState.patch({ busy }),
  setControlsDisabled: controlsDisabled => shellState.patch({ controlsDisabled }),
});
function run(...args: Parameters<typeof requestRunner.run>) { return requestRunner.run(...args); }

const previewChrome=createPreviewChrome(),canvasChrome=createCanvasChrome();
const documentSearch:SearchActions={
  async search(options,signal){
    const id=workspace.documentId;if(!id)throw new Error(translate('Документ не открыт'));
    const query=new URLSearchParams({query:options.query,field:options.field,caseSensitive:String(options.caseSensitive),offset:String(options.offset),limit:'30'});
    if(options.revision!==undefined)query.set('revision',String(options.revision));
    const data=await request('/api/v1/documents/'+encodeURIComponent(id)+'/search?'+query,{},signal,()=>workspace.documentId===id&&!signal.aborted);
    if(!data||typeof data!=='object'||!('items' in data)||!Array.isArray(data.items)||!('revision' in data)||!Number.isSafeInteger(data.revision))throw new Error(translate('Некорректный результат поиска'));
    return data as SearchResponse;
  },
  async replace(options){
    const id=workspace.documentId,epoch=sessionState.navigationEpoch;
    if(!id||!canEditDocument(getDocumentRole())||visualNodeEditor.editPending||visualNodeEditor.hasDirtyDraft())throw new Error(translate('Сначала завершите редактирование.'));
    const current=()=>workspace.documentId===id&&sessionState.navigationEpoch===epoch;
    if(revisions.revision!==options.expectedRevision)throw new Error(translate('Результат устарел. Повторите поиск.'));
    const mutation=createDocumentCommand(id,'replace-document-text',options);
    const result=await mutation.execute({request,isCurrent:current,synchronize:ack=>synchronizeConfirmation(sessionState.navigationSignal,ack.revision,current,[],true)});
    if(result.kind==='rejected'&&result.error instanceof ApiError&&result.error.code==='NO_MATCHES')return 0;
    if(result.kind==='rejected'||result.kind==='conflict'||result.kind==='uncertain')throw result.error;
    if(result.kind!=='confirmed'||result.synchronization!=='synced')throw new Error(translate('Изменение подтверждено, но документ не обновился.'));
    return result.confirmation.affectedIds.length;
  },
  open(item){
    if(visualNodeEditor.editPending)return;
    void componentNavigation.navigateUsage({nodeId:item.nodeId,nodeName:item.name,kind:item.kind,pageId:item.pageId??null,pageName:item.pageName??null,
      screenId:item.screenId??null,screenName:item.screenName??null,ownerComponentId:item.componentId??null,ownerComponentName:item.componentName??null},item.variantId??undefined);
  }
};
const editorShell = createEditorShell({ documentSearch, storage: {
  read: async signal=>{
    const id=workspace.documentId;
    if(!id)throw new Error(translate("Документ не открыт"));
    const usage=parseUserStorageUsage(await request('/api/v1/documents/'+encodeURIComponent(id)+'/storage-usage',{},signal));
    if(workspace.documentId===id&&!signal.aborted)applyQuotaReadOnly(usage.readOnly===true);
    return usage;
  },
  maintain: async (clearHistory,deleteSavedVersions)=>{
    const id=workspace.documentId, expectedRevision=revisions.revision;
    if(!id||expectedRevision===null)throw new Error(translate("Документ не открыт"));
    const result=await request('/api/v1/documents/'+encodeURIComponent(id)+'/storage-maintenance',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({expectedRevision,clearHistory,deleteSavedVersions})},sessionState.navigationSignal);
    if(!result||typeof result!=='object'||!('beforeBytes' in result)||!('afterBytes' in result)||!('compacted' in result)||typeof result.beforeBytes!=='number'||typeof result.afterBytes!=='number'||typeof result.compacted!=='boolean')throw new Error(translate("Некорректный результат обслуживания"));
    if(workspace.documentId===id){documentHistory.prepare();void documentHistory.load();}
    return {beforeBytes:result.beforeBytes,afterBytes:result.afterBytes,compacted:result.compacted};
  }
}, guided: {graph:signal=>guideDocuments.graph(signal),graphPreview:(...args)=>guideDocuments.graphPreview(...args),disposeGraph:()=>guideDocuments.disposeGraph(),openGraphScreen:screen=>guideDocuments.openGraphScreen(screen),screens:signal=>guideDocuments.screens(signal),nodes:(id,signal)=>guideDocuments.nodes(id,signal),geometry:(id,signal)=>guideDocuments.geometry(id,signal),read:signal=>guideDocuments.read(signal),compile:(...args)=>guideDocuments.compile(...args),write:(changes,rev)=>guideDocuments.write(changes,rev),start:(...args)=>guideDocuments.start(...args),next:()=>guideDocuments.next(),togglePause:()=>guideDocuments.togglePause()}, canvasChrome, zoomIn:()=>canvasViewport.zoomIn(),zoomOut:()=>canvasViewport.zoomOut(),fitCanvas:()=>canvasViewport.fit(),actualSize:()=>canvasViewport.actualSize(),setGrid:next=>canvasViewport.setGrid(next),setShowDataPreview:next=>{canvasChrome.patch({showDataPreview:next});visualScreens.setShowDataPreview(next);},setShowPresenceCursors:next=>{canvasChrome.patch({showPresenceCursors:next});presence.setShowCursors(next);},addGuide:axis=>canvasViewport.addGuide(axis), previewChrome, previewComparisonSession:()=>visualScreens.comparisonSession(), leaveAuthoring:()=>{void componentNavigation.leave();},setAuthoringSample:index=>componentNavigation.selectSample(index), openPreview:()=>{if(!componentNavigation.root){canvasNodes.exitPathEditor();visualScreens.openPreview();diagnostics.refresh();}}, closePreview:()=>{visualScreens.closePreview();diagnostics.refresh();},openDataset:id=>{const open=()=>{if(previewChrome.getSnapshot().active)visualScreens.closePreview();editorShell.showDatasets();datasets.select(id);};if(scenarios.requestLeave(open))open();},configurePlayground:patch=>visualScreens.configurePlayground(patch),restorePlayground:()=>visualScreens.restorePlayground(),refreshPlaygroundSource:()=>void visualScreens.refreshPlaygroundSource(),loadPlaygroundChoices:kind=>void visualScreens.loadPlaygroundChoices(kind),loadPlaygroundFixture:id=>visualScreens.loadPlaygroundFixture(id),clearPlaygroundJournal:()=>visualScreens.clearPlaygroundJournal(),duplicatePlayground:()=>void visualScreens.duplicatePlayground(),activateComparison:()=>visualScreens.activateComparison(),closeComparison:()=>visualScreens.closeComparison(),changePlaygroundEnvironment:patch=>visualScreens.changePlaygroundEnvironment(patch),setPlaygroundVariable:(id,value,item,surface)=>void visualScreens.setPlaygroundVariable(id,value,item,surface),setPlaygroundInspectState:(states,control,variant)=>void visualScreens.setPlaygroundInspectState(states,control,variant),selectPlaygroundRuntimeTarget:id=>visualScreens.selectPlaygroundRuntimeTarget(id),selectPlaygroundSlot:id=>visualScreens.selectPlaygroundSlot(id),inspectPreview:(open,surface,offset)=>visualScreens.inspectPreview(open,surface,offset),inspectCollections:(open,repeater,item,offset)=>visualScreens.inspectCollections(open,repeater,item,offset),changeCollection:(repeater,event,value)=>visualScreens.changeCollection(repeater,event,value), changePreviewTheme:theme=>{visualScreens.changeTheme(theme);components.refreshView();diagnostics.refresh();}, changePreviewMode:mode=>visualScreens.changePreviewMode(mode), changeResponsiveWidth:width=>visualScreens.changeResponsiveWidth(width), resetPreview:()=>visualScreens.resetPreview(), previewBack:()=>visualScreens.goBack(), retryRender:()=>{if(previewChrome.getSnapshot().playground||layers.sourceNodes)visualScreens.retry();else void loadSelectedScreen();}, beforePrototypeLeave: next => scenarios.requestLeave(next), navigateStyle: id => styles.select(id), addTool: kind => {if(kind==='Path')return canvasNodes.startPen();canvasNodes.exitPathEditor();return visualNodeEditor.addFromToolbar(kind);},exitPathEditor:()=>canvasNodes.exitPathEditor(),pathAction:action=>canvasNodes.pathAction(action), canInsertImage:()=>componentEditorContext().canInsert, insertImage:id=>{if(!componentEditorContext().canInsert)return false;if(!visualNodeEditor.insertImage(id))return false;editorShell.showEditor();return true;}, createPage, document: documentShell, deletion: deletionView, renameDocument, retryDeletion, createScreen, refreshPages: () => { void refreshPages(); } });
const views = createApplicationViews();
initializeApplicationLanguage();
mountApplicationRoot(createElement(ApplicationShell, { shell: editorShell, views, model: shellState, actions: {
  signOut: () => { void signOut(); },
  createDocument: () => { void documentCreation.createDocument(); }, changeDocumentName: documentName => shellState.patch({ documentName }),
  chooseImportFile: importFile => shellState.patch({ importFile }), importDocument: () => { void documentCreation.importDocument(); },
  refresh: () => { void loadList(); },
  openFolder: path => { catalog.selectFolder(path); shellState.patch({documentName:''}); void loadList(); },
  searchDocuments: query => { catalog.selectSearch(query); void loadList(); },
  previous: () => { const page = catalog.previous(); if (page) void loadList(page.index, page.cursor); },
  next: () => { const page = catalog.next(); if (page) void loadList(page.index, page.cursor); },
  retry: () => { void requestRunner.retry(); },
} }));
const authenticationView = createAuthenticationView(views.authentication, submitBearerToken);
const documentListView = createDocumentListView(views.documentList, deleteCatalogDocument, (path,signal)=>request.readPng(path,{},signal),
  async operation => {
    const session=sessionState.sessionEpoch;
    let epoch=sessionState.navigationEpoch;
    const active=()=>sessionState.sessionEpoch===session&&sessionState.navigationEpoch===epoch&&shellState.getSnapshot().view==='documents';
    const result=await operation.execute({request,isCurrent:active,synchronize:async()=>{
      const loading=loadList();epoch=sessionState.navigationEpoch;await loading;
      return active()&&shellState.getSnapshot().catalog!==null;
    }});
    if(!active())return;
    if(result.kind==='confirmed'){
      if(result.synchronization!=='synced')message('',translate("Команда подтверждена. Повторите обновление документа."));
    }else if(result.kind==='uncertain'||result.kind==='rejected'||result.kind==='conflict')throw result.error;
  });
const homeNavigation = createHomeNavigation(views.homeNavigation, selectHomeView);
const userAdmin = createUserAdmin(views.userAdmin, auth);
function selectHomeView(view: HomeView) {
  const selected = view==='users'&&!homeNavigation.isAdmin()?'documents':view;
  shellState.patch({ homeView: selected });
  homeNavigation.select(selected);
  if (selected==='mcp') mcpAccess.show(); else mcpAccess.reset();
  if (selected==='profile'&&auth.isGoogleMode()) accountProfile.show(); else accountProfile.reset();
  if (selected==='users') void userAdmin.show(homeNavigation.isAdmin()); else userAdmin.hide();
}
const pageSize = 20;
const workspace = createDocumentWorkspace(sessionState, resetWorkspaceViews, {
  start: () => startLive(),
  stop: () => stopLive(),
});
const { selection: selectionState, revisions } = workspace;
let selectionIntent = 0;
let screenRead: AbortController | null = null;
let pendingScreen: { signal: AbortSignal; nodes: Promise<NonNullable<typeof layers.sourceNodes>> } | null = null;
function cancelScreenRead() {
  screenRead?.abort(); screenRead = null; pendingScreen = null;
}
let statusDismissTimer: ReturnType<typeof setTimeout> | undefined;
let pendingBearerSignIn = false;
const request: ApiClient = createApiClient({
  auth,
  getToken: () => sessionState.token,
  getSessionEpoch: () => sessionState.sessionEpoch,
  getSessionSignal: () => sessionState.signal,
  onUnauthorized: () => {
    const signInFailed = pendingBearerSignIn;
    clearSession();
    if (signInFailed) {
      authenticationView.setError(translate("Не удалось войти. Проверьте токен и попробуйте снова."));
      authenticationView.focusToken();
    } else message('', translate("Сессия завершена. Войдите повторно."));
  }
});

const accountProfile = createAccountProfile(views.accountProfile, request);

const documentCreation = createDocumentCreation({
  auth,
  shellState, request, run, message, navigate, loadList, session: sessionState,
  onUnauthorized: () => { clearSession(); message('', translate("Сессия завершена. Войдите повторно.")); }
});

const diagnostics: ReturnType<typeof createScreenDiagnostics> = createScreenDiagnostics({ model: views.diagnostics,
  request, pageSize, feedback:previewChrome.design,
  openLayer: (id, current) => {
    const select = () => {
      if (!current()) return;
      if (!layers.currentSnapshot()) { message('', translate("Слои ещё загружаются. Повторите переход.")); return; }
      if (componentNavigation.root && !layers.findLayer(id)) componentNavigation.clear();
      if (layers.selectFromCanvas(id)) {
        editorShell.showEditor();
        editorShell.rightTab.publish('design');
        const bounds=visualScreens.designModel?.boxes.get(id)?.bounds;
        if(bounds && bounds.width>0 && bounds.height>0)canvasViewport.focusBounds(bounds);
      } else message('', translate("Слой больше недоступен. Обновите страницы."));
    };
    if (scenarios.requestLeave(select)) select();
  },
  openDataset: (id, current) => {
    const open = () => {
      if (!current()) return;
      if (previewChrome.getSnapshot().active) visualScreens.closePreview();
      editorShell.showDatasets(); datasets.select(id);
    };
    if (scenarios.requestLeave(open)) open();
  },
  fitText: (issue,apply) => {
    const model=visualScreens.designModel, node=issue.nodeId&&model?.nodes.get(issue.nodeId);
    const h=issue.evidence?.contentHeight,w=issue.evidence?.contentWidth;
    if(!['Owner','Editor'].includes(getDocumentRole()??'')||!node||!model||node.kind!=='Text'||model.revision!==revisions.revision||screenVariants.selectedManualVariantId||screenVariants.selectedBreakpointId||typeof h!=='number'||typeof w!=='number'||!Number.isFinite(h)||!Number.isFinite(w)||h<1||w<1)return false;
    const value=(key:string)=>node.properties[key]??model.kinds.get(node.kind)?.properties[key]?.defaultValue;
    const fixed=(key:string)=>{const v=value(key);return v?.type==='enum'&&v.value==='Fixed';};
    if(!fixed('widthMode')||!fixed('heightMode'))return false;
    const wrap=value('wrap');
    if(wrap?.type==='boolean'&&wrap.value&&Number(issue.evidence?.extraHeight??0)<=1)return false;
    if(!apply)return true;
    const properties:Record<string,{type:'number';value:number}>={height:{type:'number',value:Math.ceil(h)}};
    if(wrap?.type==='boolean'&&!wrap.value)properties.width={type:'number',value:Math.ceil(w)};
    return visualNodeEditor.editBatch([{action:'set',nodeId:node.id,expectedParentId:node.parentId,properties}],model.revision);
  },
  getContext: () => ({ documentId: workspace.documentId, screen: selectionState.selectedScreen, revision: revisions.revision, token: sessionState.token, navigationEpoch: sessionState.navigationEpoch, isEditorVisible: isEditorVisible() }),
  getAuditContext: () => workspace.documentId&&selectionState.selectedScreen&&revisions.revision!==null&&isEditorVisible()&&
    !componentNavigation.root&&!previewChrome.getSnapshot().active ? {documentId:workspace.documentId,screenId:selectionState.selectedScreen,
    revision:revisions.revision,theme:visualScreens.currentTheme,variantId:screenVariants.selectedManualVariantId,
    breakpointId:screenVariants.selectedBreakpointId,designWidth:screenVariants.designWidth,navigationEpoch:sessionState.navigationEpoch}:null
});
const screenResize: ReturnType<typeof createScreenResize> = createScreenResize({ model: views.screenResize,
  request, refreshPages: synchronizeWorkspace,
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; }, get documentRole() { return getDocumentRole(); },
    get selectedScreen() { return selectionState.selectedScreen; }, get hasLayerSelection() { return layers.selectedIds.length>0; }, get screensItems() { return selectionState.screens; },
    get generation() { return sessionState.generation; }, get token() { return sessionState.token; },
    get navigationEpoch() { return sessionState.navigationEpoch; }, get revision() { return revisions.revision; }
  }
});

const documentQueries = createDocumentQueries(request);
const componentNavigation=createComponentNavigation({request,queries:documentQueries,selection:selectionState,chrome:canvasChrome,shell:editorShell,
  layers:()=>layers,viewport:()=>canvasViewport,designModel:()=>visualScreens.designModel,run,
  refreshWorkspace:(...args)=>documentSync.refreshForegroundWorkspace(...args),documentId:()=>workspace.documentId,
  revision:()=>revisions.revision,editPending:()=>visualNodeEditor.editPending,requestLeave:next=>scenarios.requestLeave(next),
  resetPanels:()=>{diagnostics.reset();scenarios.reset();screenVariants.reset();},refreshComponents:()=>components.refreshView(),
  bumpSelection:()=>{selectionIntent++;},renderCanvas,selectScreenVariant:(id,signal,current)=>screenVariants.selectFromSearch(id,signal,current)});
const guideDocuments=createGuidedDocumentController({request,queries:documentQueries,
  context:()=>({documentId:workspace.documentId,revision:revisions.revision,epoch:sessionState.navigationEpoch,editable:canEditDocument(getDocumentRole())}),
  synchronize:synchronizeConfirmation,authoring:()=>!!componentNavigation.root,editPending:()=>visualNodeEditor.editPending,
  open:(...args)=>visualScreens.openGuidedPreview(...args),openGraphScreen:screen=>{
    if(!screen.pageId||!selectionState.pages.some(page=>page.id===screen.pageId))return;
    const open=()=>{
      editorShell.showEditor();
      if(screen.pageId!==selectionState.selectedPage)openPage(screen.pageId!,screen.id);
      else selectScreen(screen.id);
    };
    if(scenarios.requestLeave(open))open();
  },next:()=>visualScreens.advanceGuided(),togglePause:()=>visualScreens.toggleGuidedPause()});
const componentCreation=createComponentCreation({request,
  context:()=>({documentId:workspace.documentId,revision:revisions.revision,editable:canEditDocument(getDocumentRole()),
    editPending:visualNodeEditor.editPending,variantId:screenVariants.selectedVariantId,selectedIds:layers.selectedIds}),
  run,synchronize:(signal,revision,current)=>synchronizeConfirmation(signal,revision,current,[],true),openSource:(id)=>componentNavigation.open(id)});
const findRole = documentQueries.findRole;

const mcpAccess = createMcpAccess(views.mcp, request);

const { start: startLive, stop: stopLive } = createDocumentCollaboration({
  auth,
  request,
  workspace: {
    get documentId() { return workspace.documentId; },
    get revision() { return revisions.revision; },
    get token() { return sessionState.token; }
  },
  isEditorVisible,
  readRevision: (signal, targetRevision, changes) => documentSync.readConfirmedEvents(signal, targetRevision, changes),
  onRecovering: () => {workspace.markRecovering();presence.streamLost();},
  onPresence: event => presence.receive(event),
  onConnected: () => workspace.markReady(),
  onConnectionStatus: (connectionStatus, connectionState) => documentShell.patch({ connectionStatus, connectionState }),
  onAccessLost: closeInaccessibleDocument,
  readRole: documentQueries.findRole, onRoleChanged: setDocumentRole,
  onUnauthorized: () => {
    clearSession();
    message('', translate("Сессия завершена. Войдите повторно."));
  }
});

const documentExport: ReturnType<typeof createDocumentExport> = createDocumentExport({
  auth,
  model: views.documentExport, isEditorVisible, getContext: () => ({ token: sessionState.token, documentId: workspace.documentId, documentRole: getDocumentRole(), revision: revisions.revision, navigationEpoch: sessionState.navigationEpoch }),
  onUnauthorized: () => {
    clearSession();
    message('', translate("Сессия завершена. Войдите повторно."));
  }
});

const tokens: ReturnType<typeof createTokens> = createTokens({
  models:views.tokens,showEditor:editorShell.showEditor,selectLayer:id=>layers.selectById(id),request,
  getContext: () => ({ documentId: workspace.documentId, documentRole: getDocumentRole(), revision: revisions.revision, generation: sessionState.navigationEpoch, navigationEpoch: sessionState.navigationEpoch }),
  startRequest: startSynchronization, readPages: (signal, revision) => revision === undefined ? readPages(signal) : synchronizeConfirmation(signal, revision)
});
const styles: ReturnType<typeof createStyles> = createStyles({
  models:views.styles,selectLayer:id=>{editorShell.showEditor();editorShell.rightTab.publish('design');layers.selectById(id);},request, getTokens: () => tokens.items,
  getContext: () => ({ documentId: workspace.documentId, documentRole: getDocumentRole(), revision: revisions.revision, generation: sessionState.navigationEpoch, navigationEpoch: sessionState.navigationEpoch }),
  startRequest: startSynchronization, readPages: (signal, revision) => revision === undefined ? readPages(signal) : synchronizeConfirmation(signal, revision)
});
const components: ReturnType<typeof createComponents> = createComponents({
  model: views.components, request, pageSize,
  openSource: rootId => { void componentNavigation.open(rootId); },
  openPlayground:openComponentPlayground,
  navigateUsage: usage => { void componentNavigation.navigateUsage(usage); },
  canReturnFromUsage:()=>componentNavigation.canReturn,
  returnFromUsage:()=>{void componentNavigation.returnFromUsage();},
  getEditor: componentEditorContext,
  createComponent: componentCreation.create,
  synchronizePackage: revision => synchronizeWorkspace(revision, true),
  editContract: (edit,revision) => componentEditorContext().canEdit&&visualNodeEditor.editLibraryContract(edit,revision),
  insertInstance: id => {
    const model=visualScreens.designModel,placement=componentInsertPlacement();
    const inserted=!!model&&!!placement&&componentEditorContext().canInsert&&visualNodeEditor.insertComponent(id,placement,model.revision);
    if(inserted)editorShell.inspectorTarget.publish('layer');
    return inserted;
  },
  applyTemplate: target => {
    const model=visualScreens.designModel,ctx=componentEditorContext();
    return !!model&&ctx.canEdit&&ctx.selected?.id===target.edit.nodeId&&visualNodeEditor.editBatch([target.edit],model.revision);
  },
  resourceName: (kind,id) => kind==='token' ? tokens.items.find(t=>t.id===id)?.name : kind==='style' ? styles.items.find(s=>s.id===id)?.name : undefined,
  getContext: () => ({ documentId: workspace.documentId, revision: revisions.revision, catalogRevision: revisions.catalogRevision, theme: previewChrome.getSnapshot().playground?.editorTheme??previewChrome.getSnapshot().theme })
});
const screenVariants: ReturnType<typeof createScreenVariants> = createScreenVariants({ model: views.screenVariants,
  request, refreshPages: revision => synchronizeWorkspace(revision, true),
  onSelectionChanged: () => { selectionIntent++;layers.refreshEditingAccess();visualNodeEditor.refresh();components.refreshView();renderCanvas();diagnostics.refresh(); }, onStructureAvailabilityChanged: () => visualNodeEditor.refresh(), pageSize,
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; }, get documentRole() { return getDocumentRole(); },
    get selectedScreen() { return selectionState.selectedScreen; }, get revision() { return revisions.revision; },
    get catalogRevision() { return revisions.catalogRevision; },
    get token() { return sessionState.token; }, get navigationEpoch() { return sessionState.navigationEpoch; }
  }
});
const datasets: ReturnType<typeof createDatasets> = createDatasets({
  model: views.datasets, request, pageSize, openUsage:usage=>{void componentNavigation.navigateUsage(usage);}, isActive:()=>editorShell.mode.getSnapshot()==='datasets',
  getContext: () => ({ documentId: workspace.documentId, documentRole: getDocumentRole(), revision: revisions.revision, catalogRevision: revisions.catalogRevision, token: sessionState.token, generation: sessionState.navigationEpoch, navigationEpoch: sessionState.navigationEpoch }),
  startRequest: startSynchronization,
  synchronizeConfirmation: (signal, revision, current) => synchronizeConfirmation(signal, revision, current),
  refreshWorkspace: (signal, current) => documentSync.refreshForegroundWorkspace(signal, 0, current), run
});
editorShell.mode.subscribe(()=>{if(editorShell.mode.getSnapshot()==='datasets')void datasets.load();});
function discardDocumentReceipts(id: string, keepDeletion = false) {
  documentHistory.discardDocument(id);
  documentMutations.discardDocument(id, keepDeletion);
}
function discardDocumentEdits(id: string, keepReceipts = false) {
  guideDocuments.discard(id); componentCreation.discard(id);
  scenarios.clearDocumentCommands(id); pageCommands.discard(id); visualNodeEditor.clearDocument(id);
  layers.discardDocument(id); screenResize.discardDocument(id);
  screenVariants.discardDocument(id); datasets.discardDocument(id,keepReceipts); tokens.discardDocument(id);
  styles.discardDocument(id);
  if (!keepReceipts) discardDocumentReceipts(id);
  visualScreens.clearPropertyPreviews(); requestRunner.clearRetry();
}
function setDocumentRole(role: string) {
  const previous=documentShell.getSnapshot().role;
  if(previous===role||!workspace.documentId)return;
  selectionState.cancelNavigation();
  cancelScreenRead();
  documentShell.patch({role});
  visualScreens.invalidateDocumentAccess();
  const id=workspace.documentId,epoch=sessionState.navigationEpoch;
  if(canEditDocument(previous)&&!canEditDocument(role)){
    discardDocumentEdits(workspace.documentId);
    scenarios.reset(); datasets.reset(); tokens.reset(); styles.reset();
    screenResize.resetDraft(); documentExport.reset(); resetDocumentRename(); documentHistory.reset();
    documentShell.patch({pageBusy:false,renameBusy:false});
  }
  // Reload read-only data on demotion and restore controls on promotion.
  void readPages(sessionState.navigationSignal,0,null,()=>workspace.documentId===id&&sessionState.navigationEpoch===epoch&&documentShell.getSnapshot().role===role).catch(error=>{
    if(!aborted(error)&&workspace.documentId===id&&sessionState.navigationEpoch===epoch&&documentShell.getSnapshot().role===role)message('',errorMessage(error));
  });
  documentHistory.prepare(); void documentHistory.load();
  members.prepare(documentShell.getSnapshot().role);
  datasets.refreshAccess(); tokens.refreshAccess(); layers.refreshMoveAvailability();
  renderPages(); canvasViewport.render(); screenResize.render(); visualNodeEditor.refresh(); documentExport.render();
}
function applyQuotaReadOnly(value:boolean){
  if(documentShell.getSnapshot().quotaReadOnly===value)return;
  documentShell.patch({quotaReadOnly:value});
  documentHistory.prepare();void documentHistory.load();
  members.prepare(documentShell.getSnapshot().role);
  datasets.refreshAccess();tokens.refreshAccess();layers.refreshMoveAvailability();
  renderPages();canvasViewport.render();screenResize.render();visualNodeEditor.refresh();documentExport.render();
}
/** All document-scoped views and subscriptions are reset through one transition. */
function resetWorkspaceViews(previousDocument: string | null) {
  editorShell.assetContext.publish(null);
  editorShell.showEditor();
  editorShell.settingsSection.publish('collaboration');
  componentNavigation.reset();
  requestRunner.clearRetry();
  message();
  shellState.patch({ busy: false, controlsDisabled: false });
  editorShell.menu.publish(null);
  editorShell.documentPanel.publish(null);editorShell.inspectorTarget.publish('layer');
  canvasViewport.resetDocument();
  // Navigation releases workspace resources, not the session's command receipts.
  // Late acknowledgements for deletion/history are reconciled on the original document.
  if (previousDocument) discardDocumentEdits(previousDocument, true);
  cancelScreenRead();
  presence.stop();
  diagnostics.reset(); scenarios.reset(); members.reset(); documentExport.reset();
  documentHistory.reset(); tokens.reset(); styles.reset(); components.reset(); datasets.reset();
  screenVariants.reset(); screenResize.resetDraft(); resetDocumentRename();
  visualScreens.clearPropertyPreviews();
  documentShell.patch({ role: null, quotaReadOnly:false, pageBusy: false, revisionLabel: '', title: '' });
  layers.reset(); renderPages(); renderCanvas();
}
function closeInaccessibleDocument(status: number) {
  const id = workspace.documentId;
  if (!id) return;
  // Access loss may arrive via SSE before the acknowledgement of our own deletion.
  // Release the workspace immediately, but let that specific command settle.
  if (documentMutations.detachDeletionOnAccessLoss(id, () => {
    discardDocumentReceipts(id, true);
    shellState.patch({ view: 'none' });
    workspace.transition(null);
    document.title = translate("FigVam — доступ потерян");
    renderScreens();
  })) return;
  discardDocumentReceipts(id);
  shellState.patch({ view: 'none' });
  history.replaceState(null, '', '/');
  const loading = loadList(), epoch = sessionState.navigationEpoch;
  void loading.then(() => {
    if (sessionState.navigationEpoch !== epoch || !sessionState.token) return;
    message(translate("Доступ к документу больше не предоставлен."), status === 404
      ? translate("Документ удалён или больше недоступен.")
      : translate("Доступ к документу потерян. Запросите права у владельца и откройте документ снова."));
  });
}

function message(status = '', error = '') {
  clearTimeout(statusDismissTimer);
  statusDismissTimer = undefined;
  shellState.patch({ status, error, canRetry: requestRunner.canRetry });
  // Progress and errors are persistent; successful editor notifications expire.
  if (status && !error && !status.endsWith('…') && shellState.getSnapshot().view === 'editor') {
    statusDismissTimer = setTimeout(() => {
      if (shellState.getSnapshot().status === status) shellState.patch({ status: '' });
      statusDismissTimer = undefined;
    }, 4000);
  }
}

function clearSession() {
  pendingBearerSignIn = false;
  confirmation.cancel();
  documentCreation.reset();
  pageCommands.clear();
  documentMutations.clear(); datasets.clearCommands(); screenVariants.clearCommands(); tokens.clearCommands(); styles.clearCommands();
  scenarios.clearCommands(); layers.clearCommands();
  workspace.transition(null);
  setToken('');
  auth.setCsrf('');
  homeNavigation.setAdmin(false);
  selectHomeView('documents');
  documentHistory.clearCommands(); screenResize.clear();
  visualNodeEditor.clear();
  authenticationView.clearToken();
  authenticationView.setError('');
  shellState.patch({ documentName: '' });
  documentListView.clear();
  renderCanvas();
  documentShell.patch({ screenPreset: '1440x900', screenWidth: '1440', screenHeight: '900', pageBusy: false, title: '', revisionLabel: '' });
  resetDocumentRename();
  document.title = translate("FigVam — документы");
  shellState.patch({ authenticated: false, view: 'none', busy: false, controlsDisabled: false, catalog: null });
  authenticationView.setVisible(true);
  catalog.reset();
  requestRunner.clearRetry();
  message();
}

const members: ReturnType<typeof createMembers> = createMembers({ model: views.members,
  request, findRole, openDocument, loadList, message,
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; },
    get documentRole() { return documentShell.getSnapshot().role; },
    get canWrite() { return getDocumentRole()==='Owner'; },
    get navigationEpoch() { return sessionState.navigationEpoch; },
    get token() { return sessionState.token; }
  }
});

const documentHistory: ReturnType<typeof createDocumentHistory> = createDocumentHistory({ models: views.history,
  request, pageSize, refreshPages: synchronizeWorkspace,
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; },
    get documentRole() { return getDocumentRole(); },
    get navigationEpoch() { return sessionState.navigationEpoch; },
    get token() { return sessionState.token; },
    get revision() { return revisions.revision; }
  }
});

const layers: ReturnType<typeof createLayers> = createLayers({
  editLayerProperties:(id,properties)=>revisions.revision!==null&&visualNodeEditor.editBatch([{action:'set',nodeId:id,properties}],revisions.revision),
  deleteMultiple:ids=>{const model=visualScreens.designModel;if(!model)return false;const selected=new Set(ids);return visualNodeEditor.editBatch(ids.filter(id=>{for(let p=model.nodes.get(id)?.parentId;p;p=model.nodes.get(p)?.parentId)if(selected.has(p))return false;return true;}).map(nodeId=>({action:'delete',nodeId})),model.revision);},
  model: views.layers, setMoveEnabled:layerMoveEnabled=>documentShell.patch({layerMoveEnabled}), element, request, closeInaccessibleDocument, message,
  cachedSourceNodes: (id, screen, revision) => visualScreens.cachedSourceNodes(id, screen, revision),
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; },
    get documentRole() { return componentNavigation.variant||screenVariants.selectedVariantId?'Viewer':getDocumentRole(); },
    get selectedScreen() { return selectionState.selectedScreen; },
    get revision() { return revisions.revision; },
    get navigationEpoch() { return sessionState.navigationEpoch; },
    get token() { return sessionState.token; }
  },
  runPageRefresh: runSynchronization,
  readCurrentPages: (signal, isCurrent, reveal, revision) => revision === undefined ? readPages(signal, 0, null, isCurrent, reveal) : synchronizeConfirmation(signal, revision, isCurrent, reveal),
  beforeSelectionChange: next => scenarios.requestLeave(next),
  onSelectionIntent: () => { selectionIntent++; editorShell.inspectorTarget.publish('layer'); },
  onSelectionCleared: () => { screenResize.render(); scenarios.clearLayerSelection(); visualScreens.syncSelection(); visualNodeEditor.refresh(); components.refreshView(); },
  onLayerSelected: () => { screenResize.render(); scenarios.onLayerSelected(); visualScreens.syncSelection(); visualNodeEditor.refresh(); components.refreshView(); }
});

const scenarios: ReturnType<typeof createScenarios> = createScenarios({
  models:views.scenarios,element, request, pageSize,
  prototypeVisible:()=>editorShell.rightTab.getSnapshot()==='prototype',subscribePrototype:editorShell.rightTab.subscribe,
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; },
    get documentRole() { return getDocumentRole(); },
    get revision() { return revisions.revision; },
    get selectedScreen() { return selectionState.selectedScreen; },
    get layerSelection() { return layers.selection; },
    get token() { return sessionState.token; },
    get navigationEpoch() { return sessionState.navigationEpoch; }
  },
  findLayer: layers.findLayer,
  setInteractiveNodes: layers.setInteractiveNodes,
  selectSource: id => { layers.selectFromCanvas(id); },
  reloadPages: (targetRevision, isCurrent) =>
    runSynchronization((signal,current)=>targetRevision === null ? readPages(signal,0,null,()=>current()&&isCurrent()) : synchronizeConfirmation(signal,targetRevision,()=>current()&&isCurrent())),
  findRole,
  setDocumentRole,
  closeInaccessibleDocument
});

function loadList(index=0,cursor:string|null|undefined=null){return workspaceNavigation.loadList(index,cursor);}
function openDocument(id:string){return workspaceNavigation.openDocument(id);}

function deleteCatalogDocument(item:DocumentListItem,command:DeleteCatalogCommand){return documentMutations.deleteCatalogDocument(item,command);}

function navigatorCanEdit() {
  return canEditDocument(getDocumentRole());
}
function navigatorEditState(kind: NavigatorKind) {
  return selectionState.renameDraft(kind);
}
function setNavigatorEditState(kind: NavigatorKind, value: RenameDraft | null) {
  selectionState.setRenameDraft(kind, value);
}
function renderNavigatorKind(kind: NavigatorKind, synchronous=false) {
  if (kind === 'page') renderPages(synchronous);
  else {renderScreens();if(synchronous)renderPages(true);}
}
function startNavigatorNameEdit(kind: NavigatorKind, id: string, name: string) {
  if (!navigatorCanEdit() || documentShell.getSnapshot().pageBusy) return;
  setNavigatorEditState(kind === 'page' ? 'screen' : 'page', null);
  setNavigatorEditState(kind, {id, value:name, original:name});
  renderNavigatorKind(kind);
}
function discardNavigatorRename(kind: NavigatorKind, id: string, restoreFocus = true) {
  if (navigatorEditState(kind)?.id !== id) return;
  setNavigatorEditState(kind, null);
  renderNavigatorKind(kind,restoreFocus);
  if (restoreFocus) document.querySelector<HTMLElement>('[data-editor-menu="' + kind + ':' + id + '"] > summary')?.focus({ preventScroll: true });
}
function renderPages(synchronous=false) {
  navigatorView.render(selectionState.navigatorState(navigatorCanEdit()),synchronous);
}
function selectPage(id: string) {
  if(componentNavigation.root)componentNavigation.clear();
  if (selectionState.selectedPage !== id && !scenarios.requestLeave(() => selectPage(id))) return;
  selectionIntent++;
  if (selectionState.selectedPage === id) {
    selectionState.togglePage();
    renderPages(true);
    element('pages').querySelector<HTMLElement>('[data-page-id="' + id + '"]')?.focus();
    return;
  }
  openPage(id);
}
function openPage(id: string, preferredScreen?:string) {
  confirmation.cancel();
  layers.onScreenContextChanged();
  selectionState.selectPage(id);
  cancelScreenRead();
  diagnostics.reset(); scenarios.reset(); screenVariants.reset(); layers.reset();
  renderScreens(); void loadPageScreens(id,preferredScreen);
}
function selectScreen(id: string) {
  if(componentNavigation.root)componentNavigation.clear();
  if ((selectionState.selectedScreen !== id || layers.selection) && !scenarios.requestLeave(() => selectScreen(id))) return;
  selectionIntent++;
  if (selectionState.selectedScreen !== id) openScreen(id);
  else {
    layers.clearSelection();
    renderPages(); renderCanvas();
  }
}
function openScreen(id: string) {
  confirmation.cancel();
  layers.onScreenContextChanged(); selectionState.selectScreen(id);
  diagnostics.reset(); scenarios.reset(); layers.reset(); screenVariants.reset();
  void loadSelectedScreen();
}

async function loadPageScreens(page: string, preferredScreen?:string) {
  const id = workspace.documentId, revision = revisions.revision, signal = selectionState.navigationSignal;
  if (!id || revision === null) return;
  const current = () => !signal.aborted && id === workspace.documentId && revision === revisions.revision &&
    page === selectionState.selectedPage && selectionState.loading;
  try {
    const empty = revisions.catalogRevision === revision && selectionState.pages.some(item => item.id === page && item.childCount === 0);
    const screens = selectionState.cachedScreens(page, revision) ??
      (empty ? [] : (await documentQueries.readScreens(id, page, signal, current, revision))?.items);
    if (!current() || !screens) return;
    selectionState.acceptPageScreens(page, revision, screens);
    if(preferredScreen&&screens.some(item=>item.id===preferredScreen))selectionState.selectScreen(preferredScreen);
    await loadSelectedScreen();
  } catch (error) {
    if (current()) reportNavigationFailure(error);
  }
}

async function loadSelectedScreen() {
  const { navigationSignal, selectedScreen: screen } = selectionState;
  if (!screen) { renderScreens(); return; }
  cancelScreenRead();
  const controller = new AbortController();
  screenRead = controller;
  const signal = AbortSignal.any([controller.signal, navigationSignal]);
  try {
    await documentSync.readLocalScreen(signal, () => !layers.sourceNodes);
  } catch (error) {
    if (!signal.aborted) reportNavigationFailure(error);
  } finally {
    if (screenRead === controller) screenRead = null;
  }
}

function reportNavigationFailure(error: unknown) {
  if (aborted(error)) return;
  if (error instanceof ApiError && (error.status === 403 || error.code === 'DOCUMENT_NOT_FOUND')) {
    closeInaccessibleDocument(error.status);
    return;
  }
  message('', errorMessage(error));
}
function renderScreens(reuseResources = false) {
  renderPages();
  renderCanvas(reuseResources); screenResize.render();
  const activeScreen = selectionState.activeScreen;
  documentShell.patch({ layersTitle: activeScreen
    ? translate("Слои · {0}",activeScreen.name ?? translate('Экран ') + (selectionState.screens.indexOf(activeScreen) + 1))
    : translate("Слои выбранного экрана") });
  // Only suggest creation on the first empty page. Opening the popover on every
  // navigation obscures the page tree, and closing a user-opened menu mid-command
  // makes the form unusable while the page creation is still being committed.
  if (selectionState.loading || selectionState.selectedScreen || selectionState.screens.length > 0 || selectionState.pages.length > 1) editorShell.menu.close('screen-create');
  else if (selectionState.selectedPage && selectionState.pages.length === 1 &&
      (getDocumentRole() === 'Owner' || getDocumentRole() === 'Editor') &&
      editorShell.menu.getSnapshot()===null && !selectionState.renameDraft('page')) editorShell.menu.publish('screen-create');
}




const presence: ReturnType<typeof createPresence> = createPresence({
  auth,
  isEditorVisible,
  models: views.presence,
  element,
  getContext: () => ({ token: sessionState.token, documentId: workspace.documentId, navigationEpoch: sessionState.navigationEpoch, selectedScreen: selectionState.selectedScreen, selectedLayer: layers.selection }),
  toViewportPoint: point => canvasViewport.toViewportPoint(point)
});
canvasChrome.patch({showPresenceCursors:presence.showCursors});
const canvasViewport: ReturnType<typeof createCanvasViewport> = createCanvasViewport({
  chrome:canvasChrome,element,
  getScreen: () => {const screen=selectionState.activeScreen,width=screenVariants.designWidth;return screen&&width!==null?{...screen,dimensions:{...screen.dimensions,width}}:screen;},
  getFocusBounds:()=>componentNavigation.root?visualScreens.designModel?.boxes.get(componentNavigation.root)?.bounds:undefined,
  getSelectedScreen: () => selectionState.selectedScreen,
  getDocumentId:()=>workspace.documentId,
  getRevision:()=>revisions.revision,
  canEditGuides:()=>!componentNavigation.root&&canEditDocument(getDocumentRole())&&!documentShell.getSnapshot().pageBusy,
  editGuides:(screenId,action,guides,expectedRevision,onAccepted,onSettled)=>{void pageCommand('edit-screen-guides',{screenId,action,guides:[...guides],expectedRevision},undefined,onAccepted,onSettled);},
  onBackgroundClick:()=>{if(visualScreens.designModel&&layers.selection)layers.selectRegion([],false);},
  cancelNodeGesture:()=>canvasNodes.cancelGesture(),
  onViewportChange: () => { presence.render(); canvasNodes.paintOverlay(); },
  setPresenceCursor: presence.setCursor
});
const visualScreens: ReturnType<typeof createVisualScreens> = createVisualScreens({
  chrome:previewChrome,publishMode:active=>{if(previewChrome.getSnapshot().active!==active)flushSync(()=>previewChrome.patch({active}));},
  element, request, closeInaccessibleDocument, onDesignChange: () => {componentNavigation.onDesignChange();canvasNodes.sync();visualNodeEditor.refresh();components.refreshView();},
  getContext: () => ({ documentId: workspace.documentId, revision: revisions.revision, navigationEpoch: sessionState.navigationEpoch, screen: selectionState.activeScreen,
    authoringRoot:componentNavigation.root, authoringVariant:componentNavigation.variant, authoringSample:componentNavigation.sample, sourceNodes: layers.sourceNodes ?? (!pendingScreen?.signal.aborted ? pendingScreen ?? undefined : undefined),
    selection: layers.selection, selectedIds:layers.selectedIds,tokens: tokens.items, styles: styles.items, variantId: screenVariants.selectedVariantId,manualVariantId:screenVariants.selectedManualVariantId,breakpointId:screenVariants.selectedBreakpointId,designWidth:screenVariants.designWidth })
});
function openComponentPlayground(id:string,variant:string|null,templateKind:string|null,sourceInstanceId?:string,sourceTemplate?:import('../canvas/chrome-contracts').PlaygroundTemplateSource){
  if(visualNodeEditor.editPending)return;
  const open=()=>{void visualScreens.openComponentPlayground(id,variant,templateKind,sourceInstanceId,sourceTemplate);};
  if(scenarios.requestLeave(open))open();
}
const visualNodeEditor: ReturnType<typeof createVisualNodeEditor> = createVisualNodeEditor({
  openPlayground:openComponentPlayground,
  openDataset:id=>{if(scenarios.requestLeave(()=>{editorShell.showDatasets();datasets.select(id);})) {editorShell.showDatasets();datasets.select(id);}},
  models: views.propertyFields,
  request, readModel: visualScreens.readDesignModel,getCanvasModel:()=>visualScreens.designModel, closeInaccessibleDocument,
  previewProperties: visualScreens.setPropertyPreview,
  onDrawingToolsChanged: editorShell.setDrawingTools,
  removeSelection:()=>layers.deleteNode(),
  openTemplate:(rootId,sample)=>{void componentNavigation.open(rootId,sample);}, findComponentUsages:(id,mode)=>{components.findUsages(id,mode);editorShell.componentLibraryIntent.publish(editorShell.componentLibraryIntent.getSnapshot()+1);}, createSelectionComponent:()=>{components.startCreateFromSelection();editorShell.componentLibraryIntent.publish(editorShell.componentLibraryIntent.getSnapshot()+1);}, selectAuthoringVariant:componentNavigation.selectVariant, decorateAuthoring:visualScreens.decorateAuthoring,decorateInstanceSlot:visualScreens.decorateInstanceSlot,
  getContext: () => ({ documentId: workspace.documentId, documentRole: getDocumentRole(), revision: revisions.revision, screen: selectionState.selectedScreen,
    authoringRoot:componentNavigation.root, authoringVariant:componentNavigation.variant, usageTarget:componentNavigation.usageTarget?.nodeId===layers.selection?.id?componentNavigation.usageTarget:undefined, variantId: screenVariants.selectedVariantId, selection: layers.selection, selectedIds:layers.selectedIds,selectionIntent,navigationEpoch: sessionState.navigationEpoch, token: sessionState.token, theme:visualScreens.currentTheme }),
  selectCommandResult: layers.selectCommandResult,
  synchronize: async (newRevision, isCurrent) => {
    let synced = false;
    await runSynchronization(async (signal,current)=>{
      const active=()=>current()&&isCurrent();
      synced = await synchronizeConfirmation(signal,newRevision,active) === true;
    });
    return synced;
  }
});
const canvasNodes: ReturnType<typeof createCanvasNodeEditor> = createCanvasNodeEditor({
  element, getContext: () => ({screenId:selectionState.selectedScreen,documentId:workspace.documentId,authoringRoot:componentNavigation.root,authoringVariant:componentNavigation.variant,variantId:screenVariants.selectedVariantId,preview:previewChrome.getSnapshot().active, documentRole: getDocumentRole(), revision: revisions.revision, selection: layers.selection,selectedIds:layers.selectedIds }),
  getModel: () => visualScreens.designModel, getScale: () => canvasViewport.scale,getGrid:()=>canvasViewport.grid,
  selectLayer: (node,_nodes,mode)=>layers.selectFromCanvas(node.id,mode),
  selectRegion:(items,_nodes,add)=>layers.selectRegion(items.map(node=>node.id),add), editGeometry: visualNodeEditor.editGeometry,
  editBatch: (operations,revision,settle)=>visualNodeEditor.editBatch(operations.map(op=>op.action==='set'&&screenVariants.selectedVariantId&&selectionState.selectedScreen?{...op,screenId:selectionState.selectedScreen,variantId:screenVariants.selectedVariantId}:op),revision,settle),
  isEditPending: () => visualNodeEditor.editPending,previewSplit:visualScreens.setDesignSplitPreview,previewGeometry:visualScreens.setDesignGeometryPreview,
  setHint:hint=>canvasChrome.patch({hint}),onPathState:pathEditing=>canvasChrome.patch({pathEditing}),deleteSelected:layers.deleteNode,editCollectionTemplate:root=>{void componentNavigation.open(root,0);},
  componentDrag:components.getDrag,finishComponentDrag:components.endDrag,
  insertComponent:(id,placement,revision)=>componentEditorContext().canEdit&&visualNodeEditor.insertComponent(id,placement,revision)
});
function componentInsertPlacement(){
  const model=visualScreens.designModel;
  if(!model||model.revision!==revisions.revision||model.screen!==selectionState.selectedScreen)return null;
  const selected=layers.selection&&model.nodes.get(layers.selection.id);
  if(selected&&(selected.canContainChildren??model.kinds.get(selected.kind)?.canContainChildren))
    return planComponentPlacement(model,selected.id);
  return planComponentPlacement(model,componentNavigation.root??model.screen);
}
function componentEditorContext():LibraryEditorContext {
  const canCreate=!componentNavigation.variant&&!!workspace.documentId&&revisions.revision!==null&&canEditDocument(getDocumentRole())&&!previewChrome.getSnapshot().active&&!screenVariants.selectedVariantId&&!visualNodeEditor.editPending;
  if(!workspace.documentId||!selectionState.selectedScreen)return {canEdit:false,canInsert:false,canCreate,selectionCount:0,selected:null,reason:translate("Выберите экран")};
  const model=visualScreens.designModel;
  const selected=model&&layers.selection?model.nodes.get(layers.selection.id)??null:null;
  const canEdit=!componentNavigation.variant&&canEditDocument(getDocumentRole())&&!!model&&model.revision===revisions.revision&&
    !previewChrome.getSnapshot().active&&!screenVariants.selectedVariantId&&!visualNodeEditor.editPending;
  return {canEdit,canCreate,selectionCount:layers.selectedIds.length,canInsert:canEdit&&!!componentInsertPlacement(),selected,reason:canEdit?'':translate("Редактирование недоступно")};
}
function renderCanvas(nodeEdit = false) {
  canvasViewport.render();
  const activeScreen=selectionState.activeScreen;
  documentShell.patch({ structureLoading: selectionState.loading, hasPage: Boolean(selectionState.selectedPage), hasScreen: Boolean(selectionState.selectedScreen), screenName: activeScreen?(activeScreen.name??translate("Экран ")+(selectionState.screens.indexOf(activeScreen)+1)):'', selectedPageEmpty: !selectionState.loading && Boolean(selectionState.selectedPage) && selectionState.screens.length===0 });
  visualScreens.refresh(nodeEdit);
  visualNodeEditor.refresh();
}
function renderRevision() {
  const id=workspace.documentId, revision=revisions.revision;
  if(id&&revision!==null) editorShell.assetContext.publish({
    documentId:id, revision, scope:id+':'+sessionState.navigationEpoch, signal:workspace.signal, request,
    synchronize:next=>synchronizeWorkspace(next),editable:()=>workspace.documentId===id&&canEditDocument(getDocumentRole()),navigateUsage:target=>{if(workspace.documentId!==id||revisions.revision!==revision)return;if(target.datasetId){editorShell.openDataset?.(target.datasetId);return;}if(!target.nodeId||!target.pageId||!target.screenId)return;void componentNavigation.navigateUsage({chain:[],collectionId:null,collectionName:null,definitionId:target.componentId??target.nodeId,kind:'imageAsset',nodeId:target.nodeId,nodeName:translate("Изображение"),ownerComponentId:target.componentId,ownerComponentName:null,pageId:target.pageId,pageName:null,screenId:target.screenId,screenName:null,targetKey:null,targetName:null,usageKey:target.nodeId,variantId:target.variantId,variantName:null});}
  });
  documentShell.patch({ revisionLabel: translate("Общий черновик · ревизия {0}",revisions.revision) });
  documentExport.render();
}

function applyLayerSnapshot(snapshot: Parameters<typeof layers.applySnapshot>[0],
  selection: Parameters<typeof layers.applySnapshot>[1]) {
  if(componentNavigation.root&&!snapshot.nodes.some(n=>n.id===componentNavigation.root)){componentNavigation.clear(false);message('', translate("Исходный компонент больше недоступен."));}
  if (snapshot.screen) visualScreens.rememberSourceNodes(snapshot.documentId, snapshot.screen, snapshot.revision, snapshot.nodes);
  layers.applySnapshot(snapshot, selection);
}

const documentSync = createDocumentSync({
  context: () => ({ documentId: workspace.documentId, screen: selectionState.selectedScreen, page: selectionState.selectedPage, navigationEpoch: sessionState.navigationEpoch,
    selectionSignal: selectionState.navigationSignal, revision: revisions.revision, catalogRevision: revisions.catalogRevision }),
  shouldReportFailure: signal => signal === sessionState.pending?.signal,
  queries: documentQueries, layers, tokens, styles, currentLayers: layers.currentSnapshot,
  readChanges: (id, since, signal) => request(`/api/v1/documents/${encodeURIComponent(id)}/reconnect?lastSeenRevision=${since}`, {}, signal),
  startScreen(snapshot, signal) {
    const nodes = snapshot.then(result => result.nodes);
    void nodes.catch(() => {});
    pendingScreen = { signal, nodes };
    renderScreens();
    void screenVariants.load();
    diagnostics.refresh();
    scenarios.refresh(selectionState.selectedScreen);
  },
  applyScreen(snapshot) {
    pendingScreen = null;
    applyLayerSnapshot(snapshot, null);
  },
  applyNodeEdit(newRevision, screen, layerSnapshot, usages, affectedScreens, reuseLayers) {
    cancelScreenRead();
    const previous = revisions.revision;
    if (previous !== null) {
      visualScreens.advanceKnownRevision(previous, newRevision, affectedScreens);
      selectionState.advanceUnchangedRevision(previous, newRevision);
    }
    revisions.confirmNodeEdit(newRevision);
    components.refresh();
    tokens.applySelectedUsages(usages);
    styles.refreshSelectedUsages();
    if (reuseLayers) layers.rebaseSnapshot(layerSnapshot);
    else applyLayerSnapshot(layerSnapshot, layers.selection);
    renderCanvas(true);
    void screenVariants.load();
    scenarios.retainAfterNodeEdit(screen);
    diagnostics.refresh();
    renderRevision();
  },
  applyScoped(snapshot) {
    cancelScreenRead();
    const previous = revisions.revision, next = snapshot.layers.revision;
    const { areas } = snapshot;
    if (previous !== null)
      visualScreens.advanceKnownRevision(previous, next, snapshot.affectedScreens, snapshot.tokens?.items, snapshot.styles);
    selectionState.applyMetadata(next, snapshot.pages?.items, snapshot.screens?.items);
    if (areas.has('pages') || areas.has('screens') || areas.has('tokens') || areas.has('styles')) revisions.confirmCatalog(next);
    else revisions.confirmNodeEdit(next);
    components.refresh();
    if (snapshot.tokens) tokens.apply(snapshot.tokens);
    if (snapshot.usages) tokens.applySelectedUsages(snapshot.usages);
    if (snapshot.styles || snapshot.tokens) styles.apply(snapshot.styles ?? styles.items, snapshot.nodesChanged);
    else if (snapshot.nodesChanged) styles.refreshSelectedUsages();
    if (snapshot.reuseLayers) layers.rebaseSnapshot(snapshot.layers);
    else applyLayerSnapshot(snapshot.layers, layers.selection);
    if (snapshot.name !== undefined) {
      const name = snapshot.name, renameState = documentShell.getSnapshot();
      documentShell.patch({title:name,...(!renameState.renameBusy&&!renameState.renameRetry&&renameState.renameName===renameState.title?{renameName:name}:{})});
      document.title = `${name} — FigVam`;
    }
    if (snapshot.pages || snapshot.screens) renderScreens(true);
    else renderCanvas(true);
    if (areas.has('history')) void documentHistory.refreshVersions(next);
    void screenVariants.load();
    scenarios.refresh(selectionState.selectedScreen);
    diagnostics.refresh();
    renderRevision();
  },
  applyStructure(structure, layerSnapshot, tokenSnapshot, styleSnapshot, name) {
    cancelScreenRead();
    const { revision: nextRevision, selection: { screen } } = structure;
    const selection = layers.selection;
    const { pagesChanged, screensChanged } = selectionState.accept(structure, () => layers.reset());
    revisions.confirmCatalog(nextRevision);
    tokens.apply(tokenSnapshot);
    styles.apply(styleSnapshot, true);
    applyLayerSnapshot(layerSnapshot, selection);
    if (pagesChanged) renderPages();
    if (screensChanged || pagesChanged) renderScreens();
    else renderCanvas();
    const renameState=documentShell.getSnapshot();
    documentShell.patch({title:name,...(!renameState.renameBusy&&!renameState.renameRetry&&renameState.renameName===renameState.title?{renameName:name}:{})});
    document.title = `${name} — FigVam`;
    tokens.clearBusy();
    components.load(); datasets.load(); screenVariants.load();
    diagnostics.refresh();
    scenarios.refresh(screen);
    renderRevision();
  }
});
function readPages(...args: Parameters<typeof documentSync.readPages>) { return documentSync.refreshWorkspace(...args); }
function synchronizeConfirmation(signal: AbortSignal, revision: number, active = () => true, reveal: string[] = [], refreshSelection = false) {
  return documentSync.readAcknowledgedEdit(AbortSignal.any([signal, workspace.signal]), revision, active, reveal, refreshSelection);
}

function resetDocumentRename() {
  documentShell.patch({ renameName: '', renameBusy: false, renameRetry: false, renameStatus: '', renameError: '' });
}



const documentMutations=createDocumentMutations({
  sessionState,shellState,documentShell,deletionView,request,getDocumentId:()=>workspace.documentId,getRevision:()=>revisions.revision,
  loadList,openDocument,refresh:(signal,current,revision)=>revision === undefined ? readPages(signal,0,null,current) : synchronizeConfirmation(signal,revision,current),message,setRetry:requestRunner.setRetry,
  navigateHome:()=>history.pushState(null,'','/'),confirmDeletion:message=>requestConfirmation(message,{action:translate("Удалить")}),
});
function retryDeletion(){documentMutations.retryDeletion();}
function renameDocument(retry=false){return documentMutations.renameDocument(retry);}

// A confirmed mutation must not seize or cancel the foreground navigation lane.
async function runSynchronization(work:Parameters<typeof requestRunner.run>[1]):Promise<void>{
  const signal=sessionState.navigationSignal,epoch=sessionState.navigationEpoch,id=workspace.documentId;
  const current=()=>!signal.aborted&&epoch===sessionState.navigationEpoch&&id===workspace.documentId;
  try{await work(signal,current);}
  catch(error){if(current()&&!aborted(error))message('',errorMessage(error));}
}
async function synchronizeWorkspace(revision?: number, refreshSelection = false):Promise<boolean>{
  let synced=false;
  await runSynchronization(async(signal,current)=>{synced=(revision === undefined ? await readPages(signal,0,null,current) : await synchronizeConfirmation(signal,revision,current,[],refreshSelection))===true;});
  return synced;
}
let pageRefreshGeneration = 0;
async function refreshPages(offset = 0): Promise<void> {
  const generation = ++pageRefreshGeneration;
  // A refresh may replace the layer tree even at the same revision. Do not
  // accept a gesture until the entire foreground snapshot has been applied.
  layers.setPageRefreshPending(true);
  try {
    await run(() => refreshPages(offset), async (signal, current) => {
      const refreshed=await documentSync.refreshForegroundWorkspace(signal, offset, current);
      if (refreshed && current()) message(translate("Страницы обновлены."));
    });
  } finally {
    if (generation === pageRefreshGeneration) layers.setPageRefreshPending(false);
  }
}

const pageCommands = createPageCommands({
  request,
  context: () => ({documentId: workspace.documentId,revision:revisions.revision,navigationEpoch:sessionState.navigationEpoch,
    sessionEpoch:sessionState.sessionEpoch,selectionIntent,canEdit:canEditDocument(getDocumentRole())}),
  setBusy:pageBusy=>{documentShell.patch({pageBusy});canvasViewport.render();},
  setRetry:requestRunner.setRetry,message,
  select({page,screen}) {
    if (screen) {
      if (page === selectionState.selectedPage && screen !== selectionState.selectedScreen &&
          selectionState.screens.some(item => item.id === screen)) openScreen(screen);
    } else if (page !== selectionState.selectedPage && selectionState.pages.some(item => item.id === page)) openPage(page);
  },
  refresh:(signal,current)=>readPages(signal,0,null,current),
  synchronize:synchronizeConfirmation,
});
const pageCommand=pageCommands.start;

const workspaceNavigation = createWorkspaceNavigation({
  request,queries:documentQueries,catalog,run,pageSize,message,
  authenticated:()=>Boolean(sessionState.token),
  leaveDeletion:()=>{documentMutations.leaveDeletion();},
  deletingId:()=>documentMutations.deletingId,
  replaceCatalogRoute:()=>history.replaceState(null,'','/'),
  transition:id=>{
    confirmation.cancel();
    if(id!==null){shellState.patch({view:'none'});document.title=translate("FigVam — открытие документа");}
    workspace.transition(id);
  },
  showCatalog:()=>{
    shellState.patch({view:'documents'});selectHomeView('documents');documentListView.clear();
    shellState.patch({catalog:null});document.title=translate("FigVam — документы");
  },
  publishCatalog:(items,folders,index,canGoBack,canGoForward,ownedStorageBytes,userQuotaBytes)=>{
    pendingBearerSignIn = false;
    documentListView.render(items,catalog.search ? null : catalog.folder);shellState.patch({catalog:{count:items.length,folders,folder:catalog.folder,search:catalog.search,index,canGoBack,canGoForward,ownedStorageBytes,userQuotaBytes}});
  },
  prepareDocument:(name,role)=>{
    pendingBearerSignIn = false;
    documentShell.patch({role,title:name,renameName:name});documentMutations.restoreRename(workspace.documentId);members.prepare(role);document.title=`${name} — FigVam`;
    tokens.refreshAccess();datasets.refreshAccess();documentHistory.prepare();
  },
  readPages:signal=>readPages(signal,0),
  showDocument:()=>{
    shellState.patch({view:'editor'});workspace.markReady();diagnostics.refresh();presence.start();layers.refreshMoveAvailability();documentHistory.load();
    if(selectionState.selectedScreen)canvasViewport.scheduleFit();
    message();pageCommands.resume();
  },
});

let leavingDocument=false;
async function finishInspectorEdits(){
  if(leavingDocument)return false;
  const epoch=sessionState.navigationEpoch,token=sessionState.token,id=workspace.documentId;
  const current=()=>epoch===sessionState.navigationEpoch&&token===sessionState.token&&id===workspace.documentId;
  leavingDocument=true;
  try{
    const result=await visualNodeEditor.flushDrafts();
    if(!current()||result==='stale')return false;
    if(result==='saved')return true;
    const message=result==='sync'?translate("Изменение подтверждено, но документ не обновился."):
      result==='uncertain'?translate("Сервер не подтвердил сохранение. Изменение могло сохраниться."):translate("Часть изменений свойств не сохранена.");
    return await requestConfirmation(message+translate("\nМожно остаться и проверить свойства. При выходе локальные изменения будут потеряны."),
      {action:translate("Выйти без сохранения"),cancelLabel:translate("Остаться")})&&current();
  }finally{leavingDocument=false;}
}

const navigation = createNavigation({
  isAuthenticated: () => !!sessionState.token,
  openDocument, loadList,
  requestLeave: resume => {
    const finish=()=>{void finishInspectorEdits().then(allowed=>{if(allowed)resume();});};
    if(!scenarios.requestLeave(finish))return false;
    if(!visualNodeEditor.hasDirtyDraft())return true;
    finish();return false;
  },
  currentDocument: () => workspace.documentId,
  focusContent: () => element('content').focus(),
  hasDirtyDraft: () => scenarios.hasDirtyDraft()||datasets.hasDirtyDraft()||visualNodeEditor.hasDirtyDraft(),
});
function route() { return navigation.route(); }
function navigate(path: string) { navigation.navigate(path); }

function submitBearerToken(supplied: string) {
  if (!isValidBearerToken(supplied)) {
    message('', translate("Введите токен без пробелов и префикса Bearer."));
    return;
  }
  authenticationView.setError('');
  pendingBearerSignIn = true;
  setToken(supplied);
  authenticationView.clearToken();
  authenticationView.setVisible(false);
  shellState.patch({ authenticated: true });
  route();
  requestAnimationFrame(() => element('content').focus());
}
async function signOut() {
  const epoch = sessionState.sessionEpoch;
  if(visualNodeEditor.hasDirtyDraft()&&!(await finishInspectorEdits()))return;
  if(datasets.hasDirtyDraft()&&!(await requestConfirmation(translate("Есть несохранённые датасеты. Выйти без сохранения?"),{action:translate("Выйти")})))return;
  if(epoch!==sessionState.sessionEpoch)return;
  if (auth.isGoogleMode()) {
    try {
      await logoutGoogleSession(auth, sessionState.signal);
    } catch (error) { if (epoch === sessionState.sessionEpoch) message('', errorMessage(error)); return; }
  }
  if (epoch !== sessionState.sessionEpoch) return;
  clearSession();
  if (!auth.isGoogleMode()) authenticationView.focusToken();
}
function createScreen() {
  if (documentShell.getSnapshot().pageBusy) return;
  const width = parseNewScreenDimension(documentShell.getSnapshot().screenWidth), height = parseNewScreenDimension(documentShell.getSnapshot().screenHeight);
  if (width === null || height === null) { message('', NEW_SCREEN_DIMENSION_ERROR); return; }
  const pageId = selectionState.selectedPage;
  if (!pageId) return;
  const screenId = crypto.randomUUID();
  pageCommand('add-screen', { pageId, screenId, dimensions: { width, height } }, {page:pageId,screen:screenId});
}
const navigatorView = createDocumentNavigator(views.navigator, {
  menu:editorShell.menu,
  isBusy: () => documentShell.getSnapshot().pageBusy || !navigatorCanEdit(),
  selectPage, selectScreen,
  startRename: startNavigatorNameEdit,
  changeDraft(kind, value) {
    const draft = navigatorEditState(kind);
    if (draft) { setNavigatorEditState(kind, { ...draft, value }); renderPages(); }
  },
  discardRename: discardNavigatorRename,
  saveRename(kind, id, previousName, name, restoreFocus) {
    if (navigatorEditState(kind)?.id !== id) return;
    discardNavigatorRename(kind, id, restoreFocus);
    if (name === previousName) return;
    if (kind === 'page') void pageCommand('rename-page', {pageId:id, name});
    else void pageCommand('rename-screen', {screenId:id, name});
  },
  async deletePage(item) {
    const revision = revisions.revision, doc = workspace.documentId, epoch = sessionState.navigationEpoch, session = sessionState.sessionEpoch;
    if (revision === null || !doc || !navigatorCanEdit()) return;
    if (!(await requestConfirmation(translate("Удалить страницу «") + item.name + translate("»?\nВсе экраны страницы и их содержимое будут удалены."),{action:translate("Удалить")}))) return;
    if (revision !== revisions.revision || doc !== workspace.documentId || epoch !== sessionState.navigationEpoch || session !== sessionState.sessionEpoch || !navigatorCanEdit()) return;
    void pageCommand('delete-page', {pageId:item.id, expectedRevision: revision});
  },
  async deleteScreen(item) {
    const name = item.name ?? translate("Экран ") + (selectionState.screens.indexOf(item) + 1);
    const revision = revisions.revision, doc = workspace.documentId, epoch = sessionState.navigationEpoch, session = sessionState.sessionEpoch;
    if (revision === null || !doc || !navigatorCanEdit()) return;
    if (!(await requestConfirmation(translate("Удалить экран «") + name + translate("»?\nВсе элементы и варианты экрана будут удалены."),{action:translate("Удалить")}))) return;
    if (revision !== revisions.revision || doc !== workspace.documentId || epoch !== sessionState.navigationEpoch || session !== sessionState.sessionEpoch || !navigatorCanEdit()) return;
    void pageCommand('delete-screen', {screenId:item.id, expectedRevision: revision});
  },
  duplicateScreen(item) {
    const pageId = selectionState.selectedPage;
    if (revisions.revision === null || !pageId) return;
    const newScreenId = crypto.randomUUID();
    void pageCommand('duplicate-screen', {screenId:item.id, newScreenId, expectedRevision: revisions.revision}, {page:pageId,screen:newScreenId});
  },
});
renderPages();
function createPage() {
  if (documentShell.getSnapshot().pageBusy) return;
  const pageId = crypto.randomUUID();
  pageCommand('add-page', { pageId }, {page:pageId});
}
const detachNavigation=navigation.attach();
window.addEventListener('pagehide', event => {
  try { clearSession(); } finally {
    if (!event.persisted) {
      detachNavigation();mcpAccess.dispose();scenarios.dispose();documentHistory.dispose();layers.dispose();
      screenResize.dispose();canvasNodes.dispose();canvasViewport.dispose();visualScreens.dispose();navigatorView.dispose();disposeApplicationRoot();
    }
  }
});
window.addEventListener('pageshow',event=>{if(event.persisted)void initializeAuthentication();});
const mcpAuthorize = new URLSearchParams(location.search).get('mcpAuthorize');
if (mcpAuthorize?.startsWith('/connect/authorize?')) sessionStorage.setItem('figvam-mcp-authorize',mcpAuthorize);
async function initializeAuthentication() {
  const epoch = sessionState.sessionEpoch;
  try {
    const { mode, googleEnabled, passwordEnabled, developerAuthentication, developerUserName, developerUserPassword, emailDeliveryEnabled } = await readAuthenticationMode();
    if (epoch !== sessionState.sessionEpoch) return;
    auth.configureAuth(mode);
    shellState.patch({authenticationMode:mode});
    if (mode === 'bearer') {
      authenticationView.setMode('bearer');
      return;
    }
    authenticationView.setMode('google');
    authenticationView.setMethods(googleEnabled, passwordEnabled, developerAuthentication, developerUserName, developerUserPassword, emailDeliveryEnabled);
    const authError = new URLSearchParams(location.search).get('auth_error');
    if (authError) authenticationView.setError(authError==='invitation_required'?translate("Для регистрации нового аккаунта нужна ссылка-приглашение от администратора."):authError==='invalid_invitation'?translate("Приглашение недействительно, уже использовано, истекло или предназначено для другого email. Запросите новую ссылку."):translate("Google-аккаунт не подтверждён или доступ к FigVam не разрешён."));
    if(authenticationView.hasPendingReset()&&passwordEnabled)return;
    const session = await restoreGoogleSession();
    if (!session || epoch !== sessionState.sessionEpoch) return;
    const resumeOAuth = sessionStorage.getItem('figvam-mcp-authorize');
    if (resumeOAuth?.startsWith('/connect/authorize?')) {
      sessionStorage.removeItem('figvam-mcp-authorize'); location.replace(resumeOAuth); return;
    }
    auth.setCsrf(session.csrfToken);
    setToken('__figvam_browser_session__');
    authenticationView.setVisible(false);
    shellState.patch({ authenticated: true });
    route();
    homeNavigation.setAdmin(session.admin === true);
    if(new URLSearchParams(location.search).has('account_status'))selectHomeView('profile');
  } catch (error) {
    if (epoch === sessionState.sessionEpoch) authenticationView.setError(errorMessage(error));
  }
}
clearSession();
initializeAuthentication();
