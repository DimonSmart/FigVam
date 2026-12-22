import type { ReactNode } from 'react';

/** A fixed, compact row of state and optional contextual status details. */
export function StatusBar({start, middle, end}: {start?: ReactNode; middle?: ReactNode; end?: ReactNode}) {
  return <footer className="workspace-status-bar" aria-label="Строка состояния">
    <div className="status-bar-start">{start}</div>
    <div className="status-bar-middle">{middle}</div>
    <div className="status-bar-end">{end}</div>
  </footer>;
}
