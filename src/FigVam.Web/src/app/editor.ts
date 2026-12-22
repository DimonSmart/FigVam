import { readScreenLayout } from '../canvas/screen-layout';
import { parseGuidedScenario, type GuidedMode, type GuidedPresentation, type GuidedScenario } from '../canvas/guided-preview';
import { readScreenSourceNodes } from '../canvas/screen-source-nodes';
import { confirmation, requestConfirmation } from '../ui/confirmation';
import { createDocumentCommand } from '../api/document-commands';
import { createCommandRetrySlot } from './command-retry-slot';
import type { ComponentCreationInput } from '../features/components/components';
import { planComponentPlacement } from '../canvas/component-placement';
import type { LibraryEditorContext } from '../features/components/component-actions';
import { createAuthContext } from '../api/auth-client';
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
import { aborted, errorMessage, text, requiredRecord, array } from '../api/decode';
import type { DocumentListItem } from '../api/document-list';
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
const guideWrite = createCommandRetrySlot<null>();
const componentCreation = createCommandRetrySlot<string>();
const sessionState = createSessionLifecycle();
const auth = createAuthContext();
const { setToken, startRequest } = sessionState;
// Synchronization reads must not supersede unrelated foreground work.
const startSynchronization = () => ({signal:sessionState.navigationSignal,current:sessionState.navigationEpoch});
const catalog = createDocumentCatalog();
const shellState = createApplicationShellState();
const documentShell = createDocumentShellModel();
const deletionView = createDeletionViewModel();
const getDocumentRole = () => documentShell.getSnapshot().role;
const isEditorVisible = () => shellState.getSnapshot().view === 'editor';
const requestRunner = createRequestRunner(sessionState, {
  message,
  setBusy: busy => shellState.patch({ busy }),
  setControlsDisabled: controlsDisabled => shellState.patch({ controlsDisabled }),
});
function run(...args: Parameters<typeof requestRunner.run>) { return requestRunner.run(...args); }

const previewChrome=createPreviewChrome(),canvasChrome=createCanvasChrome();
const editorShell = createEditorShell({ guided: {screens:readGuideScreens,nodes:readGuideNodes,geometry:readGuideGeometry,read:readDocumentGuides,write:writeDocumentGuides,start:startGuide,next:()=>visualScreens.advanceGuided()}, canvasChrome, zoomIn:()=>canvasViewport.zoomIn(),zoomOut:()=>canvasViewport.zoomOut(),fitCanvas:()=>canvasViewport.fit(),actualSize:()=>canvasViewport.actualSize(),setGrid:next=>canvasViewport.setGrid(next),setShowDataPreview:next=>{canvasChrome.patch({showDataPreview:next});visualScreens.setShowDataPreview(next);},setShowPresenceCursors:next=>{canvasChrome.patch({showPresenceCursors:next});presence.setShowCursors(next);},addGuide:axis=>canvasViewport.addGuide(axis), previewChrome, leaveAuthoring:()=>{void leaveComponentAuthoring();},setAuthoringSample:index=>{if(!authoringRoot)return;authoringSamples.set(authoringRoot,index);const state=canvasChrome.getSnapshot().authoring;if(state)canvasChrome.patch({authoring:{...state,sampleIndex:index}});renderCanvas();}, openPreview:()=>{if(!authoringRoot)visualScreens.openPreview();}, closePreview:()=>visualScreens.closePreview(),openDataset:id=>{const open=()=>{if(previewChrome.getSnapshot().active)visualScreens.closePreview();editorShell.showDatasets();datasets.select(id);};if(scenarios.requestLeave(open))open();},configurePlayground:patch=>visualScreens.configurePlayground(patch),restorePlayground:()=>visualScreens.restorePlayground(),refreshPlaygroundSource:()=>void visualScreens.refreshPlaygroundSource(),loadPlaygroundChoices:kind=>void visualScreens.loadPlaygroundChoices(kind),loadPlaygroundFixture:id=>visualScreens.loadPlaygroundFixture(id),clearPlaygroundJournal:()=>visualScreens.clearPlaygroundJournal(),duplicatePlayground:()=>void visualScreens.duplicatePlayground(),activateComparison:()=>visualScreens.activateComparison(),closeComparison:()=>visualScreens.closeComparison(),changePlaygroundEnvironment:patch=>visualScreens.changePlaygroundEnvironment(patch),setPlaygroundVariable:(id,value,item,surface)=>void visualScreens.setPlaygroundVariable(id,value,item,surface),setPlaygroundInspectState:(states,control,variant)=>void visualScreens.setPlaygroundInspectState(states,control,variant),selectPlaygroundRuntimeTarget:id=>visualScreens.selectPlaygroundRuntimeTarget(id),selectPlaygroundSlot:id=>visualScreens.selectPlaygroundSlot(id),inspectPreview:(open,surface,offset)=>visualScreens.inspectPreview(open,surface,offset),inspectCollections:(open,repeater,item,offset)=>visualScreens.inspectCollections(open,repeater,item,offset),changeCollection:(repeater,event,value)=>visualScreens.changeCollection(repeater,event,value), changePreviewTheme:theme=>{visualScreens.changeTheme(theme);components.refreshView();}, changePreviewMode:mode=>visualScreens.changePreviewMode(mode), changeResponsiveWidth:width=>visualScreens.changeResponsiveWidth(width), resetPreview:()=>visualScreens.resetPreview(), previewBack:()=>visualScreens.goBack(), retryRender:()=>{if(previewChrome.getSnapshot().playground||layers.sourceNodes)visualScreens.retry();else void loadSelectedScreen();}, beforePrototypeLeave: next => scenarios.requestLeave(next), navigateStyle: id => styles.select(id), addTool: kind => visualNodeEditor.addFromToolbar(kind), canInsertImage:()=>componentEditorContext().canInsert, insertImage:id=>{if(!componentEditorContext().canInsert)return false;if(!visualNodeEditor.insertImage(id))return false;editorShell.showEditor();return true;}, signOut: () => { void signOut(); }, createPage, document: documentShell, deletion: deletionView, renameDocument, retryDeletion, createScreen, refreshPages: () => { void refreshPages(); } });
const views = createApplicationViews();
mountApplicationRoot(createElement(ApplicationShell, { shell: editorShell, views, model: shellState, actions: {
  createDocument: () => { void documentCreation.createDocument(); }, changeDocumentName: documentName => shellState.patch({ documentName }),
  chooseImportFile: importFile => shellState.patch({ importFile }), importDocument: () => { void documentCreation.importDocument(); },
  refresh: () => { void loadList(); },
  previous: () => { const page = catalog.previous(); if (page) void loadList(page.index, page.cursor); },
  next: () => { const page = catalog.next(); if (page) void loadList(page.index, page.cursor); },
  retry: () => { void requestRunner.retry(); },
} }));
const authenticationView = createAuthenticationView(views.authentication, submitBearerToken);
const documentListView = createDocumentListView(views.documentList, deleteCatalogDocument);
const homeNavigation = createHomeNavigation(views.homeNavigation, selectHomeView);
const userAdmin = createUserAdmin(views.userAdmin, auth);
function selectHomeView(view: 'users' | 'documents') {
  const users = view === 'users' && homeNavigation.isAdmin();
  shellState.patch({ homeView: users ? 'users' : 'documents' });
  homeNavigation.select(users ? 'users' : 'documents');
}
const pageSize = 20;
const workspace = createDocumentWorkspace(sessionState, resetWorkspaceViews, {
  start: () => startLive(),
  stop: () => stopLive(),
});
const { selection: selectionState, revisions } = workspace;
let selectionIntent = 0;
let authoringRoot:string|null=null,authoringVariant:string|null=null;
const authoringSamples=new Map<string,number>();
function selectAuthoringVariant(id:string|null,name:string){if(!authoringRoot||visualNodeEditor.editPending)return;authoringVariant=id;const state=canvasChrome.getSnapshot().authoring;if(state)canvasChrome.patch({authoring:{...state,variantName:name}});layers.refreshMoveAvailability();renderCanvas();}
const authoringStack:{root:string|null;variant:string|null;variantName?:string;page:string|null;screen:string|null;selection:string[];viewport:{scale:number;x:number;y:number}}[]=[];
let authoringFit=false;
let usageReturn:(typeof authoringStack)[number]|null=null;
let usageFocus:string|null=null;
let usageTarget:import('../features/components/catalog').Usage|null=null;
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
      authenticationView.setError('Не удалось войти. Проверьте токен и попробуйте снова.');
      authenticationView.focusToken();
    } else message('', 'Сессия завершена. Войдите повторно.');
  }
});

