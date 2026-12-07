import { changeImpact, contiguousChanges, type ChangeImpact, type CommittedChange } from './change-impact';
import { ApiError } from '../api/api-client';
import type { createDocumentQueries } from '../api/document-queries';
import { aborted } from '../api/decode';
import type { createLayers } from '../features/editor/layers';
import type { createTokens } from '../features/tokens/tokens';
import type { createStyles } from '../features/styles/styles';
import { readDocumentStructure, type DocumentStructure } from './document-workspace';

type Layers = ReturnType<typeof createLayers>;
type Tokens = ReturnType<typeof createTokens>;
type Styles = ReturnType<typeof createStyles>;
type LayerSnapshot = Awaited<ReturnType<Layers['readSnapshot']>>;
type UsageSnapshot = Awaited<ReturnType<Tokens['readSelectedUsages']>>;
type TokenSnapshot = Awaited<ReturnType<Tokens['read']>>;
type StyleSnapshot = Awaited<ReturnType<Styles['read']>>;
export interface ScopedSnapshot extends ChangeImpact {
  reuseLayers: boolean;
  layers: LayerSnapshot;
  pages?: NonNullable<Awaited<ReturnType<ReturnType<typeof createDocumentQueries>['readPages']>>>;
  screens?: NonNullable<Awaited<ReturnType<ReturnType<typeof createDocumentQueries>['readScreens']>>>;
  name?: string;
  tokens?: TokenSnapshot;
  usages?: UsageSnapshot;
  styles?: StyleSnapshot;
}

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
  applyScoped?(snapshot: ScopedSnapshot): void;
  readChanges?(documentId: string, since: number, signal: AbortSignal): Promise<unknown>;
  tokens: Pick<Tokens, 'read' | 'readSelectedUsages'>;
  styles: Pick<Styles, 'read'>;
  applyNodeEdit(revision: number, screen: string | null, layers: LayerSnapshot, usages: UsageSnapshot,
    affectedScreens: ReadonlySet<string>, reuseLayers: boolean): void;
  applyStructure(structure: DocumentStructure, layers: LayerSnapshot, tokens: TokenSnapshot,
    styles: StyleSnapshot, name: string): void;
  startScreen(snapshot: Promise<LayerSnapshot>, signal: AbortSignal): void;
  applyScreen(snapshot: LayerSnapshot): void;
}

