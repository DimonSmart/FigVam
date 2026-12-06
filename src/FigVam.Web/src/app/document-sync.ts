import { changedScreens, contiguousChanges, type CommittedChange } from './change-impact';
import type { createDocumentQueries } from '../api/document-queries';
import { aborted } from '../api/decode';
import type { createLayers } from '../features/editor/layers';
import type { createTokens } from '../features/tokens/tokens';
import type { createStyles } from '../features/styles/styles';
import { readDocumentStructure, type DocumentStructure } from './document-workspace';

export type SelectionChange = { nodeId: string; previousId?: string; nodeIds?: string[] };
type Layers = ReturnType<typeof createLayers>;
type Tokens = ReturnType<typeof createTokens>;
type Styles = ReturnType<typeof createStyles>;
type LayerSnapshot = Awaited<ReturnType<Layers['readSnapshot']>>;
type UsageSnapshot = Awaited<ReturnType<Tokens['readSelectedUsages']>>;
type TokenSnapshot = Awaited<ReturnType<Tokens['read']>>;
type StyleSnapshot = Awaited<ReturnType<Styles['read']>>;

interface Context {
  documentId: string | null;
  screen: string | null;
  page: string | null;
  navigationEpoch: number;
  selectionSignal: AbortSignal;
  revision: number | null;
  catalogRevision: number | null;
}
interface Dependencies {
  context(): Context;
  shouldReportFailure(signal: AbortSignal): boolean;
  queries: ReturnType<typeof createDocumentQueries>;
  layers: Pick<Layers, 'readSnapshot'>;
  currentLayers?(): LayerSnapshot | undefined;
  readChanges?(documentId: string, since: number, signal: AbortSignal): Promise<unknown>;
  tokens: Pick<Tokens, 'read' | 'readSelectedUsages'>;
  styles: Pick<Styles, 'read'>;
  applyNodeEdit(revision: number, screen: string | null, layers: LayerSnapshot, usages: UsageSnapshot,
    change?: SelectionChange, resourcesChanged?: boolean, affectedScreens?: ReadonlySet<string>, reuseLayers?: boolean): void;
  applyStructure(structure: DocumentStructure, layers: LayerSnapshot, tokens: TokenSnapshot,
    styles: StyleSnapshot, name: string, change?: SelectionChange): void;
  startScreen(snapshot: Promise<LayerSnapshot>, signal: AbortSignal): void;
  applyScreen(snapshot: LayerSnapshot): void;
}

