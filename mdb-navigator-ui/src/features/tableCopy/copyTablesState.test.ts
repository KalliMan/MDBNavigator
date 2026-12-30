import { describe, expect, it } from 'vitest';
import type { TableCopyReview, TableCopyReviewColumn } from '../../models/tableCopy/tableCopy';
import type { BatchTableResult, BatchTableReview, TableCopyBatchFinished } from '../../models/tableCopy/tableCopyBatch';
import {
  copyTablesReducer, copyable, resultSummary, reviewLabel, shownView, tableFailureText, type CopyTablesPhase, type ReviewedTables,
} from './copyTablesState';

const result = (table: string, status: BatchTableResult['status'] = 'Completed', changes: Partial<BatchTableResult> = {}): BatchTableResult =>
  ({ table, status, rowsCopied: 0, notes: [], error: null, errorCode: null, ...changes });

const finished = (status: TableCopyBatchFinished['status'], tables: BatchTableResult[], copyId = 'a'): TableCopyBatchFinished =>
  ({ copyId, status, elapsedMs: 42_000, tables });

const progress = (index: number, rowsCopied = 5, copyId = 'a') =>
  ({ type: 'progress' as const, message: { copyId, index, rowsCopied, estimatedRows: 100, elapsedMs: 1200 } });

const tableFinished = (index: number, table: BatchTableResult, copyId = 'a') =>
  ({ type: 'tableFinished' as const, message: { copyId, index, table } });

const tables = ['actor', 'city', 'film'];
const starting: CopyTablesPhase = { kind: 'starting', copyId: 'a', tables };
const running: CopyTablesPhase = {
  kind: 'running', copyId: 'a', tables, results: [result('actor'), null, null], current: { index: 1, rowsCopied: 5, estimatedRows: 100 }, elapsedMs: 1200, stopping: false,
};
const form: CopyTablesPhase = { kind: 'form' };

const review = (changes: Partial<TableCopyReview> = {}): TableCopyReview => ({ columns: [], remarks: [], notInNewTable: null, blocker: null, script: null, ...changes });
const good: BatchTableReview = { table: 'actor', review: review(), error: null };
const blocked: BatchTableReview = { table: 'city', review: review({ blocker: 'The name is taken.' }), error: null };
const failed: BatchTableReview = { table: 'film', review: null, error: 'Not found.' };
const reviewed = (...reviews: BatchTableReview[]): ReviewedTables =>
  ({ form: { sourceSchema: 'public', connectionId: 'c2', databaseName: 'shop', schema: 'dbo', selected: new Set() }, tables: reviews });

describe('copyTablesReducer, the copy', () => {
  it('starts from the form', () => {
    expect(copyTablesReducer(form, { type: 'start', copyId: 'a', tables })).toEqual(starting);
    expect(copyTablesReducer(running, { type: 'start', copyId: 'b', tables })).toBe(running);
  });

  it('goes back to the form when the start request failed', () => {
    expect(copyTablesReducer(starting, { type: 'startFailed' })).toEqual(form);
    expect(copyTablesReducer(running, { type: 'startFailed' })).toBe(running);
  });

  it('runs from the first progress', () => {
    expect(copyTablesReducer(starting, progress(0, 0))).toEqual({
      kind: 'running', copyId: 'a', tables, results: [null, null, null], current: { index: 0, rowsCopied: 0, estimatedRows: 100 }, elapsedMs: 1200, stopping: false,
    });
  });

  it('runs from the first table that is over, which can fail before its rows start', () => {
    const gone = result('actor', 'Failed', { error: 'Not found.' });
    expect(copyTablesReducer(starting, tableFinished(0, gone))).toEqual({
      kind: 'running', copyId: 'a', tables, results: [gone, null, null], current: null, elapsedMs: 0, stopping: false,
    });
  });

  it('files each result under its table and waits for the next', () => {
    const next = copyTablesReducer(running, tableFinished(1, result('city')));
    expect(next).toEqual({ ...running, results: [result('actor'), result('city'), null], current: null });
    expect(copyTablesReducer(next, progress(2))).toMatchObject({ current: { index: 2 } });
  });

  it('keeps stopping until the end', () => {
    const stopping = copyTablesReducer(running, { type: 'stop' });
    expect(stopping).toEqual({ ...running, stopping: true });
    expect(copyTablesReducer(stopping, progress(1, 50))).toMatchObject({ stopping: true });
    expect(copyTablesReducer(form, { type: 'stop' })).toBe(form);
  });

  it('ignores messages of another copy', () => {
    for (const phase of [starting, running, form]) {
      expect(copyTablesReducer(phase, progress(0, 5, 'b'))).toBe(phase);
      expect(copyTablesReducer(phase, tableFinished(0, result('actor'), 'b'))).toBe(phase);
      expect(copyTablesReducer(phase, { type: 'finished', message: finished('Completed', [], 'b') })).toBe(phase);
    }
  });

  it('finishes from starting, running and lost, with the results of the message', () => {
    const message = finished('Failed', [result('actor'), result('city', 'Failed'), result('film')]);
    for (const phase of [starting, running, { kind: 'lost', copyId: 'a' } as const]) {
      expect(copyTablesReducer(phase, { type: 'finished', message })).toEqual({ kind: 'finished', result: message });
    }
    expect(copyTablesReducer(form, { type: 'finished', message })).toBe(form);
  });

  it('is lost when the hub drops, and takes no progress then', () => {
    const lost = { kind: 'lost', copyId: 'a' } as const;
    expect(copyTablesReducer(starting, { type: 'hubLost' })).toEqual(lost);
    expect(copyTablesReducer(running, { type: 'hubLost' })).toEqual(lost);
    expect(copyTablesReducer(form, { type: 'hubLost' })).toBe(form);
    expect(copyTablesReducer(lost, progress(1))).toBe(lost);
  });

  it('goes back to the form from the result', () => {
    expect(copyTablesReducer({ kind: 'finished', result: finished('Failed', []) }, { type: 'back' })).toEqual(form);
    expect(copyTablesReducer(running, { type: 'back' })).toBe(running);
  });
});