const documentCreation = createDocumentCreation({
  auth,
  shellState, request, run, message, navigate, loadList, session: sessionState,
  onUnauthorized: () => { clearSession(); message('', 'Сессия завершена. Войдите повторно.'); }
});

const diagnostics: ReturnType<typeof createScreenDiagnostics> = createScreenDiagnostics({ model: views.diagnostics,
  request, pageSize, feedback:previewChrome.design,
  openLayer: (id, current) => {
    const select = () => {
      if (!current()) return;
      if (!layers.currentSnapshot()) { message('', 'Слои ещё загружаются. Повторите переход.'); return; }
      if (authoringRoot && !layers.findLayer(id)) clearAuthoring();
      if (layers.selectFromCanvas(id)) {
        editorShell.showEditor();
        editorShell.rightTab.publish('design');
      } else message('', 'Слой больше недоступен. Обновите страницы.');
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
  getContext: () => ({ documentId: workspace.documentId, screen: selectionState.selectedScreen, revision: revisions.revision, token: sessionState.token, navigationEpoch: sessionState.navigationEpoch, isEditorVisible: isEditorVisible() })
});
const screenResize: ReturnType<typeof createScreenResize> = createScreenResize({ model: views.screenResize,
  element, request, refreshPages: synchronizeWorkspace,
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; }, get documentRole() { return getDocumentRole(); },
    get selectedScreen() { return selectionState.selectedScreen; }, get hasLayerSelection() { return layers.selectedIds.length>0; }, get screensItems() { return selectionState.screens; },
    get generation() { return sessionState.generation; }, get token() { return sessionState.token; },
    get navigationEpoch() { return sessionState.navigationEpoch; }, get revision() { return revisions.revision; }
  }
});

const documentQueries = createDocumentQueries(request);
const findRole = documentQueries.findRole;

const mcpContext = () => ({ documentId: workspace.documentId, token: sessionState.token, navigationEpoch: sessionState.navigationEpoch, role: getDocumentRole(), title: documentShell.getSnapshot().title, theme: visualScreens.currentTheme });
const mcpAccess: ReturnType<typeof createMcpAccess> = createMcpAccess({ model: views.mcp, request, surface: editorShell.mcpSurface, getContext: mcpContext });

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
    message('', 'Сессия завершена. Войдите повторно.');
  }
});

