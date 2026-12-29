import { createSessionLifecycle } from '../src/core/session';
import { describe, expect, it, vi } from 'vitest';
import { createDocumentRevisionState, createDocumentWorkspace, readDocumentStructure, type DocumentStructure } from '../src/app/document-workspace';
import { createDocumentSync, type ScopedSnapshot } from '../src/app/document-sync';
import { ApiError } from '../src/api/api-client';
import { createPageCommands } from '../src/app/page-commands';
import { createRequestRunner } from '../src/app/request-runner';
import { createWorkspaceSelection } from '../src/app/workspace-selection';
import type { createDocumentQueries } from '../src/api/document-queries';
import { createAuthContext } from '../src/api/auth-client';
import { createDocumentCollaboration } from '../src/features/collaboration/document-collaboration';
import { createPresence, createPresenceModels } from '../src/features/collaboration/presence';

function queries() {
  const result: ReturnType<typeof createDocumentQueries> = {
    readPages: vi.fn(async () => ({ revision: 7, items: [{ id: 'page', type: 'page', name: 'Page', childCount: 1 }], total: 1 })),
    readScreens: vi.fn(async () => ({ revision: 7, items: [{ id: 'screen', type: 'screen', dimensions: { width: 100, height: 100 } }], total: 1 })),
    findRole: vi.fn(async () => 'Owner'),
    readName: vi.fn(async () => 'Document'),
  };
  return result;
}
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(complete => { resolve = complete; });
  return { promise, resolve };
}
describe('document workspace', () => {
  it('keeps the current selection and pins screen queries to the confirmed page revision', async () => {
    const api = queries();
    const signal = new AbortController().signal;
    const valid = () => true;
    const result = await readDocumentStructure(api, 'doc', signal, valid, null, { page: 'page', screen: 'screen' });
    expect(result?.selection).toEqual({ page: 'page', screen: 'screen' });
    expect(api.readScreens).toHaveBeenCalledWith('doc', 'page', signal, valid, 7);
  });
  it('selects the first screen when selecting the fallback page', async () => {
    const result = await readDocumentStructure(queries(), 'doc', new AbortController().signal, () => true, null,
      { page: 'deleted', screen: 'screen' });
    expect(result?.selection).toEqual({ page: 'page', screen: 'screen' });
  });
  it('automatically selects the first screen on opening or after deleting the selected screen', async () => {
    for (const selection of [{page:null,screen:null},{page:'page',screen:'deleted'}]) {
      const result = await readDocumentStructure(queries(), 'doc', new AbortController().signal, () => true, null, selection);
      expect(result?.selection).toEqual({page:'page',screen:'screen'});
    }
  });
  it('preserves a non-first valid screen and page and uses document order for fallback', async () => {
    const api = queries();
    vi.mocked(api.readPages).mockResolvedValue({revision:7,total:2,items:[
      {id:'first',type:'page',name:'First',childCount:1},{id:'second',type:'page',name:'Second',childCount:2}
    ]});
    vi.mocked(api.readScreens).mockResolvedValue({revision:7,total:2,items:[
      {id:'s1',type:'screen',dimensions:{width:10,height:10}},
      {id:'s2',type:'screen',dimensions:{width:10,height:10}}
    ]});
    const read = (page:string|null,screen:string|null) => readDocumentStructure(api,'doc',new AbortController().signal,()=>true,null,{page,screen});
    expect((await read('second','s2'))?.selection).toEqual({page:'second',screen:'s2'});
    expect((await read('second','removed'))?.selection).toEqual({page:'second',screen:'s1'});
    expect((await read('removed','s2'))?.selection).toEqual({page:'first',screen:'s1'});
    expect((await read('second',null))?.selection).toEqual({page:'second',screen:'s1'});
  });
  it('discards a screen response that becomes obsolete while loading', async () => {
    const api = queries();
    let current = true;
    vi.mocked(api.readScreens).mockImplementationOnce(async () => {
      current = false;
      return {revision:7,total:1,items:[{id:'old',type:'screen',dimensions:{width:10,height:10}}]};
    });
    expect(await readDocumentStructure(api,'doc',new AbortController().signal,()=>current,null,{page:'page',screen:null})).toBeNull();
  });
  it('leaves selection empty only for actually empty lists', async () => {
    const api = queries();
    vi.mocked(api.readScreens).mockResolvedValueOnce({revision:7,items:[],total:0});
    const read = () => readDocumentStructure(api,'doc',new AbortController().signal,()=>true,null,{page:'page',screen:'deleted'});
    expect((await read())?.selection).toEqual({page:'page',screen:null});
    vi.mocked(api.readPages).mockResolvedValueOnce({revision:7,items:[],total:0});
    expect((await read())?.selection).toEqual({page:null,screen:null});
  });
  it('stops before screen loading when the request is obsolete', async () => {
    const api = queries();
    const result = await readDocumentStructure(api, 'doc', new AbortController().signal, () => false, null,
      { page: 'page', screen: 'screen' });
    expect(result).toBeNull();
    expect(api.readScreens).not.toHaveBeenCalled();
  });
  it('separates confirmed node revisions from complete catalog snapshots and resets both', () => {
    const state = createDocumentRevisionState();
    state.confirmCatalog(7);
    state.confirmNodeEdit(8);
    expect(state.revision).toBe(8);
    expect(state.catalogRevision).toBe(7);
    state.confirmNodeEdit(6);
    state.confirmCatalog(7);
    expect(state.revision).toBe(8);
    expect(state.catalogRevision).toBe(7);
    state.reset();
    expect(state.revision).toBeNull();
    expect(state.catalogRevision).toBeNull();
  });
  it('keeps bounded page lists for the active revision and forgets them on document reset', () => {
    const selection = createWorkspaceSelection();
    for (let i = 0; i < 9; i++) {
      const page = `page-${i}`;
      selection.selectPage(page);
      selection.acceptPageScreens(page, 7, [{ id: `screen-${i}`, type: 'screen', dimensions: { width: 10, height: 10 } }]);
    }
    expect(selection.selectedScreen).toBe('screen-8');
    expect(selection.cachedScreens('page-0', 7)).toBeUndefined();
    expect(selection.cachedScreens('page-8', 7)?.[0]?.id).toBe('screen-8');
    expect(selection.cachedScreens('page-8', 8)).toBeUndefined();
    selection.reset();
    expect(selection.cachedScreens('page-8', 7)).toBeUndefined();
  });
});

