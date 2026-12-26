import { t as translate } from "../i18n/language";
import type { ApiClient } from '../api/api-client';
import { ApiError } from '../api/api-client';
import { requiredRecord, text } from '../api/decode';
import type { components } from '../api/schema.generated';

type Schema = components['schemas'];
export type ControlInteraction = Schema['ControlInteraction'];
export type PreviewOperation = Schema['PreviewSessionOperation'];
export interface ConfirmedPreviewSession {
  sessionId: string;
  version: number;
  preview: Record<string, unknown>;
  partStates: Schema['ControlPartStateOverride'][];
  playgroundEvents?: Schema['PlaygroundEventEntry'][];
  playgroundInspecting?:boolean;
  playgroundInspectControl?:Schema['ControlPartStateOverride'];
  playgroundInspectVariant?:string;
  simulation?: Schema['PreviewSimulationReceipt'];
}
interface Scope {
  documentId: string;
  revision: number;
  abort: AbortController;
  tail: Promise<unknown>;
  state: ConfirmedPreviewSession | null;
  sessionId: string | null;
  startId: string;
  cleanupRequested: boolean;
  advanceFailure: { error: unknown } | null;
  startFailure: { error: unknown } | null;
  needsReconcile: boolean;
  visualQueue: Map<string, string>;
  pending: number;
}
const cancelled = () => new DOMException('Cancelled', 'AbortError');
// A/B experiments have different controllers but share one browser API client
// and the same server-side actor quota.
const pendingCleanup = new WeakMap<ApiClient, Promise<void>>();

// Transitions and interactions share the queue for one server session.
export class PreviewSessionController {
  private scope: Scope | null = null;
  constructor(private readonly request: ApiClient) {}
  get pending() { return (this.scope?.pending ?? 0) > 0; }
  // A temporarily unconfirmed snapshot does not mean the session was lost.
  get hasSession() { return this.scope?.sessionId != null; }
  get confirmed() { return this.scope && !this.scope.needsReconcile ? this.scope.state : null; }

  private path(scope: Scope) {
    return `/api/v1/documents/${scope.documentId}/preview/sessions`;
  }

  private decode(scope: Scope, value: unknown, revision = scope.revision): ConfirmedPreviewSession {
    if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
    const result = requiredRecord(value);
    const preview = requiredRecord(result.preview);
    const sessionId = text(result.sessionId), version = Number(result.version);
    if (!sessionId || !Number.isSafeInteger(version) || version < 0 ||
        preview.documentId !== scope.documentId || Number(preview.revision) !== revision ||
        scope.sessionId && scope.sessionId !== sessionId)
      throw new Error(translate("Получен некорректный результат Preview."));
    const partStates = Array.isArray(result.partStates) ? result.partStates as Schema['ControlPartStateOverride'][] : [];
    const playgroundEvents=Array.isArray(result.playgroundEvents)?result.playgroundEvents as Schema['PlaygroundEventEntry'][]:undefined;
    return { sessionId, version, preview, partStates, ...(playgroundEvents?{playgroundEvents}:{}),
      ...(result.playgroundInspecting===true?{playgroundInspecting:true}:{}),
      ...(result.playgroundInspectControl?{playgroundInspectControl:result.playgroundInspectControl as Schema['ControlPartStateOverride']}: {}),
      ...(typeof result.playgroundInspectVariant==='string'?{playgroundInspectVariant:result.playgroundInspectVariant}: {}),
      ...(result.simulation?{simulation:result.simulation as Schema['PreviewSimulationReceipt']}: {}) };
  }

  open(documentId: string, revision: number, selection: Schema['PreviewSelection']): Promise<ConfirmedPreviewSession> {
    return this.openSource(documentId, revision, { revision, selection });
  }

  openComponent(documentId: string, revision: number, component: Schema['ComponentPlaygroundStart']): Promise<ConfirmedPreviewSession> {
    return this.openSource(documentId, revision, { revision, selection: null, component });
  }

  configureComponent(component: Schema['ComponentPlaygroundStart']): Promise<ConfirmedPreviewSession> {
    return this.enqueue({ operation: 6, component });
  }

