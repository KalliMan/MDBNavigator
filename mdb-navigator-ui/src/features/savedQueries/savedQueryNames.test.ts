import { describe, expect, it } from 'vitest';
import { SavedQuerySummary } from '../../models/savedQuery/savedQuery';
import { findByName, normalizeName } from './savedQueryNames';

function summary(id: string, name: string): SavedQuerySummary {
  return { id, name, preview: 'select 1', length: 8, updatedAtUtc: '2026-12-12T10:00:00Z' };
}

describe('normalizeName', () => {
  it('trims and upper-cases', () => {
    expect(normalizeName('  Top films ')).toBe('TOP FILMS');
  });
});

describe('findByName', () => {
  const list = [summary('1', 'Top films'), summary('2', 'Orders')];

  it('finds a name ignoring case and outer spaces', () => {
    expect(findByName(list, ' top FILMS ')?.id).toBe('1');
  });

  it('does not match a different name', () => {
    expect(findByName(list, 'Top film')).toBeUndefined();
  });

  it('matches nothing for an empty or blank name', () => {
    expect(findByName(list, '')).toBeUndefined();
    expect(findByName(list, '   ')).toBeUndefined();
  });

  it('keeps inner spaces significant', () => {
    expect(findByName(list, 'Top  films')).toBeUndefined();
  });
});
