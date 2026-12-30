import { describe, expect, it } from 'vitest';
import type { TableCopyReview, TableCopyReviewColumn } from '../../models/tableCopy/tableCopy';
import type { BatchTableResult, BatchTableReview, TableCopyBatchFinished } from '../../models/tableCopy/tableCopyBatch';
import {
  copyTablesReducer, copyable, reviewLabel, shownView, type CopyTablesEvent, type CopyTablesPhase, type ReviewedTables,
} from './copyTablesState';
import type { CopyTablesForm } from './copyTablesForm';

const result = (table: string, status: BatchTableResult['status'] = 'Completed', changes: Partial<BatchTableResult> = {}): BatchTableResult =>
  ({ table, status, rowsCopied: 0, notes: [], error: null, errorCode: null, ...changes });

const finished = (status: TableCopyBatchFinished['status'], tables: BatchTableResult[], copyId = 'a'): TableCopyBatchFinished =>
  ({ copyId, status, elapsedMs: 42_000, tables, error: null, errorCode: null, oldRows: null });

const progress = (index: number, rowsCopied = 5, copyId = 'a') =>
  ({ type: 'progress' as const, message: { copyId, step: 'Copying' as const, index, rowsCopied, estimatedRows: 100, elapsedMs: 1200 } });

const tableFinished = (index: number, table: BatchTableResult, copyId = 'a') =>
  ({ type: 'tableFinished' as const, message: { copyId, index, table } });

const tables = ['actor', 'city', 'film'];
const sent = { mode: 'Create' as const, leftOut: [] };
const start = (copyId: string, names: string[], mode: CopyTablesForm['mode'] = 'Create'): CopyTablesEvent =>
  ({ type: 'start', copyId, mode, tables: names });
const starting: CopyTablesPhase = { kind: 'starting', copyId: 'a', ...sent, tables };
const running: CopyTablesPhase = {
  kind: 'running', copyId: 'a', ...sent, tables, results: [result('actor'), null, null], step: 'Copying',
  current: { index: 1, rowsCopied: 5, estimatedRows: 100 }, elapsedMs: 1200, stopping: false,
};
const form: CopyTablesPhase = { kind: 'form' };

const review = (changes: Partial<TableCopyReview> = {}): TableCopyReview => ({ columns: [], remarks: [], notInNewTable: null, blocker: null, script: null, ...changes });
const good: BatchTableReview = { table: 'actor', review: review(), error: null };
const blocked: BatchTableReview = { table: 'city', review: review({ blocker: 'The name is taken.' }), error: null };
const failed: BatchTableReview = { table: 'film', review: null, error: 'Not found.' };
const reviewed = (...reviews: BatchTableReview[]): ReviewedTables =>
  ({ form: copyForm('Create'), tables: reviews });
function copyForm(mode: CopyTablesForm['mode']): CopyTablesForm {
  return { sourceSchema: 'public', connectionId: 'c2', databaseName: 'shop', schema: 'dbo', selected: new Set(), mode };
}