/** Reads pinned snapshots and never commits work from an obsolete request. */
export function createDocumentSync(deps: Dependencies) {
  const { context, queries, layers, tokens, styles } = deps;
  function sameSelection(start: Context, now: Context) {
    return start.selectionSignal === now.selectionSignal && start.page === now.page && start.screen === now.screen;
  }

  async function readLocalScreen(signal: AbortSignal, isCurrent: () => boolean): Promise<void> {
    const start = context();
    if (!start.documentId || !start.screen || start.revision === null || !isCurrent()) return;
    const valid = () => {
      const now = context();
      return !signal.aborted && start.documentId === now.documentId && start.navigationEpoch === now.navigationEpoch &&
        start.revision === now.revision && sameSelection(start, now) && isCurrent();
    };
    const snapshot = layers.readSnapshot({ documentId: start.documentId, screen: start.screen, revision: start.revision,
      signal, isCurrent: valid, reveal: [], shouldReportFailure: valid });
    deps.startScreen(snapshot, signal);
    const result = await snapshot;
    if (valid()) deps.applyScreen(result);
  }
  async function readNodeEditRevision(signal: AbortSignal, newRevision: number, isCurrent: () => boolean,
    reveal: string[], change?: SelectionChange, resourcesChanged = false, affectedScreens?: ReadonlySet<string>): Promise<true | undefined> {
    const start = context();
    if (!start.documentId || (start.revision !== null && newRevision < start.revision)) return;
    const valid = () => {
      const now = context();
      return !signal.aborted && start.navigationEpoch === now.navigationEpoch && start.revision === now.revision &&
        start.documentId === now.documentId && sameSelection(start, now) && isCurrent();
    };
    const readSignal = AbortSignal.any([signal, start.selectionSignal]);
    const base = `/api/v1/documents/${encodeURIComponent(start.documentId)}`;
    const previousLayers = affectedScreens && start.screen && !affectedScreens.has(start.screen.toLowerCase())
      ? deps.currentLayers?.() : undefined;
    const reuseLayers = previousLayers !== undefined && previousLayers.documentId === start.documentId &&
      previousLayers.screen === start.screen && previousLayers.revision === start.revision;
    const layerRead = reuseLayers && previousLayers
      ? Promise.resolve({ ...previousLayers, revision: newRevision, reveal })
      : layers.readSnapshot({ documentId: start.documentId, screen: start.screen, revision: newRevision, signal: readSignal,
        isCurrent: valid, reveal, shouldReportFailure: () => deps.shouldReportFailure(signal) });
    const result = await Promise.all([
      layerRead, tokens.readSelectedUsages(base, newRevision, readSignal, valid)
    ]).catch(error => { if (!valid() && aborted(error)) return undefined; throw error; });
    if (!result || !valid()) return;
    const [snapshot, usages] = result;
    deps.applyNodeEdit(newRevision, start.screen, snapshot, usages, change, resourcesChanged, affectedScreens, reuseLayers);
    return true;
  }

  async function readPages(signal: AbortSignal, _offset = 0, targetRevision: number | null = null,
    isCurrent = () => true, reveal: string[] = [], change?: SelectionChange): Promise<true | undefined> {
    const start = context();
    const active = () => {
      const now = context();
      return !signal.aborted && start.documentId === now.documentId && start.navigationEpoch === now.navigationEpoch && isCurrent();
    };
    while (active()) {
      const selection = context();
      const matchesSelection = () => sameSelection(selection, context());
      const current = () => active() && matchesSelection();
      const readSignal = AbortSignal.any([signal, selection.selectionSignal]);
      try {
        const result = await readWorkspace(readSignal, selection, targetRevision, current,
          () => deps.shouldReportFailure(signal), reveal, change);
        if (result || matchesSelection()) return result;
      } catch (error) {
        if (!aborted(error) || !active() || matchesSelection()) throw error;
      }
    }
  }

  async function readWorkspace(signal: AbortSignal, start: Context, targetRevision: number | null,
    valid: () => boolean, shouldReportFailure: () => boolean, reveal: string[], change?: SelectionChange): Promise<true | undefined> {
    if (!start.documentId || signal.aborted || !valid()) return;
    const base = `/api/v1/documents/${encodeURIComponent(start.documentId)}`;
    const structure = await readDocumentStructure(queries, start.documentId, signal, valid, targetRevision,
      { page: start.page, screen: start.screen });
    if (!structure || !valid() || structure.revision < (context().revision ?? -1)) return;
    const { revision, selection: { screen } } = structure;
    const snapshotIsCurrent = () => valid() && revision >= (context().revision ?? -1);
    const [snapshot, tokenSnapshot, styleSnapshot, name] = await Promise.all([
      layers.readSnapshot({ documentId: start.documentId, screen, revision, signal, isCurrent: snapshotIsCurrent, reveal,
        shouldReportFailure }),
      tokens.read(base, revision, signal, snapshotIsCurrent), styles.read(base, revision, signal, snapshotIsCurrent),
      queries.readName(start.documentId, signal, revision, snapshotIsCurrent)
    ]);
    if (!snapshotIsCurrent()) return;
    // A concurrent live update or command refresh may already have published this complete revision.
    // Avoid rebuilding the tree (and cancelling a newly started gesture) for that duplicate snapshot.
    // Explicit refreshes and command-specific reveal/selection intents still apply normally.
    if (start.catalogRevision !== revision && context().catalogRevision === revision && !reveal.length && !change) return true;
    deps.applyStructure(structure, snapshot, tokenSnapshot, styleSnapshot, name, change);
    return true;
  }
  /** Applies a validated suffix once; an unsupported impact uses the pinned
   * recovery read rather than guessing which derived models are unaffected. */
  async function applyConfirmedEvents(signal: AbortSignal, targetRevision: number,
    input?: readonly CommittedChange[], isCurrent = () => true): Promise<true | undefined> {
    const start = context();
    if (signal.aborted || !isCurrent() || !start.documentId || start.revision === null) return;
    if (start.revision >= targetRevision) return true;
    const current = () => !signal.aborted && context().documentId === start.documentId &&
      context().navigationEpoch === start.navigationEpoch && isCurrent();
    const changes = input ? contiguousChanges(start.documentId, start.revision, targetRevision, input) : null;
    const impact = changes ? changedScreens(changes) : null;
    // A selected page can be loading independently. A full read will settle its
    // structure if there is not yet a screen or coherent layer snapshot to update.
    if (impact && start.screen && deps.currentLayers?.()) {
      try {
        if (await readNodeEditRevision(signal, targetRevision, current, [], undefined, false, impact)) return true;
      } catch (error) {
        if (!aborted(error)) throw error;
      }
      if (!current()) return;
      if ((context().revision ?? -1) >= targetRevision) return true;
    }
    return readPages(signal, 0, targetRevision, current);
  }
  // Serialize ACK and SSE application within a workspace, not across document lifetimes.
  let lane: { epoch: number; documentId: string | null; tail: Promise<unknown> } | undefined;
  function enqueue(signal: AbortSignal, work: () => Promise<true | undefined>): Promise<true | undefined> {
    const start = context();
    if (!lane || lane.epoch !== start.navigationEpoch || lane.documentId !== start.documentId)
      lane = { epoch: start.navigationEpoch, documentId: start.documentId, tail: Promise.resolve() };
    const currentLane = lane;
    const pending = currentLane.tail.then(() => {
      const now = context();
      if (signal.aborted || now.navigationEpoch !== start.navigationEpoch || now.documentId !== start.documentId) return;
      return work();
    });
    currentLane.tail = pending.catch(() => {});
    return pending;
  }
  function readConfirmedEvents(signal: AbortSignal, revision: number, changes?: readonly CommittedChange[]) {
    return enqueue(signal, () => applyConfirmedEvents(signal, revision, changes));
  }
  function readAcknowledgedEdit(signal: AbortSignal, revision: number, isCurrent: () => boolean, reveal: string[] = [], change?: SelectionChange, refreshSelection = false) {
    return enqueue(signal, async () => {
      const start = context();
      if (!isCurrent() || !start.documentId || start.revision === null) return;
      if (refreshSelection || reveal.length || change) {
        return readPages(signal, 0, null, isCurrent, reveal, change);
      }
      if (start.revision >= revision) return true;
      const response = await deps.readChanges?.(start.documentId, start.revision, signal);
      if (!isCurrent() || signal.aborted) return;
      if (response && typeof response === 'object' && 'revision' in response &&
          typeof response.revision === 'number' && Number.isSafeInteger(response.revision) && response.revision >= revision) {
        const changes = 'code' in response && response.code === 'EVENTS' && 'events' in response && Array.isArray(response.events)
          ? contiguousChanges(start.documentId, start.revision, response.revision, response.events) : null;
        return applyConfirmedEvents(signal, response.revision, changes ?? undefined, isCurrent);
      }
      return applyConfirmedEvents(signal, revision, undefined, isCurrent);
    });
  }
  function refreshWorkspace(...args: Parameters<typeof readPages>) {
    return enqueue(args[0], () => readPages(...args));
  }
  return { readLocalScreen, readNodeEditRevision, readPages, readConfirmedEvents, readAcknowledgedEdit, refreshWorkspace };
}
