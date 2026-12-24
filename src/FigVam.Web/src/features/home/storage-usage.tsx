import { useEffect, useState } from 'react';
import { AlertTriangle } from 'lucide-react';
import type { UserStorageUsage } from '../../api/document-list';
import { formatBytes } from '../../core/format-bytes';

export function quotaState(usage: UserStorageUsage | null): 'normal' | 'near' | 'exceeded' {
  if (!usage || usage.ownedStorageBytes === null || usage.userQuotaBytes === null) return 'normal';
  const ratio = usage.ownedStorageBytes / usage.userQuotaBytes;
  return ratio >= 1 ? 'exceeded' : ratio >= .8 ? 'near' : 'normal';
}

function quotaMessage(usage: UserStorageUsage, state: 'near' | 'exceeded') {
  const title = state === 'near' ? 'Хранилище почти заполнено' : usage.ownedStorageBytes! > usage.userQuotaBytes! ? 'Квота хранилища превышена' : 'Квота хранилища достигнута';
  return `${title}: ${formatBytes(usage.ownedStorageBytes!)} из ${formatBytes(usage.userQuotaBytes!)}. Редактирование доступно.`;
}

export function CatalogStorageUsage({usage}: {usage: UserStorageUsage}) {
  const state = quotaState(usage);
  return <div className="home-storage" title="Сумма размеров неудалённых документов с ролью владельца, включая историю">
    <p id="home-storage">Мои документы: {usage.ownedStorageBytes === null ? 'размер недоступен' : formatBytes(usage.ownedStorageBytes)}
      {usage.userQuotaBytes !== null && <> / {formatBytes(usage.userQuotaBytes)}</>}</p>
    {state !== 'normal' && <p className="storage-quota-warning" data-severity={state} role="status"><AlertTriangle size={15} aria-hidden="true"/>{quotaMessage(usage,state)}</p>}
  </div>;
}

/** Isolated, throttled background read; never cancels foreground edits or retries on logout. */
export function EditorStorageWarning({active,read}: {active: boolean; read: (signal: AbortSignal) => Promise<UserStorageUsage>}) {
  const [usage, setUsage] = useState<UserStorageUsage | null>(null);
  useEffect(() => {
    if (!active) { setUsage(null); return; }
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    async function refresh() {
      try {
        const value = await read(controller.signal);
        if (!controller.signal.aborted) setUsage(value);
      } catch {
        if (!controller.signal.aborted) setUsage(null);
      } finally {
        if (!controller.signal.aborted) timer = setTimeout(refresh, 15000);
      }
    }
    void refresh();
    return () => { controller.abort(); clearTimeout(timer); };
  },[active,read]);
  const state=quotaState(usage);
  if (!active || !usage || state === 'normal') return null;
  return <p id="editor-storage-warning" className="storage-quota-warning" data-severity={state} role="status"><AlertTriangle size={15} aria-hidden="true"/>{quotaMessage(usage,state)}</p>;
}
