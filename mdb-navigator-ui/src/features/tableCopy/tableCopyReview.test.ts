import { AxiosError, AxiosHeaders, type AxiosResponse } from 'axios';
import { describe, expect, it } from 'vitest';
import type { TableCopyReview, TableCopyReviewColumn } from '../../models/tableCopy/tableCopy';
import { reviewEnd, reviewErrorText, reviewRows, summaryText, tableLines } from './tableCopyReview';

const column = (name: string, overrides: Partial<TableCopyReviewColumn> = {}): TableCopyReviewColumn => ({
  name, sourceType: 'integer', targetName: name, targetType: 'int', remarks: [], canStop: null, ...overrides,
});

const review = (overrides: Partial<TableCopyReview> = {}): TableCopyReview => ({
  columns: [], remarks: [], notInNewTable: null, blocker: null, script: null, ...overrides,
});

const notCopied = column('area', {
  targetName: null, targetType: null, remarks: [{ weight: 'Loss', text: 'Not copied: the target has no column of that name.' }],
});

describe('reviewRows', () => {
  it('keeps the order and gives each column its target', () => {
    expect(reviewRows(review({ columns: [column('id'), column('Name', { targetName: 'name', targetType: 'nvarchar(20)' })] }))).toEqual([
      { name: 'id', sourceType: 'integer', target: { name: 'id', type: 'int' }, lines: [] },
      { name: 'Name', sourceType: 'integer', target: { name: 'name', type: 'nvarchar(20)' }, lines: [] },
    ]);
  });

  it('has no target for a column that is not copied, and says why', () => {
    expect(reviewRows(review({ columns: [notCopied] }))).toEqual([{
      name: 'area', sourceType: 'integer', target: null,
      lines: [{ kind: 'Loss', text: 'Not copied: the target has no column of that name.' }],
    }]);
  });

  it('keeps the weights and puts what can stop the copy last', () => {
    const [row] = reviewRows(review({ columns: [column('n', {
      remarks: [{ weight: 'Fact', text: 'a' }, { weight: 'Loss', text: 'b' }, { weight: 'Blocks', text: 'c' }],
      canStop: 'The copy stops if a number is NaN.',
    })] }));
    expect(row.lines).toEqual([
      { kind: 'Fact', text: 'a' }, { kind: 'Loss', text: 'b' }, { kind: 'Blocks', text: 'c' },
      { kind: 'Stops', text: 'The copy stops if a number is NaN.' },
    ]);
  });
});

describe('tableLines', () => {
  it("leaves out the blocker, which has a place of its own, and keeps the table's other remarks", () => {
    expect(tableLines(review({
      remarks: [{ weight: 'Loss', text: 'No key.' }, { weight: 'Blocks', text: 'It exists.' }, { weight: 'Blocks', text: 'Too many columns.' }],
      blocker: 'It exists.',
    }))).toEqual([{ kind: 'Loss', text: 'No key.' }, { kind: 'Blocks', text: 'Too many columns.' }]);
  });

  it("keeps a plain fact that reads like the blocker", () => {
    expect(tableLines(review({
      remarks: [{ weight: 'Fact', text: 'It exists.' }, { weight: 'Blocks', text: 'It exists.' }],
      blocker: 'It exists.',
    }))).toEqual([{ kind: 'Fact', text: 'It exists.' }]);
  });

  it('is not touched by a blocker of a column', () => {
    expect(tableLines(review({ remarks: [{ weight: 'Fact', text: 'x' }], blocker: 'Column a: x' }))).toEqual([{ kind: 'Fact', text: 'x' }]);
  });
});

describe('summaryText', () => {
  const text = (...columns: TableCopyReviewColumn[]) => summaryText(reviewRows(review({ columns })));

  const loss = { remarks: [{ weight: 'Loss' as const, text: 'x' }] };

  it('counts the columns by what is to be decided about them', () => {
    expect(text(
      column('a'), notCopied, column('b', { canStop: 'x' }), column('c', { ...loss, canStop: 'x' }),
      column('d', { remarks: [{ weight: 'Blocks', text: 'x' }] }),
    )).toBe('5 columns: 1 with a problem, 1 not copied, 1 with a loss, 2 with values that could stop the copy.');
  });

  it('leaves out what there is none of, and plain notes', () => {
    expect(text(column('a'))).toBe('1 column.');
    expect(text(column('a'), column('b', { remarks: [{ weight: 'Fact', text: 'x' }] }))).toBe('2 columns.');
    // The loss of a column that isn't copied is that it isn't copied.
    expect(text(column('a'), notCopied)).toBe('2 columns: 1 not copied.');
    expect(text(...Array.from({ length: 1200 }, (_, i) => column(`c${i}`, loss)))).toBe('1,200 columns: 1,200 with a loss.');
  });
});

describe('reviewErrorText', () => {
  const answered = (status: number, data: unknown) => {
    const config = { headers: new AxiosHeaders() };
    return new AxiosError('Request failed', undefined, config, null, { status, data, statusText: '', headers: {}, config } as AxiosResponse);
  };

  it("gives the server's own text", () => {
    expect(reviewErrorText(answered(404, { message: 'Table public.t was not found.' })))
      .toBe("Couldn't review the copy. Table public.t was not found.");
  });

  it('says that a connection is gone', () => {
    expect(reviewErrorText(answered(400, { message: 'Not Connected! Please reconnect.', code: 'NotConnected', connectionId: 'c1' })))
      .toBe("Couldn't review the copy. A server is no longer connected. Reconnect to it, then try again.");
  });

  it('says that no answer came', () => {
    expect(reviewErrorText(new AxiosError('timeout', AxiosError.ECONNABORTED)))
      .toBe("Couldn't review the copy. The server did not respond in time.");
    expect(reviewErrorText(new AxiosError('Network Error', AxiosError.ERR_NETWORK)))
      .toBe("Couldn't review the copy. Network error: cannot connect to the server.");
  });
});

describe('reviewEnd', () => {
  it('ends with Copy for a signed-in user, without a word about the demo', () => {
    expect(reviewEnd(false, 'create table')).toEqual({ canCopy: true, notice: null });
    expect(reviewEnd(false, null)).toEqual({ canCopy: true, notice: null });
  });

  it('has no Copy for a demo guest, and says why', () => {
    expect(reviewEnd(true, 'create table')).toEqual({
      canCopy: false,
      notice: 'Copying is off in the demo, whose databases are read-only. Open as script shows the statement that would make the table.',
    });
  });

  it('does not name a script that is not there', () => {
    expect(reviewEnd(true, null)).toEqual({ canCopy: false, notice: 'Copying is off in the demo, whose databases are read-only.' });
  });
});
