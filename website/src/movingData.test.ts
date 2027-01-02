import { describe, expect, it } from 'vitest';
import { STATUS, TYPES, TYPE_COLUMNS } from './movingData';

describe('TYPES', () => {
  it('has a cell for each column', () => {
    expect(TYPES.length).toBeGreaterThan(0);
    for (const row of TYPES) {
      expect(row, row[0]).toHaveLength(TYPE_COLUMNS.length);
    }
  });
});

describe('STATUS', () => {
  it('says something about today, and leaves "later" out rather than empty', () => {
    expect(STATUS.length).toBeGreaterThan(0);
    for (const { what, today, later } of STATUS) {
      expect(today, what).not.toBe('');
      expect(later, what).not.toBe('');
    }
  });
});

// A backtick without its partner would show the rest of the text as code.
describe('the texts of both tables', () => {
  it('close every backtick', () => {
    const texts = [...TYPES.flat(), ...STATUS.flatMap(({ what, today, later }) => [what, today, later ?? ''])];
    for (const text of texts) {
      expect((text.split('`').length - 1) % 2, text).toBe(0);
    }
  });
});