describe('document synchronization', () => {
  it('starts Canvas on the pending source read and ignores a late screen response after a round trip', async () => {
    let selection = new AbortController();
    const makeSnapshot = (screen: string | null, revision: number) => ({ documentId: 'doc', screen, revision, nodes: [], reveal: [] });
    const previous = deferred<ReturnType<typeof makeSnapshot>>();
    const current = deferred<ReturnType<typeof makeSnapshot>>();
    const layers = { readSnapshot: vi.fn().mockReturnValueOnce(previous.promise).mockReturnValueOnce(current.promise) };
    const startScreen = vi.fn(), applyScreen = vi.fn();
    const api = queries();
    const tokens = { read: vi.fn(), readSelectedUsages: vi.fn() };
    const styles = { read: vi.fn() };
    const sync = createDocumentSync({
      context: () => ({ documentId: 'doc', page: 'page', screen: 'screen', navigationEpoch: 1,
        selectionSignal: selection.signal, revision: 7, catalogRevision: 7 }),
      shouldReportFailure: () => false, queries: api, layers, tokens, styles,
      applyNodeEdit: vi.fn(), applyStructure: vi.fn(), startScreen, applyScreen,
    });
    const oldSignal = selection.signal;
    const oldRead = sync.readLocalScreen(oldSignal, () => true);
    expect(startScreen).toHaveBeenLastCalledWith(previous.promise, oldSignal);
    selection.abort(); selection = new AbortController();
    const newRead = sync.readLocalScreen(selection.signal, () => true);
    expect(startScreen).toHaveBeenLastCalledWith(current.promise, selection.signal);
    expect(applyScreen).not.toHaveBeenCalled();
    expect(api.readPages).not.toHaveBeenCalled();
    expect(tokens.read).not.toHaveBeenCalled();
    expect(styles.read).not.toHaveBeenCalled();
    const target = makeSnapshot('screen', 7);
    current.resolve(target);
    await newRead;
    previous.resolve(makeSnapshot('screen', 7));
    await oldRead;
    expect(applyScreen).toHaveBeenCalledExactlyOnceWith(target);
  });

  it('continues a confirmed revision read on the page selected while synchronization was pending', async () => {
    const selection = createWorkspaceSelection(), api = queries();
    selection.selectPage('page');
    vi.mocked(api.readPages).mockResolvedValue({ revision: 7, total: 2, items: [
      { id: 'page', type: 'page', name: 'Page', childCount: 1 },
      { id: 'new-page', type: 'page', name: 'New Page', childCount: 1 },
    ] });
    vi.mocked(api.readScreens).mockImplementationOnce(async (_id, _page, signal) => {
      selection.selectPage('new-page');
      expect(signal.aborted).toBe(true);
      throw new DOMException('Cancelled', 'AbortError');
    });
    const applyStructure = vi.fn();
    const sync = createDocumentSync({
      context: () => ({ documentId: 'doc', page: selection.selectedPage, screen: selection.selectedScreen,
        navigationEpoch: 1, selectionSignal: selection.navigationSignal, revision: 6, catalogRevision: 6 }),
      shouldReportFailure: () => false, queries: api,
      layers: { readSnapshot: vi.fn(async () => ({ documentId: 'doc', screen: 'screen', revision: 7, nodes: [], reveal: [] })) },
      tokens: { read: async () => ({ items: [], folders: [], assets: [], selection: null, usages: [] }), readSelectedUsages: vi.fn() },
      styles: { read: async () => [] }, applyNodeEdit: vi.fn(), applyStructure, startScreen: vi.fn(), applyScreen: vi.fn(),
    });
    expect(await sync.readPages(new AbortController().signal, 0, 7)).toBe(true);
    expect(applyStructure).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      revision: 7, selection: { page: 'new-page', screen: 'screen' },
    }), expect.anything(), expect.anything(), expect.anything(), 'Document');
  });

  it('invalidates an in-flight layer snapshot after a newer revision is confirmed', async () => {
    let revision = 6;
    const selectionSignal = new AbortController().signal;
    const applyStructure = vi.fn();
    const sync = createDocumentSync({
      context: () => ({ documentId: 'doc', page: 'page', screen: 'screen', navigationEpoch: 1, selectionSignal, revision, catalogRevision: 6 }),
      shouldReportFailure: () => true,
      queries: queries(),
      layers: {
        async readSnapshot({ documentId, screen, revision: requested, isCurrent, reveal }) {
          expect(isCurrent()).toBe(true);
          revision = 8;
          expect(isCurrent()).toBe(false);
          return { documentId, screen, revision: requested, nodes: [], reveal };
        },
      },
      tokens: { read: async () => ({ items: [], folders: [], assets: [], selection: null, usages: [] }), readSelectedUsages: vi.fn() },
      styles: { read: async () => [] },
      applyNodeEdit: vi.fn(),
      applyStructure,
      startScreen: vi.fn(), applyScreen: vi.fn(),
    });
    expect(await sync.readPages(new AbortController().signal, 0, 7)).toBeUndefined();
    expect(applyStructure).not.toHaveBeenCalled();
  });

  it('publishes concurrent complete snapshots once without skipping explicit refreshes', async () => {
    const view = { documentId: 'doc', page: 'page', screen: 'screen', navigationEpoch: 1, selectionSignal: new AbortController().signal,
      revision: 6, catalogRevision: 6 };
    const layers = {
      readSnapshot: vi.fn(async () => ({ documentId: 'doc', screen: 'screen', revision: 7, nodes: [], reveal: [] })),
    };
    const tokens = {
      read: vi.fn(async () => ({ items: [], folders: [], assets: [], selection: null, usages: [] })),
      readSelectedUsages: vi.fn(async () => ({ selection: null, usages: [] }))
    };
    const styles = { read: vi.fn(async () => []) };
    const applyStructure = vi.fn((structure: DocumentStructure) => {
      view.revision = structure.revision;
      view.catalogRevision = structure.revision;
    });
    const sync = createDocumentSync({
      context: () => ({ ...view }), shouldReportFailure: () => false,
      queries: queries(), layers, tokens, styles, applyNodeEdit: vi.fn(), applyStructure, startScreen: vi.fn(), applyScreen: vi.fn(),
    });
    const signal = new AbortController().signal;
    expect(await Promise.all([sync.readPages(signal, 0, 7), sync.readPages(signal, 0, 7)])).toEqual([true, true]);
    expect(applyStructure).toHaveBeenCalledOnce();
    await sync.readPages(signal, 0, 7);
    expect(applyStructure).toHaveBeenCalledTimes(2);
    view.catalogRevision = 6;
    await sync.readPages(signal, 0, 7);
    expect(applyStructure).toHaveBeenCalledTimes(3);
  });
});

