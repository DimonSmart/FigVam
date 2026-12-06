import { describe, expect, it } from 'vitest';
import { catalogScreenImpact, changedAreas, changedScreens, contiguousChanges, decodeCommittedChange } from '../src/app/change-impact';

const change = (revision: number, affectedScreenId: string | null = 'screen-a', type = 'SET_NODE_PROPERTY') =>
  ({ documentId: 'doc', revision, commandId: 'command-' + revision, type, affectedScreenIds: affectedScreenId ? [affectedScreenId] : null });

describe('confirmed event impact', () => {
  it('accepts a contiguous suffix and discards already applied events', () => {
    const suffix = contiguousChanges('doc', 4, 6, [change(4), change(5), change(6, 'screen-b')]);
    expect(suffix?.map(event => event.revision)).toEqual([5, 6]);
    expect(changedScreens(suffix!)).toEqual(new Set(['screen-a', 'screen-b']));
    expect(contiguousChanges('doc', 6, 6, [change(5), change(6)])).toEqual([]);
  });
  it('rejects gaps, wrong documents and unordered revisions', () => {
    expect(contiguousChanges('doc', 4, 6, [change(6)])).toBeNull();
    expect(contiguousChanges('doc', 4, 6, [change(6), change(5)])).toBeNull();
    expect(contiguousChanges('doc', 4, 5, [{ ...change(5), documentId: 'other' }])).toBeNull();
    expect(decodeCommittedChange({ ...change(5), revision: 5.1 }, 'doc')).toBeNull();
  });
  it('unions transitive screen scopes and recognizes metadata and resource areas', () => {
    expect(changedScreens([{ ...change(5), affectedScreenIds: ['screen-a', 'screen-b'] }])).toEqual(new Set(['screen-a','screen-b']));
    expect(changedAreas([change(5, null, 'RENAME_DOCUMENT'), change(6, null, 'SET_TOKEN_VALUE')])).toEqual(new Set(['name','tokens']));
    expect(changedAreas([change(5, null, 'RENAME_DOCUMENT'), change(6, null, 'MOVE_NODE')])).toBeNull();
    expect(catalogScreenImpact([{ ...change(5,null,'SET_TOKEN_VALUE'), affectedScreenIds: [] }])).toEqual(new Set());
    expect(catalogScreenImpact([change(5, 'screen-b','SET_TOKEN_VALUE')])).toEqual(new Set(['screen-b']));
    expect(catalogScreenImpact([change(5,null,'SET_TOKEN_VALUE')])).toBeNull();
  });
  it('requires server-proven impact for the complete range, including atomic batches', () => {
    expect(changedScreens([change(5, 'screen-a', 'EXECUTE_BATCH')])).toEqual(new Set(['screen-a']));
    expect(changedScreens([change(5), change(6, null)])).toBeNull();
    expect(changedScreens([change(5), change(6, 'screen-b', 'FUTURE_EVENT')])).toBeNull();
  });
});
