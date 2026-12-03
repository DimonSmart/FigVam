import type { FocusEvent, FormEvent, KeyboardEvent } from 'react';

// Enter and blur share a commit path; Escape never causes a subsequent blur commit.
const completed = new WeakMap<HTMLInputElement, string>();
export function inlineRenameEvents(commit: (restoreFocus: boolean) => void, cancel: () => void) {
  return {
    onFocus(event: FocusEvent<HTMLInputElement>) { completed.delete(event.currentTarget); },
    onInput(event: FormEvent<HTMLInputElement>) { completed.delete(event.currentTarget); },
    onBlur(event: FocusEvent<HTMLInputElement>) {
      const input = event.currentTarget;
      const previous = completed.get(input);
      completed.delete(input);
      if (previous !== undefined) return;
      commit(false);
    },
    onKeyDown(event: KeyboardEvent<HTMLInputElement>) {
      if (event.nativeEvent.isComposing || event.key === 'Process') return;
      if (event.key !== 'Enter' && event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      completed.set(event.currentTarget, event.currentTarget.value);
      if (event.key === 'Escape') cancel();
      else commit(true);
    }
  };
}