/** Reads pinned snapshots and never commits work from an obsolete request. */
export function createDocumentSync(deps: Dependencies) {
  const { context, queries, layers, tokens, styles } = deps;
  let lastComplete: { revision: number; selectionSignal: AbortSignal } | undefined;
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
  async function readPages(signal: AbortSignal, _offset = 0, targetRevision: number | null = null,
    isCurrent = () => true, reveal: string[] = [], minimumRevision = targetRevision): Promise<true | undefined> {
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
          () => deps.shouldReportFailure(signal), reveal, minimumRevision);
        if (result || matchesSelection()) return result;
      } catch (error) {
        if (!aborted(error) || !active() || matchesSelection()) throw error;
      }
    }
  }

  async function readWorkspace(signal: AbortSignal, start: Context, targetRevision: number | null,
    valid: () => boolean, shouldReportFailure: () => boolean, reveal: string[],
    minimumRevision: number | null): Promise<true | undefined> {
    if (!start.documentId || signal.aborted || !valid()) return;
    const completeAtStart = lastComplete;
    const base = `/api/v1/documents/${encodeURIComponent(start.documentId)}`;
    const structure = await readDocumentStructure(queries, start.documentId, signal, valid, targetRevision,
      { page: start.page, screen: start.screen });
    if (!structure || !valid() || structure.revision < Math.max(context().revision ?? -1, minimumRevision ?? -1)) return;
    const { revision, selection: { screen } } = structure;
    const snapshotIsCurrent = () => valid() && revision >= (context().revision ?? -1);
    const [snapshot, tokenSnapshot, styleSnapshot, name] = await Promise.all([
      layers.readSnapshot({ documentId: start.documentId, screen, revision, signal, isCurrent: snapshotIsCurrent, reveal,
        shouldReportFailure }),
      tokens.read(base, revision, signal, snapshotIsCurrent), styles.read(base, revision, signal, snapshotIsCurrent),
      queries.readName(start.documentId, signal, revision, snapshotIsCurrent)
    ]);
    if (!snapshotIsCurrent() || snapshot.revision !== revision || snapshot.documentId !== start.documentId || snapshot.screen !== screen) return;
    // A scoped catalog commit can advance catalogRevision without refreshing the whole workspace.
    if (lastComplete !== completeAtStart && lastComplete?.revision === revision &&
        lastComplete.selectionSignal === start.selectionSignal && !reveal.length) return true;
    deps.applyStructure(structure, snapshot, tokenSnapshot, styleSnapshot, name);
    lastComplete = { revision, selectionSignal: start.selectionSignal };
    return true;
  }
  async function readScoped(signal: AbortSignal, start: Context, revision: number, impact: ChangeImpact,
    current: () => boolean): Promise<true | undefined> {
    const { areas, affectedScreens, nodesChanged } = impact;
    const previous = deps.currentLayers?.();
    if ((areas.size && !deps.applyScoped) || !start.documentId || !previous || previous.revision !== start.revision ||
        previous.documentId !== start.documentId || previous.screen !== start.screen) return;
    const valid = () => {
      const now = context();
      return current() && !start.selectionSignal.aborted && sameSelection(start, now) &&
        now.revision === start.revision && now.catalogRevision === start.catalogRevision;
    };
    const base = `/api/v1/documents/${encodeURIComponent(start.documentId)}`;
    const reuseLayers = !start.screen || !affectedScreens.has(start.screen.toLowerCase());
    const scopedRead = new AbortController();
    const readSignal = AbortSignal.any([signal, start.selectionSignal, scopedRead.signal]);
    const [pages, screens, name, tokenSnapshot, usages, styleSnapshot, layerSnapshot] = await Promise.all([
      areas.has('pages') ? queries.readPages(start.documentId, readSignal, valid, revision) : undefined,
      areas.has('screens') && start.page ? queries.readScreens(start.documentId, start.page, readSignal, valid, revision) : undefined,
      areas.has('name') ? queries.readName(start.documentId, readSignal, revision, valid) : undefined,
      areas.has('tokens') ? tokens.read(base, revision, readSignal, valid) : undefined,
      (nodesChanged || areas.has('styles')) && !areas.has('tokens')
        ? tokens.readSelectedUsages(base, revision, readSignal, valid) : undefined,
      areas.has('styles') ? styles.read(base, revision, readSignal, valid) : undefined,
      reuseLayers ? { ...previous, revision, reveal: [] } :
        layers.readSnapshot({ documentId: start.documentId, screen: start.screen, revision, signal: readSignal,
          isCurrent: valid, reveal: [], shouldReportFailure: () => false }),
    ]).catch(error => { scopedRead.abort(); throw error; });
    if (!valid() || (areas.has('pages') && pages?.revision !== revision) ||
        (areas.has('screens') && start.page && screens?.revision !== revision) ||
        layerSnapshot.revision !== revision || layerSnapshot.documentId !== start.documentId ||
        layerSnapshot.screen !== start.screen) return;
    if (areas.size) {
      deps.applyScoped?.({ ...impact, reuseLayers, layers: layerSnapshot,
        ...(pages ? { pages } : {}), ...(screens ? { screens } : {}), ...(name !== undefined ? { name } : {}),
        ...(tokenSnapshot ? { tokens: tokenSnapshot } : {}), ...(usages ? { usages } : {}), ...(styleSnapshot ? { styles: styleSnapshot } : {}) });
    } else if (usages) {
      deps.applyNodeEdit(revision, start.screen, layerSnapshot, usages, affectedScreens, reuseLayers);
    }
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
    const impact = changes ? changeImpact(changes) : null;
    let recoveryRevision: number | null = targetRevision;
    if (impact) {
      try {
        if (await readScoped(signal, start, targetRevision, impact, current)) return true;
      } catch (error) {
        if (error instanceof ApiError) {
          if (error.code === 'REVISION_UNAVAILABLE') recoveryRevision = null;
          else if ([401, 403, 429].includes(error.status) || error.code === 'DOCUMENT_NOT_FOUND') throw error;
        }
        if (!aborted(error)) console.debug('FigVam synchronization: scoped read failed', error);
      }
      if (!current()) return;
      if ((context().revision ?? -1) >= targetRevision) return true;
    }
    console.debug('FigVam synchronization: full recovery for unclassified or unavailable impact');
    try {
      return await readPages(signal, 0, recoveryRevision, current, [], targetRevision);
    } catch (error) {
      if (!(error instanceof ApiError) || error.code !== 'REVISION_UNAVAILABLE' || recoveryRevision === null || !current()) throw error;
      return readPages(signal, 0, null, current, [], targetRevision);
    }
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
  function readAcknowledgedEdit(signal: AbortSignal, revision: number, isCurrent: () => boolean, reveal: string[] = [], refreshSelection = false) {
    return enqueue(signal, async () => {
      const start = context();
      if (!isCurrent() || !start.documentId || start.revision === null) return;
      if (start.revision >= revision) {
        return refreshSelection || reveal.length ? readPages(signal, 0, null, isCurrent, reveal) : true;
      }
      if (reveal.length) return readPages(signal, 0, null, isCurrent, reveal);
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
  // An explicit read may overlap confirmed changes. If a new revision supersedes
  // its snapshot, repeat the read against the latest revision.
  async function refreshForegroundWorkspace(signal: AbortSignal, offset: number, isCurrent: () => boolean, reveal: string[] = []) {
    const start = context();
    const active = () => !signal.aborted && isCurrent() &&
      context().documentId === start.documentId && context().navigationEpoch === start.navigationEpoch;
    while (active()) {
      const { revision } = context();
      try {
        const result = await readPages(signal, offset, null, active, reveal);
        if (result || context().revision === revision) return result;
      } catch (error) {
        if (!aborted(error) || !active() || context().revision === revision) throw error;
      }
    }
  }
  return { readLocalScreen, readPages, readConfirmedEvents, readAcknowledgedEdit, refreshWorkspace, refreshForegroundWorkspace };
}
