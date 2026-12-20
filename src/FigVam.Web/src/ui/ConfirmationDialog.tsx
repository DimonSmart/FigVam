import { useRef, useSyncExternalStore } from 'react';
import { AlertDialog } from '@base-ui/react/alert-dialog';
import { Button } from './Button';
import { confirmation } from './confirmation';

export function ConfirmationDialog() {
  const request = useSyncExternalStore(confirmation.subscribe, confirmation.getSnapshot);
  const cancel = useRef<HTMLButtonElement>(null);
  return <AlertDialog.Root open={request !== null} onOpenChange={open => {
    if (!open && request) confirmation.settle(request, false);
  }}>
    {request && <AlertDialog.Portal container={request.container ?? undefined}>
      <AlertDialog.Backdrop className="ui-confirmation-backdrop"/>
      <AlertDialog.Popup className="ui-confirmation-dialog" initialFocus={cancel}>
        <AlertDialog.Title className="ui-confirmation-title">{request.title}</AlertDialog.Title>
        {request.description && <AlertDialog.Description className="ui-confirmation-description">{request.description}</AlertDialog.Description>}
        <div className="ui-confirmation-actions">
          <AlertDialog.Close render={<Button ref={cancel}/>}>{request.cancelLabel}</AlertDialog.Close>
          <Button className="ui-confirmation-accept" data-destructive={request.destructive || undefined}
            onClick={() => confirmation.settle(request, true)}>{request.action}</Button>
        </div>
      </AlertDialog.Popup>
    </AlertDialog.Portal>}
  </AlertDialog.Root>;
}
