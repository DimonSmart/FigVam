import { t as translate } from "../i18n/language";
export interface ConfirmationOptions {
  action?: string;
  cancelLabel?: string;
  destructive?: boolean;
  container?: HTMLElement | null;
}

export interface ConfirmationRequest {
  title: string;
  description: string;
  action: string;
  cancelLabel: string;
  destructive: boolean;
  container: HTMLElement | null;
}

export function createConfirmationService() {
  let pending: { request: ConfirmationRequest; resolve(value: boolean): void } | null = null;
  const listeners = new Set<() => void>();
  const publish = () => listeners.forEach(listener => listener());
  function settle(request: ConfirmationRequest, accepted: boolean) {
    if (pending?.request !== request) return;
    const { resolve } = pending;
    pending = null;
    publish();
    resolve(accepted);
  }
  return {
    subscribe(listener: () => void) { listeners.add(listener); return () => { listeners.delete(listener); }; },
    getSnapshot: () => pending?.request ?? null,
    request(message: string, options: ConfirmationOptions = {}): Promise<boolean> {
      // Never replace an outstanding destructive intention with another one.
      if (pending) return Promise.resolve(false);
      const [title = '', ...description] = message.split('\n');
      return new Promise(resolve => {
        pending = { request: { title, description: description.join('\n'), action: options.action ?? translate("Подтвердить"),
          cancelLabel: options.cancelLabel ?? translate("Отмена"), destructive: options.destructive ?? true, container: options.container ?? null }, resolve };
        publish();
      });
    },
    settle,
    cancel() { if (pending) settle(pending.request, false); },
  };
}

export const confirmation = createConfirmationService();
export const requestConfirmation = confirmation.request;
