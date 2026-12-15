import { describe, expect, it } from 'vitest';
import type { TableCopyFinished, TableCopyProgress } from '../../models/tableCopy/tableCopy';
import { copyReducer, failureText, formatElapsed, progressFraction, progressText, type CopyPhase } from './tableCopyState';

const progress = (copyId: string, rowsCopied: number, estimatedRows: number | null = null): TableCopyProgress =>
  ({ copyId, rowsCopied, estimatedRows, elapsedMs: 1200 });

const finished = (copyId: string, status: TableCopyFinished['status'] = 'Completed'): TableCopyFinished => ({
  copyId, status, rowsCopied: 5, elapsedMs: 3000, skippedColumns: [], error: null, errorCode: null,
});

const running = (copyId = 'a', stopping = false): CopyPhase =>
  ({ kind: 'running', copyId, rowsCopied: 10, estimatedRows: 100, elapsedMs: 500, stopping });

describe('copyReducer', () => {
  it('starts from the form only', () => {
    expect(copyReducer({ kind: 'form' }, { type: 'start', copyId: 'a' })).toEqual({ kind: 'starting', copyId: 'a' });
    expect(copyReducer(running(), { type: 'start', copyId: 'b' })).toEqual(running());
  });

  it('goes back to the form when the start request failed', () => {
    expect(copyReducer({ kind: 'starting', copyId: 'a' }, { type: 'startFailed' })).toEqual({ kind: 'form' });
    expect(copyReducer(running(), { type: 'startFailed' })).toEqual(running());
  });

  it('moves from starting to running on the first progress', () => {
    expect(copyReducer({ kind: 'starting', copyId: 'a' }, { type: 'progress', message: progress('a', 0, 1000) })).toEqual({
      kind: 'running', copyId: 'a', rowsCopied: 0, estimatedRows: 1000, elapsedMs: 1200, stopping: false,
    });
  });

  it('updates a running copy and keeps stopping', () => {
    const next = copyReducer(running('a', true), { type: 'progress', message: progress('a', 50, 100) });
    expect(next).toEqual({ kind: 'running', copyId: 'a', rowsCopied: 50, estimatedRows: 100, elapsedMs: 1200, stopping: true });
  });

  it('ignores messages of another copy', () => {
    const starting: CopyPhase = { kind: 'starting', copyId: 'a' };
    expect(copyReducer(starting, { type: 'progress', message: progress('b', 1) })).toBe(starting);
    expect(copyReducer(starting, { type: 'finished', message: finished('b') })).toBe(starting);
    const phase = running();
    expect(copyReducer(phase, { type: 'progress', message: progress('b', 1) })).toBe(phase);
    expect(copyReducer(phase, { type: 'finished', message: finished('b') })).toBe(phase);
  });

  it('finishes from starting, running and lost', () => {
    const done = finished('a', 'Failed');
    expect(copyReducer({ kind: 'starting', copyId: 'a' }, { type: 'finished', message: done })).toEqual({ kind: 'finished', result: done });
    expect(copyReducer(running(), { type: 'finished', message: done })).toEqual({ kind: 'finished', result: done });
    expect(copyReducer({ kind: 'lost', copyId: 'a' }, { type: 'finished', message: done })).toEqual({ kind: 'finished', result: done });
  });

  it('does not finish from the form or a finished copy', () => {
    const form: CopyPhase = { kind: 'form' };
    expect(copyReducer(form, { type: 'finished', message: finished('a') })).toBe(form);
    const done: CopyPhase = { kind: 'finished', result: finished('a') };
    expect(copyReducer(done, { type: 'finished', message: finished('a', 'Failed') })).toBe(done);
  });

  it('does not take progress once lost', () => {
    const lost: CopyPhase = { kind: 'lost', copyId: 'a' };
    expect(copyReducer(lost, { type: 'progress', message: progress('a', 5) })).toBe(lost);
  });

  it('sets stopping on stop, only while running', () => {
    expect(copyReducer(running(), { type: 'stop' })).toEqual(running('a', true));
    const form: CopyPhase = { kind: 'form' };
    expect(copyReducer(form, { type: 'stop' })).toBe(form);
  });

  it('loses the copy when the hub drops, only from starting and running', () => {
    expect(copyReducer({ kind: 'starting', copyId: 'a' }, { type: 'hubLost' })).toEqual({ kind: 'lost', copyId: 'a' });
    expect(copyReducer(running(), { type: 'hubLost' })).toEqual({ kind: 'lost', copyId: 'a' });
    const form: CopyPhase = { kind: 'form' };
    expect(copyReducer(form, { type: 'hubLost' })).toBe(form);
    const done: CopyPhase = { kind: 'finished', result: finished('a') };
    expect(copyReducer(done, { type: 'hubLost' })).toBe(done);
  });

  it('goes back to the form from finished only', () => {
    expect(copyReducer({ kind: 'finished', result: finished('a') }, { type: 'back' })).toEqual({ kind: 'form' });
    expect(copyReducer(running(), { type: 'back' })).toEqual(running());
  });
});

describe('failureText', () => {
  it('gives the error and says that nothing was written', () => {
    expect(failureText({ ...finished('a', 'Failed'), error: 'no such type' })).toBe('The copy failed: no such type. Nothing was written.');
    expect(failureText({ ...finished('a', 'Failed'), error: 'Why?' })).toBe('The copy failed: Why? Nothing was written.');
    expect(failureText(finished('a', 'Failed'))).toBe('The copy failed: Unknown error. Nothing was written.');
    expect(failureText({ ...finished('a', 'Failed'), error: 'x', errorCode: 'NotConnected' })).toBe('A server is no longer connected. Nothing was written.');
  });

  it('does not say so when that is not known', () => {
    expect(failureText({ ...finished('a', 'Failed'), error: 'Look at dbo.t.', errorCode: 'OutcomeUnknown' })).toBe('Look at dbo.t.');
  });
});

describe('progressText', () => {
  it('shows the rows with en-US grouping', () => {
    expect(progressText(12345, null)).toBe('12,345 rows');
    expect(progressText(0, null)).toBe('0 rows');
    expect(progressText(1, null)).toBe('1 row');
  });

  it('adds the estimate', () => {
    expect(progressText(12345, 1000000)).toBe('12,345 of about 1,000,000 rows');
  });
});

describe('progressFraction', () => {
  it('is the share of the estimate', () => {
    expect(progressFraction(250, 1000)).toBe(0.25);
    expect(progressFraction(0, 1000)).toBe(0);
  });

  it('never reaches 1 before the copy has finished', () => {
    expect(progressFraction(1000, 1000)).toBe(0.99);
    expect(progressFraction(5000, 1000)).toBe(0.99);
  });

  it('is null without a usable estimate', () => {
    expect(progressFraction(10, null)).toBeNull();
    expect(progressFraction(10, 0)).toBeNull();
  });
});

describe('formatElapsed', () => {
  it('shows tenths under 10 seconds', () => {
    expect(formatElapsed(3200)).toBe('3.2 s');
    expect(formatElapsed(0)).toBe('0.0 s');
    expect(formatElapsed(9999)).toBe('9.9 s');
  });

  it('shows whole seconds under a minute', () => {
    expect(formatElapsed(42000)).toBe('42 s');
    expect(formatElapsed(10000)).toBe('10 s');
  });

  it('shows minutes and seconds from a minute', () => {
    expect(formatElapsed(125000)).toBe('2:05');
    expect(formatElapsed(60000)).toBe('1:00');
  });
});
