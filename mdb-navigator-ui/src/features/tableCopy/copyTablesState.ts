import type {
  BatchTableResult, BatchTableReview, TableCopyBatchFinished, TableCopyBatchProgress, TableCopyBatchTableFinished,
} from '../../models/tableCopy/tableCopyBatch';
import type { CopyTablesForm } from './copyTablesForm';
import { reviewRows, tableLines } from './tableCopyReview';
import { formatElapsed, progressText, sentence } from './tableCopyState';

// The reviews of all tables together with what they were asked for: Copy sends exactly this form.
export interface ReviewedTables {
  form: CopyTablesForm;
  tables: BatchTableReview[];
}

// Where the Copy Tables dialog is, as CopyPhase for one table. Pure, so the transitions have unit tests.
export type CopyTablesPhase =
  // reviewError: why the last review failed.
  | { kind: 'form'; reviewError?: string }
  // To another database type only. The review comes in parts: done of total tables are here.
  | { kind: 'reviewing'; reviewId: string; done: number; total: number }
  | { kind: 'review'; reviewed: ReviewedTables }
  // tables: what was asked to be copied. reviewed: the copy was started from its review, which stays on screen.
  | { kind: 'starting'; copyId: string; tables: string[]; reviewed?: ReviewedTables }
  | {
    kind: 'running'; copyId: string; tables: string[];
    // One for each table; null while it isn't over.
    results: (BatchTableResult | null)[];
    // The table being copied; null between two of them.
    current: { index: number; rowsCopied: number; estimatedRows: number | null } | null;
    elapsedMs: number; stopping: boolean;
  }
  | { kind: 'finished'; result: TableCopyBatchFinished }
  // The hub connection dropped while the copy ran: its outcome can't be known here.
  | { kind: 'lost'; copyId: string };

export type CopyTablesEvent =
  | { type: 'review'; reviewId: string; total: number }
  | { type: 'reviewProgress'; reviewId: string; done: number }
  | { type: 'reviewed'; reviewId: string; reviewed: ReviewedTables }
  | { type: 'reviewFailed'; reviewId: string; message: string }
  // The form was changed: the review that is on its way, or the error of the last one, is not about it any more.
  | { type: 'edited' }
  | { type: 'start'; copyId: string; tables: string[] }
  // The POST failed (the API layer's toast says why): back to where the copy was started.
  | { type: 'startFailed' }
  | { type: 'progress'; message: TableCopyBatchProgress }
  | { type: 'tableFinished'; message: TableCopyBatchTableFinished }
  | { type: 'finished'; message: TableCopyBatchFinished }
  // Stop was clicked.
  | { type: 'stop' }
  | { type: 'hubLost' }
  // From finished, or from the review, to the form, with the same choices.
  | { type: 'back' };

type Running = Extract<CopyTablesPhase, { kind: 'running' }>;

