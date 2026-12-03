import type { FocusEvent, FormEvent, KeyboardEvent } from 'react';

// Enter and blur share a commit path; Escape never causes a subsequent blur commit.
const completed = new WeakSet<HTMLInputElement>();
export function inlineRenameEvents(commit: (restoreFocus: boolean) => void, cancel: () => void) {
  return {
    onFocus(event: FocusEvent<HTMLInputElement>) { completed.delete(event.currentTarget); },
    onInput(event: FormEvent<HTMLInputElement>) { completed.delete(event.currentTarget); },
    onBlur(event: FocusEvent<HTMLInputElement>) {
      const input = event.currentTarget;
      const previous = completed.has(input);
      completed.delete(input);
      if (previous) return;
      commit(false);
    },
    onKeyDown(event: KeyboardEvent<HTMLInputElement>) {
      if (event.nativeEvent.isComposing || event.key === 'Process') return;
      if (event.key !== 'Enter' && event.key !== 'Escape') return;
      event.preventDefault();
      event.stopPropagation();
      completed.add(event.currentTarget);
      if (event.key === 'Escape') cancel();
      else commit(true);
    }
  };
}
