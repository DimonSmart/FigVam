import { createContext } from 'react';

/** A catalog selection changes the inspector context without changing the
 * selected canvas node (which is still the target for insert/apply). */
export const ComponentInspectorContext = createContext<(select: () => void) => void>(select => select());
