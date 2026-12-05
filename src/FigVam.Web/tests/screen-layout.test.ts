import { expect, it, vi } from 'vitest';
import { ApiError, type ApiClient } from '../src/api/api-client';
import { readScreenLayout } from '../src/canvas/screen-layout';

const start = () => Object.assign(vi.fn<ApiClient>(), { readPng: vi.fn<ApiClient['readPng']>() });
const nodeId = (index: number) => index === 0 ? 'screen' : `node-${index}`;
function page(offset: number, total: number, screenId = 'screen') {
  const ids = Array.from({ length: Math.min(100, total - offset) }, (_, index) =>
    offset + index === 0 ? screenId : nodeId(offset + index));
  return {
    documentId: 'document', screenId, revision: 7, offset, limit: 100, total,
    diagnostics: [{ objectId: screenId, property: 'layout', code: 'TEST', message: 'Layout diagnostic' }],
    boxes: ids.map(objectId => ({ objectId, bounds: { x: 0, y: 0, width: 10, height: 10 } })),
    renderNodes: ids.filter(id => id !== screenId).map(id => ({ id, parentId: screenId, kind: 'Frame' })),
    overrides: ids.slice(-1).map(id => ({ nodeId: id, properties: { x: { type: 'number', value: offset } } })),
  };
}
const offsetOf = (path: string) => Number(new URL(path, 'https://figvam.test').searchParams.get('offset'));
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(complete => { resolve = complete; });
  return { promise, resolve };
}

it('assembles boxes, overrides and projected nodes in tree order when pages resolve out of order', async () => {
  const request = start(), pending = new Map<number, ReturnType<typeof deferred<unknown>>>();
  const total = 602;
  request.mockImplementation((path) => {
    const url = new URL(path, 'https://figvam.test');
    expect(url.pathname).toBe('/api/v1/documents/document/screens/screen/layout');
    expect(url.searchParams.get('revision')).toBe('7');
    expect(url.searchParams.get('theme')).toBe('Dark');
    const offset = offsetOf(path);
    if (offset === 0) return Promise.resolve(page(offset, total));
    const response = deferred<unknown>();
    pending.set(offset, response);
    return response.promise;
  });
  const result = readScreenLayout(request, 'document', 'screen', 7, { theme: 'Dark' }, new AbortController().signal);
  await vi.waitFor(() => expect([...pending.keys()]).toEqual([100, 200, 300, 400, 500]));
  for (const [offset, response] of [...pending].reverse()) response.resolve(page(offset, total));
  await vi.waitFor(() => expect(pending.has(600)).toBe(true));
  pending.get(600)?.resolve(page(600, total));
  const layout = await result;
  const ids = Array.from({ length: total }, (_, index) => nodeId(index));
  expect(layout.items.map(item => item.objectId)).toEqual(ids);
  expect(layout.renderNodes?.map(item => item.id)).toEqual(ids.slice(1));
  expect(layout.overrides.map(item => item.nodeId)).toEqual([99, 199, 299, 399, 499, 599, 601].map(nodeId));
  expect(layout.diagnostics).toHaveLength(1);
});

it.each([
  { revision: 8 },
  { screenId: 'other-screen' },
  { total: 102 },
  { offset: 0 },
  { boxes: [] },
  { renderNodes: undefined },
])('rejects inconsistent pages (%o)', async (change) => {
  const request = start();
  request.mockResolvedValueOnce(page(0, 101)).mockResolvedValueOnce({ ...page(100, 101), ...change });
  await expect(readScreenLayout(request, 'document', 'screen', 7, {}, new AbortController().signal))
    .rejects.toThrow(TypeError);
});

it('aborts in-flight pages on a denied read and preserves the HTTP error', async () => {
  const request = start(), response = deferred<unknown>();
  const forbidden = new ApiError(403, {});
  request.mockResolvedValueOnce(page(0, 201)).mockReturnValueOnce(response.promise).mockImplementationOnce(async () => {
    throw forbidden;
  });
  await expect(readScreenLayout(request, 'document', 'screen', 7, {}, new AbortController().signal))
    .rejects.toBe(forbidden);
  expect(request.mock.calls[1]?.[2]?.aborted).toBe(true);
  response.resolve(page(100, 201));
});

it('discards late pages after switching screens and does not request another batch', async () => {
  const request = start(), oldView = new AbortController(), late = deferred<void>();
  request.mockImplementation(async (path) => {
    if (new URL(path, 'https://figvam.test').pathname.endsWith('/new-screen/layout'))
      return { ...page(0, 1, 'new-screen'), renderNodes: undefined };
    const offset = offsetOf(path);
    if (offset !== 0) await late.promise;
    return page(offset, 602);
  });
  const stale = readScreenLayout(request, 'document', 'screen', 7, {}, oldView.signal);
  const staleRejection = expect(stale).rejects.toMatchObject({ name: 'AbortError' });
  await vi.waitFor(() => expect(request).toHaveBeenCalledTimes(6));
  oldView.abort();
  expect(request.mock.calls.every(([, , signal]) => signal?.aborted)).toBe(true);
  const current = await readScreenLayout(request, 'document', 'new-screen', 7, {}, new AbortController().signal);
  expect(current.items.map(item => item.objectId)).toEqual(['new-screen']);
  expect(current.renderNodes).toBeUndefined();
  late.resolve();
  await staleRejection;
  expect(request).toHaveBeenCalledTimes(7);
  expect(request.mock.lastCall?.[2]?.aborted).toBe(false);
});