describe('copyTablesReducer, the copy', () => {
  it('starts from the form', () => {
    expect(copyTablesReducer(form, start('a', tables))).toEqual(starting);
    expect(copyTablesReducer(running, start('b', tables))).toBe(running);
  });

  it('goes back to the form when the start request failed', () => {
    expect(copyTablesReducer(starting, { type: 'startFailed' })).toEqual(form);
    expect(copyTablesReducer(running, { type: 'startFailed' })).toBe(running);
  });

  it('runs from the first progress', () => {
    expect(copyTablesReducer(starting, progress(0, 0))).toEqual({
      kind: 'running', copyId: 'a', ...sent, tables, results: [null, null, null], step: 'Copying',
      current: { index: 0, rowsCopied: 0, estimatedRows: 100 }, elapsedMs: 1200, stopping: false,
    });
  });

  it('runs from the first table that is over, which can fail before its rows start', () => {
    const gone = result('actor', 'Failed', { error: 'Not found.' });
    expect(copyTablesReducer(starting, tableFinished(0, gone))).toEqual({
      kind: 'running', copyId: 'a', ...sent, tables, results: [gone, null, null], step: 'Copying', current: null, elapsedMs: 0, stopping: false,
    });
  });

  it('files each result under its table and waits for the next', () => {
    const next = copyTablesReducer(running, tableFinished(1, result('city')));
    expect(next).toEqual({ ...running, results: [result('actor'), result('city'), null], current: null });
    expect(copyTablesReducer(next, progress(2))).toMatchObject({ current: { index: 2 } });
  });

  it('takes the step from each progress message', () => {
    const emptying = { type: 'progress' as const, message: { ...progress(0, 0).message, step: 'Emptying' as const } };
    expect(copyTablesReducer(running, emptying)).toMatchObject({ step: 'Emptying' });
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
    for (const phase of [starting, running, { kind: 'lost', copyId: 'a', ...sent } as const]) {
      expect(copyTablesReducer(phase, { type: 'finished', message })).toEqual({ kind: 'finished', ...sent, result: message });
    }
    expect(copyTablesReducer(form, { type: 'finished', message })).toBe(form);
  });

  it('is lost when the hub drops, and takes no progress then', () => {
    const lost = { kind: 'lost', copyId: 'a', ...sent } as const;
    expect(copyTablesReducer(starting, { type: 'hubLost' })).toEqual(lost);
    expect(copyTablesReducer(running, { type: 'hubLost' })).toEqual(lost);
    expect(copyTablesReducer(form, { type: 'hubLost' })).toBe(form);
    expect(copyTablesReducer(lost, progress(1))).toBe(lost);
  });

  it('goes back to the form from the result', () => {
    expect(copyTablesReducer({ kind: 'finished', ...sent, result: finished('Failed', []) }, { type: 'back' })).toEqual(form);
    expect(copyTablesReducer(running, { type: 'back' })).toBe(running);
  });
});

