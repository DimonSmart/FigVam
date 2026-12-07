import { afterEach, describe, expect, it, vi } from 'vitest';
import { createDocumentSync } from '../src/app/document-sync';
import type { CanvasNode } from '../src/canvas/canvas-model';
import { createVisualNodeEditor } from '../src/features/editor/visual-node-editor';
import { createPropertyFieldModels } from '../src/ui/property-layout';

type Operation = 'add' | 'group' | 'ungroup';

function fixture(operation: Operation) {
  vi.stubGlobal('document', { activeElement: null });
  const models = createPropertyFieldModels();
  const publishPalette = vi.spyOn(models.palette, 'publish');
  const publishInspector = vi.spyOn(models.inspector, 'publish');
  const publishInspectorPanel = vi.spyOn(models.inspectorPanel, 'publish');
  const publishAsset = vi.spyOn(models.asset, 'publish');
  const signal = new AbortController().signal;
  const node = (id: string, parentId: string, kind = 'Frame'): CanvasNode => ({ id, parentId, kind, properties: {} });
  const parent = node('parent', 'screen');
  const group = node('group', parent.id, 'Group');
  const childParent = operation === 'ungroup' ? group.id : parent.id;
  const children = [node('first', childParent), node('second', childParent)];
  let orderedNodes = [parent, ...(operation === 'ungroup' ? [group] : []), ...children];
  const groupSelection = operation === 'ungroup' ? group : children[1]!;
  const view = {
    documentId: 'doc', documentRole: 'Owner', revision: 1, screen: 'screen', variantId: null,
    selection: (operation === 'add' ? parent : groupSelection) as CanvasNode | null, selectionIntent: 0,
    navigationEpoch: 0, token: 'token', theme: 'Light' as const
  };
  const drawing = () => ({
    screen: view.screen, revision: view.revision, orderedNodes, nodes: new Map(orderedNodes.map(item => [item.id, item])),
    kinds: new Map([['Frame', { kind: 'Frame', properties: { opacity: { type: 'Number', defaultValue: { type: 'number' as const, value: 1 } } }, semanticRole: '', canContainChildren: true, previewEvents: [] }]]),
    boxes: new Map(), tokens: new Map(), assets: new Map()
  });
  const snapshot = (revision: number) => ({ documentId: 'doc', screen: view.screen, revision, nodes: [], reveal: [] });
  const readSnapshot = vi.fn(async () => snapshot(2));
  const readPages = vi.fn();
  let finishRequest!: (value: unknown) => void;
  const pendingRequest = new Promise(resolve => { finishRequest = resolve; });
  let commandId = '', resultId = '';
  const request = vi.fn((path: string, options?: RequestInit) => {
    if (options?.method === 'PUT') {
      const url = new URL(path, 'https://example.test');
      commandId = url.searchParams.get('commandId') ?? '';
      resultId = url.pathname.split('/').at(-1) ?? '';
    } else {
      const body = JSON.parse(String(options?.body));
      commandId = body.commandId;
      resultId = body.operations?.[0]?.nodeId ?? body.nodeId;
    }
    return pendingRequest;
  });
  const change = () => ({
    documentId: 'doc', revision: 2, commandId, type: operation === 'add' ? 'ADD_NODE' : 'EXECUTE_BATCH',
    affectedScreenIds: ['screen']
  });
  const readChanges = vi.fn(async () => ({ code: 'EVENTS', revision: 2, events: [change()] }));
  const applyNodeEdit = vi.fn((revision: number) => {
    view.revision = revision;
    if (operation === 'ungroup') {
      orderedNodes = [parent, ...children.map(item => ({ ...item, parentId: parent.id }))];
      view.selection = null;
    } else if (operation === 'group') {
      orderedNodes = [parent, group, ...children.map(item => ({ ...item, parentId: group.id }))];
    } else {
      orderedNodes = [...orderedNodes, node(resultId, parent.id)];
    }
  });
  const sync = createDocumentSync({
    context: () => ({ ...view, page: 'page', selectionSignal: signal, catalogRevision: 1 }),
    shouldReportFailure: () => false,
    queries: { readPages, readScreens: vi.fn(), readName: vi.fn(), findRole: vi.fn() },
    layers: { readSnapshot }, currentLayers: () => snapshot(view.revision),
    readChanges, tokens: { read: vi.fn(), readSelectedUsages: vi.fn(async () => ({ selection: null, usages: [] })) }, styles: { read: vi.fn() },
    applyNodeEdit, applyStructure: vi.fn(), startScreen: vi.fn(), applyScreen: vi.fn()
  });
  const selectCommandResult = vi.fn();
  const editor = createVisualNodeEditor({
    models, request: Object.assign(request, { readPng: vi.fn() }), getContext: () => view,
    readModel: async () => drawing(), getCanvasModel: drawing,
    synchronize: async (revision, current) => await sync.readAcknowledgedEdit(signal, revision, current) === true,
    selectCommandResult, closeInaccessibleDocument: vi.fn()
  });
  async function submit() {
    editor.refresh();
    await vi.waitFor(() => expect(publishPalette).toHaveBeenLastCalledWith(expect.objectContaining({ blocked: false })));
    if (operation === 'add') expect(editor.addFromToolbar('Frame')).toBe(true);
    else if (operation === 'group')
      expect(editor.editBatch([{ action: 'group', nodeId: group.id, nodeIds: ['first', 'second'], parentId: parent.id }], 1)).toBe(true);
    else expect(editor.editBatch([{ action: 'ungroup', nodeId: group.id, parentId: parent.id }], 1)).toBe(true);
    expect(request).toHaveBeenCalledOnce();
  }
  return {
    submit, view, editor, selectCommandResult, applyNodeEdit, readSnapshot, readChanges, readPages, request,
    property: () => publishInspector.mock.lastCall?.[0]?.entries.find(entry => entry.name === 'opacity')?.field,
    inspectorPanel: () => publishInspectorPanel.mock.lastCall?.[0],
    asset: () => publishAsset.mock.lastCall?.[0],
    expectedIds: () => operation === 'ungroup' ? ['first', 'second'] : [resultId],
    event: () => sync.readConfirmedEvents(signal, 2, [change()]),
    acknowledge: () => finishRequest({
      documentId: 'doc', revision: 2, commandId, nodeId: resultId, status: 'ACCEPTED',
      pageId: null, screenId: null, versionId: null, affectedIds: [resultId]
    }),
  };
}

