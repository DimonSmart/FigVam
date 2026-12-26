import { t as translate } from "../../i18n/language";
import type { AuthPolicy } from '../../api/auth-client.js';
import { ApiError } from '../../api/api-client.js';
import { contiguousChanges, decodeCommittedChange, type CommittedChange } from '../../app/change-impact';
export type ConnectionState = 'idle' | 'connected' | 'recovering' | 'offline';
interface CollaborationOptions {
  auth: AuthPolicy;
  request(path: string, options: RequestInit, signal: AbortSignal): Promise<unknown>;
  workspace: { documentId: string | null; revision: number | null; token: string | null };
  isEditorVisible(): boolean;
  readRevision(signal: AbortSignal, revision: number, changes?: readonly CommittedChange[]): Promise<unknown>;
  onRecovering?(): void;
  onConnected?(): void;
  onPresence?(event: unknown): void;
  onConnectionStatus(status: string, state: ConnectionState): void;
  onAccessLost(status: number): void;
  readRole(id: string, signal: AbortSignal): Promise<string | null>;
  onRoleChanged(role: string): void;
  onUnauthorized(): void;
}
function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}
function isRevision(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value);
}

export function createDocumentCollaboration({
  auth, request, workspace, isEditorVisible, readRevision, onConnectionStatus, onAccessLost, readRole, onRoleChanged, onUnauthorized, onRecovering, onConnected, onPresence
}: CollaborationOptions) {
  let liveController: AbortController | null = null;
  function stop() {
    const controller = liveController;
    liveController = null;
    controller?.abort();
    onConnectionStatus('', 'idle');
  }

  function start() {
    const id = workspace.documentId;
    if (liveController || !workspace.token || !id || !isEditorVisible() || !Number.isSafeInteger(workspace.revision)) return;
    const controller = new AbortController();
    liveController = controller;
    followDocument(id, controller);
  }

  async function followDocument(id: string, controller: AbortController) {
    const signal = controller.signal, base = `/api/v1/documents/${encodeURIComponent(id)}`;
    const active = () => !signal.aborted && liveController === controller && workspace.documentId === id;
    let delay = 1000;
    async function reconcileRole() {
      const role=await readRole(id,signal);
      if(!active())return;
      if(role===null)throw new ApiError(403,{});
      onRoleChanged(role);
    }
    const pending: CommittedChange[] = [];
    async function flushChanges() {
      if (!pending.length || !active()) { pending.length = 0; return; }
      const batch = pending.splice(0, pending.length);
      const current = workspace.revision;
      if (!isRevision(current)) throw new Error(translate("Некорректная текущая ревизия"));
      const target = Math.max(...batch.map(change => change.revision));
      if (target <= current) return;
      const changes = contiguousChanges(id, current, target, batch);
      if (!changes) throw new Error(translate("Пропуск ревизии"));
      await readRevision(signal, target, changes);
      if (active() && (workspace.revision ?? -1) < target) throw new Error(translate("Не удалось применить ревизию"));
      if (active()) onConnectionStatus(translate("Подключено · изменения участников получаются автоматически."), 'connected');
    }
    async function frame(raw: string) {
      const data = raw.split('\n').filter(line => line.startsWith('data:')).map(line => line.slice(5).trimStart()).join('\n');
      if (!data || !active()) return;
      const event: unknown = JSON.parse(data);
      if (!isRecord(event) || typeof event.code !== 'string') throw new Error(translate("Некорректное событие"));
      if (event.code === 'FORBIDDEN') throw new ApiError(403, {});
      if (event.code === 'RECONNECT_REQUIRED') throw new Error(translate("Требуется восстановление"));
      if (event.code === 'PRESENCE') { onPresence?.(event); return; }
      if (event.code !== 'CHANGE') {
        await flushChanges();
        if (event.code === 'HEARTBEAT') await reconcileRole();
        return;
      }
      const change = decodeCommittedChange(event.change, id);
      if (!change || !isRevision(event.revision) || event.revision !== change.revision)
        throw new Error(translate("Некорректное событие"));
      if (change.revision <= (workspace.revision ?? -1)) return;
      // Coalesce frames already received in a transport chunk. Never wait for
      // additional network data before publishing and never buffer unboundedly.
      if (pending.at(-1)?.revision === change.revision && pending.at(-1)?.commandId === change.commandId) return;
      pending.push(change);
      if (pending.length >= 128) await flushChanges();
    }
    while (active()) {
      let body: ReadableStream<Uint8Array> | null = null;
      let reader: ReadableStreamDefaultReader<Uint8Array> | undefined;
      const cancelReader = () => { void reader?.cancel().catch(() => {}); };
      try {
        pending.length = 0;
        onRecovering?.();
        onConnectionStatus(translate("Восстановление соединения…"), 'recovering');
        const recovery = await request(`${base}/reconnect?lastSeenRevision=${workspace.revision}`, {}, signal);
        if (!active()) return;
        if (!isRecord(recovery) || typeof recovery.code !== 'string' || !['EVENTS', 'SNAPSHOT'].includes(recovery.code) || !isRevision(recovery.revision) || !isRevision(workspace.revision)) throw new Error(translate("Некорректный ответ восстановления"));
        if (recovery.revision > workspace.revision) {
          const changes = recovery.code === 'EVENTS' && Array.isArray(recovery.events)
            ? contiguousChanges(id, workspace.revision, recovery.revision, recovery.events) : null;
          if (!changes) console.warn('FigVam synchronization: recovery snapshot or incomplete event suffix');
          await readRevision(signal, recovery.revision, changes ?? undefined);
        }
        if (!active()) return;
        if ((workspace.revision ?? -1) < recovery.revision) throw new Error(translate("Не удалось восстановить ревизию"));
        const response = await fetch(`${base}/events?lastSeenRevision=${workspace.revision}`, {
          signal, cache: 'no-store', credentials: auth.credentialsMode(), redirect: 'error', headers: {...auth.authHeaders(workspace.token ?? ''), 'X-FigVam-Presence': '1'}
        });
        body = response.body;
        if (!active()) return;
        if (response.status === 401) { onUnauthorized(); return; }
        if (!response.ok) { throw new ApiError(response.status, {}); }
        if (!response.headers.get('content-type')?.startsWith('text/event-stream')) throw new Error(translate("Некорректный поток"));
        if (!body) throw new Error(translate("Пустой поток"));
        reader = body.getReader();
        signal.addEventListener('abort', cancelReader, { once: true });
        const decoder = new TextDecoder(); let buffer = '';
        onConnected?.();
        onConnectionStatus(translate("Подключено · изменения участников получаются автоматически."), 'connected');
        delay = 1000;
        while (active()) {
          const chunk = await reader.read();
          if (!active() || chunk.done) break;
          buffer += decoder.decode(chunk.value, { stream: true });
          buffer = buffer.replace(/\r\n/g, '\n');
          let boundary;
          while ((boundary = buffer.indexOf('\n\n')) >= 0) {
            const raw = buffer.slice(0, boundary); buffer = buffer.slice(boundary + 2); await frame(raw);
          }
          if (buffer.length > 1048576) throw new Error(translate("Слишком большое событие"));
          await flushChanges();
        }
      } catch (error) {
        if (!active() || (error instanceof Error && error.name === 'AbortError')) return;
        if (error instanceof ApiError && [403, 404].includes(error.status)) { onAccessLost(error.status); return; }
        if (error instanceof ApiError && error.status === 429) delay = 30000;
        console.warn('FigVam synchronization: reconnect after stream failure', error instanceof Error ? error.message : 'unknown failure');
      } finally {
        if (reader) {
          signal.removeEventListener('abort', cancelReader);
          cancelReader();
          reader.releaseLock();
        } else {
          void body?.cancel().catch(() => {});
        }
      }
      if (!active()) return;
      onRecovering?.();
      onConnectionStatus(translate("Связь прервана · повторное подключение автоматически. Показана последняя полученная ревизия."), 'offline');
      if (!active()) return;
      await new Promise<void>(resolve => {
        const done = () => { clearTimeout(timer); signal.removeEventListener('abort', done); resolve(); };
        const timer = setTimeout(done, delay); signal.addEventListener('abort', done, { once: true });
      });
      delay = Math.min(delay * 2, 30000);
    }
  }

  return { start, stop };
}