  setPlaygroundVariable(variableId:string,variableValue:Schema['PrototypeValue'],variableItem?:Schema['PreviewCollectionAddress'],variableSurfaceId?:string):Promise<ConfirmedPreviewSession>{
    return this.enqueue({operation:10,variableId,variableValue,variableItem,variableSurfaceId});
  }
  inspectState(inspectStates:Schema['ControlPartStateOverride'][]|null,inspectControl?:Schema['ControlPartStateOverride']|null,inspectVariant?:string|null):Promise<ConfirmedPreviewSession>{
    return this.enqueue({operation:9,inspectStates,inspectControl,inspectVariant});
  }

  restoreComponent(): Promise<ConfirmedPreviewSession> {
    return this.enqueue({ operation: 7 });
  }

  private openSource(documentId: string, revision: number, body: Schema['PreviewSessionStartRequest']): Promise<ConfirmedPreviewSession> {
    this.close();
    const scope: Scope = { documentId, revision, abort: new AbortController(), tail: Promise.resolve(), state: null,
      sessionId: null, startId: crypto.randomUUID(), cleanupRequested: false,
      advanceFailure: null, startFailure: null, needsReconcile: false, visualQueue: new Map(), pending: 1 };
    this.scope = scope;
    const send = () => {
      if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
      return this.request(this.path(scope), { method: 'POST', body: JSON.stringify({ ...body, startId: scope.startId }) }, scope.abort.signal);
    };
    // Finish old-session cleanup before admitting a replacement. Otherwise
    // repeated A/B switches can transiently exhaust the actor's quota.
    const cleanup = pendingCleanup.get(this.request);
    const started = (cleanup ? cleanup.then(send) : send())
      .then(result => {
        const state = this.decode(scope, result);
        scope.sessionId = state.sessionId;
        return scope.state = state;
      })
      .catch(error => {
        if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
        scope.startFailure = { error };
        // Transport failure or malformed response does not prove that the server
        // failed to register the session. Cancel by the preallocated start ID.
        if (!(error instanceof ApiError) || error.status >= 500) this.release(scope);
        else scope.cleanupRequested = true;
        throw error;
      })
      .finally(() => scope.pending--);
    scope.tail = started.catch(() => undefined);
    return started;
  }

  execute(operation: PreviewOperation, interactions?: ControlInteraction[], presentation?: Schema['PreviewPresentation']): Promise<ConfirmedPreviewSession> {
    return this.enqueue({ operation, interactions, presentation });
  }

  advanceRevision(revision: number): Promise<ConfirmedPreviewSession> {
    return this.enqueue({ operation: 5, revision });
  }

  private async reconcile(scope: Scope, path: string): Promise<void> {
    // Keep the last confirmed snapshot, but do not use its version for writes
    // until the ambiguous outcome has been reconciled. A failed GET is not a
    // failed session start and must not permanently poison the queue.
    scope.needsReconcile = true;
    try {
      const state = this.decode(scope, await this.request(path, {}, scope.abort.signal));
      if (scope.state && state.version < scope.state.version)
        throw new Error(translate("Получена устаревшая версия сессии Preview."));
      scope.state = state;
      scope.needsReconcile = false;
    } catch (error) {
      if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
      throw error;
    }
  }

