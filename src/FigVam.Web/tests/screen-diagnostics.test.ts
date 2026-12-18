import { describe, expect, it, vi } from 'vitest';
import type { ApiClient } from '../src/api/api-client';
import { createScreenDiagnostics, createScreenDiagnosticsModel, diagnosticReason } from '../src/features/editor/screen-diagnostics';

const raw = { code: 'DATA_MISSING_VALUE', path: '/nodes/frame/properties/repeater', message: 'The requested property or array item is missing.' };
const entry = { ...raw, dataPath: '$.rows', datasetName: 'Audit fixture', datasetId: 'data', nodeId: 'frame', nodeName: 'Audit repeater' };

describe('screen diagnostics presentation and navigation', () => {
  it('localizes a missing source path and distinguishes relative item paths', () => {
    expect(diagnosticReason(entry)).toBe('Путь «$.rows» отсутствует в датасете «Audit fixture».');
    expect(diagnosticReason({ ...entry, dataPath: '$.title', itemKey: 'i:0' })).toContain('в записи датасета');
    expect(diagnosticReason(raw)).toContain('отсутствует');
    expect(diagnosticReason({ ...raw, code: 'unknown' })).toContain('технических подробностях');
  });

  it('ignores actions from an outdated screen, revision or session', async () => {
    const context = { isEditorVisible: true, documentId: 'doc', screen: 'screen', revision: 1, token: 'token', navigationEpoch: 0 };
    const model = createScreenDiagnosticsModel(), publish = vi.spyOn(model, 'publish');
    const request: ApiClient = Object.assign(async (path: string) => {
      const params = new URL(path, 'http://localhost').searchParams;
      return { documentId: 'doc', screenId: params.get('screenId'), revision: Number(params.get('revision')), offset: 0, limit: 20, total: 1, items: [entry] };
    }, { readPng: async () => new Blob() });
    const openLayer = vi.fn(), openDataset = vi.fn();
    const controller = createScreenDiagnostics({ model, request, pageSize: 20, getContext: () => context, openLayer, openDataset });
    controller.refresh();
    await vi.waitFor(() => expect(publish.mock.lastCall?.[0]?.state.items).toEqual([entry]));
    const first = publish.mock.lastCall![0]!;
    first.openLayer('frame'); first.openDataset('data');
    expect(openLayer).toHaveBeenCalledWith('frame', expect.any(Function));
    expect(openDataset).toHaveBeenCalledWith('data', expect.any(Function));
    context.screen = 'other'; first.openLayer('frame'); first.openDataset('data');
    expect(openLayer).toHaveBeenCalledTimes(1); expect(openDataset).toHaveBeenCalledTimes(1);
    controller.refresh();
    await vi.waitFor(() => expect(publish.mock.lastCall?.[0]?.state.items).toEqual([entry]));
    const second = publish.mock.lastCall![0]!;
    context.revision++; second.openLayer('frame');
    expect(openLayer).toHaveBeenCalledTimes(1);
    controller.refresh();
    await vi.waitFor(() => expect(publish.mock.lastCall?.[0]?.state.items).toEqual([entry]));
    const third = publish.mock.lastCall![0]!;
    context.navigationEpoch++; third.openDataset('data');
    expect(openDataset).toHaveBeenCalledTimes(1);
  });
});
