import { describe, expect, it, vi } from 'vitest';
import { ApiError, type ApiClient } from '../src/api/api-client';
import { PreviewSessionController, type ControlInteraction } from '../src/canvas/preview-session-controller';

const selection = { screenId: 'screen', datasetId: null, variantId: null, theme: 0, viewport: { width: 800, height: 600 } };
const snapshot = (version: number, sessionId = 'session', revision = 1) =>
  ({ sessionId, version, preview: { documentId: 'document', revision }, partStates: [] });
const visual = (value: string, role = 'Increment'): ControlInteraction =>
  ({ nodeId: 'numeric', role, event: 'SetState', value, hasValue: true });
const click: ControlInteraction = { nodeId: 'numeric', role: 'Increment', event: 'Click', hasValue: false };
const unavailable = () => new ApiError(503, {});
const setup = () => {
  const request = vi.fn<(...args: Parameters<ApiClient>) => Promise<unknown>>();
  const controller = new PreviewSessionController(Object.assign(request, { readPng: vi.fn<ApiClient['readPng']>() }));
  return { request, controller };
};

describe('Preview session recovery and ordering (FV-713)', () => {
  it('reconciles an existing session after both an interaction and its reconciliation read fail', async () => {
    const { request, controller } = setup();
    request.mockResolvedValueOnce(snapshot(0))
      .mockRejectedValueOnce(unavailable()).mockRejectedValueOnce(unavailable())
      .mockRejectedValueOnce(unavailable())
      .mockResolvedValueOnce(snapshot(1)).mockResolvedValueOnce(snapshot(2));
    await controller.open('document', 1, selection);
    await expect(controller.execute(0, [visual('Hover')])).rejects.toMatchObject({ status: 503 });
    expect(controller.confirmed).toBeNull();
    expect(controller.hasSession).toBe(true);
    await expect(controller.execute(0, [visual('Default')])).rejects.toMatchObject({ status: 503 });
    expect(controller.confirmed).toBeNull();
    await expect(controller.execute(0, [click])).resolves.toMatchObject({ sessionId: 'session', version: 2 });
    expect(request.mock.calls.map(([path, options]) => [path.split('/').at(-1), options?.method ?? 'GET']))
      .toEqual([['sessions','POST'], ['interact','POST'], ['session','GET'], ['session','GET'], ['session','GET'], ['interact','POST']]);
    expect(JSON.parse(String(request.mock.calls.at(-1)?.[1]?.body))).toMatchObject({ expectedVersion: 1, interactions: [click] });
    expect(controller.pending).toBe(false);
  });

  it('does not reconcile a definitive rate-limit rejection, but does reconcile an ambiguous retry', async () => {
    const { request, controller } = setup();
    request.mockResolvedValueOnce(snapshot(0)).mockRejectedValueOnce(new ApiError(429, {}))
      .mockResolvedValueOnce(snapshot(1))
      .mockRejectedValueOnce(new TypeError('network')).mockRejectedValueOnce(new ApiError(429, {}))
      .mockResolvedValueOnce(snapshot(2)).mockResolvedValueOnce(snapshot(3));
    await controller.open('document', 1, selection);
    await expect(controller.execute(0, [visual('Hover')])).rejects.toMatchObject({ status: 429 });
    expect(controller.confirmed?.version).toBe(0);
    await controller.execute(0, [visual('Default')]);
    await expect(controller.execute(0, [visual('Hover')])).rejects.toMatchObject({ status: 429 });
    expect(request.mock.calls[3]?.[1]?.body).toBe(request.mock.calls[4]?.[1]?.body);
    expect(controller.confirmed?.version).toBe(2);
    await expect(controller.execute(0, [click])).resolves.toMatchObject({ version: 3 });
  });

  it('accepts processed rejection and completed prefix without reconciliation', async () => {
    const { request, controller } = setup();
    const rejected = (completedEventCount: number, requestedEventCount: number, version: number) => ({
      ...snapshot(version), simulation: { simulationStatus: 'Rejected', completedEventCount,
        requestedEventCount, steps: [], diagnostics: [{ code: 'PREVIEW_CONTROL_DISABLED' }] },
    });
    request.mockResolvedValueOnce(snapshot(0)).mockResolvedValueOnce(rejected(0, 1, 0))
      .mockResolvedValueOnce(rejected(1, 3, 1)).mockResolvedValueOnce(snapshot(2));
    await controller.open('document', 1, selection);
    await expect(controller.execute(0, [click])).resolves.toMatchObject({ version: 0, simulation: { simulationStatus: 'Rejected' } });
    await expect(controller.execute(0, [click, click, click])).resolves.toMatchObject({ version: 1, simulation: { completedEventCount: 1 } });
    await expect(controller.execute(0, [click])).resolves.toMatchObject({ version: 2 });
    expect(request.mock.calls.map(([,options])=>options?.method ?? 'GET')).toEqual(['POST','POST','POST','POST']);
    expect(request.mock.calls.slice(1).map(([,options])=>JSON.parse(String(options?.body)).expectedVersion)).toEqual([0,0,1]);
  });

  it('supersedes unsent visual states without crossing a functional action', async () => {
    const { request, controller } = setup();
    request.mockResolvedValueOnce(snapshot(0)).mockResolvedValueOnce(snapshot(1))
      .mockResolvedValueOnce(snapshot(2)).mockResolvedValueOnce(snapshot(3));
    await controller.open('document', 1, selection);
    await Promise.all([
      controller.execute(0, [visual('Hover')]),
      controller.execute(0, [visual('Default')]),
      controller.execute(0, [click]),
      controller.execute(0, [visual('Hover')]),
    ]);
    const commands=request.mock.calls.slice(1).map(([,options])=>JSON.parse(String(options?.body)));
    expect(commands.map(c=>c.interactions[0])).toEqual([visual('Default'),click,visual('Hover')]);
    expect(commands.map(c=>c.expectedVersion)).toEqual([0,1,2]);
  });

  it('preserves the original start failure for queued actions', async () => {
    const { request, controller } = setup();
    request.mockRejectedValueOnce(unavailable()).mockResolvedValueOnce(undefined);
    const opened=controller.open('document',1,selection);
    const queued=controller.execute(0,[visual('Hover')]);
    await Promise.all([expect(opened).rejects.toMatchObject({status:503}),expect(queued).rejects.toMatchObject({status:503})]);
    const startId = JSON.parse(String(request.mock.calls[0]?.[1]?.body)).startId;
    expect(request.mock.calls[1]).toEqual([`/api/v1/documents/document/preview/sessions/starts/${startId}`, { method: 'DELETE' }]);
    expect(request).toHaveBeenCalledTimes(2);
  });

  it('cancels an old opening and queued actions when a replacement scope opens', async () => {
    const { request, controller } = setup();
    let finish!: (value: unknown) => void;
    request.mockImplementationOnce(()=>new Promise(resolve=>{finish=resolve;}))
      .mockResolvedValueOnce(undefined).mockResolvedValueOnce(snapshot(0,'new')).mockResolvedValueOnce(snapshot(1,'new'));
    const opening=controller.open('document',1,selection);
    const queued=controller.execute(0,[visual('Hover')]);
    const oldChecks=Promise.all([expect(opening).rejects.toMatchObject({name:'AbortError'}),expect(queued).rejects.toMatchObject({name:'AbortError'})]);
    controller.close();
    await controller.open('document',1,selection);
    finish(snapshot(0,'old'));
    await oldChecks;
    await expect(controller.execute(0,[click])).resolves.toMatchObject({sessionId:'new',version:1});
    const startId=JSON.parse(String(request.mock.calls[0]?.[1]?.body)).startId;
    expect(request.mock.calls.map(([path])=>path.split('/').at(-1))).toEqual(['sessions',startId,'sessions','interact']);
    expect(request.mock.calls[1]?.[1]?.method).toBe('DELETE');
  });

  it('cleans up lost starts repeatedly, including document switches and A/B controllers', async () => {
    const { request, controller } = setup();
    const other = new PreviewSessionController(Object.assign(request, { readPng: vi.fn<ApiClient['readPng']>() }));
    const live = new Map<string, string>();
    const canceled = new Set<string>();
    const component = { definitionId: 'component', variantId: null, ignoreSourceOverrides: false, theme: 0, viewport: { width: 320, height: 200 } };
    let loseResponse = true;
    request.mockImplementation(async (path, options) => {
      if (options?.method === 'POST' && path.endsWith('/sessions')) {
        const { startId } = JSON.parse(String(options.body));
        expect(live.size).toBeLessThan(4);
        live.set(startId, path);
        if (loseResponse) throw new TypeError('response lost after registration');
        return { ...snapshot(0, startId), preview: { documentId: path.includes('/second/') ? 'second' : 'document', revision: 1 } };
      }
      if (options?.method === 'DELETE') {
        const id = path.split('/').at(-1)!;
        live.delete(id); canceled.add(id);
        return undefined;
      }
      throw new Error('Unexpected request: ' + path);
    });
    for (let i=0;i<6;i++) {
      const current=i%2?other:controller;
      await expect(current.openComponent(i%2?'second':'document',1,component)).rejects.toThrow('response lost');
      current.close();
    }
    loseResponse=false;
    await expect(controller.openComponent('document',1,component)).resolves.toMatchObject({ version: 0 });
    expect(canceled.size).toBe(6);
    expect(live.size).toBe(1);
    controller.close();
    await expect(other.openComponent('second',1,component)).resolves.toMatchObject({ version: 0 });
    expect(live.size).toBe(1);
    expect(canceled.size).toBe(7);
  });

  it('cancels reconciliation and queued commands on close', async () => {
    const { request, controller } = setup();
    let finish!: (value:unknown)=>void;
    let reading!: ()=>void;
    const readStarted=new Promise<void>(resolve=>{reading=resolve;});
    request.mockResolvedValueOnce(snapshot(0)).mockRejectedValueOnce(unavailable())
      .mockImplementationOnce(()=>new Promise(resolve=>{finish=resolve;reading();}))
      .mockResolvedValueOnce(undefined);
    await controller.open('document',1,selection);
    const action=controller.execute(0,[visual('Hover')]);
    const queued=controller.execute(0,[click]);
    const checks=Promise.all([expect(action).rejects.toMatchObject({name:'AbortError'}),expect(queued).rejects.toMatchObject({name:'AbortError'})]);
    await readStarted;
    controller.close();
    finish(snapshot(0));
    await checks;
    expect(controller.confirmed).toBeNull();
    expect(controller.hasSession).toBe(false);
    expect(request.mock.calls.filter(([path])=>path.endsWith('/interact'))).toHaveLength(1);
    expect(request.mock.calls.at(-1)?.[1]?.method).toBe('DELETE');
  });
});