afterEach(() => vi.unstubAllGlobals());

describe('visual node command synchronization', () => {
  it.each<Operation>(['add', 'group', 'ungroup'])('applies %s once in either ACK/SSE order', async operation => {
    for (const eventFirst of [true, false]) {
      const state = fixture(operation);
      await state.submit();
      if (eventFirst) {
        await state.event();
        expect(state.view.revision).toBe(2);
        expect(state.selectCommandResult).not.toHaveBeenCalled();
      }
      state.acknowledge();
      await vi.waitFor(() => expect(state.selectCommandResult).toHaveBeenCalledExactlyOnceWith(state.expectedIds()));
      if (!eventFirst) await state.event();
      expect(state.applyNodeEdit).toHaveBeenCalledOnce();
      expect(state.readSnapshot).toHaveBeenCalledOnce();
      expect(state.readChanges).toHaveBeenCalledTimes(eventFirst ? 0 : 1);
      expect(state.readPages).not.toHaveBeenCalled();
    }
  });

  it('keeps a later explicit selection, even when it has the same primary layer', async () => {
    const state = fixture('group');
    await state.submit();
    state.view.selectionIntent++;
    await state.event();
    state.acknowledge();
    await vi.waitFor(() => expect(state.editor.editPending).toBe(false));
    expect(state.selectCommandResult).not.toHaveBeenCalled();
    expect(state.applyNodeEdit).toHaveBeenCalledOnce();
  });

  it('settles an ACK on the current screen without restoring the previous screen selection', async () => {
    const state = fixture('add');
    await state.submit();
    state.view.screen = 'another-screen';
    state.view.selectionIntent++;
    state.acknowledge();
    await vi.waitFor(() => expect(state.applyNodeEdit).toHaveBeenCalledOnce());
    state.view.screen = 'screen';
    state.view.selectionIntent++;
    await vi.waitFor(() => expect(state.editor.editPending).toBe(false));
    expect(state.selectCommandResult).not.toHaveBeenCalled();
    expect(state.readPages).not.toHaveBeenCalled();
  });

  it('discards a debounced edit when switching documents and reopening the same document', async () => {
    const state = fixture('add');
    state.editor.refresh();
    await vi.waitFor(() => expect(state.property()).toBeDefined());
    vi.useFakeTimers();
    try {
      state.property()?.edit('0.5', 'input');
      expect(vi.getTimerCount()).toBe(1);
      state.view.documentId = 'other';
      state.view.navigationEpoch++;
      state.editor.clearDocument('doc');
      expect(vi.getTimerCount()).toBe(0);
      state.editor.refresh();
      await vi.advanceTimersByTimeAsync(500);
      state.view.documentId = 'doc';
      state.view.navigationEpoch++;
      state.editor.clearDocument('other');
      state.editor.refresh();
      await vi.advanceTimersByTimeAsync(500);
      expect(state.request).not.toHaveBeenCalled();
      expect(state.property()?.read()).not.toBe('0.5');
      expect(state.inspectorPanel()?.retryHidden).toBe(true);
    } finally {
      vi.useRealTimers();
    }
  });

  it('does not synchronize a submitted inspector edit into a reopened document', async () => {
    const state = fixture('add');
    state.editor.refresh();
    await vi.waitFor(() => expect(state.property()).toBeDefined());
    state.property()?.edit('0.5', 'discrete');
    await vi.waitFor(() => expect(state.request).toHaveBeenCalledOnce());
    state.view.navigationEpoch++;
    state.editor.clearDocument('doc');
    state.editor.refresh();
    state.acknowledge();
    await vi.waitFor(() => expect(state.editor.editPending).toBe(false));
    expect(state.readChanges).not.toHaveBeenCalled();
    expect(state.readSnapshot).not.toHaveBeenCalled();
    expect(state.applyNodeEdit).not.toHaveBeenCalled();
  });

  it('discards a pending upload and ignores its late acknowledgement after switching documents', async () => {
    const state = fixture('add');
    state.editor.refresh();
    await vi.waitFor(() => expect(state.asset()).toBeDefined());
    state.asset()?.choose(new File(['image'], 'image.png', { type: 'image/png' }));
    state.asset()?.submit();
    expect(state.request).toHaveBeenCalledOnce();
    state.view.documentId = 'other';
    state.view.navigationEpoch++;
    state.editor.clearDocument('doc');
    state.editor.refresh();
    state.acknowledge();
    await Promise.resolve();
    await Promise.resolve();
    await vi.waitFor(() => expect(state.asset()?.status).not.toContain('загружено'));
    expect(state.readChanges).not.toHaveBeenCalled();
    expect(state.applyNodeEdit).not.toHaveBeenCalled();
  });
});
