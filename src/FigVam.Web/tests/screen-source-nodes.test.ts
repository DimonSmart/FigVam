import { describe, expect, it, vi } from 'vitest';
import type { ApiClient } from '../src/api/api-client';
import { readScreenSourceNodes } from '../src/canvas/screen-source-nodes';

const source = (id: string, parentId: string, childCount = 0) => ({ id, parentId, childCount, type: 'node', kind: 'Frame' });
const page = (items: unknown[], total = items.length, offset = 0, revision = 7) =>
  ({ documentId: 'doc', revision, offset, total, items });
const start = () => Object.assign(vi.fn<ApiClient>(), { readPng: vi.fn<ApiClient['readPng']>() });

describe('screen source nodes', () => {
  it('pins paginated reads and preserves the order of parents and children across batches', async () => {
    const request = start(), signal = new AbortController().signal;
    const roots = Array.from({ length: 99 }, (_, index) => source(`root-${index}`, 'screen'));
    request.mockResolvedValueOnce(page([...roots, source('parent', 'screen', 1)], 102));
    request.mockResolvedValueOnce(page([source('child', 'parent'), source('last', 'screen')], 102, 100));
    const nodes = await readScreenSourceNodes(request, 'doc', 'screen', 7, signal);
    expect(nodes.slice(-3).map(({ id, parentId }) => [id, parentId])).toEqual([
      ['parent', 'screen'], ['child', 'parent'], ['last', 'screen'],
    ]);
    expect(request.mock.calls.map(([url, , receivedSignal]) => {
      const { pathname, searchParams } = new URL(url, 'https://figvam.test');
      expect(receivedSignal).toBe(signal);
      return [pathname, searchParams.get('screenId'), searchParams.get('revision'), searchParams.get('offset')];
    })).toEqual([['/api/v1/documents/doc/nodes', 'screen', '7', '0'], ['/api/v1/documents/doc/nodes', 'screen', '7', '100']]);
  });

  it('requests and preserves authored repeaters rather than deriving them from rendered occurrences', async () => {
    const request = start(), signal = new AbortController().signal;
    const repeater = {
      datasetId: 'data', items: { path: [{ type: 'property', name: 'rows' }], expectedType: 5, operation: 0 },
      templateNodeId: 'template', emptyViewNodeId: 'empty', bindings: [], itemKey: 'id',
      useParentItem: false, view: { pageIndex: 1, pageSize: 2, selection: 1 },
    };
    request.mockImplementationOnce(async url => {
      const fields = new URL(url, 'https://figvam.test').searchParams.get('fields')?.split(',') ?? [];
      return page([
        { ...source('owner', 'screen', 2), ...(fields.includes('repeater') ? { repeater } : {}) },
        source('template', 'owner'), source('empty', 'owner'), source('other', 'screen'),
      ]);
    });
    const nodes = await readScreenSourceNodes(request, 'doc', 'screen', 7, signal);
    expect(nodes[0]?.repeater).toEqual(repeater);
    expect(nodes[3]?.repeater).toBeUndefined();
  });

  it('rejects mixed revisions, nodes from another screen and incomplete trees', async () => {
    const request = start(), signal = new AbortController().signal;
    request.mockResolvedValueOnce(page([source('parent', 'screen', 1)], 2));
    request.mockResolvedValueOnce(page([source('child', 'parent')], 2, 1, 8));
    await expect(readScreenSourceNodes(request, 'doc', 'screen', 7, signal)).rejects.toThrow(TypeError);
    request.mockResolvedValueOnce(page([source('node', 'other-screen')]));
    await expect(readScreenSourceNodes(request, 'doc', 'screen', 7, signal)).rejects.toThrow(TypeError);
    request.mockResolvedValueOnce(page([source('parent', 'screen', 1)]));
    await expect(readScreenSourceNodes(request, 'doc', 'screen', 7, signal)).rejects.toThrow(TypeError);
  });

  it('discards a response after cancellation without requesting subsequent pages', async () => {
    const request = start(), controller = new AbortController();
    request.mockImplementationOnce(async () => {
      controller.abort();
      return page([source('parent', 'screen', 1)], 2);
    });
    await expect(readScreenSourceNodes(request, 'doc', 'screen', 7, controller.signal)).rejects.toMatchObject({ name: 'AbortError' });
    expect(request).toHaveBeenCalledOnce();
  });
});
