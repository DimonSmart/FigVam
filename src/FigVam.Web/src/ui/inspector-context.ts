import { createContext } from 'react';

// While component inspection is pending we reveal only placement, never private internals.
export const InspectorInstanceContext=createContext(false);
