import { describe, expect, it, vi } from 'vitest';
import { createDocumentWorkspace } from '../src/app/document-workspace';
import { createSessionLifecycle } from '../src/core/session';
import { createMembers, createMembersModel } from '../src/features/collaboration/members';

function fixture() {
  const session = createSessionLifecycle(); session.setToken('token');
  const subscription = { start: vi.fn(), stop: vi.fn() };
  const model = createMembersModel(), publish = vi.spyOn(model, 'publish');
  let members: ReturnType<typeof createMembers>;
  const lifecycle = createDocumentWorkspace(session, () => members?.reset(), subscription);
  let finishRequest!: (value: unknown) => void, finishRole!: (value: string | null) => void;
  const roster=[{memberId:'owner',role:'Owner',name:null,email:null,isStorageOwner:true,isCurrentUser:true,isDisabled:false}];
  const request = Object.assign(vi.fn((_path:string,options?:RequestInit) => options?.method
    ? new Promise<unknown>(resolve => { finishRequest = resolve; }) : Promise.resolve({items:roster})), { readPng: vi.fn() });
  const findRole = vi.fn((_id: string, _signal: AbortSignal) => new Promise<string | null>(resolve => { finishRole = resolve; }));
  const openDocument = vi.fn(async (id: string) => { lifecycle.transition(id); });
  const loadList = vi.fn(async () => { lifecycle.transition(null); });
  const message = vi.fn();
  members = createMembers({ model, request, findRole, openDocument, loadList, message,
    workspace: { get documentId() { return lifecycle.documentId; }, documentRole: 'Owner', canWrite:true,
      get navigationEpoch() { return session.navigationEpoch; }, get token() { return session.token; }, isEditorVisible: () => true } });
  lifecycle.transition('doc'); lifecycle.revisions.confirmCatalog(1); lifecycle.markReady(); members.prepare('Owner');
  subscription.start.mockClear(); subscription.stop.mockClear();
  publish.mock.lastCall![0]!.refresh();
  const ready=()=>vi.waitFor(()=>expect(publish.mock.lastCall![0]!.state.members).toHaveLength(1));
  return { ready, change: () => publish.mock.lastCall![0]!.change('add', 'member', 'Editor'), findRole, openDocument, loadList, message, lifecycle, subscription, publish,
    acknowledge: () => finishRequest({ code: 'ACCEPTED', documentId: 'doc' }), role: (value: string | null) => finishRole(value) };
}

describe('member changes and workspace lifetime', () => {
  it('keeps the subscription during an ordinary change and a concurrent event', async () => {
    const f = fixture(); await f.ready(); f.change(); f.lifecycle.revisions.confirmNodeEdit(2); f.acknowledge();
    await vi.waitFor(() => expect(f.findRole).toHaveBeenCalledOnce()); f.role('Owner');
    await vi.waitFor(() => expect(f.publish.mock.lastCall![0]!.state.status).toContain('добавлен'));
    expect(f.lifecycle.revisions.revision).toBe(2);
    expect(f.subscription.stop).not.toHaveBeenCalled(); expect(f.subscription.start).not.toHaveBeenCalled();
  });
  it.each(['Editor', null])('transitions through the workspace when own role becomes %s', async role => {
    const f = fixture(); await f.ready(); f.change(); f.acknowledge();
    await vi.waitFor(() => expect(f.findRole).toHaveBeenCalledOnce()); f.role(role);
    await vi.waitFor(() => expect(role ? f.openDocument : f.loadList).toHaveBeenCalledOnce());
    expect(f.subscription.stop).toHaveBeenCalledOnce(); expect(f.lifecycle.documentId).toBe(role ? 'doc' : null);
  });
  it('ignores a stale role response after an access event changes context', async () => {
    const f = fixture(); await f.ready(); f.change(); f.acknowledge();
    await vi.waitFor(() => expect(f.findRole).toHaveBeenCalledOnce());
    const signal = f.findRole.mock.calls[0]![1]; f.lifecycle.transition('other'); f.role(null);
    await vi.waitFor(() => expect(signal.aborted).toBe(true));
    expect(f.loadList).not.toHaveBeenCalled(); expect(f.openDocument).not.toHaveBeenCalled(); expect(f.message).not.toHaveBeenCalled();
    expect(f.lifecycle.documentId).toBe('other');
  });
});

