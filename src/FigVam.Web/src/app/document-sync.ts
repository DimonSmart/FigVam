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
  tokens: Pick<Tokens, 'read' | 'readSelectedUsages'>;
  styles: Pick<Styles, 'read'>;
  applyNodeEdit(revision: number, screen: string | null, layers: LayerSnapshot, usages: UsageSnapshot,
    change?: SelectionChange, resourcesChanged?: boolean): void;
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
    reveal: string[], change?: SelectionChange, resourcesChanged = false): Promise<true | undefined> {
    const start = context();
    if (!start.documentId || (start.revision !== null && newRevision < start.revision)) return;
    const valid = () => {
      const now = context();
      return !signal.aborted && start.navigationEpoch === now.navigationEpoch && start.revision === now.revision &&
        start.documentId === now.documentId && sameSelection(start, now) && isCurrent();
    };
    const readSignal = AbortSignal.any([signal, start.selectionSignal]);
    const base = `/api/v1/documents/${encodeURIComponent(start.documentId)}`;
    const result = await Promise.all([
      layers.readSnapshot({ documentId: start.documentId, screen: start.screen, revision: newRevision, signal: readSignal,
        isCurrent: valid, reveal, shouldReportFailure: () => deps.shouldReportFailure(signal) }),
      tokens.readSelectedUsages(base, newRevision, readSignal, valid)
    ]).catch(error => { if (!valid() && aborted(error)) return undefined; throw error; });
    if (!result || !valid()) return;
    const [snapshot, usages] = result;
    deps.applyNodeEdit(newRevision, start.screen, snapshot, usages, change, resourcesChanged);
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
  return { readLocalScreen, readNodeEditRevision, readPages };
}
