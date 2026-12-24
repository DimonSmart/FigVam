import { describe, expect, it } from 'vitest';
import { formatBytes } from '../src/core/format-bytes';
import { parseDocumentList, parseUserStorageUsage } from '../src/api/document-list';

describe('document catalog contract', () => {
  it('preserves nullable metadata and unknown compatibility codes', () => {
    const value = parseDocumentList({ items: [{ documentId: '1', name: 'Design', role: 'Viewer',
      revision: 3, compatibilityIssue: 'NEW_CODE' }], nextCursor: null });
    expect(value.items[0]).toMatchObject({ documentId: '1', profileVersion: null, revision: 3, compatibilityIssue: 'NEW_CODE' });
  });
  it('decodes an optional cover and supports older list responses', () => {
    const item = {documentId: '1', name: 'Design', role: 'Owner'};
    expect(parseDocumentList({items:[item]}).items[0]?.coverAssetId).toBeNull();
    expect(parseDocumentList({items:[{...item,coverAssetId:'asset-1'}]}).items[0]?.coverAssetId).toBe('asset-1');
    expect(()=>parseDocumentList({items:[{...item,coverAssetId:42}]})).toThrow(TypeError);
  });
  it('decodes byte sizes without coercion and supports missing values', () => {
    const item = {documentId: '1', name: 'Design', role: 'Owner'};
    const parsed = parseDocumentList({items:[{...item,storageBytes:1024}],ownedStorageBytes:2048});
    expect(parsed.items[0]?.storageBytes).toBe(1024);
    expect(parsed.ownedStorageBytes).toBe(2048);
    expect(parseDocumentList({items:[item]}).items[0]?.storageBytes).toBeNull();
    expect(parseDocumentList({items:[]}).ownedStorageBytes).toBeNull();
    for (const storageBytes of [-1, 1.5, '1024', Number.MAX_SAFE_INTEGER+1])
      expect(()=>parseDocumentList({items:[{...item,storageBytes}]})).toThrow(TypeError);
    expect(()=>parseDocumentList({items:[],ownedStorageBytes:-1})).toThrow(TypeError);
  });
  it('validates the optional positive quota separately from measured usage', () => {
    expect(parseUserStorageUsage({ownedStorageBytes:80,userQuotaBytes:100})).toEqual({ownedStorageBytes:80,userQuotaBytes:100});
    expect(parseUserStorageUsage({})).toEqual({ownedStorageBytes:null,userQuotaBytes:null});
    expect(()=>parseUserStorageUsage({userQuotaBytes:0})).toThrow(TypeError);
    expect(()=>parseUserStorageUsage({userQuotaBytes:-1})).toThrow(TypeError);
  });
  it('formats byte sizes in readable binary units', () => {
    expect(formatBytes(0)).toBe('0 Б');
    expect(formatBytes(1024)).toBe('1.0 КиБ');
    expect(formatBytes(1024**2)).toBe('1.0 МиБ');
    expect(formatBytes(2*1024**3)).toBe('2.0 ГиБ');
  });
  it('rejects malformed metadata instead of coercing values', () => {
    expect(() => parseDocumentList({ items: [{ documentId: '1', name: 'Design', role: 'Owner', revision: '3' }] })).toThrow(TypeError);
  });
});
