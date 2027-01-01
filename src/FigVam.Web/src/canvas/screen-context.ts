import type { ScreenSourceNode } from './screen-source-nodes';
import type { LayoutParameters } from './screen-layout';

export interface Screen {
  id: string;
  name?: string | null;
  dimensions: { width: number; height: number };
}
export type SourceNodes = ScreenSourceNode[] | { nodes: Promise<ScreenSourceNode[]>; signal: AbortSignal };
export interface InputContext {
  authoringSample?: number;
  authoringRoot?: string | null;
  authoringVariant?: string | null;
  documentId: string | null;
  revision: number | null;
  navigationEpoch: number;
  screen?: Screen;
  sourceNodes?: SourceNodes;
  selection?: { id: string } | null;
  selectedIds?: readonly string[];
  tokens: unknown[];
  styles?: unknown[];
  variantId: string | null;
  manualVariantId?: string | null;
  breakpointId?: string | null;
  designWidth?: number | null;
}
export type Context = Omit<InputContext, 'documentId' | 'revision' | 'screen' | 'sourceNodes'> & {
  documentId: string; revision: number; screen: Screen; sourceNodes: SourceNodes;
};

export function sourceNodes(value: SourceNodes) { return Array.isArray(value) ? value : value.nodes; }

export function toScreenContext(next: InputContext): Context | null {
  return next.screen && next.documentId && next.sourceNodes && typeof next.revision === 'number' && Number.isSafeInteger(next.revision)
    ? { ...next, screen: next.screen, documentId: next.documentId, revision: next.revision, sourceNodes: next.sourceNodes } : null;
}

export function screenContextKey(context: Context | null): string | null {
  return context ? `${context.navigationEpoch}:${context.documentId}:${context.screen.id}:${context.revision}:${context.variantId ?? "base"}:${context.manualVariantId??""}:${context.breakpointId??""}:${context.designWidth??""}:${context.authoringRoot??""}:${context.authoringVariant??""}:${context.authoringSample??""}` : null;
}

export function manualVariant(context: Context): string | null {
  return context.manualVariantId === undefined ? context.variantId : context.manualVariantId;
}

export function designLayoutParameters(context: Context, showDataPreview: boolean): LayoutParameters {
  return { ...(context.breakpointId ? { breakpointId: context.breakpointId } : {}),
    ...(context.designWidth != null ? { designWidth: context.designWidth } : {}),
    ...(!context.authoringRoot && showDataPreview ? { designDataPreview: true } : {}),
    ...(context.authoringRoot ? { authoringRootId: context.authoringRoot,
      ...(context.authoringSample !== undefined ? { designSampleIndex: context.authoringSample } : {}),
      ...(context.authoringVariant ? { authoringVariantId: context.authoringVariant } : {}) } : {}) };
}
