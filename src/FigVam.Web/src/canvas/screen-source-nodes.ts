import { t as translate } from "../i18n/language";
import type { ApiClient } from '../api/api-client';
import { array, requiredRecord, text } from '../api/decode';
import type { CanvasNode } from './canvas-model';
import { node } from './render-model';

export type ScreenSourceNode = CanvasNode & { childCount: number; tag?: string; hasUserIntent?:boolean;componentInstance?:boolean };

export async function readScreenSourceNodes(request: ApiClient, documentId: string, screenId: string,
  revision: number, signal: AbortSignal, isCurrent = () => true, includeTags=false): Promise<ScreenSourceNode[]> {
  const nodes: ScreenSourceNode[] = [];
  const byId = new Map<string, ScreenSourceNode>();
  const childCounts = new Map<string, number>();
  const url = `/api/v1/documents/${encodeURIComponent(documentId)}/nodes`;
  let total: number | undefined;
  const ensureCurrent = () => {
    signal.throwIfAborted();
    if (!isCurrent()) throw new DOMException('Cancelled', 'AbortError');
  };
  do {
    ensureCurrent();
    const query = new URLSearchParams({
      screenId, revision: String(revision), offset: String(nodes.length), limit: '100',
      fields: 'kind,properties,name,parentId,childCount,canContainChildren,tabControl,controlTemplate,repeater,hasUserIntent'+(includeTags?',semanticKey,componentInstance':''),
    });
    const response = await request(`${url}?${query}`, {}, signal, isCurrent);
    ensureCurrent();
    const page = requiredRecord(response);
    if (text(page.documentId).toLowerCase() !== documentId.toLowerCase() || page.revision !== revision ||
      page.offset !== nodes.length || typeof page.total !== 'number' || !Number.isSafeInteger(page.total) ||
      page.total < 0 || (total !== undefined && total !== page.total)) {
      throw new TypeError(translate("Некорректный список слоёв."));
    }
    total = page.total;
    const batch = array(page.items, value => {
      const item = node(value);
      const count = item.childCount;
      if (requiredRecord(value).type !== 'node' || count === undefined || !Number.isSafeInteger(count) || count < 0 ||
        item.id === screenId || byId.has(item.id) || (item.parentId !== screenId && !byId.has(item.parentId))) {
        throw new TypeError(translate("Некорректная структура слоёв."));
      }
      const rawTag=includeTags?requiredRecord(value).semanticKey:undefined;
      const hasUserIntent=requiredRecord(value).hasUserIntent===true;
      const source = { ...item, childCount: count, ...(includeTags&&requiredRecord(value).componentInstance===true?{componentInstance:true}:{}), ...(hasUserIntent?{hasUserIntent:true}:{}), ...(typeof rawTag==='string'?{tag:rawTag}:{}) };
      byId.set(source.id, source);
      childCounts.set(source.parentId, (childCounts.get(source.parentId) ?? 0) + 1);
      return source;
    });
    if (batch.length > 100 || nodes.length + batch.length > total || (!batch.length && nodes.length < total))
      throw new TypeError(translate("Не удалось загрузить полный список слоёв."));
    nodes.push(...batch);
  } while (nodes.length < total);
  if (nodes.some(item => item.childCount !== (childCounts.get(item.id) ?? 0)))
    throw new TypeError(translate("Некорректная структура слоёв."));
  return nodes;
}
