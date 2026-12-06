import { createSessionLifecycle } from '../src/core/session';
import { describe, expect, it, vi } from 'vitest';
import { createDocumentRevisionState, createDocumentWorkspace, readDocumentStructure, type DocumentStructure } from '../src/app/document-workspace';
import { createDocumentSync } from '../src/app/document-sync';
import { createWorkspaceSelection } from '../src/app/workspace-selection';
import type { createDocumentQueries } from '../src/api/document-queries';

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
    state.confirmStructure(7);
    state.confirmNodeEdit(8);
    expect(state.revision).toBe(8);
    expect(state.catalogRevision).toBe(7);
    state.confirmNodeEdit(6);
    state.confirmStructure(7);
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
      tokens: { read: async () => ({ items: [], selection: null, usages: [] }), readSelectedUsages: vi.fn() },
      styles: { read: async () => [] }, applyNodeEdit: vi.fn(), applyStructure, startScreen: vi.fn(), applyScreen: vi.fn(),
    });
    expect(await sync.readPages(new AbortController().signal, 0, 7)).toBe(true);
    expect(applyStructure).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({
      revision: 7, selection: { page: 'new-page', screen: 'screen' },
    }), expect.anything(), expect.anything(), expect.anything(), 'Document', undefined);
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
      tokens: { read: async () => ({ items: [], selection: null, usages: [] }), readSelectedUsages: vi.fn() },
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
      read: vi.fn(async () => ({ items: [], selection: null, usages: [] })),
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
  it('invalidates the previous context on reopening the same id, but not on screen navigation', () => {
    const session = createSessionLifecycle();
    session.setToken('token');
    const reset = vi.fn();
    const workspace = createDocumentWorkspace(session, reset);
    expect(workspace.phase).toBe('Closed');
    workspace.transition('doc');
    const first = workspace.signal;
    expect(workspace.phase).toBe('Opening');
    workspace.revisions.confirmStructure(7);
    workspace.markReady();
    workspace.selection.selectScreen('screen');
    expect(first.aborted).toBe(false);
    expect(workspace.phase).toBe('Ready');
    workspace.markRecovering();
    expect(workspace.phase).toBe('Recovering');
    workspace.markReady();
    expect(workspace.phase).toBe('Ready');
    workspace.transition('doc');
    expect(first.aborted).toBe(true);
    expect(workspace.revisions.revision).toBeNull();
    expect(workspace.selection.selectedScreen).toBeNull();
    expect(session.token).toBe('token');
    const second = workspace.signal;
    workspace.transition(null);
    expect(second.aborted).toBe(true);
    expect(workspace.documentId).toBeNull();
    expect(workspace.phase).toBe('Closed');
    expect(reset).toHaveBeenCalledTimes(3);
  });
});

describe('incremental confirmed event synchronization', () => {
  function fixture() {
    const view = { documentId: 'doc', page: 'page', screen: 'screen', navigationEpoch: 1,
      selectionSignal: new AbortController().signal, revision: 6, catalogRevision: 6 };
    const previous = { documentId: 'doc', screen: 'screen', revision: 6, nodes: [], reveal: [] };
    const snapshot = { ...previous, revision: 7 };
    const layers = { readSnapshot: vi.fn(async () => snapshot) };
    const tokens = { read: vi.fn(async () => ({ items: [], selection: null, usages: [] })),
      readSelectedUsages: vi.fn(async () => ({ selection: null, usages: [] })) };
    const styles = { read: vi.fn(async () => []) };
    const api = queries();
    const applyNodeEdit = vi.fn((revision: number) => { view.revision = revision; });
    const applyStructure = vi.fn((structure: DocumentStructure) => { view.revision = structure.revision; });
    const applyScoped = vi.fn((snapshot: { layers: { revision: number } }) => { view.revision = snapshot.layers.revision; });
    const readChanges = vi.fn(async () => ({ code: 'EVENTS', revision: 7, events: [{ documentId: 'doc', revision: 7,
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
  it('does not apply a queued confirmation to a newly opened workspace', async () => {
    const f = fixture();
    const update = f.sync.readAcknowledgedEdit(f.signal, 7, () => true);
    f.view.navigationEpoch++;
    expect(await update).toBeUndefined();
    expect(f.readChanges).not.toHaveBeenCalled();
    expect(f.applyNodeEdit).not.toHaveBeenCalled();
  });
});
