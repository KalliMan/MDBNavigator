import { describe, expect, it } from 'vitest';
import type { BatchTableResult, TableCopyBatchFinished } from '../../models/tableCopy/tableCopyBatch';
import { copyReport, failureText } from './copyTablesReport';

const result = (table: string, status: BatchTableResult['status'] = 'Completed', changes: Partial<BatchTableResult> = {}): BatchTableResult =>
  ({ table, status, rowsCopied: 0, notes: [], error: null, errorCode: null, ...changes });

const finished = (
  status: TableCopyBatchFinished['status'], tables: BatchTableResult[], changes: Partial<TableCopyBatchFinished> = {},
): TableCopyBatchFinished =>
  ({ copyId: 'a', status, elapsedMs: 42_000, tables, error: null, errorCode: null, oldRows: null, ...changes });

const many = (copied: number, other: BatchTableResult['status'], total = 6, rows = 100) =>
  Array.from({ length: total }, (_, i) => result(`t${i}`, i < copied ? 'Completed' : other, { rowsCopied: i < copied ? rows : 0 }));

const texts = (lines: { table: string; text: string }[]) => lines.map(line => `${line.table}: ${line.text}`);

describe('copyReport, all done', () => {
  it('says what each mode did', () => {
    const tables = [result('a', 'Completed', { rowsCopied: 200 }), result('b', 'Completed', { rowsCopied: 1, notes: ['A note.'] })];
    const created = copyReport(finished('Completed', tables), 'Create', []);
    expect(created).toMatchObject({ tone: 'success', summary: 'Copied 2 tables, 201 rows, in 42 s.', notDone: [], deleted: null });
    expect(texts(created.done)).toEqual(['a: New table, 200 rows copied.', 'b: New table, 1 row copied.']);
    expect(created.done[1].notes).toEqual(['A note.']);
    expect(texts(copyReport(finished('Completed', tables), 'Append', []).done)).toEqual(['a: 200 rows added.', 'b: 1 row added.']);
    const replaced = copyReport(finished('Completed', tables, { oldRows: 'Deleted' }), 'Replace', []);
    expect(replaced).toMatchObject({ tone: 'success', deleted: 'The old rows of 2 tables were deleted.' });
    expect(replaced.summary).toBe('Copied 2 tables, 201 rows, in 42 s.');
    expect(texts(replaced.done)).toEqual(['a: 200 rows copied.', 'b: 1 row copied.']);
  });

  it('counts one table and one row', () => {
    const report = copyReport(finished('Completed', many(1, 'Failed', 1, 1), { oldRows: 'Deleted' }), 'Replace', []);
    expect(report.summary).toBe('Copied 1 table, 1 row, in 42 s.');
    expect(report.deleted).toBe('The old rows of 1 table were deleted.');
  });
});

