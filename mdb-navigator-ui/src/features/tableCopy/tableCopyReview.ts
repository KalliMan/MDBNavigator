import { AxiosError } from 'axios';
import type { TableCopyRemark, TableCopyRemarkWeight, TableCopyReview } from '../../models/tableCopy/tableCopy';
import { NOT_CONNECTED_CODE } from '../../services/connectionExpiry';
import { getErrorMessage } from '../../utils/errorMessage';

// What the review step of the Copy Table dialog shows. Pure helpers, so the rules have unit tests.

// A remark's weight, or Stops: values of this column can stop the copy.
export type ReviewLineKind = TableCopyRemarkWeight | 'Stops';

export interface ReviewLine {
  kind: ReviewLineKind;
  text: string;
}

export interface ReviewRow {
  name: string;
  sourceType: string;
  // null: the column isn't copied; the first line says why.
  target: { name: string; type: string } | null;
  lines: ReviewLine[];
}

const toLine = (remark: TableCopyRemark): ReviewLine => ({ kind: remark.weight, text: remark.text });

// One row for each column, in the server's order: the source's, and those that the source leaves out last.
export function reviewRows(review: TableCopyReview): ReviewRow[] {
  return review.columns.map(column => ({
    name: column.name,
    sourceType: column.sourceType,
    target: column.targetName === null ? null : { name: column.targetName, type: column.targetType ?? '' },
    lines: [
      ...column.remarks.map(toLine),
      ...(column.canStop === null ? [] : [{ kind: 'Stops' as const, text: column.canStop }]),
    ],
  }));
}

// What the review says of the whole table, without the blocker: that has a place of its own above. A blocker of a column has the
// column's name in front, so it is none of these and stays in its row too.
export function tableLines(review: TableCopyReview): ReviewLine[] {
  return review.remarks.filter(remark => remark.weight !== 'Blocks' || remark.text !== review.blocker).map(toLine);
}

// "13 columns: 1 not copied, 3 with a loss, 10 with values that could stop the copy.": with many columns their remarks are below
// the edge of the table. Plain notes aren't counted, they need no decision.
export function summaryText(rows: ReviewRow[]): string {
  const count = (test: (row: ReviewRow) => boolean) => rows.filter(test).length;
  const has = (row: ReviewRow, kind: ReviewLineKind) => row.target !== null && row.lines.some(line => line.kind === kind);
  const parts = ([
    [count(row => has(row, 'Blocks')), 'with a problem'],
    [count(row => row.target === null), 'not copied'],
    [count(row => has(row, 'Loss')), 'with a loss'],
    [count(row => has(row, 'Stops')), 'with values that could stop the copy'],
  ] as [number, string][]).filter(([n]) => n > 0).map(([n, what]) => `${n.toLocaleString('en-US')} ${what}`);
  const columns = `${rows.length.toLocaleString('en-US')} ${rows.length === 1 ? 'column' : 'columns'}`;
  return parts.length === 0 ? `${columns}.` : `${columns}: ${parts.join(', ')}.`;
}

// What the form says when the review could not be made. The request is quiet (no toast), so this is the only place.
export function reviewErrorText(error: unknown): string {
  return `Couldn't review the copy. ${reasonOf(error)}`;
}

// Why a quiet request of a dialog failed, in a sentence. The Convert to… dialog's requests fail for the same reasons.
export function reasonOf(error: unknown): string {
  if (error instanceof AxiosError) {
    if (error.code === AxiosError.ECONNABORTED || error.code === AxiosError.ETIMEDOUT) {
      return 'The server did not respond in time.';
    }
    if (!error.response) {
      return 'Network error: cannot connect to the server.';
    }
    const data: unknown = error.response.data;
    if (typeof data === 'object' && data !== null && (data as { code?: unknown }).code === NOT_CONNECTED_CODE) {
      // The API layer told the banner behind the dialog, which reconnects by itself or offers to.
      return 'A server is no longer connected. Reconnect to it, then try again.';
    }
  }
  return getErrorMessage(error);
}

// What the review ends with. A demo guest gets no Copy (the API answers 403 to one) and is told why, in the words of Import CSV.
export function reviewEnd(isGuest: boolean, script: string | null): { canCopy: boolean; notice: string | null } {
  if (!isGuest) {
    return { canCopy: true, notice: null };
  }
  const off = 'Copying is off in the demo, whose databases are read-only.';
  return { canCopy: false, notice: script === null ? off : `${off} Open as script shows the statement that would make the table.` };
}