describe('document workspace lifetime', () => {
  it('clears presence polling and ignores a late presence response after reopening', async () => {
    vi.useFakeTimers();
    const session = createSessionLifecycle();
    session.setToken('token');
    let visible = true;
    const models = createPresenceModels();
    const publish = vi.spyOn(models.list, 'publish');
    const firstPoll = deferred<void>();
    const secondPoll = deferred<void>();
    const staleResponse = deferred<Response>();
    let reads = 0;
    const fetchPresence = vi.fn(async (_url: string, init?: RequestInit) => {
      if (init?.method === 'PUT') return Response.json({});
      if (++reads === 1) return Response.json({ code: 'PRESENCE', participants: [] });
      secondPoll.resolve();
      return staleResponse.promise;
    });
    vi.stubGlobal('fetch', fetchPresence);
    const workspace = createDocumentWorkspace(session, () => presence.stop(), { start() {}, stop() {} });
    const presence = createPresence({
      auth: createAuthContext(), models, element: () => ({ clientWidth: 100, clientHeight: 100 }) as HTMLElement,
      getContext: () => ({
        token: session.token, documentId: workspace.documentId, navigationEpoch: session.navigationEpoch,
        selectedLayer: null, selectedScreen: null,
      }),
      toViewportPoint: point => point,
      isEditorVisible: () => visible,
    });
    const publishSettings = models.settings.publish;
    vi.spyOn(models.settings, 'publish').mockImplementation(settings => {
      publishSettings(settings);
      if (settings?.status === 'Сейчас участников нет.') firstPoll.resolve();
    });
    try {
      workspace.transition('doc');
      presence.start();
      await firstPoll.promise;
      expect(vi.getTimerCount()).toBeGreaterThan(0);
      workspace.transition('doc');
      expect(vi.getTimerCount()).toBe(0);
      presence.start();
      await secondPoll.promise;
      const oldRequest = fetchPresence.mock.lastCall?.[1]?.signal;
      visible = false;
      workspace.transition(null);
      expect(oldRequest?.aborted).toBe(true);
      staleResponse.resolve(Response.json({
        code: 'PRESENCE', participants: [{ name: 'Old', color: '#2455a4', selectedIds: [] }],
      }));
      await vi.advanceTimersByTimeAsync(10000);
      expect(reads).toBe(2);
      expect(publish.mock.lastCall?.[0]?.participants).toEqual([]);
    } finally {
      workspace.transition(null);
      vi.unstubAllGlobals();
      vi.useRealTimers();
    }
  });

  it.each([
    { transition: 'close', next: null },
    { transition: 'reopen', next: 'doc' },
    { transition: 'switch', next: 'different' },
    { transition: 'sign out', next: null },
    { transition: 'close during reconnect backoff', next: null },
  ])('cancels old work and releases SSE resources on $transition', async ({ transition, next }) => {
    const session = createSessionLifecycle();
    session.setToken('token');
    const view = { message: vi.fn(), setBusy: vi.fn(), setControlsDisabled: vi.fn() };
    const runner = createRequestRunner(session, view);
    const connected = deferred<void>();
    const retrying = deferred<void>();
    const cancelStream = vi.fn();
    const readRole = vi.fn(async () => 'Owner');
    let stream!: ReadableStreamDefaultController<Uint8Array>;
    const body = new ReadableStream<Uint8Array>({
      start(controller) { stream = controller; },
      cancel: cancelStream,
    });
    const fetchEvents = vi.fn(async (_url: string, _init?: RequestInit) =>
      new Response(body, { headers: { 'Content-Type': 'text/event-stream' } }));
    vi.stubGlobal('fetch', fetchEvents);
    const workspace = createDocumentWorkspace(session, runner.clearRetry, {
      start: () => collaboration.start(),
      stop: () => collaboration.stop(),
    });
    const collaboration = createDocumentCollaboration({
      auth: createAuthContext(),
      request: async () => ({ code: 'EVENTS', revision: 7, events: [] }),
      workspace: {
        get documentId() { return workspace.documentId; },
        get revision() { return workspace.revisions.revision; },
        get token() { return session.token; },
      },
      isEditorVisible: () => true,
      readRevision: vi.fn(async () => {}),
      onConnected: () => connected.resolve(),
      onConnectionStatus: status => { if (status.startsWith('Связь прервана')) retrying.resolve(); },
      onAccessLost: vi.fn(),
      onUnauthorized: vi.fn(),
      readRole,
      onRoleChanged: vi.fn(),
    });
    try {
      workspace.transition('doc');
      workspace.revisions.confirmCatalog(7);
      workspace.markReady();
      await connected.promise;
      const eventSignal = fetchEvents.mock.calls[0]?.[1]?.signal;
      expect(eventSignal?.aborted).toBe(false);
      const documentSignal = workspace.signal;
      const screenSignal = workspace.selection.navigationSignal;
      const finish = deferred<void>();
      const publish = vi.fn();
      let requestSignal!: AbortSignal;
      const foreground = runner.run(async () => {}, async (signal, current) => {
        requestSignal = signal;
        await finish.promise;
        if (current()) publish();
        throw new Error('Late failure');
      });
      const backingOff = transition === 'close during reconnect backoff';
      if (backingOff) {
        vi.useFakeTimers();
        stream.close();
        await retrying.promise;
        expect(vi.getTimerCount()).toBe(1);
      } else {
        stream.enqueue(new TextEncoder().encode('data: {"code":"HEARTBEAT"}\n\n'));
      }
      workspace.transition(next);
      if (transition === 'sign out') session.setToken('');
      expect(workspace.documentId).toBe(next);
      expect(requestSignal.aborted).toBe(true);
      expect(documentSignal.aborted).toBe(true);
      expect(screenSignal.aborted).toBe(true);
      expect(eventSignal?.aborted).toBe(true);
      expect(runner.canRetry).toBe(false);
      finish.resolve();
      await foreground;
      if (backingOff) {
        expect(vi.getTimerCount()).toBe(0);
        await vi.advanceTimersByTimeAsync(30000);
        expect(fetchEvents).toHaveBeenCalledOnce();
      } else {
        expect(cancelStream).toHaveBeenCalledOnce();
      }
      expect(body.locked).toBe(false);
      expect(readRole).not.toHaveBeenCalled();
      expect(publish).not.toHaveBeenCalled();
      expect(view.message).not.toHaveBeenCalledWith('', 'Late failure');
    } finally {
      workspace.transition(null);
      vi.useRealTimers();
      vi.unstubAllGlobals();
    }
  });

  it('starts on ready, stops on reopen and close, and retains the subscription during recovery and screen navigation', () => {
    const session = createSessionLifecycle();
    session.setToken('token');
    const reset = vi.fn();
    const subscription = { start: vi.fn(), stop: vi.fn() };
    const workspace = createDocumentWorkspace(session, reset, subscription);
    expect(workspace.phase).toBe('Closed');
    workspace.transition('doc');
    const first = workspace.signal;
    expect(workspace.phase).toBe('Opening');
    workspace.markReady();
    expect(subscription.start).not.toHaveBeenCalled();
    workspace.revisions.confirmCatalog(7);
    workspace.markReady();
    expect(subscription.start).toHaveBeenCalledOnce();
    workspace.selection.selectScreen('screen');
    expect(first.aborted).toBe(false);
    expect(workspace.phase).toBe('Ready');
    workspace.markRecovering();
    expect(workspace.phase).toBe('Recovering');
    workspace.markReady();
    expect(workspace.phase).toBe('Ready');
    expect(subscription.start).toHaveBeenCalledOnce();
    expect(subscription.stop).not.toHaveBeenCalled();
    workspace.transition('doc');
    expect(subscription.stop).toHaveBeenCalledOnce();
    expect(first.aborted).toBe(true);
    expect(workspace.revisions.revision).toBeNull();
    expect(workspace.selection.selectedScreen).toBeNull();
    expect(session.token).toBe('token');
    const second = workspace.signal;
    workspace.revisions.confirmCatalog(7);
    workspace.markReady();
    expect(subscription.start).toHaveBeenCalledTimes(2);
    workspace.transition(null);
    expect(second.aborted).toBe(true);
    expect(workspace.documentId).toBeNull();
    expect(workspace.phase).toBe('Closed');
    expect(subscription.stop).toHaveBeenCalledTimes(2);
    expect(reset).toHaveBeenCalledTimes(3);
  });
});

