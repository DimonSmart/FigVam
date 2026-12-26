import { t as translate } from "../i18n/language";
import type { ApiClient } from '../api/api-client';
import { array, requiredRecord, text } from '../api/decode';
import type { paths } from '../api/schema.generated';
import type { Theme } from '../core/tokens/token-model';
import type { CanvasNode, NodeProperties } from './canvas-model';
import { box, node, properties } from './render-model';

const pageSize = 100;
const parallelPages = 5;

type LayoutQuery = NonNullable<paths['/api/v1/documents/{documentId}/screens/{screenId}/layout']['get']['parameters']['query']>;
export type LayoutParameters = Omit<LayoutQuery, 'revision' | 'limit' | 'offset' | 'theme'> & { theme?: Theme };

export interface LayoutDiagnostic {
  objectId: string;
  property: string;
  message: string;
  code: string;
}

function diagnostic(value: unknown): LayoutDiagnostic {
  const item = requiredRecord(value);
  return { objectId: text(item.objectId), property: text(item.property), message: text(item.message), code: text(item.code) };
}

function layoutOverride(value: unknown): { nodeId: string; properties: NodeProperties } {
  const item = requiredRecord(value);
  return { nodeId: text(item.nodeId), properties: properties(item.properties) };
}

export async function readScreenLayout(request: ApiClient, documentId: string, screenId: string, revision: number,
  parameters: LayoutParameters, viewSignal: AbortSignal) {
  const controller = new AbortController();
  const signal = AbortSignal.any([viewSignal, controller.signal]);
  const path = `/api/v1/documents/${encodeURIComponent(documentId)}/screens/${encodeURIComponent(screenId)}/layout`;
  const query = new URLSearchParams(Object.entries(parameters).map(([key, value]) => [key, String(value)]));
  query.set('revision', String(revision));
  query.set('limit', String(pageSize));

  async function readPage(offset: number, expectedTotal?: number, projected?: boolean) {
    signal.throwIfAborted();
    const url = new URLSearchParams(query);
    url.set('offset', String(offset));
    const page = requiredRecord(await request(`${path}?${url}`, {}, signal));
    signal.throwIfAborted();
    const { total, boxes, renderNodes } = page;
    if (text(page.documentId).toLowerCase() !== documentId.toLowerCase() ||
      text(page.screenId).toLowerCase() !== screenId.toLowerCase() || page.revision !== revision ||
      page.offset !== offset || page.limit !== pageSize || typeof total !== 'number' ||
      !Number.isSafeInteger(total) || total < offset ||
      (expectedTotal !== undefined && total !== expectedTotal) ||
      !Array.isArray(boxes) || boxes.length !== Math.min(pageSize, total - offset) ||
      (projected !== undefined && projected !== (renderNodes != null))) {
      throw new TypeError(translate("Сервер вернул неполный или несогласованный результат компоновки."));
    }

    return {
      total, boxes: boxes.map(box),
      diagnostics: offset === 0 ? array(page.diagnostics, diagnostic) : [],
      overrides: array(page.overrides ?? [], layoutOverride),
      renderNodes: renderNodes == null ? undefined : array(renderNodes, node),
      slotVisualNodes: Object.fromEntries(Object.entries(requiredRecord(page.slotVisualNodes??{})).map(([id,ids])=>[id,array(ids,text)])),
    };
  }

  try {
    const first = await readPage(0);
    const { total, boxes, diagnostics, overrides, slotVisualNodes } = first;
    const renderNodes: CanvasNode[] | undefined = first.renderNodes;
    // The first page fixes the total for this revision and set of layout parameters.
    for (let offset = pageSize; offset < total; offset += pageSize * parallelPages) {
      const count = Math.min(parallelPages, Math.ceil((total - offset) / pageSize));
      const pages = await Promise.all(Array.from({ length: count }, (_, index) =>
        readPage(offset + index * pageSize, total, renderNodes !== undefined)));
      for (const page of pages) {
        boxes.push(...page.boxes);
        overrides.push(...page.overrides);
        if (page.renderNodes) renderNodes?.push(...page.renderNodes);
        for(const [id,ids] of Object.entries(page.slotVisualNodes)) (slotVisualNodes[id]??=[]).push(...ids);
      }
    }
    signal.throwIfAborted();
    return { items: boxes, diagnostics, overrides, renderNodes, ...(Object.keys(slotVisualNodes).length?{slotVisualNodes}:{}) };
  } catch (error) {
    controller.abort();
    throw error;
  }
}
