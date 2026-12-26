import { t as translate } from "../i18n/language";
import { createDocumentCommand, type DocumentCommandRequest, type DocumentCommandOperation } from '../api/document-commands';
import { errorMessage } from '../api/decode';
import type { ApiClient } from '../api/api-client';

type PageCommandName = 'add-page' | 'rename-page' | 'delete-page' | 'add-screen' | 'rename-screen' | 'duplicate-screen' | 'delete-screen' | 'edit-screen-guides';
export type PageCommandData = { [K in PageCommandName]: Omit<DocumentCommandRequest<K>, 'commandId'> };

export function preparePageCommand<K extends PageCommandName>(documentId: string, command: K, data: PageCommandData[K]) {
  return createDocumentCommand(documentId, command, data);
}

interface Context {
  documentId: string | null;
  revision: number | null;
  navigationEpoch: number;
  sessionEpoch: number;
  selectionIntent: number;
  canEdit: boolean;
}
interface SelectionTarget { page: string; screen?: string }
interface Dependencies {
  request: ApiClient;
  context(): Context;
  setBusy(value: boolean): void;
  setRetry(retry: (() => Promise<unknown>) | null): void;
  message(status?: string, error?: string): void;
  select(target: SelectionTarget): void;
  refresh(signal: AbortSignal, current: () => boolean): Promise<true | undefined>;
  synchronize(signal: AbortSignal, revision: number, current: () => boolean): Promise<true | undefined>;
}
interface Pending {
  operation: DocumentCommandOperation;
  origin: Context;
  nextSelection: SelectionTarget | undefined;
  controller: AbortController | null;
  onAccepted?: (() => void) | undefined;
  onSettled?: (() => void) | undefined;
}

/** One outstanding navigation mutation per document. Navigation does not cancel
 * the write or lose its confirmation; a retry resends only an uncertain write. */
export function createPageCommands(deps: Dependencies) {
  const pending = new Map<string, Pending>();
  const active = (context: Context) => {
    const now = deps.context();
    return now.documentId === context.documentId && now.navigationEpoch === context.navigationEpoch &&
      now.sessionEpoch === context.sessionEpoch && now.canEdit;
  };
  function completeSelection(entry: Pending) {
    if (entry.nextSelection && active(entry.origin) && deps.context().selectionIntent === entry.origin.selectionIntent)
      deps.select(entry.nextSelection);
  }
  function report(entry: Pending) {
    const state = entry.operation.getSnapshot();
    if (entry.controller) { deps.message(translate("Отправка изменений в общий черновик…")); return; }
    if (state.kind === 'uncertain' || state.kind === 'confirmed') {
      deps.setRetry(() => execute(entry));
      deps.message('', state.kind === 'confirmed'
        ? translate("Команда подтверждена. Не удалось обновить документ. Повторите обновление.")
        : translate("Результат команды неизвестен. Повторите запрос с исходными параметрами: команда могла выполниться."));
    }
  }
  async function execute(entry: Pending): Promise<void> {
    const context = deps.context(), id = entry.operation.documentId;
    if (entry.controller || context.documentId !== id || !context.canEdit || pending.get(id) !== entry) return;
    const controller = new AbortController();
    entry.controller = controller;
    const current = () => active(context) && pending.get(id) === entry;
    deps.setRetry(null);
    deps.setBusy(true);
    deps.message(translate("Отправка изменений в общий черновик…"));
    try {
      const result = await entry.operation.execute({
        request: deps.request, signal: controller.signal, isCurrent: current,
        synchronize: async confirmation =>
          await deps.synchronize(controller.signal, confirmation.revision, current) === true &&
          (deps.context().revision ?? -1) >= confirmation.revision,
      });
      if (result.kind === 'confirmed') { entry.onAccepted?.(); entry.onAccepted = undefined; }
      if (pending.get(id) !== entry) return;
      if (result.kind === 'confirmed' && result.synchronization === 'synced') {
        pending.delete(id);
        completeSelection(entry);
        entry.onSettled?.();
        if (active(context)) deps.message(translate("Изменения подтверждены в общем черновике."));
      } else if (result.kind === 'conflict' || result.kind === 'rejected') {
        pending.delete(id);
        if (active(context)) {
          if (result.kind === 'conflict') {
            try { await deps.refresh(controller.signal, () => active(context)); } catch { /* original conflict remains authoritative */ }
          }
          if (active(context)) deps.message('',errorMessage(result.error));
        }
        entry.onSettled?.();
      }
    } finally {
      entry.controller = null;
      if (active(context)) {
        deps.setBusy(false);
        if (pending.get(id) === entry) report(entry);
      }
    }
  }
  async function start<K extends PageCommandName>(command: K, data: PageCommandData[K], nextSelection?: SelectionTarget, onAccepted?: () => void, onSettled?: () => void) {
    const origin = deps.context(), id = origin.documentId;
    if (!id || !origin.canEdit) { onSettled?.(); return; }
    const existing = pending.get(id);
    if (existing) { report(existing); onSettled?.(); return; }
    const entry: Pending = { operation: preparePageCommand(id, command, data), origin, nextSelection, controller: null, onAccepted, onSettled };
    pending.set(id, entry);
    await execute(entry);
  }
  function resume() {
    const context = deps.context(), entry = context.documentId && pending.get(context.documentId);
    if (!entry || !context.canEdit) return;
    const state = entry.operation.getSnapshot();
    if (state.kind === 'confirmed' && !entry.controller && (context.revision ?? -1) >= state.confirmation.revision) {
      pending.delete(entry.operation.documentId);
      completeSelection(entry);
      entry.onSettled?.();
      return;
    }
    report(entry);
  }
  function discard(id: string) {
    const entry = pending.get(id);
    pending.delete(id);
    entry?.controller?.abort();
    entry?.onSettled?.();
  }
  return {start,resume,discard,clear(){for(const id of pending.keys())discard(id);}};
}