describe('incremental confirmed event synchronization', () => {
  function fixture() {
    const view = { documentId: 'doc', page: 'page', screen: 'screen', navigationEpoch: 1,
      selectionSignal: new AbortController().signal, revision: 6, catalogRevision: 6 };
    const previous = { documentId: 'doc', screen: 'screen', revision: 6, nodes: [], reveal: [] };
    const layers = { readSnapshot: vi.fn<Parameters<typeof createDocumentSync>[0]['layers']['readSnapshot']>(
      async ({ screen, revision }) => ({ ...previous, screen, revision })) };
    const tokens = { read: vi.fn(async () => ({ items: [], folders: [], assets: [], selection: null, usages: [] })),
      readSelectedUsages: vi.fn(async () => ({ selection: null, usages: [] })) };
    const styles = { read: vi.fn(async () => []) };
    const api = queries();
    const applyNodeEdit = vi.fn((revision: number) => { view.revision = revision; });
    const applyStructure = vi.fn((structure: DocumentStructure) => { view.revision = structure.revision; });
    const applyScoped = vi.fn((snapshot: ScopedSnapshot) => {
      view.revision = snapshot.layers.revision;
      if ((['pages', 'screens', 'tokens', 'styles'] as const).some(area => snapshot.areas.has(area)))
        view.catalogRevision = view.revision;
    });
    const readChanges = vi.fn<NonNullable<Parameters<typeof createDocumentSync>[0]['readChanges']>>(async () => ({ code: 'EVENTS', revision: 7, events: [{ documentId: 'doc', revision: 7,
      commandId: 'command-7', type: 'SET_NODE_PROPERTY', affectedScreenIds: ['screen'] }] }));
    const sync = createDocumentSync({ context: () => ({ ...view }), shouldReportFailure: () => false,
      queries: api, layers, tokens, styles, currentLayers: () => previous, applyNodeEdit, applyStructure, applyScoped,
      readChanges,
      startScreen: vi.fn(), applyScreen: vi.fn() });
    const signal = new AbortController().signal;
    const change = (affectedScreenId: string | null) => ({ documentId: 'doc', revision: 7,
      commandId: 'command-7', type: 'SET_NODE_PROPERTY', affectedScreenIds: affectedScreenId ? [affectedScreenId] : null });
    return { sync, view, signal, change, previous, layers, tokens, styles, api, applyNodeEdit, applyStructure, applyScoped, readChanges };
  }
  it('reuses active layers for an independently changed screen and ignores a duplicate', async () => {
    const f = fixture();
    expect(await f.sync.readConfirmedEvents(f.signal, 7, [f.change('other-screen')])).toBe(true);
    expect(f.layers.readSnapshot).not.toHaveBeenCalled();
    expect(f.api.readPages).not.toHaveBeenCalled();
    expect(f.tokens.read).not.toHaveBeenCalled();
    expect(f.styles.read).not.toHaveBeenCalled();
    expect(f.applyNodeEdit).toHaveBeenCalledOnce();
    expect(f.applyNodeEdit.mock.calls[0]?.[0]).toBe(7);
    expect(await f.sync.readConfirmedEvents(f.signal, 7, [f.change('other-screen')])).toBe(true);
    expect(f.applyNodeEdit).toHaveBeenCalledOnce();
  });
  it('reloads only active layers and usages when the current screen is affected', async () => {
    const f = fixture();
    expect(await f.sync.readConfirmedEvents(f.signal, 7, [f.change('screen')])).toBe(true);
    expect(f.layers.readSnapshot).toHaveBeenCalledOnce();
    expect(f.tokens.readSelectedUsages).toHaveBeenCalledOnce();
    expect(f.api.readPages).not.toHaveBeenCalled();
    expect(f.tokens.read).not.toHaveBeenCalled();
    expect(f.styles.read).not.toHaveBeenCalled();
    expect(f.applyNodeEdit).toHaveBeenCalledOnce();
  });
  it('falls back to the full pinned read when a shared dependency is not proven independent', async () => {
    const f = fixture();
    expect(await f.sync.readConfirmedEvents(f.signal, 7, [f.change(null)])).toBe(true);
    expect(f.applyStructure).toHaveBeenCalledOnce();
    expect(f.applyNodeEdit).not.toHaveBeenCalled();
    expect(f.api.readPages).toHaveBeenCalledOnce();
  });
  it('refreshes only document metadata for a rename', async () => {
    const f = fixture();
    expect(await f.sync.readConfirmedEvents(f.signal, 7, [{ ...f.change(null), type: 'RENAME_DOCUMENT' }])).toBe(true);
    expect(f.api.readName).toHaveBeenCalledOnce();
    expect(f.api.readPages).not.toHaveBeenCalled();
    expect(f.layers.readSnapshot).not.toHaveBeenCalled();
    expect(f.tokens.read).not.toHaveBeenCalled();
    expect(f.applyScoped).toHaveBeenCalledOnce();
  });
  it('reads the token catalog and reuses layers when a token value changes', async () => {
    const f = fixture();
    expect(await f.sync.readConfirmedEvents(f.signal, 7, [{ ...f.change(null), type: 'SET_TOKEN_VALUE', affectedScreenIds: ['other-screen'] }])).toBe(true);
    expect(f.tokens.read).toHaveBeenCalledOnce();
    expect(f.styles.read).not.toHaveBeenCalled();
    expect(f.api.readPages).not.toHaveBeenCalled();
    expect(f.layers.readSnapshot).not.toHaveBeenCalled();
    expect(f.applyScoped).toHaveBeenCalledWith(expect.objectContaining({ affectedScreens: new Set(['other-screen']) }));
  });
  it.each(['other-screen', 'screen'])('applies rename and structural change on %s at one revision', async screen => {
    const f = fixture();
    const result = await f.sync.readConfirmedEvents(f.signal, 8, [
      { ...f.change(null), type: 'RENAME_DOCUMENT' },
      { ...f.change(screen), revision: 8, type: 'MOVE_NODE' },
    ]);
    const reuseLayers = screen !== 'screen';
    expect(result).toBe(true);
    expect(vi.mocked(f.api.readName).mock.calls[0]?.[2]).toBe(8);
    expect(f.layers.readSnapshot).toHaveBeenCalledTimes(reuseLayers ? 0 : 1);
    if (!reuseLayers) expect(f.layers.readSnapshot.mock.calls[0]?.[0].revision).toBe(8);
    expect(f.applyScoped).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      name: 'Document', affectedScreens: new Set([screen]), reuseLayers, layers: expect.objectContaining({ revision: 8 }),
    }));
    expect(f.view).toMatchObject({ revision: 8, catalogRevision: 6 });
    if (reuseLayers) expect(f.applyScoped.mock.calls[0]?.[0].layers.nodes).toBe(f.previous.nodes);
    expect(f.applyStructure).not.toHaveBeenCalled();
  });
  it.each([true, false])('applies mixed resource ACK and SSE once (ACK first %s)', async ackFirst => {
    const f = fixture();
    const changes = [
      { ...f.change('token-screen'), type: 'SET_TOKEN_VALUE' },
      { ...f.change('style-screen'), type: 'UPSERT_STYLE', revision: 8 },
      { ...f.change('other-screen'), type: 'DELETE_NODE', revision: 9 },
    ];
    f.readChanges.mockResolvedValue({ code: 'EVENTS', revision: 9, events: changes });
    const ack = () => f.sync.readAcknowledgedEdit(f.signal, 9, () => true);
    const event = () => f.sync.readConfirmedEvents(f.signal, 9, changes);
    expect(await Promise.all(ackFirst ? [ack(), event()] : [event(), ack()])).toEqual([true, true]);
    expect(f.tokens.read).toHaveBeenCalledExactlyOnceWith(expect.anything(), 9, expect.anything(), expect.anything());
    expect(f.styles.read).toHaveBeenCalledExactlyOnceWith(expect.anything(), 9, expect.anything(), expect.anything());
    expect(f.tokens.readSelectedUsages).not.toHaveBeenCalled();
    expect(f.layers.readSnapshot).not.toHaveBeenCalled();
    expect(f.applyScoped).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      affectedScreens: new Set(['token-screen', 'style-screen', 'other-screen']), reuseLayers: true,
    }));
    expect(f.view).toMatchObject({ revision: 9, catalogRevision: 9 });
  });
  it('finishes an explicit refresh when a scoped catalog update applies the same revision', async () => {
    const f = fixture();
    const started = deferred<void>(), finish = deferred<void>();
    f.layers.readSnapshot.mockImplementationOnce(async ({ revision }) => {
      started.resolve();
      await finish.promise;
      return { ...f.previous, revision };
    });
    const foreground = f.sync.refreshForegroundWorkspace(f.signal, 0, () => true);
    await started.promise;
    await f.sync.readConfirmedEvents(f.signal, 7, [{ ...f.change('other-screen'), type: 'SET_TOKEN_VALUE' }]);
    expect(f.view.catalogRevision).toBe(7);
    finish.resolve();
    expect(await foreground).toBe(true);
    expect(f.applyStructure).toHaveBeenCalledOnce();
  });
  it('uses full recovery for a mixed series with an unknown event', async () => {
    const f = fixture();
    f.view.revision = f.previous.revision = 5;
    expect(await f.sync.readConfirmedEvents(f.signal, 7, [
      { ...f.change(null), revision: 6, type: 'RENAME_DOCUMENT' },
      { ...f.change('other-screen'), type: 'FUTURE_EVENT' },
    ])).toBe(true);
    expect(f.applyScoped).not.toHaveBeenCalled();
    expect(f.applyStructure).toHaveBeenCalledOnce();
    expect(vi.mocked(f.api.readPages).mock.calls[0]?.[3]).toBe(7);
  });
  it('cancels the mixed read when the selected screen changes', async () => {
    const f = fixture();
    const selection = new AbortController();
    f.view.selectionSignal = selection.signal;
    const started = deferred<AbortSignal>(), finish = deferred<void>();
    vi.mocked(f.api.readName).mockImplementationOnce(async (_doc, signal) => {
      started.resolve(signal);
      await finish.promise;
      return 'Renamed';
    });
    const pending = f.sync.readConfirmedEvents(f.signal, 8, [
      { ...f.change(null), type: 'RENAME_DOCUMENT' },
      { ...f.change('screen'), revision: 8, type: 'MOVE_NODE' },
    ]);
    const readSignal = await started.promise;
    selection.abort();
    f.view.screen = 'later-screen';
    f.view.selectionSignal = new AbortController().signal;
    vi.mocked(f.api.readPages).mockResolvedValueOnce({ revision: 8, total: 1, items: [{ id: 'page', type: 'page', name: 'Page', childCount: 1 }] });
    vi.mocked(f.api.readScreens).mockResolvedValueOnce({ revision: 8, total: 1, items: [{ id: 'later-screen', type: 'screen', dimensions: { width: 100, height: 100 } }] });
    expect(readSignal.aborted).toBe(true);
    finish.resolve();
    expect(await pending).toBe(true);
    expect(f.applyScoped).not.toHaveBeenCalled();
    expect(f.applyStructure.mock.calls[0]?.[0]).toMatchObject({ revision: 8, selection: { screen: 'later-screen' } });
  });
  it('recovers at the latest coherent revision when a scoped revision is unavailable', async () => {
    const f = fixture();
    vi.mocked(f.api.readName).mockRejectedValueOnce(new ApiError(404, { code: 'REVISION_UNAVAILABLE' }));
    expect(await f.sync.readConfirmedEvents(f.signal, 7, [{ ...f.change(null), type: 'RENAME_DOCUMENT' }])).toBe(true);
    expect(f.applyScoped).not.toHaveBeenCalled();
    expect(vi.mocked(f.api.readPages).mock.calls[0]?.[3]).toBeNull();
    expect(f.applyStructure).toHaveBeenCalledOnce();
  });
  it('applies ACK and SSE for the same revision only once, regardless of arrival order', async () => {
    for (const ackFirst of [true, false]) {
      const f = fixture();
      const ack = () => f.sync.readAcknowledgedEdit(f.signal, 7, () => true);
      const event = () => f.sync.readConfirmedEvents(f.signal, 7, [f.change('screen')]);
      expect(await Promise.all(ackFirst ? [ack(), event()] : [event(), ack()])).toEqual([true, true]);
      expect(f.applyNodeEdit).toHaveBeenCalledOnce();
      expect(f.layers.readSnapshot).toHaveBeenCalledOnce();
      expect(f.readChanges).toHaveBeenCalledTimes(ackFirst ? 1 : 0);
    }
  });
  it.each(['ACK', 'SSE'])('synchronizes page commands once when %s arrives first', async first => {
    for (const action of ['copy', 'delete']) {
      const f = fixture();
      const ack = deferred<void>();
      const request = Object.assign(async (_url: string, options?: RequestInit) => {
        await ack.promise;
        return { status: 'ACCEPTED', documentId: 'doc', commandId: JSON.parse(String(options?.body)).commandId,
          revision: 7, pageId: null, screenId: null, nodeId: null, versionId: null, affectedIds: [] };
      }, { readPng: async () => new Blob() });
      const target = { page: 'page', screen: 'copy' };
      const select = vi.fn(() => { f.view.screen = target.screen; });
      const remainingScreens = action === 'copy' ? ['screen', 'copy'] : ['remaining'];
      vi.mocked(f.api.readScreens).mockResolvedValue({ revision: 7, total: remainingScreens.length,
        items: remainingScreens.map(id => ({ id, type: 'screen', dimensions: { width: 100, height: 100 } })) });
      const change = { ...f.change(null), type: action === 'copy' ? 'DUPLICATE_SCREEN' : 'DELETE_SCREEN' };
      f.readChanges.mockResolvedValue({ code: 'EVENTS', revision: 7, events: [change] });
      f.applyStructure.mockImplementation(structure => {
        f.view.revision = structure.revision;
        f.view.screen = structure.selection.screen ?? '';
      });
      const commands = createPageCommands({ request, select, context: () => ({ ...f.view, canEdit: true, sessionEpoch: 1, selectionIntent: 0 }),
        synchronize: f.sync.readAcknowledgedEdit, refresh: vi.fn(), setBusy: vi.fn(), setRetry: vi.fn(), message: vi.fn() });
      const work = action === 'copy'
        ? commands.start('duplicate-screen', { screenId: 'screen', newScreenId: 'copy', expectedRevision: 6 }, target)
        : commands.start('delete-screen', { screenId: 'screen', expectedRevision: 6 });
      const event = () => f.sync.readConfirmedEvents(f.signal, 7, [change]);
      if (first === 'SSE') await event();
      ack.resolve();
      await work;
      if (first === 'ACK') await event();
      expect(f.view.screen).toBe(action === 'copy' ? 'copy' : 'remaining');
      expect(select).toHaveBeenCalledTimes(action === 'copy' ? 1 : 0);
      expect(f.applyStructure).toHaveBeenCalledOnce();
      expect(f.api.readPages).toHaveBeenCalledOnce();
      expect(f.readChanges).toHaveBeenCalledTimes(first === 'ACK' ? 1 : 0);
    }
  });
  it('applies a live event during a foreground refresh and discards the obsolete foreground snapshot', async () => {
    const f = fixture();
    const session = createSessionLifecycle();
    session.setToken('token');
    let connected = deferred<void>();
    const applied = deferred<void>();
    const lostAccess = deferred<number>();
    const foregroundStarted = deferred<void>();
    const finishForegroundRead = deferred<void>();
    const retrying = deferred<void>();
    let stream!: ReadableStreamDefaultController<Uint8Array>;
    const fetchEvents = vi.fn(async (_url: string, init?: RequestInit) => new Response(new ReadableStream<Uint8Array>({
      start(controller) {
        stream = controller;
        init?.signal?.addEventListener('abort', () => controller.error(init.signal?.reason), { once: true });
      },
    }), { headers: { 'Content-Type': 'text/event-stream' } }));
    vi.stubGlobal('fetch', fetchEvents);
    const workspace = createDocumentWorkspace(session, () => {}, {
      start: () => collaboration.start(),
      stop: () => collaboration.stop(),
    });
    const collaboration = createDocumentCollaboration({
      auth: createAuthContext(),
      request: async () => ({ code: 'EVENTS', revision: f.view.revision, events: [] }),
      workspace: {
        get documentId() { return workspace.documentId; },
        get revision() { return f.view.revision; },
        get token() { return session.token; }
      },
      isEditorVisible: () => true,
      readRevision: async (signal, target, changes) => {
        await f.sync.readConfirmedEvents(signal, target, changes);
        applied.resolve();
      },
      onRecovering: workspace.markRecovering,
      onConnected: () => { workspace.markReady(); connected.resolve(); },
      onConnectionStatus: status => { if (status.startsWith('Связь прервана')) retrying.resolve(); },
      onAccessLost: status => {
        workspace.transition(null);
        lostAccess.resolve(status);
      },
      readRole: async () => 'Owner',
      onRoleChanged: () => {},
      onUnauthorized: () => {},
    });
    const send = (frame: unknown) => stream.enqueue(new TextEncoder().encode(`data: ${JSON.stringify(frame)}\n\n`));
    try {
      workspace.transition('doc');
      workspace.revisions.confirmCatalog(6);
      workspace.markReady();
      await connected.promise;
      const signal = fetchEvents.mock.calls[0]?.[1]?.signal;
      expect(signal?.aborted).toBe(false);
      vi.mocked(f.api.readPages).mockImplementationOnce(async (...args) => {
        const result = await queries().readPages(...args);
        return result && { ...result, revision: 6 };
      });
      f.layers.readSnapshot.mockImplementationOnce(async ({ isCurrent }) => {
        foregroundStarted.resolve();
        await finishForegroundRead.promise;
        if (!isCurrent()) throw new DOMException('Superseded', 'AbortError');
        return f.previous;
      });
      const runner = createRequestRunner(session, { message: vi.fn(), setBusy: vi.fn(), setControlsDisabled: vi.fn() });
      const foreground = runner.run(null, (signal, current) => f.sync.refreshForegroundWorkspace(signal, 0, current));
      await foregroundStarted.promise;
      expect(f.api.readPages).toHaveBeenCalledOnce();
      send({ code: 'CHANGE', revision: 7, change: f.change('other-screen') });
      await applied.promise;
      expect(f.view.revision).toBe(7);
      expect(signal?.aborted).toBe(false);
      expect(f.applyStructure).not.toHaveBeenCalled();
      finishForegroundRead.resolve();
      await foreground;
      expect(f.applyStructure).toHaveBeenCalledExactlyOnceWith(
        expect.objectContaining({ revision: 7 }), expect.anything(), expect.anything(), expect.anything(), 'Document');
      expect(fetchEvents).toHaveBeenCalledOnce();
      vi.useFakeTimers();
      connected = deferred<void>();
      stream.close();
      await retrying.promise;
      expect(workspace.phase).toBe('Recovering');
      await vi.advanceTimersByTimeAsync(1000);
      await connected.promise;
      expect(workspace.phase).toBe('Ready');
      expect(fetchEvents).toHaveBeenLastCalledWith('/api/v1/documents/doc/events?lastSeenRevision=7', expect.anything());
      const unfinished = deferred<void>();
      let unfinishedSignal!: AbortSignal;
      const pendingRead = runner.run(null, async requestSignal => {
        unfinishedSignal = requestSignal;
        await unfinished.promise;
      });
      const reopenedSignal = fetchEvents.mock.lastCall?.[1]?.signal;
      send({ code: 'FORBIDDEN' });
      expect(await lostAccess.promise).toBe(403);
      expect(reopenedSignal?.aborted).toBe(true);
      expect(unfinishedSignal.aborted).toBe(true);
      expect(workspace.phase).toBe('Closed');
      expect(session.token).toBe('token');
      unfinished.resolve();
      await pendingRead;
    } finally {
      workspace.transition(null);
      vi.useRealTimers();
      vi.unstubAllGlobals();
    }
  });
  it('does not apply a queued confirmation to a newly opened workspace', async () => {
    const f = fixture();
    const update = f.sync.readAcknowledgedEdit(f.signal, 7, () => true);
    f.view.navigationEpoch++;
    expect(await update).toBeUndefined();
    expect(f.readChanges).not.toHaveBeenCalled();
    expect(f.applyNodeEdit).not.toHaveBeenCalled();
  });
});
