import type {
  BatchCopyMode, BatchTableResult, TableCopyBatchFinished,
} from '../../models/tableCopy/tableCopyBatch';
import { tablesText } from './copyTablesState';
import { formatElapsed, progressText, sentence } from './tableCopyState';

// What the dialog says about a copy of several tables that is over. Pure, so the texts have unit tests.

// A table that the review left out, so it was never sent.
export interface LeftOutTable {
  table: string;
  reason: string;
}

export interface ReportLine {
  table: string;
  text: string;
  tone: 'muted' | 'danger';
  notes: string[];
}

export interface CopyReport {
  tone: 'success' | 'info' | 'error';
  summary: string;
  notDone: ReportLine[];
  // Said first under "Done": the deletion is a step of its own. null when nothing was deleted, or it isn't known.
  deleted: string | null;
  done: ReportLine[];
}

export function copyReport(result: TableCopyBatchFinished, mode: BatchCopyMode, leftOut: LeftOutTable[]): CopyReport {
  const copied = result.tables.filter(t => t.status === 'Completed');
  const notCopied = [
    ...result.tables.filter(t => t.status === 'Failed' || t.status === 'Cancelled'),
    ...result.tables.filter(t => t.status === 'NotStarted'),
  ];
  const isDeleted = result.oldRows === 'Deleted';
  // Where it isn't known what became of the rows, the table is never called empty.
  const isEmpty = (t: BatchTableResult) => isDeleted && t.errorCode !== 'OutcomeUnknown';

  const notDone: ReportLine[] = [
    ...notCopied.map(t => ({
      table: t.table,
      text: isEmpty(t) ? `${failureText(t)} It is empty now.` : failureText(t),
      tone: t.status === 'Failed' ? 'danger' as const : 'muted' as const,
      notes: t.notes,
    })),
    // Never sent, so their rows were never deleted.
    ...leftOut.map(t => ({ table: t.table, text: `Left out by the review: ${sentence(t.reason)}`, tone: 'muted' as const, notes: [] })),
  ];
  const done = copied.map(t => ({ table: t.table, text: doneText(t.rowsCopied, mode), tone: 'muted' as const, notes: t.notes }));

  let summary = summaryText(result, copied, result.tables.length + leftOut.length);
  if (result.error !== null) {
    summary += ` ${sentence(result.error)}`;
  }
  const empty = notCopied.filter(isEmpty).length;
  if (empty > 0) {
    summary += ` ${tablesText(empty)} ${empty === 1 ? 'is' : 'are'} empty now.`;
  }
  if (result.oldRows === 'Kept' && result.status === 'Cancelled') {
    summary += ' Nothing was deleted.';
  }

  const allSent = notCopied.length === 0;
  const tone = allSent && leftOut.length === 0 ? 'success' : result.status === 'Cancelled' || allSent ? 'info' : 'error';

  return {
    tone,
    summary,
    notDone,
    deleted: isDeleted ? `The old rows of ${tablesText(result.tables.length)} were deleted.` : null,
    done,
  };
}

// total: the tables that were picked, those the review left out included.
function summaryText(result: TableCopyBatchFinished, copied: BatchTableResult[], total: number): string {
  const count = copied.length;
  if (result.status === 'Cancelled') {
    return count === 0
      ? 'Stopped. Nothing was copied.'
      : `Stopped. ${count} of ${tablesText(total)} ${count === 1 ? 'was copied and stays' : 'were copied and stay'}.`;
  }
  if (count === 0) {
    return total === 1 ? 'The table was not copied.' : `None of the ${tablesText(total)} was copied.`;
  }
  const rows = progressText(copied.reduce((sum, t) => sum + t.rowsCopied, 0), null);
  return `Copied ${count === total ? tablesText(total) : `${count} of ${tablesText(total)}`}, ${rows}, in ${formatElapsed(result.elapsedMs)}.`;
}

function doneText(rowsCopied: number, mode: BatchCopyMode): string {
  const rows = progressText(rowsCopied, null);
  switch (mode) {
    case 'Create':
      return `New table, ${rows} copied.`;
    case 'Append':
      return `${rows} added.`;
    case 'Replace':
      return `${rows} copied.`;
  }
}

// What the report says about a table that wasn't copied.
export function failureText(result: BatchTableResult): string {
  if (result.status === 'NotStarted') {
    return 'Not started.';
  }
  if (result.status === 'Cancelled') {
    return 'Stopped. Nothing of it was written.';
  }
  if (result.errorCode === 'NotConnected') {
    return 'A server is no longer connected. Nothing of it was written.';
  }
  const error = sentence(result.error ?? 'Unknown error');
  // Then "nothing was written" may be wrong, and the error says what to look at.
  return result.errorCode === 'OutcomeUnknown' ? error : `${error} Nothing of it was written.`;
}