const documentExport: ReturnType<typeof createDocumentExport> = createDocumentExport({
  auth,
  model: views.documentExport, isEditorVisible, getContext: () => ({ token: sessionState.token, documentId: workspace.documentId, documentRole: getDocumentRole(), revision: revisions.revision, navigationEpoch: sessionState.navigationEpoch }),
  onUnauthorized: () => {
    clearSession();
    message('', 'Сессия завершена. Войдите повторно.');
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
  openSource: rootId => { void openTemplateSource(rootId); },
  openPlayground:openComponentPlayground,
  navigateUsage: usage => { void navigateToComponentUsage(usage); },
  canReturnFromUsage:()=>usageReturn!==null,
  returnFromUsage:()=>{void returnFromComponentUsage();},
  getEditor: componentEditorContext,
  createComponent: createLibraryComponent,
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
  onSelectionChanged: () => { selectionIntent++;layers.refreshEditingAccess();visualNodeEditor.refresh();components.refreshView();renderCanvas(); }, onStructureAvailabilityChanged: () => visualNodeEditor.refresh(), pageSize,
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; }, get documentRole() { return getDocumentRole(); },
    get selectedScreen() { return selectionState.selectedScreen; }, get revision() { return revisions.revision; },
    get catalogRevision() { return revisions.catalogRevision; },
    get token() { return sessionState.token; }, get navigationEpoch() { return sessionState.navigationEpoch; }
  }
});
const datasets: ReturnType<typeof createDatasets> = createDatasets({
  model: views.datasets, request, pageSize, openUsage:usage=>{void navigateToComponentUsage(usage);}, isActive:()=>editorShell.mode.getSnapshot()==='datasets',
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
  guideWrite.discard(id); componentCreation.discard(id);
  scenarios.clearDocumentCommands(id); pageCommands.discard(id); visualNodeEditor.clearDocument(id);
  layers.discardDocument(id); screenResize.discardDocument(id);
  screenVariants.discardDocument(id); datasets.discardDocument(id,keepReceipts); tokens.discardDocument(id);
  styles.discardDocument(id);
  if (!keepReceipts) discardDocumentReceipts(id);
  visualScreens.clearPropertyPreviews(); requestRunner.clearRetry();
}
function setDocumentRole(role: string) {
  const previous=getDocumentRole();
  if(previous===role||!workspace.documentId)return;
  selectionState.cancelNavigation();
  cancelScreenRead();
  documentShell.patch({role});
  visualScreens.invalidateDocumentAccess();
  const id=workspace.documentId,epoch=sessionState.navigationEpoch;
  if(canEditDocument(previous)&&!canEditDocument(role)){
    discardDocumentEdits(workspace.documentId);
    scenarios.reset(); datasets.reset(); tokens.reset(); styles.reset();
    screenResize.resetDraft(); documentExport.reset(); mcpAccess.reset(); resetDocumentRename(); documentHistory.reset();
    documentShell.patch({pageBusy:false,renameBusy:false});
  }
  // Reload read-only data on demotion and restore controls on promotion.
  void readPages(sessionState.navigationSignal,0,null,()=>workspace.documentId===id&&sessionState.navigationEpoch===epoch&&getDocumentRole()===role).catch(error=>{
    if(!aborted(error)&&workspace.documentId===id&&sessionState.navigationEpoch===epoch&&getDocumentRole()===role)message('',errorMessage(error));
  });
  documentHistory.prepare(); void documentHistory.load();
  members.prepare(role);
  datasets.refreshAccess(); tokens.refreshAccess(); layers.refreshMoveAvailability();
  renderPages(); canvasViewport.render(); screenResize.render(); visualNodeEditor.refresh(); documentExport.render();
}
/** All document-scoped views and subscriptions are reset through one transition. */
function resetWorkspaceViews(previousDocument: string | null) {
  editorShell.assetContext.publish(null);
  editorShell.showEditor();
  editorShell.settingsSection.publish('collaboration');
  authoringRoot=null;authoringVariant=null;authoringSamples.clear();authoringStack.length=0;authoringFit=false;usageReturn=null;usageFocus=null;usageTarget=null;canvasChrome.patch({authoring:undefined});layers.setAuthoringRoot(null);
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
  mcpAccess.reset(); diagnostics.reset(); scenarios.reset(); members.reset(); documentExport.reset();
  documentHistory.reset(); tokens.reset(); styles.reset(); components.reset(); datasets.reset();
  screenVariants.reset(); screenResize.resetDraft(); resetDocumentRename();
  visualScreens.clearPropertyPreviews();
  documentShell.patch({ role: null, pageBusy: false, revisionLabel: '', title: '' });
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
    document.title = 'FigVam — доступ потерян';
    renderScreens();
  })) return;
  discardDocumentReceipts(id);
  shellState.patch({ view: 'none' });
  history.replaceState(null, '', '/');
  const loading = loadList(), epoch = sessionState.navigationEpoch;
  void loading.then(() => {
    if (sessionState.navigationEpoch !== epoch || !sessionState.token) return;
    message('Доступ к документу больше не предоставлен.', status === 404
      ? 'Документ удалён или больше недоступен.'
      : 'Доступ к документу потерян. Запросите права у владельца и откройте документ снова.');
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
  editorShell.accountIdentity.publish(null);
  auth.setCsrf('');
  userAdmin.hide();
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
  document.title = 'FigVam — документы';
  shellState.patch({ authenticated: false, view: 'none', busy: false, controlsDisabled: false, catalog: null });
  authenticationView.setVisible(true);
  catalog.reset();
  requestRunner.clearRetry();
  message();
}

const members: ReturnType<typeof createMembers> = createMembers({ model: views.members,
  element, request, findRole, openDocument, loadList, message,
  workspace: {
    isEditorVisible,
    get documentId() { return workspace.documentId; },
    get documentRole() { return getDocumentRole(); },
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
    get documentRole() { return authoringVariant||screenVariants.selectedVariantId?'Viewer':getDocumentRole(); },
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
  if(authoringRoot)clearAuthoring();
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
function openPage(id: string) {
  confirmation.cancel();
  layers.onScreenContextChanged();
  selectionState.selectPage(id);
  cancelScreenRead();
  diagnostics.reset(); scenarios.reset(); screenVariants.reset(); layers.reset();
  renderScreens(); void loadPageScreens(id);
}
function selectScreen(id: string) {
  if(authoringRoot)clearAuthoring();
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

async function loadPageScreens(page: string) {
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
    ? `Слои · ${activeScreen.name ?? 'Экран ' + (selectionState.screens.indexOf(activeScreen) + 1)}`
    : 'Слои выбранного экрана' });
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
  getScreen: () => selectionState.activeScreen,
  getFocusBounds:()=>authoringRoot?visualScreens.designModel?.boxes.get(authoringRoot)?.bounds:undefined,
  getSelectedScreen: () => selectionState.selectedScreen,
  getDocumentId:()=>workspace.documentId,
  getRevision:()=>revisions.revision,
  canEditGuides:()=>!authoringRoot&&canEditDocument(getDocumentRole())&&!documentShell.getSnapshot().pageBusy,
  editGuides:(screenId,action,guides,expectedRevision,onAccepted,onSettled)=>{void pageCommand('edit-screen-guides',{screenId,action,guides:[...guides],expectedRevision},undefined,onAccepted,onSettled);},
  onBackgroundClick:()=>{if(visualScreens.designModel&&layers.selection)layers.selectRegion([],false);},
  onViewportChange: () => { presence.render(); canvasNodes.paintOverlay(); },
  setPresenceCursor: presence.setCursor
});
const visualScreens: ReturnType<typeof createVisualScreens> = createVisualScreens({
  chrome:previewChrome,publishMode:active=>{if(previewChrome.getSnapshot().active!==active)flushSync(()=>previewChrome.patch({active}));},
  element, request, closeInaccessibleDocument, onDesignChange: () => {if(usageFocus){const bounds=visualScreens.designModel?.boxes.get(usageFocus)?.bounds;if(bounds){usageFocus=null;canvasViewport.focusBounds(bounds);}}if(authoringFit&&authoringRoot&&visualScreens.designModel?.boxes.has(authoringRoot)){authoringFit=false;canvasViewport.scheduleFit();}canvasNodes.sync();visualNodeEditor.refresh();components.refreshView();},
  getContext: () => ({ documentId: workspace.documentId, revision: revisions.revision, navigationEpoch: sessionState.navigationEpoch, screen: selectionState.activeScreen,
    authoringRoot, authoringVariant, authoringSample:authoringRoot?authoringSamples.get(authoringRoot):undefined, sourceNodes: layers.sourceNodes ?? (!pendingScreen?.signal.aborted ? pendingScreen ?? undefined : undefined),
    selection: layers.selection, selectedIds:layers.selectedIds,tokens: tokens.items, styles: styles.items, variantId: screenVariants.selectedVariantId })
});
function guideDocument(signal:AbortSignal){
  const documentId=workspace.documentId,revision=revisions.revision,epoch=sessionState.navigationEpoch;
  if(!documentId||revision===null)throw new Error('Документ ещё не открыт.');
  const current=()=>!signal.aborted&&workspace.documentId===documentId&&revisions.revision===revision&&sessionState.navigationEpoch===epoch;
  return {documentId,revision,current};
}
async function readGuideScreens(signal:AbortSignal){
  const {documentId,revision,current}=guideDocument(signal);
  const pages=await documentQueries.readPages(documentId,signal,current,revision);
  if(!pages||!current())return [];
  const screens=[];
  for(const page of pages.items){
    const read=await documentQueries.readScreens(documentId,page.id,signal,current,revision);
    if(!read||!current())return [];
    screens.push(...read.items.map(screen=>({...screen,label:(page.name?page.name+' / ':'')+(screen.name||'Без названия')})));
  }
  return screens;
}
async function readGuideNodes(screenId:string,signal:AbortSignal){
  const {documentId,revision,current}=guideDocument(signal);
  return readScreenSourceNodes(request,documentId,screenId,revision,signal,current,true);
}
async function readGuideGeometry(screenId:string,signal:AbortSignal){
  const {documentId,revision,current}=guideDocument(signal);
  const layout=await readScreenLayout(request,documentId,screenId,revision,{},signal);
  if(!current())throw new DOMException('Cancelled','AbortError');
  return layout.items;
}
async function readDocumentGuides(signal:AbortSignal){
  const {documentId,revision,current}=guideDocument(signal);
  const data=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(documentId)+'/guides?revision='+revision,{},signal,current));
  if(!current())throw new DOMException('Cancelled','AbortError');
  if(data.documentId!==documentId||data.revision!==revision)throw new Error('Не удалось получить сценарии на текущей ревизии.');
  return array(data.items,value=>parseGuidedScenario(JSON.stringify(requiredRecord(value).definition)));
}
async function writeDocumentGuides(changes:{id:string;definition:GuidedScenario|null;addOnly?:boolean}[],expectedRevision:number){
  const id=workspace.documentId, epoch=sessionState.navigationEpoch;
  if(!id||revisions.revision===null||!canEditDocument(getDocumentRole()))throw new Error('Документ недоступен для записи.');
  const current=()=>workspace.documentId===id&&sessionState.navigationEpoch===epoch;
  const abort=new AbortController();
  const normalized=changes.map(item=>({...item,addOnly:item.addOnly??false}));
  const entry=guideWrite.prepare(id,JSON.stringify(normalized),()=>({operation:createDocumentCommand(id,'edit-guides',{expectedRevision,changes:normalized}),value:null}));
  const result=await entry.operation.execute({request,signal:abort.signal,isCurrent:current,
    synchronize:ack=>synchronizeConfirmation(abort.signal,ack.revision,current)});
  guideWrite.settle(entry,result);
  if(result.kind==='conflict')throw new Error('Документ изменился. Черновик не перезаписан. Вернитесь к списку и откройте последнюю версию.');
  if(result.kind==='rejected'||result.kind==='uncertain')throw result.error;
  if(result.kind!=='confirmed'||!current())throw new Error('Сохранение сценария не подтверждено.');
  if(result.synchronization!=='synced')throw new Error('Сценарий записан, но рабочая копия не обновилась. Обновите документ.');
  return result.confirmation.revision;
}
function startGuide(scenario:GuidedScenario,mode:GuidedMode,screen:Awaited<ReturnType<typeof readGuideScreens>>[number],settings:GuidedPresentation){
  if(authoringRoot)throw new Error('Завершите редактирование компонента.');
  if(visualNodeEditor.editPending)throw new Error('Дождитесь сохранения текущей правки.');
  if(!visualScreens.openGuidedPreview(scenario,mode,screen,settings))throw new Error('Не удалось начать сценарий из текущего состояния редактора.');
}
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
  openTemplate:(rootId,sample)=>{void openTemplateSource(rootId,sample);}, findComponentUsages:(id,mode)=>{components.findUsages(id,mode);editorShell.componentLibraryIntent.publish(editorShell.componentLibraryIntent.getSnapshot()+1);}, createSelectionComponent:()=>{components.startCreateFromSelection();editorShell.componentLibraryIntent.publish(editorShell.componentLibraryIntent.getSnapshot()+1);}, selectAuthoringVariant, decorateAuthoring:visualScreens.decorateAuthoring,decorateInstanceSlot:visualScreens.decorateInstanceSlot,
  getContext: () => ({ documentId: workspace.documentId, documentRole: getDocumentRole(), revision: revisions.revision, screen: selectionState.selectedScreen,
    authoringRoot, authoringVariant, usageTarget:usageTarget?.nodeId===layers.selection?.id?usageTarget:undefined, variantId: screenVariants.selectedVariantId, selection: layers.selection, selectedIds:layers.selectedIds,selectionIntent,navigationEpoch: sessionState.navigationEpoch, token: sessionState.token, theme:visualScreens.currentTheme }),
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
  element, getContext: () => ({authoringRoot, documentRole: getDocumentRole(), revision: revisions.revision, selection: layers.selection,selectedIds:layers.selectedIds }),
  getModel: () => visualScreens.designModel, getScale: () => canvasViewport.scale,getGrid:()=>canvasViewport.grid,
  selectLayer: (node,_nodes,mode)=>layers.selectFromCanvas(node.id,mode),
  selectRegion:(items,_nodes,add)=>layers.selectRegion(items.map(node=>node.id),add), editGeometry: visualNodeEditor.editGeometry,
  editBatch: (operations,revision,settle)=>visualNodeEditor.editBatch(operations.map(op=>op.action==='set'&&screenVariants.selectedVariantId&&selectionState.selectedScreen?{...op,screenId:selectionState.selectedScreen,variantId:screenVariants.selectedVariantId}:op),revision,settle),
  isEditPending: () => visualNodeEditor.editPending,previewSplit:visualScreens.setDesignSplitPreview,previewGeometry:visualScreens.setDesignGeometryPreview,
  setHint:hint=>canvasChrome.patch({hint}),deleteSelected:layers.deleteNode,editCollectionTemplate:root=>{void openTemplateSource(root,0);},
  componentDrag:components.getDrag,finishComponentDrag:components.endDrag,
  insertComponent:(id,placement,revision)=>componentEditorContext().canEdit&&visualNodeEditor.insertComponent(id,placement,revision)
});
function componentInsertPlacement(){
  const model=visualScreens.designModel;
  if(!model||model.revision!==revisions.revision||model.screen!==selectionState.selectedScreen)return null;
  const selected=layers.selection&&model.nodes.get(layers.selection.id);
  if(selected&&(selected.canContainChildren??model.kinds.get(selected.kind)?.canContainChildren))
    return planComponentPlacement(model,selected.id);
  return planComponentPlacement(model,authoringRoot??model.screen);
}
async function createLibraryComponent(input:ComponentCreationInput):Promise<boolean>{
  const id=workspace.documentId,revision=revisions.revision;
  if(!id||revision===null||!canEditDocument(getDocumentRole())||visualNodeEditor.editPending||screenVariants.selectedVariantId)return false;
  const nodeIds=input.fromSelection?[...layers.selectedIds]:[];
  if(input.fromSelection&&!nodeIds.length)return false;
  let confirmed=false, root:string|undefined;
  await run(null,async(signal,current)=>{
    const valid=()=>current()&&workspace.documentId===id;
    const entry=componentCreation.prepare(id,JSON.stringify({input,nodeIds}),()=>{
      const root=nodeIds.length===1?nodeIds[0]!:crypto.randomUUID(),definitionId=crypto.randomUUID();
      const operation=createDocumentCommand(id,'edit-nodes',{expectedRevision:revision,operations:[{
        action:'edit-component-contract',nodeId:definitionId,componentEdit:{action:input.fromSelection?'create-selection':'create-empty',
          definitionId,nodeId:root,nodeIds,name:input.name,description:input.description,width:input.width,height:input.height}}]});
      return {operation,value:root};
    });
    const outcome=await entry.operation.execute({request,signal,isCurrent:valid,synchronize:ack=>synchronizeConfirmation(signal,ack.revision,valid,[],true)});
    componentCreation.settle(entry,outcome);
    if(outcome.kind==='rejected'||outcome.kind==='conflict'||outcome.kind==='uncertain')throw outcome.error;
    if(outcome.kind!=='confirmed'||outcome.synchronization!=='synced')throw new Error('Создание не подтверждено. Повторите исходную операцию.');
    confirmed=valid();root=entry.value;
  });
  if(confirmed&&root)await openTemplateSource(root);
  return confirmed;
}
function componentEditorContext():LibraryEditorContext {
  const canCreate=!authoringVariant&&!!workspace.documentId&&revisions.revision!==null&&canEditDocument(getDocumentRole())&&!previewChrome.getSnapshot().active&&!screenVariants.selectedVariantId&&!visualNodeEditor.editPending;
  if(!workspace.documentId||!selectionState.selectedScreen)return {canEdit:false,canInsert:false,canCreate,selectionCount:0,selected:null,reason:'Выберите экран'};
  const model=visualScreens.designModel;
  const selected=model&&layers.selection?model.nodes.get(layers.selection.id)??null:null;
  const canEdit=!authoringVariant&&canEditDocument(getDocumentRole())&&!!model&&model.revision===revisions.revision&&
    !previewChrome.getSnapshot().active&&!screenVariants.selectedVariantId&&!visualNodeEditor.editPending;
  return {canEdit,canCreate,selectionCount:layers.selectedIds.length,canInsert:canEdit&&!!componentInsertPlacement(),selected,reason:canEdit?'':'Редактирование недоступно'};
}
function renderCanvas(nodeEdit = false) {
  canvasViewport.render();
  const activeScreen=selectionState.activeScreen;
  documentShell.patch({ structureLoading: selectionState.loading, hasPage: Boolean(selectionState.selectedPage), hasScreen: Boolean(selectionState.selectedScreen), screenName: activeScreen?(activeScreen.name??'Экран '+(selectionState.screens.indexOf(activeScreen)+1)):'', selectedPageEmpty: !selectionState.loading && Boolean(selectionState.selectedPage) && selectionState.screens.length===0 });
  visualScreens.refresh(nodeEdit);
  visualNodeEditor.refresh();
}
function renderRevision() {
  const id=workspace.documentId, revision=revisions.revision;
  if(id&&revision!==null) editorShell.assetContext.publish({
    documentId:id, revision, scope:id+':'+sessionState.navigationEpoch, signal:workspace.signal, request,
    synchronize:next=>synchronizeWorkspace(next),editable:()=>workspace.documentId===id&&canEditDocument(getDocumentRole()),navigateUsage:target=>{if(workspace.documentId!==id||revisions.revision!==revision)return;if(target.datasetId){editorShell.openDataset?.(target.datasetId);return;}if(!target.nodeId||!target.pageId||!target.screenId)return;void navigateToComponentUsage({chain:[],collectionId:null,collectionName:null,definitionId:target.componentId??target.nodeId,kind:'imageAsset',nodeId:target.nodeId,nodeName:'Изображение',ownerComponentId:target.componentId,ownerComponentName:null,pageId:target.pageId,pageName:null,screenId:target.screenId,screenName:null,targetKey:null,targetName:null,usageKey:target.nodeId,variantId:target.variantId,variantName:null});}
  });
  documentShell.patch({ revisionLabel: `Общий черновик · ревизия ${revisions.revision}` });
  documentExport.render();
}

