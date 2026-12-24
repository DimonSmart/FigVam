import { describe, it, expect } from 'vitest';
import { quotaState } from '../src/features/home/storage-usage';

describe('advisory storage quota', () => {
  const state = (used: number | null, quota: number | null = 100) => quotaState({ownedStorageBytes:used,userQuotaBytes:quota});
  it('warns at exactly eighty percent and marks the full quota at one hundred percent', () => {
    expect(state(0)).toBe('normal');
    expect(state(79)).toBe('normal');
    expect(state(80)).toBe('near');
    expect(state(99)).toBe('near');
    expect(state(100)).toBe('exceeded');
    expect(state(150)).toBe('exceeded');
  });
  it('does not warn for unknown quota or unknown usage', () => {
    expect(state(null)).toBe('normal');
    expect(state(100,null)).toBe('normal');
    expect(quotaState(null)).toBe('normal');
  });
});
