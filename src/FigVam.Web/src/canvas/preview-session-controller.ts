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
}
interface Scope {
  documentId: string;
  revision: number;
  abort: AbortController;
  tail: Promise<unknown>;
  state: ConfirmedPreviewSession | null;
  sessionId: string | null;
  advanceFailure: { error: unknown } | null;
  pending: number;
}
const cancelled = () => new DOMException('Cancelled', 'AbortError');

// Transitions and interactions share the queue for one server session.
export class PreviewSessionController {
  private scope: Scope | null = null;
  constructor(private readonly request: ApiClient) {}
  get pending() { return (this.scope?.pending ?? 0) > 0; }
  get confirmed() { return this.scope?.state ?? null; }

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
      throw new Error('Получен некорректный результат Preview.');
    const partStates = Array.isArray(result.partStates) ? result.partStates as Schema['ControlPartStateOverride'][] : [];
    return { sessionId, version, preview, partStates };
  }

  open(documentId: string, revision: number, selection: Schema['PreviewSelection']): Promise<ConfirmedPreviewSession> {
    this.close();
    const scope: Scope = { documentId, revision, abort: new AbortController(), tail: Promise.resolve(), state: null,
      sessionId: null, advanceFailure: null, pending: 1 };
    this.scope = scope;
    const body: Schema['PreviewSessionStartRequest'] = { revision, selection };
    const started = this.request(this.path(scope), { method: 'POST', body: JSON.stringify(body) }, scope.abort.signal)
      .then(result => {
        const state = this.decode(scope, result);
        scope.sessionId = state.sessionId;
        return scope.state = state;
      })
      .catch(error => {
        if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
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

  private enqueue(command: Omit<Schema['PreviewSessionCommand'], 'operationId' | 'expectedVersion' | 'revision'> &
    { revision?: number }): Promise<ConfirmedPreviewSession> {
    const scope = this.scope;
    if (!scope) return Promise.reject(new Error('Preview session is not open.'));
    const operationId = crypto.randomUUID();
    scope.pending++;
    const action = scope.tail.then(async () => {
      if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
      const { revision } = command;
      if (scope.advanceFailure) {
        if (revision !== undefined) throw scope.advanceFailure.error;
        throw cancelled();
      }
      if (!scope.state) throw new Error('Preview session could not be started.');
      const expectedVersion = scope.state.version;
      const body: Schema['PreviewSessionCommand'] = { operationId, expectedVersion, ...command };
      const path = `${this.path(scope)}/${scope.state.sessionId}`;
      const send = () => this.request(path + '/interact', { method: 'POST', body: JSON.stringify(body) }, scope.abort.signal);
      try {
        let response: unknown;
        try { response = await send(); }
        catch (error) {
          if (scope.abort.signal.aborted || error instanceof ApiError) throw error;
          // A lost response must retry the exact operation, not construct another action.
          response = await send();
        }
        const state = this.decode(scope, response, revision ?? scope.revision);
        if (state.version !== expectedVersion + 1)
          throw new Error('Получена некорректная версия сессии Preview.');
        if (revision != null) scope.revision = revision;
        return scope.state = state;
      } catch (error) {
        if (this.scope !== scope || scope.abort.signal.aborted) throw cancelled();
        if (revision != null) scope.advanceFailure = { error };
        else {
          // Reconcile after a conflict or ambiguous transport outcome before accepting queued work.
          try { scope.state = this.decode(scope, await this.request(path, {}, scope.abort.signal)); }
          catch { scope.state = null; }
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
    return !!scope && scope.state === state && !scope.abort.signal.aborted;
  }

  close() {
    const scope = this.scope;
    this.scope = null;
    if (!scope) return;
    scope.abort.abort();
    if (scope.sessionId) void this.request(`${this.path(scope)}/${scope.sessionId}`, { method: 'DELETE' }).catch(() => undefined);
  }
}
