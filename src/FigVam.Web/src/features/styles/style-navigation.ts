import { createContext } from 'react';

// Inspector picks a style locally; the library edits its shared definition.
export const StyleNavigationContext = createContext<((styleId: string) => void) | null>(null);