function applyLayerSnapshot(snapshot: Parameters<typeof layers.applySnapshot>[0],
  selection: Parameters<typeof layers.applySnapshot>[1]) {
  if(authoringRoot&&!snapshot.nodes.some(n=>n.id===authoringRoot)){authoringRoot=null;authoringVariant=null;authoringStack.length=0;authoringFit=false;canvasChrome.patch({authoring:undefined});layers.setAuthoringRoot(null);message('', 'Исходный компонент больше недоступен.');}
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
  navigateHome:()=>history.pushState(null,'','/'),confirmDeletion:message=>requestConfirmation(message,{action:'Удалить'}),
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
function clearAuthoring(){authoringRoot=null;authoringVariant=null;authoringStack.length=0;authoringFit=false;canvasChrome.patch({authoring:undefined});layers.setAuthoringRoot(null);renderCanvas();}
async function leaveComponentAuthoring(){
  const previous=authoringStack.pop();if(!previous){clearAuthoring();return;}
  const id=workspace.documentId;if(!id)return;
  authoringRoot=null;authoringVariant=null;layers.setAuthoringRoot(null);canvasChrome.patch({authoring:undefined});
  await run(null,async(signal,current)=>{
    layers.onScreenContextChanged();layers.reset();
    if(previous.page)selectionState.selectPage(previous.page);if(previous.screen)selectionState.selectScreen(previous.screen);
    const nav=selectionState.navigationSignal,valid=()=>current()&&!nav.aborted&&workspace.documentId===id;
    const ancestors=new Set<string>();
    const rev=revisions.revision;
    if(previous.screen&&rev!==null){
      for(const nodeId of [...previous.selection,...(previous.root?[previous.root]:[])]){
        let cursor=nodeId;const seen=new Set<string>();
        while(cursor!==previous.screen&&seen.size<128&&!seen.has(cursor)&&valid()){
          seen.add(cursor);
          try{
            const data=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(id)+'/nodes/'+encodeURIComponent(cursor)+'?fields=parentId&revision='+rev,{},signal,valid));
            const item=array(data.items,requiredRecord)[0];
            if(!item||item.parentId==null)break;
            cursor=text(item.parentId);
            if(cursor!==previous.screen)ancestors.add(cursor);
          }catch(error){if(!valid())return;if(error instanceof ApiError&&error.status===404)break;throw error;}
        }
      }
    }
    const synced=await documentSync.refreshForegroundWorkspace(signal,0,valid,[...ancestors]);
    if(!synced||!valid())return;
    if(previous.root&&layers.findLayer(previous.root)){authoringRoot=previous.root;authoringVariant=previous.variant;layers.setAuthoringRoot(previous.root);canvasChrome.patch({authoring:{rootId:previous.root,name:layers.findLayer(previous.root)?.name||'Компонент',depth:authoringStack.length,variantName:previous.variantName,sampleIndex:authoringSamples.get(previous.root)}});}
    layers.selectCommandResult(previous.selection);renderCanvas();canvasViewport.restore(previous.viewport);
  });
}
async function navigateToComponentUsage(usage:import('../features/components/catalog').Usage|import('../features/datasets/datasets').DatasetUsage):Promise<void>{
  if(!usage.pageId||!usage.screenId||visualNodeEditor.editPending)return;
  if(!scenarios.requestLeave(()=>{void navigateToComponentUsage(usage);}))return;
  const id=workspace.documentId,revision=revisions.revision,page=usage.pageId,screen=usage.screenId;
  if(!id||revision===null)return;
  const previous={root:authoringRoot,variant:authoringVariant,variantName:canvasChrome.getSnapshot().authoring?.variantName,page:selectionState.selectedPage,screen:selectionState.selectedScreen,selection:[...layers.selectedIds],viewport:canvasViewport.capture()};
  selectionIntent++;
  await run(()=>navigateToComponentUsage(usage),async(signal,current)=>{
    const original=selectionState.navigationSignal;
    const valid=()=>current()&&!original.aborted&&workspace.documentId===id&&revisions.revision===revision;
    const base='/api/v1/documents/'+encodeURIComponent(id);
    let root:string|null=null;
    if(usage.ownerComponentId){
      const response=requiredRecord(await request(base+'/components/'+encodeURIComponent(usage.ownerComponentId)+'?revision='+revision,{},signal,valid));
      root=text(requiredRecord(response.component).rootNodeId);
    }
    const ancestors:string[]=[],seen=new Set<string>();
    let cursor=usage.nodeId;
    while(cursor!==screen){
      if(!valid())return;
      if(seen.has(cursor)||seen.size>128)throw new Error('Не удалось определить путь к использованию.');
      seen.add(cursor);
      const response=requiredRecord(await request(base+'/nodes/'+encodeURIComponent(cursor)+'?fields=parentId&revision='+revision,{},signal,valid));
      if(!valid())return;
      const item=array(response.items,requiredRecord)[0];
      if(!item||item.parentId==null)throw new Error('Использование больше недоступно.');
      cursor=text(item.parentId);
      if(cursor!==screen)ancestors.push(cursor);
    }
    if(!valid())return;
    authoringRoot=null;authoringVariant=null;authoringFit=false;layers.setAuthoringRoot(null);canvasChrome.patch({authoring:undefined});
    layers.onScreenContextChanged();layers.reset();selectionState.selectPage(page);selectionState.selectScreen(screen);
    diagnostics.reset();scenarios.reset();screenVariants.reset();
    const nav=selectionState.navigationSignal,active=()=>current()&&!nav.aborted&&workspace.documentId===id;
    const synced=await documentSync.refreshForegroundWorkspace(signal,0,active,ancestors);
    if(!synced||!active()||!layers.findLayer(usage.nodeId))return;
    usageReturn='usageKey' in usage?previous:null;
    if(root&&layers.findLayer(root)){
      authoringRoot=root;layers.setAuthoringRoot(root);
      canvasChrome.patch({authoring:{rootId:root,name:usage.ownerComponentName??'Компонент',depth:authoringStack.length}});
    }
    usageTarget='usageKey' in usage?usage:null;layers.selectCommandResult([usage.nodeId]);editorShell.inspectorTarget.publish('layer');editorShell.showEditor();editorShell.rightTab.publish('design');
    usageFocus=usage.nodeId;renderCanvas();
    const bounds=visualScreens.designModel?.boxes.get(usage.nodeId)?.bounds;
    if(bounds){usageFocus=null;canvasViewport.focusBounds(bounds);}
    components.refreshView();
  });
}
async function returnFromComponentUsage(){
  const previous=usageReturn;if(!previous||visualNodeEditor.editPending)return;
  usageReturn=null;usageFocus=null;usageTarget=null;
  authoringStack.push(previous);
  await leaveComponentAuthoring();
  components.refreshView();
}
async function openTemplateSource(rootId:string,sample?:number):Promise<void>{
  if(authoringRoot===rootId){if(sample!==undefined){authoringSamples.set(rootId,sample);const state=canvasChrome.getSnapshot().authoring;if(state)canvasChrome.patch({authoring:{...state,sampleIndex:sample}});renderCanvas();}layers.selectById(rootId);return;}
  const previous={root:authoringRoot,variant:authoringVariant,variantName:canvasChrome.getSnapshot().authoring?.variantName,page:selectionState.selectedPage,screen:selectionState.selectedScreen,selection:[...layers.selectedIds],viewport:canvasViewport.capture()};
  if(!scenarios.requestLeave(()=>{void openTemplateSource(rootId,sample);}))return;
  const id=workspace.documentId,revision=revisions.revision;
  if(!id||revision===null)return;
  selectionIntent++;
  await run(()=>openTemplateSource(rootId,sample),async(signal,current)=>{
    const originalSelection=selectionState.navigationSignal;
    const valid=()=>current()&&!originalSelection.aborted&&workspace.documentId===id&&revisions.revision===revision;
    const pages=await documentQueries.readPages(id,signal,valid,revision);
    if(!pages||!valid())return;
    const screenPages=new Map<string,string>();
    for(const page of pages.items){
      const screens=await documentQueries.readScreens(id,page.id,signal,valid,revision);
      if(!screens||!valid())return;
      for(const screen of screens.items)screenPages.set(screen.id,page.id);
    }
    const ancestors:string[]=[],seen=new Set<string>();
    let cursor=rootId;
    while(!screenPages.has(cursor)){
      if(seen.has(cursor)||seen.size>128)throw new Error('Не удалось определить экран шаблона.');
      seen.add(cursor);
      const response=requiredRecord(await request('/api/v1/documents/'+encodeURIComponent(id)+'/nodes/'+encodeURIComponent(cursor)+'?fields=parentId&revision='+revision,{},signal,valid));
      if(!valid())return;
      const item=array(response.items,requiredRecord)[0];
      if(!item||item.parentId==null)throw new Error('Исходный слой шаблона не найден.');
      cursor=text(item.parentId);
      if(!screenPages.has(cursor))ancestors.push(cursor);
    }
    const pageId=screenPages.get(cursor);
    if(!pageId||!valid())return;
    authoringRoot=null;authoringVariant=null;layers.setAuthoringRoot(null);
    layers.onScreenContextChanged();layers.reset();
    selectionState.selectPage(pageId);selectionState.selectScreen(cursor);
    diagnostics.reset();scenarios.reset();screenVariants.reset();
    const templateSelection=selectionState.navigationSignal;
    const active=()=>current()&&!templateSelection.aborted;
    const synced=await documentSync.refreshForegroundWorkspace(signal,0,active,ancestors);
    if(synced&&active()&&selectionState.selectedScreen===cursor&&layers.findLayer(rootId)){
      authoringStack.push(previous);authoringRoot=rootId;authoringVariant=null;authoringFit=true;
      if(sample!==undefined)authoringSamples.set(rootId,sample);else authoringSamples.delete(rootId);
      canvasChrome.patch({authoring:{rootId,name:layers.findLayer(rootId)?.name||'Компонент',depth:authoringStack.length,sampleIndex:sample}});
      layers.setAuthoringRoot(rootId);layers.selectById(rootId);editorShell.showEditor();editorShell.rightTab.publish('design');renderCanvas();
    }
  });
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
      if (refreshed && current()) message('Страницы обновлены.');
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
  leaveDeletion:()=>{mcpAccess.reset();documentMutations.leaveDeletion();},
  deletingId:()=>documentMutations.deletingId,
  replaceCatalogRoute:()=>history.replaceState(null,'','/'),
  transition:id=>{
    confirmation.cancel();
    if(id!==null){shellState.patch({view:'none'});document.title='FigVam — открытие документа';}
    workspace.transition(id);
  },
  showCatalog:()=>{
    shellState.patch({view:'documents'});selectHomeView('documents');documentListView.clear();
    shellState.patch({catalog:null});document.title='FigVam — документы';
  },
  publishCatalog:(items,index,canGoBack,canGoForward)=>{
    pendingBearerSignIn = false;
    documentListView.render(items);shellState.patch({catalog:{count:items.length,index,canGoBack,canGoForward}});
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
    const message=result==='sync'?'Изменение подтверждено, но документ не обновился.':
      result==='uncertain'?'Сервер не подтвердил сохранение. Изменение могло сохраниться.':'Часть изменений свойств не сохранена.';
    return await requestConfirmation(message+'\nМожно остаться и проверить свойства. При выходе локальные изменения будут потеряны.',
      {action:'Выйти без сохранения',cancelLabel:'Остаться'})&&current();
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
    message('', 'Введите токен без пробелов и префикса Bearer.');
    return;
  }
  authenticationView.setError('');
  pendingBearerSignIn = true;
  setToken(supplied);
  editorShell.accountIdentity.publish('bearer');
  authenticationView.clearToken();
  authenticationView.setVisible(false);
  shellState.patch({ authenticated: true });
  route();
  requestAnimationFrame(() => element('content').focus());
}
async function signOut() {
  const epoch = sessionState.sessionEpoch;
  if(visualNodeEditor.hasDirtyDraft()&&!(await finishInspectorEdits()))return;
  if(datasets.hasDirtyDraft()&&!(await requestConfirmation('Есть несохранённые датасеты. Выйти без сохранения?',{action:'Выйти'})))return;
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
    if (!(await requestConfirmation('Удалить страницу «' + item.name + '»?\nВсе экраны страницы и их содержимое будут удалены.',{action:'Удалить'}))) return;
    if (revision !== revisions.revision || doc !== workspace.documentId || epoch !== sessionState.navigationEpoch || session !== sessionState.sessionEpoch || !navigatorCanEdit()) return;
    void pageCommand('delete-page', {pageId:item.id, expectedRevision: revision});
  },
  async deleteScreen(item) {
    const name = item.name ?? 'Экран ' + (selectionState.screens.indexOf(item) + 1);
    const revision = revisions.revision, doc = workspace.documentId, epoch = sessionState.navigationEpoch, session = sessionState.sessionEpoch;
    if (revision === null || !doc || !navigatorCanEdit()) return;
    if (!(await requestConfirmation('Удалить экран «' + name + '»?\nВсе элементы и варианты экрана будут удалены.',{action:'Удалить'}))) return;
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
async function initializeAuthentication() {
  const epoch = sessionState.sessionEpoch;
  try {
    const { mode, googleEnabled, passwordEnabled, developerAuthentication, developerUserName, developerUserPassword } = await readAuthenticationMode();
    if (epoch !== sessionState.sessionEpoch) return;
    auth.configureAuth(mode);
    if (mode === 'bearer') {
      authenticationView.setMode('bearer');
      editorShell.setSignoutLabel('Забыть токен');
      return;
    }
    authenticationView.setMode('google');
    authenticationView.setMethods(googleEnabled, passwordEnabled, developerAuthentication, developerUserName, developerUserPassword);
    const authError = new URLSearchParams(location.search).get('auth_error');
    if (authError) authenticationView.setError('Google-аккаунт не подтверждён или доступ к FigVam не разрешён.');
    const session = await restoreGoogleSession();
    if (!session || epoch !== sessionState.sessionEpoch) return;
    auth.setCsrf(session.csrfToken);
    setToken('__figvam_browser_session__');
    editorShell.accountIdentity.publish({ email: session.email, name: session.name });
    authenticationView.setVisible(false);
    shellState.patch({ authenticated: true });
    route();
    homeNavigation.setAdmin(session.admin === true);
    await userAdmin.show(session.admin === true);
  } catch (error) {
    if (epoch === sessionState.sessionEpoch) authenticationView.setError(errorMessage(error));
  }
}
clearSession();
initializeAuthentication();