export function copyTablesReducer(phase: CopyTablesPhase, event: CopyTablesEvent): CopyTablesPhase {
  switch (event.type) {
    case 'review':
      return phase.kind === 'form' ? { kind: 'reviewing', reviewId: event.reviewId, done: 0, total: event.total } : phase;

    case 'reviewProgress':
      return phase.kind === 'reviewing' && phase.reviewId === event.reviewId ? { ...phase, done: event.done } : phase;

    case 'reviewed':
      return phase.kind === 'reviewing' && phase.reviewId === event.reviewId ? { kind: 'review', reviewed: event.reviewed } : phase;

    case 'reviewFailed':
      return phase.kind === 'reviewing' && phase.reviewId === event.reviewId ? { kind: 'form', reviewError: event.message } : phase;

    case 'edited':
      return phase.kind === 'reviewing' || (phase.kind === 'form' && phase.reviewError !== undefined) ? { kind: 'form' } : phase;

    case 'start':
      if (phase.kind === 'review') {
        return phase.reviewed.tables.some(copyable)
          ? { kind: 'starting', copyId: event.copyId, tables: event.tables, reviewed: phase.reviewed }
          : phase;
      }
      return phase.kind === 'form' ? { kind: 'starting', copyId: event.copyId, tables: event.tables } : phase;

    case 'startFailed':
      if (phase.kind !== 'starting') {
        return phase;
      }
      return phase.reviewed ? { kind: 'review', reviewed: phase.reviewed } : { kind: 'form' };

    case 'progress': {
      const { copyId, index, rowsCopied, estimatedRows, elapsedMs } = event.message;
      const running = runningOf(phase, copyId);
      return running ? { ...running, current: { index, rowsCopied, estimatedRows }, elapsedMs } : phase;
    }

    case 'tableFinished': {
      const { copyId, index, table } = event.message;
      const running = runningOf(phase, copyId);
      return running
        ? { ...running, results: running.results.map((result, i) => (i === index ? table : result)), current: null }
        : phase;
    }

    case 'finished': {
      // Also from 'starting' (the copy ended before any other message was seen) and from 'lost' (the connection came back
      // and the outcome arrived after all). The message has every table, whatever was missed.
      const waiting = phase.kind === 'starting' || phase.kind === 'running' || phase.kind === 'lost';
      return waiting && phase.copyId === event.message.copyId ? { kind: 'finished', result: event.message } : phase;
    }

    case 'stop':
      return phase.kind === 'running' ? { ...phase, stopping: true } : phase;

    case 'hubLost':
      return phase.kind === 'starting' || phase.kind === 'running' ? { kind: 'lost', copyId: phase.copyId } : phase;

    case 'back':
      return phase.kind === 'finished' || phase.kind === 'review' ? { kind: 'form' } : phase;
  }
}

// The running copy a message is about; the first message of a copy that is starting makes it one (a table can fail before its
// rows start, so that needn't be its progress). null for a message of another copy, which changes nothing.
function runningOf(phase: CopyTablesPhase, copyId: string): Running | null {
  if (phase.kind === 'running' && phase.copyId === copyId) {
    return phase;
  }
  if (phase.kind === 'starting' && phase.copyId === copyId) {
    return { kind: 'running', copyId, tables: phase.tables, results: phase.tables.map(() => null), current: null, elapsedMs: 0, stopping: false };
  }
  return null;
}

// Whether a reviewed table can be copied.
export function copyable(review: BatchTableReview): boolean {
  return review.review !== null && review.review.blocker === null;
}

// What the dialog shows, as far as a click meant for one view could land on the other (tableCopyState.ts).
export function shownView(phase: CopyTablesPhase): 'form' | 'review' | null {
  switch (phase.kind) {
    case 'form':
    case 'reviewing':
      return 'form';
    case 'review':
      return 'review';
    case 'starting':
      return phase.reviewed ? 'review' : 'form';
    case 'running':
    case 'finished':
    case 'lost':
      return null;
  }
}

// A reviewed table in a word or two, before its remarks are opened. A column that isn't copied is a loss too.
export function reviewLabel({ review }: BatchTableReview): { text: string; tone: 'danger' | 'warning' | 'muted' } {
  if (review === null) {
    return { text: 'Review failed', tone: 'danger' };
  }
  if (review.blocker !== null) {
    return { text: "Can't be copied", tone: 'danger' };
  }
  const columns = reviewRows(review).filter(row => row.target === null || row.lines.some(line => line.kind === 'Loss')).length;
  if (columns > 0) {
    return { text: `${columns} ${columns === 1 ? 'column' : 'columns'} with a loss`, tone: 'warning' };
  }
  // Of the whole table, no column's.
  return tableLines(review).some(line => line.kind === 'Loss') ? { text: 'With a loss', tone: 'warning' } : { text: 'No losses', tone: 'muted' };
}

// "12 tables", "1 table".
export function tablesText(count: number): string {
  return `${count.toLocaleString('en-US')} ${count === 1 ? 'table' : 'tables'}`;
}

// What the dialog says about a copy that is over; each table's own outcome is in the list below it.
export function resultSummary(result: TableCopyBatchFinished): string {
  const total = result.tables.length;
  const copied = result.tables.filter(t => t.status === 'Completed');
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

// What the result says about a table that wasn't copied.
export function tableFailureText(result: BatchTableResult): string {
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