describe('copyTablesReducer, the review', () => {
  const reviewing: CopyTablesPhase = { kind: 'reviewing', reviewId: 'r1', done: 0, total: 3 };
  const shown: CopyTablesPhase = { kind: 'review', reviewed: reviewed(good, blocked) };

  it('counts up and then shows the review it waits for', () => {
    expect(copyTablesReducer({ kind: 'form', reviewError: 'x' }, { type: 'review', reviewId: 'r1', total: 3 })).toEqual(reviewing);
    expect(copyTablesReducer(reviewing, { type: 'reviewProgress', reviewId: 'r1', done: 2 })).toEqual({ ...reviewing, done: 2 });
    expect(copyTablesReducer(reviewing, { type: 'reviewProgress', reviewId: 'r0', done: 2 })).toBe(reviewing);
    expect(copyTablesReducer(reviewing, { type: 'reviewed', reviewId: 'r1', reviewed: reviewed(good, blocked) })).toEqual(shown);
    expect(copyTablesReducer(reviewing, { type: 'reviewed', reviewId: 'r0', reviewed: reviewed(good) })).toBe(reviewing);
  });

  it('goes back to the form with the error, and drops both when the form is changed', () => {
    const error: CopyTablesPhase = { kind: 'form', reviewError: 'no' };
    expect(copyTablesReducer(reviewing, { type: 'reviewFailed', reviewId: 'r1', message: 'no' })).toEqual(error);
    expect(copyTablesReducer(reviewing, { type: 'reviewFailed', reviewId: 'r0', message: 'no' })).toBe(reviewing);
    expect(copyTablesReducer(reviewing, { type: 'edited' })).toEqual(form);
    expect(copyTablesReducer(error, { type: 'edited' })).toEqual(form);
    expect(copyTablesReducer(form, { type: 'edited' })).toBe(form);
  });

  it('starts the copy only when a table can be copied', () => {
    expect(copyTablesReducer(shown, { type: 'start', copyId: 'a', tables: ['actor'] }))
      .toEqual({ kind: 'starting', copyId: 'a', tables: ['actor'], reviewed: reviewed(good, blocked) });
    const none: CopyTablesPhase = { kind: 'review', reviewed: reviewed(blocked, failed) };
    expect(copyTablesReducer(none, { type: 'start', copyId: 'a', tables: [] })).toBe(none);
  });

  it('comes back when the start failed, and goes back to the form', () => {
    const started = copyTablesReducer(shown, { type: 'start', copyId: 'a', tables: ['actor'] });
    expect(copyTablesReducer(started, { type: 'startFailed' })).toEqual(shown);
    expect(copyTablesReducer(shown, { type: 'back' })).toEqual(form);
  });

  it('is a view of its own', () => {
    expect([form, reviewing, starting].map(shownView)).toEqual(['form', 'form', 'form']);
    expect([shown, { ...starting, reviewed: reviewed(good) }].map(shownView)).toEqual(['review', 'review']);
    expect(shownView(running)).toBeNull();
  });
});