describe('copyTablesReducer, the review', () => {
  const reviewing: CopyTablesPhase = { kind: 'reviewing', reviewId: 'r1', done: 0, total: 3 };
  const shown: CopyTablesPhase = { kind: 'review', reviewed: reviewed(good, blocked) };

  it('counts up and then shows the review it waits for', () => {
    expect(copyTablesReducer({ kind: 'form', error: 'x' }, { type: 'review', reviewId: 'r1', total: 3 })).toEqual(reviewing);
    expect(copyTablesReducer(reviewing, { type: 'reviewProgress', reviewId: 'r1', done: 2 })).toEqual({ ...reviewing, done: 2 });
    expect(copyTablesReducer(reviewing, { type: 'reviewProgress', reviewId: 'r0', done: 2 })).toBe(reviewing);
    expect(copyTablesReducer(reviewing, { type: 'reviewed', reviewId: 'r1', reviewed: reviewed(good, blocked) })).toEqual(shown);
    expect(copyTablesReducer(reviewing, { type: 'reviewed', reviewId: 'r0', reviewed: reviewed(good) })).toBe(reviewing);
  });

  it('goes back to the form with the error, and drops both when the form is changed', () => {
    const error: CopyTablesPhase = { kind: 'form', error: 'no' };
    expect(copyTablesReducer(reviewing, { type: 'reviewFailed', reviewId: 'r1', message: 'no' })).toEqual(error);
    expect(copyTablesReducer(reviewing, { type: 'reviewFailed', reviewId: 'r0', message: 'no' })).toBe(reviewing);
    expect(copyTablesReducer(reviewing, { type: 'edited' })).toEqual(form);
    expect(copyTablesReducer(error, { type: 'edited' })).toEqual(form);
    expect(copyTablesReducer(form, { type: 'edited' })).toBe(form);
  });

  it('starts the copy only when a table can be copied', () => {
    expect(copyTablesReducer(shown, start('a', ['actor'])))
      .toEqual({
        kind: 'starting', copyId: 'a', mode: 'Create', leftOut: [{ table: 'city', reason: 'The name is taken.' }], tables: ['actor'],
        reviewed: reviewed(good, blocked),
      });
    const none: CopyTablesPhase = { kind: 'review', reviewed: reviewed(blocked, failed) };
    expect(copyTablesReducer(none, start('a', []))).toBe(none);
  });

  it('comes back when the start failed, and goes back to the form', () => {
    const started = copyTablesReducer(shown, start('a', ['actor']));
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

describe('copyTablesReducer, the check and the question', () => {
  const replace = copyForm('Replace');
  const names = ['actor', 'city'];
  const check: CopyTablesEvent = { type: 'check', checkId: 'k1', form: replace, tables: names };
  const checking: CopyTablesPhase = { kind: 'checking', checkId: 'k1', form: replace, tables: names };
  const confirm: CopyTablesPhase = { kind: 'confirm', form: replace, tables: names };
  const review2: ReviewedTables = { form: replace, tables: [good, blocked] };
  const shown: CopyTablesPhase = { kind: 'review', reviewed: review2 };
  const fromReview: CopyTablesPhase = { kind: 'checking', checkId: 'k1', form: replace, tables: ['actor'], reviewed: review2 };

  it('asks only after the check it waits for', () => {
    expect(copyTablesReducer(form, check)).toEqual(checking);
    expect(copyTablesReducer(checking, { type: 'checked', checkId: 'k1' })).toEqual(confirm);
    expect(copyTablesReducer(checking, { type: 'checked', checkId: 'k0' })).toBe(checking);
    expect(copyTablesReducer(checking, { type: 'checkFailed', checkId: 'k0', message: 'no' })).toBe(checking);
  });

  it('returns a refusal to the form or the review', () => {
    const refused: CopyTablesEvent = { type: 'checkFailed', checkId: 'k1', message: 'no' };
    expect(copyTablesReducer(checking, refused)).toEqual({ kind: 'form', error: 'no' });
    expect(copyTablesReducer(fromReview, refused)).toEqual({ kind: 'review', reviewed: review2, error: 'no' });
    expect(copyTablesReducer({ kind: 'review', reviewed: review2, error: 'no' }, check)).toEqual({ ...checking, reviewed: review2 });
    expect(copyTablesReducer({ kind: 'form', error: 'no' }, check)).toEqual(checking);
    expect(copyTablesReducer({ kind: 'review', reviewed: review2, error: 'no' }, { type: 'back' })).toEqual(form);
  });

  it('takes no answer after the form was changed or Back', () => {
    const answers: CopyTablesEvent[] = [{ type: 'checked', checkId: 'k1' }, { type: 'checkFailed', checkId: 'k1', message: 'no' }];
    const edited = copyTablesReducer(checking, { type: 'edited' });
    const back = copyTablesReducer(fromReview, { type: 'back' });
    for (const phase of [edited, back]) {
      expect(phase).toEqual(form);
      answers.forEach(answer => expect(copyTablesReducer(phase, answer)).toBe(phase));
    }
  });

  it('never starts a Replace without the question', () => {
    for (const phase of [form, shown, checking, fromReview, running, starting]) {
      expect(copyTablesReducer(phase, start('b', names, 'Replace'))).toBe(phase);
    }
    // Not even when the event names another mode than the review was made for.
    expect(copyTablesReducer(shown, start('b', names, 'Append'))).toBe(shown);
    expect(copyTablesReducer(checking, start('b', names))).toBe(checking);
  });

  it('starts what was checked, and comes back to the question when the start failed', () => {
    const started = copyTablesReducer(confirm, start('a', ['other'], 'Replace'));
    expect(started).toEqual({
      kind: 'starting', copyId: 'a', mode: 'Replace', leftOut: [], tables: names, confirm: { form: replace, tables: names },
    });
    expect(shownView(started)).toBe('confirm');
    expect(copyTablesReducer(started, { type: 'startFailed' })).toEqual(confirm);
    expect(copyTablesReducer(started, start('b', names, 'Replace'))).toBe(started);
  });

  it('goes back from the question to where it was asked', () => {
    expect(copyTablesReducer(confirm, { type: 'back' })).toEqual(form);
    expect(copyTablesReducer({ ...confirm, reviewed: review2 }, { type: 'back' })).toEqual(shown);
  });

  it('keeps the mode and the left out tables when the hub is lost and when it finishes', () => {
    const started = copyTablesReducer(copyTablesReducer(fromReview, { type: 'checked', checkId: 'k1' }), start('a', [], 'Replace'));
    const kept = { mode: 'Replace', leftOut: [{ table: 'city', reason: 'The name is taken.' }] };
    const lost = copyTablesReducer(started, { type: 'hubLost' });
    expect(lost).toEqual({ kind: 'lost', copyId: 'a', ...kept });
    expect(copyTablesReducer(lost, { type: 'finished', message: finished('Completed', []) })).toMatchObject({ kind: 'finished', ...kept });
  });

  it('keeps the view it was asked from', () => {
    expect([checking, fromReview, confirm].map(shownView)).toEqual(['form', 'review', 'confirm']);
  });
});
