import { describe, expect, it } from 'vitest';
import type { ApplyResult } from '../../models/tableData/tableData';
import { failureText } from './failureText';

function failed(overrides: Partial<ApplyResult>): ApplyResult {
  return { applied: false, rowsAffected: 0, failedChange: 1, error: 'duplicate key', mayBeSaved: false, ...overrides };
}

describe('failureText', () => {
  it('names the change and says that nothing was saved, once', () => {
    expect(failureText(failed({}), 3)).toBe('Change 2 of 3 failed: duplicate key. Nothing was saved.');
    expect(failureText(failed({ error: 'The row was changed. Nothing was saved; reload and try again.' }), 3))
      .toBe('Change 2 of 3 failed: The row was changed. Nothing was saved; reload and try again.');
  });

  it('names no change when the commit failed', () => {
    expect(failureText(failed({ failedChange: null }), 3))
      .toBe('The changes failed when they were committed: duplicate key. Nothing was saved.');
  });

  it('never says that nothing was saved when that is unknown', () => {
    for (const failedChange of [1, null]) {
      const text = failureText(failed({ failedChange, mayBeSaved: true }), 3);

      expect(text).toContain('may have been saved all the same');
      expect(text).not.toMatch(/nothing was saved/i);
    }
  });
});
