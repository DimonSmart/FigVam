import { describe, expect, it, vi } from 'vitest';
import { ApiError, type ApiClient } from '../src/api/api-client';
import { createSessionLifecycle } from '../src/core/session';
import { createApplicationShellState } from '../src/app/application-shell-state';
import { createDeletionViewModel, createDocumentShellModel } from '../src/app/document-shell-state';
import { createDocumentMutations } from '../src/app/document-mutations';
import { createDocumentWorkspace } from '../src/app/document-workspace';

function fixture(send: (options: RequestInit) => Promise<unknown>) {
  const sessionState = createSessionLifecycle(), shellState = createApplicationShellState();
  const documentShell = createDocumentShellModel(), deletionView = createDeletionViewModel();
  const subscription = { start: vi.fn(), stop: vi.fn() };
  const workspace = createDocumentWorkspace(sessionState, vi.fn(), subscription);
  workspace.transition('doc'); workspace.revisions.confirmCatalog(7); workspace.markReady();
  shellState.patch({ view: 'editor' }); documentShell.patch({ role: 'Owner', title: 'Document' });
  const request: ApiClient = Object.assign(async (_path: string, options?: RequestInit) => send(options!), { readPng: vi.fn() });
  const loadList = vi.fn(async () => { workspace.transition(null); shellState.patch({ view: 'documents', catalog: { count: 0, folders:[], folder:"",search:"", index: 0, canGoBack: false, canGoForward: false, ownedStorageBytes:null, userQuotaBytes:null } }); });
  const openDocument = vi.fn(async (id: string) => { workspace.transition(id); });
  const mutations = createDocumentMutations({ sessionState, shellState, documentShell, deletionView, request,
    getDocumentId: () => workspace.documentId, getRevision: () => workspace.revisions.revision,
    loadList, openDocument, refresh: vi.fn(), message: vi.fn(), setRetry: vi.fn(), navigateHome: vi.fn(), confirmDeletion: async () => true });
  return { mutations, workspace, subscription, deletionView, loadList, openDocument };
}
function confirmation(options: RequestInit) {
  const body = JSON.parse(String(options.body)) as { commandId: string };
  return { status: 'ACCEPTED', documentId: 'doc', commandId: body.commandId, revision: 8,
    pageId: null, screenId: null, nodeId: null, versionId: null, affectedIds: [] };
}

describe('open document deletion', () => {
  it('keeps the subscription on rejection and closes it after confirmation', async () => {
    const send = vi.fn().mockRejectedValueOnce(new ApiError(400, {})).mockImplementationOnce(async (options: RequestInit) => confirmation(options));
    const f = fixture(send);
    await f.mutations.deleteDocument();
    await vi.waitFor(() => expect(f.deletionView.getSnapshot().status).toBe('idle'));
    expect(f.workspace.phase).toBe('Ready'); expect(f.subscription.stop).not.toHaveBeenCalled();
    await f.mutations.deleteDocument();
    await vi.waitFor(() => expect(f.workspace.phase).toBe('Closed'));
    expect(f.subscription.start).toHaveBeenCalledOnce(); expect(f.subscription.stop).toHaveBeenCalledOnce();
  });
  it('retries an uncertain deletion with the original command and closes on confirmation', async () => {
    const send = vi.fn().mockRejectedValueOnce(new Error('offline')).mockImplementationOnce(async (options: RequestInit) => confirmation(options));
    const f = fixture(send);
    await f.mutations.deleteDocument();
    await vi.waitFor(() => expect(f.deletionView.getSnapshot().status).toBe('uncertain'));
    expect(f.subscription.stop).not.toHaveBeenCalled();
    f.mutations.retryDeletion();
    await vi.waitFor(() => expect(f.workspace.phase).toBe('Closed'));
    expect(send.mock.calls[0]?.[0].body).toBe(send.mock.calls[1]?.[0].body);
    expect(f.subscription.stop).toHaveBeenCalledOnce();
  });
  it('settles the original deletion when access loss closes its workspace before ACK', async () => {
    let finish!: (value: unknown) => void;
    let sent!: RequestInit;
    const f = fixture(options => {
      sent = options;
      return new Promise(resolve => { finish = resolve; });
    });
    await f.mutations.deleteDocument();
    expect(f.deletionView.getSnapshot().status).toBe('pending');
    expect(f.mutations.detachDeletionOnAccessLoss('doc', () => {
      f.mutations.discardDocument('doc', true);
      f.workspace.transition(null);
    })).toBe(true);
    expect(f.workspace.phase).toBe('Closed');
    expect(f.mutations.deletingId).toBe('doc');
    finish(confirmation(sent));
    await vi.waitFor(() => expect(f.deletionView.getSnapshot().status).toBe('idle'));
    expect(f.loadList).toHaveBeenCalledOnce();
    expect(f.subscription.stop).toHaveBeenCalledOnce();
  });
  it('does not navigate on a late acknowledgement after ordinary user navigation', async () => {
    let finish!: (value: unknown) => void;
    let sent!: RequestInit;
    const f = fixture(options => {
      sent = options;
      return new Promise(resolve => { finish = resolve; });
    });
    await f.mutations.deleteDocument();
    f.mutations.leaveDeletion();
    f.workspace.transition('other');
    finish(confirmation(sent));
    await vi.waitFor(() => expect(f.deletionView.getSnapshot().message).toContain('подтверждено'));
    expect(f.workspace.documentId).toBe('other');
    expect(f.loadList).not.toHaveBeenCalled();
    f.mutations.retryDeletion();
    await vi.waitFor(() => expect(f.deletionView.getSnapshot().status).toBe('idle'));
    expect(f.loadList).toHaveBeenCalledOnce();
  });
  it('only offers retry once the pending command has settled after navigation', async () => {
    let reject!: (reason: unknown) => void;
    const send = vi.fn().mockImplementationOnce(() => new Promise((_resolve, fail) => { reject = fail; }))
      .mockImplementationOnce(async (options: RequestInit) => confirmation(options));
    const f = fixture(send);
    await f.mutations.deleteDocument();
    f.mutations.leaveDeletion();
    f.workspace.transition('other');
    expect(f.deletionView.getSnapshot().status).toBe('pending');
    f.mutations.retryDeletion();
    expect(send).toHaveBeenCalledOnce();
    reject(new Error('offline'));
    await vi.waitFor(() => expect(f.deletionView.getSnapshot().status).toBe('uncertain'));
    f.mutations.retryDeletion();
    await vi.waitFor(() => expect(f.deletionView.getSnapshot().status).toBe('idle'));
    expect(send).toHaveBeenCalledTimes(2);
    expect(send.mock.calls[0]?.[0].body).toBe(send.mock.calls[1]?.[0].body);
  });
  it.each([403, 404, 409])('handles deletion failure %i through workspace navigation', async status => {
    const f = fixture(async () => { throw new ApiError(status, {}); });
    await f.mutations.deleteDocument();
    await vi.waitFor(() => expect(status === 409 ? f.openDocument : f.loadList).toHaveBeenCalledOnce());
    expect(f.subscription.stop).toHaveBeenCalledOnce();
    expect(f.workspace.documentId).toBe(status === 409 ? 'doc' : null);
  });
});