  private enqueue(command: Omit<Schema['PreviewSessionCommand'], 'operationId' | 'expectedVersion' | 'revision'> &
    { revision?: number }): Promise<ConfirmedPreviewSession> {
    const scope = this.scope;
    if (!scope) return Promise.reject(new Error(translate("Preview session is not open.")));
    const operationId = crypto.randomUUID();
    // SetState replaces the visual flags for a single address. Supersede only
    // unsent states for that address within a contiguous visual segment. A
    // functional action or transition is a barrier and keeps its ordering.
    const interaction = command.interactions?.[0];
    const visual = command.operation === 0 && command.interactions?.length === 1 &&
      interaction?.event === 'SetState' && !interaction.collectionAddress ? interaction : undefined;
    const visualKey = visual ? JSON.stringify([visual.nodeId, visual.role ?? null, visual.tabId ?? null,
      visual.partKey ?? null, visual.targetSurfaceId ?? null]) : null;
    if (visualKey === null) scope.visualQueue = new Map();
    const visualQueue = scope.visualQueue;
    if (visualKey !== null) visualQueue.set(visualKey, operationId);
    scope.pending++;
    const action = scope.tail.then(async () => {
      if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
      const { revision } = command;
      if (scope.advanceFailure) {
        if (revision !== undefined) throw scope.advanceFailure.error;
        throw cancelled();
      }
      if (scope.startFailure) throw scope.startFailure.error;
      if (!scope.state) throw new Error(translate("Preview session could not be started."));
      const path = `${this.path(scope)}/${scope.state.sessionId}`;
      if (scope.needsReconcile) await this.reconcile(scope, path);
      if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
      if (visualKey !== null) {
        if (visualQueue.get(visualKey) !== operationId) return scope.state;
        visualQueue.delete(visualKey);
      }
      const expectedVersion = scope.state.version;
      const body: Schema['PreviewSessionCommand'] = { operationId, expectedVersion, ...command };
      const send = () => this.request(path + '/interact', { method: 'POST', body: JSON.stringify(body) }, scope.abort.signal);
      let retried = false;
      try {
        let response: unknown;
        try { response = await send(); }
        catch (error) {
          if (scope.abort.signal.aborted || error instanceof ApiError) throw error;
          // A lost response must retry the exact operation, not construct another action.
          retried = true;
          response = await send();
        }
        const state = this.decode(scope, response, revision ?? scope.revision);
        // A processed rejection can retain the version (no completed event)
        // while still changing the journal and returning a definitive receipt.
        const receipt = state.simulation;
        const completed = Number(receipt?.completedEventCount);
        const requested = command.interactions?.length ?? 0;
        if (receipt && (command.operation !== 0 ||
            Number(receipt.requestedEventCount) !== requested ||
            !Number.isSafeInteger(completed) || completed < 0 || completed > requested ||
            (receipt.simulationStatus === 'Completed' ? completed !== requested :
              receipt.simulationStatus !== 'Rejected' || completed >= requested)))
          throw new Error(translate("Получен некорректный результат взаимодействия Preview."));
        const nextVersion = expectedVersion + (receipt?.simulationStatus === 'Rejected' && completed === 0 ? 0 : 1);
        if (state.version !== nextVersion)
          throw new Error(translate("Получена некорректная версия сессии Preview."));
        if (revision != null) scope.revision = revision;
        return scope.state = state;
      } catch (error) {
        if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
        if (revision != null) scope.advanceFailure = { error };
        else if (!(error instanceof ApiError && error.status === 429 && !retried)) {
          // A first-attempt rate-limit rejection never reaches the session store.
          // All ambiguous outcomes (including a retry rejected with 429) require
          // reconciliation before the next write, even if this read fails.
          try { await this.reconcile(scope, path); }
          catch { /* The next queued action retries reconciliation, not the failed mutation. */ }
          if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
        }
        throw error;
      }
    }).finally(() => scope.pending--);
    scope.tail = action.catch(() => undefined);
    return action;
  }

  isCurrent(state: ConfirmedPreviewSession) {
    const scope = this.scope;
    return !!scope && !scope.needsReconcile && scope.state === state && !scope.abort.signal.aborted;
  }

  private release(scope: Scope) {
    if (scope.cleanupRequested) return;
    scope.cleanupRequested = true;
    const path = scope.sessionId ? `${this.path(scope)}/${scope.sessionId}`
      : `${this.path(scope)}/starts/${scope.startId}`;
    const send = async () => {
      try { await this.request(path, { method: 'DELETE' }); }
      catch (error) {
        // Retry only ambiguous/transient cleanup failures; TTL is the final fallback.
        if (!(error instanceof ApiError) || error.status >= 500 || error.status === 429) {
          try { await this.request(path, { method: 'DELETE' }); } catch { /* TTL */ }
        }
      }
    };
    const previous = pendingCleanup.get(this.request);
    const cleanup = previous ? previous.then(send) : send();
    pendingCleanup.set(this.request, cleanup);
    void cleanup.finally(() => {
      if (pendingCleanup.get(this.request) === cleanup) pendingCleanup.delete(this.request);
    });
  }

  close() {
    const scope = this.scope;
    this.scope = null;
    if (!scope) return;
    scope.abort.abort();
    this.release(scope);
  }
}
