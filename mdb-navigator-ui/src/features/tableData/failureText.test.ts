import { AxiosError } from 'axios';
import type { AxiosResponse } from 'axios';
import { describe, expect, it } from 'vitest';
import type { ApplyResult } from '../../models/tableData/tableData';
import { failureText, isOutcomeUnknown, NO_ANSWER_TEXT } from './failureText';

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
    expect(failureText(failed({ error: 'The row was changed. Nothing was saved; reload and try again.', mayBeSaved: true }), 3))
      .toMatch(/^Change 2 of 3 failed: The row was changed\. The changes, or some of them, may have been saved/);
    // Nor that the commit failed.
    expect(failureText(failed({ failedChange: null, mayBeSaved: true }), 3)).not.toContain('failed');
  });
});

describe('isOutcomeUnknown', () => {
  function httpError(status: number): AxiosError {
    return new AxiosError('failed', undefined, undefined, undefined, { status } as AxiosResponse);
  }

  it('is true when no answer came, or only that the server or the proxy failed', () => {
    expect(isOutcomeUnknown(new AxiosError('timeout of 60000ms exceeded', AxiosError.ECONNABORTED))).toBe(true);
    expect(isOutcomeUnknown(new AxiosError('Network Error', AxiosError.ERR_NETWORK))).toBe(true);
    expect(isOutcomeUnknown(httpError(500))).toBe(true);
    expect(isOutcomeUnknown(httpError(504))).toBe(true);
    expect(isOutcomeUnknown(new Error('not from the API layer'))).toBe(true);
  });

  it('is false when the server refused the request before anything ran', () => {
    for (const status of [400, 401, 404, 409, 429]) {
      expect(isOutcomeUnknown(httpError(status))).toBe(false);
    }
  });

  it('has a text that does not promise that nothing was saved', () => {
    expect(NO_ANSWER_TEXT).toContain('may have been saved all the same');
    expect(NO_ANSWER_TEXT).not.toMatch(/nothing was saved/i);
  });
});