describe('copyReport, not all done', () => {
  it('says which tables are empty after a failure behind a deletion', () => {
    const tables = [result('actor', 'Completed', { rowsCopied: 200 }), result('film', 'Failed', { error: 'Too long' })];
    const report = copyReport(finished('Failed', tables, { oldRows: 'Deleted' }), 'Replace', []);
    expect(report.tone).toBe('error');
    expect(report.summary).toBe('Copied 1 of 2 tables, 200 rows, in 42 s. 1 table is empty now.');
    expect(report.notDone).toEqual([{ table: 'film', text: 'Too long. Nothing of it was written. It is empty now.', tone: 'danger', notes: [] }]);
  });

  it('says that nothing was deleted after an early Stop, and what is empty after a late one', () => {
    const early = copyReport(finished('Cancelled', many(0, 'NotStarted'), { oldRows: 'Kept' }), 'Replace', []);
    expect(early).toMatchObject({ tone: 'info', summary: 'Stopped. Nothing was copied. Nothing was deleted.', deleted: null });
    expect(early.notDone[0].text).toBe('Not started.');

    const tables = [...many(3, 'NotStarted', 3), result('film', 'Cancelled'), result('film_actor', 'NotStarted')];
    const late = copyReport(finished('Cancelled', tables, { oldRows: 'Deleted' }), 'Replace', []);
    expect(late.tone).toBe('info');
    expect(late.summary).toBe('Stopped. 3 of 5 tables were copied and stay. 2 tables are empty now.');
    expect(texts(late.notDone)).toEqual([
      'film: Stopped. Nothing of it was written. It is empty now.', 'film_actor: Not started. It is empty now.',
    ]);
    expect(late.deleted).toBe('The old rows of 5 tables were deleted.');
    expect(late.done).toHaveLength(3);
  });

  it('gives the reason of a refused copy', () => {
    const tables = [result('actor', 'NotStarted'), result('film', 'Failed', { error: 'No column in common.' })];
    const error = "The rows of film can't be replaced, so nothing was deleted.";
    const report = copyReport(finished('Failed', tables, { error, oldRows: 'Kept' }), 'Replace', []);
    expect(report.summary).toBe(`None of the 2 tables was copied. ${error}`);
    expect(texts(report.notDone)).toEqual(['film: No column in common. Nothing of it was written.', 'actor: Not started.']);
    expect(report.done).toEqual([]);
  });

  it('calls no table empty when the outcome is unknown', () => {
    const unknown = copyReport(
      finished('Failed', many(0, 'NotStarted', 2), { error: "It isn't known.", errorCode: 'OutcomeUnknown', oldRows: 'Unknown' }), 'Replace', [],
    );
    expect(unknown.summary).toBe("None of the 2 tables was copied. It isn't known.");
    expect(unknown.deleted).toBeNull();

    const one = copyReport(
      finished('Failed', [result('film', 'Failed', { error: 'Look at film.', errorCode: 'OutcomeUnknown' })], { oldRows: 'Deleted' }), 'Replace', [],
    );
    expect(one.summary).not.toContain('empty');
    expect(one.notDone[0].text).toBe('Look at film.');
  });

  it('lists the tables that the review left out, which are never empty', () => {
    const report = copyReport(
      finished('Completed', many(5, 'Failed', 5), { oldRows: 'Deleted' }), 'Replace', [{ table: 'geo', reason: 'No type fits' }],
    );
    expect(report.tone).toBe('info');
    expect(report.summary).toBe('Copied 5 of 6 tables, 500 rows, in 42 s.');
    expect(texts(report.notDone)).toEqual(['geo: Left out by the review: No type fits.']);
    expect(report.deleted).toBe('The old rows of 5 tables were deleted.');

    const failed = copyReport(finished('Failed', many(1, 'Failed', 2)), 'Append', [{ table: 'geo', reason: 'No.' }]);
    expect(failed.tone).toBe('error');
    expect(failed.summary).toBe('Copied 1 of 3 tables, 100 rows, in 42 s.');
  });

  it('keeps the texts of a copy that failed or was stopped', () => {
    const summary = (status: TableCopyBatchFinished['status'], tables: BatchTableResult[]) => copyReport(finished(status, tables), 'Create', []).summary;
    expect(summary('Failed', many(0, 'Failed', 12))).toBe('None of the 12 tables was copied.');
    expect(summary('Failed', many(0, 'Failed', 1))).toBe('The table was not copied.');
    expect(summary('Cancelled', many(1, 'NotStarted', 12))).toBe('Stopped. 1 of 12 tables was copied and stays.');
  });
});

it('failureText says what became of a table that was not copied', () => {
  expect(failureText(result('t', 'NotStarted'))).toBe('Not started.');
  expect(failureText(result('t', 'Cancelled'))).toBe('Stopped. Nothing of it was written.');
  expect(failureText(result('t', 'Failed', { error: 'It already exists' }))).toBe('It already exists. Nothing of it was written.');
  expect(failureText(result('t', 'Failed'))).toBe('Unknown error. Nothing of it was written.');
  expect(failureText(result('t', 'Failed', { error: 'x', errorCode: 'NotConnected' }))).toBe('A server is no longer connected. Nothing of it was written.');
  expect(failureText(result('t', 'Failed', { error: 'Look at t.', errorCode: 'OutcomeUnknown' }))).toBe('Look at t.');
});