describe('a reviewed table', () => {
  const column = (name: string, changes: Partial<TableCopyReviewColumn> = {}): TableCopyReviewColumn =>
    ({ name, sourceType: 'int', targetName: name, targetType: 'int', remarks: [], canStop: null, ...changes });
  const loss = { weight: 'Loss' as const, text: 'Lost.' };

  it('can be copied when nothing blocks it', () => {
    expect([good, blocked, failed].map(copyable)).toEqual([true, false, false]);
  });

  it('has a label for what matters most', () => {
    const label = (changes: Partial<TableCopyReview>) => reviewLabel({ table: 't', review: review(changes), error: null });
    expect(reviewLabel(failed)).toEqual({ text: 'Review failed', tone: 'danger' });
    expect(reviewLabel(blocked)).toEqual({ text: "Can't be copied", tone: 'danger' });
    expect(label({ columns: [column('a'), column('b', { remarks: [loss, loss] })] })).toEqual({ text: '1 column with a loss', tone: 'warning' });
    // Left out: more than a loss, whatever its remark weighs.
    expect(label({ columns: [column('a', { targetName: null, targetType: null }), column('b', { remarks: [loss] })] }).text).toBe('2 columns with a loss');
    expect(label({ columns: [column('a')], remarks: [loss] })).toEqual({ text: 'With a loss', tone: 'warning' });
    expect(label({ columns: [column('a', { remarks: [{ weight: 'Fact', text: 'A note.' }], canStop: 'If odd.' })] })).toEqual({ text: 'No losses', tone: 'muted' });
  });
});

describe('resultSummary', () => {
  const many = (copied: number, other: BatchTableResult['status'], total = 12, rows = 1000) =>
    Array.from({ length: total }, (_, i) => result(`t${i}`, i < copied ? 'Completed' : other, { rowsCopied: rows }));

  it('says how many tables and rows were copied', () => {
    expect(resultSummary(finished('Completed', many(12, 'Failed')))).toBe('Copied 12 tables, 12,000 rows, in 42 s.');
    expect(resultSummary(finished('Completed', many(1, 'Failed', 1, 1)))).toBe('Copied 1 table, 1 row, in 42 s.');
  });

  it('counts only the rows that stayed', () => {
    expect(resultSummary(finished('Failed', many(10, 'Failed')))).toBe('Copied 10 of 12 tables, 10,000 rows, in 42 s.');
    expect(resultSummary(finished('Failed', many(0, 'Failed')))).toBe('None of the 12 tables was copied.');
    expect(resultSummary(finished('Failed', many(0, 'Failed', 1)))).toBe('The table was not copied.');
  });

  it('says what stays after Stop', () => {
    expect(resultSummary(finished('Cancelled', many(3, 'NotStarted')))).toBe('Stopped. 3 of 12 tables were copied and stay.');
    expect(resultSummary(finished('Cancelled', many(1, 'NotStarted')))).toBe('Stopped. 1 of 12 tables was copied and stays.');
    expect(resultSummary(finished('Cancelled', many(0, 'NotStarted')))).toBe('Stopped. Nothing was copied.');
  });
});

it('tableFailureText says what became of a table that was not copied', () => {
  expect(tableFailureText(result('t', 'NotStarted'))).toBe('Not started.');
  expect(tableFailureText(result('t', 'Cancelled'))).toBe('Stopped. Nothing of it was written.');
  expect(tableFailureText(result('t', 'Failed', { error: 'It already exists' }))).toBe('It already exists. Nothing of it was written.');
  expect(tableFailureText(result('t', 'Failed'))).toBe('Unknown error. Nothing of it was written.');
  expect(tableFailureText(result('t', 'Failed', { error: 'x', errorCode: 'NotConnected' }))).toBe('A server is no longer connected. Nothing of it was written.');
  expect(tableFailureText(result('t', 'Failed', { error: 'Look at t.', errorCode: 'OutcomeUnknown' }))).toBe('Look at t.');
});
