import type { SessionLifecycle } from '../core/session';
import { createWorkspaceSelection } from './workspace-selection';
import type { PageItem, ScreenItem, createDocumentQueries } from '../api/document-queries';

type Queries = ReturnType<typeof createDocumentQueries>;
interface Selection { page: string | null; screen: string | null }
export interface DocumentStructure {
  revision: number;
  pages: { items: PageItem[]; total: number };
  screens: { items: ScreenItem[]; total: number };
  selection: Selection;
}

/** A full tree refresh pins both lists to one immutable server revision. */
export async function readDocumentStructure(queries: Queries, id: string, signal: AbortSignal,
  valid: () => boolean, targetRevision: number | null, selection: Selection): Promise<DocumentStructure | null> {
  const pages = await queries.readPages(id, signal, valid, targetRevision);
  if (signal.aborted || !valid() || !pages) return null;
  const page = pages.items.some(item => item.id === selection.page) ? selection.page : pages.items[0]?.id ?? null;
  let screen = page === selection.page ? selection.screen : null;
  let screens: DocumentStructure['screens'] = { items: [], total: 0 };
  if (page) {
    const result = await queries.readScreens(id, page, signal, valid, pages.revision);
    if (signal.aborted || !valid() || !result) return null;
    screens = result;
  }
  if (!screens.items.some(item => item.id === screen)) screen = screens.items[0]?.id ?? null;
  return { revision: pages.revision, pages, screens, selection: { page, screen } };
}

/** The catalog revision changes when applying new catalog data. */
export function createDocumentRevisionState() {
  let revision: number | null = null;
  let catalogRevision: number | null = null;
  return {
    get revision() { return revision; },
    get catalogRevision() { return catalogRevision; },
    confirmCatalog(next: number) {
      if (revision !== null && next < revision) return;
      revision = catalogRevision = next;
    },
    confirmNodeEdit(next: number) { if (revision === null || next >= revision) revision = next; },
    reset() { revision = catalogRevision = null; },
  };
}

export type WorkspacePhase = 'Closed' | 'Opening' | 'Ready' | 'Recovering' | 'Closing';

/** The document lifetime is distinct from the authentication and screen lifetimes.
 * A transition always invalidates the previous navigation signal, even for the same id.
 * View/resource cleanup is registered once by the application composition root. */
export function createDocumentWorkspace(
  session: Pick<SessionLifecycle, 'advanceNavigation' | 'navigationSignal' | 'cancelRequest'>,
  resetViews: (previousDocument: string | null) => void,
  subscription: { start(): void; stop(): void },
) {
  let documentId: string | null = null;
  let phase: WorkspacePhase = 'Closed';
  const revisions = createDocumentRevisionState();
  const selection = createWorkspaceSelection();

  function transition(next: string | null) {
    const previousDocument = documentId;
    phase = 'Closing';
    if (previousDocument !== null) subscription.stop();
    session.cancelRequest();
    session.advanceNavigation();
    documentId = next;
    revisions.reset();
    selection.reset();
    phase = next === null ? 'Closed' : 'Opening';
    resetViews(previousDocument);
  }

  return {
    get documentId() { return documentId; },
    get phase() { return phase; },
    get signal() { return session.navigationSignal; },
    revisions, selection, transition,
    markReady() {
      if (revisions.revision === null) return;
      if (phase === 'Opening') {
        phase = 'Ready';
        subscription.start();
      } else if (phase === 'Recovering') phase = 'Ready';
    },
    markRecovering() {
      if (phase === 'Ready') phase = 'Recovering';
    },
  };
}
