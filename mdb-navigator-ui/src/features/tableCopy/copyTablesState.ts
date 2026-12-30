import type {
  BatchCopyMode, BatchStep, BatchTableResult, BatchTableReview, TableCopyBatchFinished, TableCopyBatchProgress, TableCopyBatchTableFinished,
} from '../../models/tableCopy/tableCopyBatch';
import type { CopyTablesForm } from './copyTablesForm';
import type { LeftOutTable } from './copyTablesReport';
import { reviewRows, tableLines } from './tableCopyReview';

// The reviews of all tables together with what they were asked for: Copy sends exactly this form.
export interface ReviewedTables {
  form: CopyTablesForm;
  tables: BatchTableReview[];
}

// What a copy that was started leaves behind for its report: no message has these.
interface Sent {
  mode: BatchCopyMode;
  // The reviewed tables that weren't sent.
  leftOut: LeftOutTable[];
}

// Where the Copy Tables dialog is, as CopyPhase for one table. Pure, so the transitions have unit tests.
export type CopyTablesPhase =
  // error: why the last review failed, or why the rows can't be replaced.
  | { kind: 'form'; error?: string }
  // To another database type only. The review comes in parts: done of total tables are here.
  | { kind: 'reviewing'; reviewId: string; done: number; total: number }
  | { kind: 'review'; reviewed: ReviewedTables; error?: string }
  // Replace only: the server looks at the foreign keys before anything is asked. form and tables: what it was asked about,
  // and what the copy will be. reviewed: asked from the review, which stays on screen.
  | { kind: 'checking'; checkId: string; form: CopyTablesForm; tables: string[]; reviewed?: ReviewedTables }
  // Replace only: the question before the old rows are deleted. Only a check that found nothing leads here.
  | { kind: 'confirm'; form: CopyTablesForm; tables: string[]; reviewed?: ReviewedTables }
  // tables: what was asked to be copied. reviewed, confirm: where the copy was started from, which stays on screen.
  | (Sent & {
    kind: 'starting'; copyId: string; tables: string[]; reviewed?: ReviewedTables;
    confirm?: { form: CopyTablesForm; tables: string[] };
  })
  | (Sent & {
    kind: 'running'; copyId: string; tables: string[];
    // One for each table; null while it isn't over.
    results: (BatchTableResult | null)[];
    step: BatchStep;
    // The table being copied or checked; null between two of them.
    current: { index: number; rowsCopied: number; estimatedRows: number | null } | null;
    elapsedMs: number; stopping: boolean;
  })
  | (Sent & { kind: 'finished'; result: TableCopyBatchFinished })
  // The hub connection dropped while the copy ran: its outcome can't be known here.
  | (Sent & { kind: 'lost'; copyId: string });

export type CopyTablesEvent =
  | { type: 'review'; reviewId: string; total: number }
  | { type: 'reviewProgress'; reviewId: string; done: number }
  | { type: 'reviewed'; reviewId: string; reviewed: ReviewedTables }
  | { type: 'reviewFailed'; reviewId: string; message: string }
  | { type: 'check'; checkId: string; form: CopyTablesForm; tables: string[] }
  | { type: 'checked'; checkId: string }
  // The keys refuse it, or the request failed.
  | { type: 'checkFailed'; checkId: string; message: string }
  // The form was changed: what is on its way, or the last error, is not about it any more.
  | { type: 'edited' }
  | { type: 'start'; copyId: string; mode: BatchCopyMode; tables: string[] }
  // The POST failed (the API layer's toast says why): back to where the copy was started.
  | { type: 'startFailed' }
  | { type: 'progress'; message: TableCopyBatchProgress }
  | { type: 'tableFinished'; message: TableCopyBatchTableFinished }
  | { type: 'finished'; message: TableCopyBatchFinished }
  // Stop was clicked.
  | { type: 'stop' }
  | { type: 'hubLost' }
  // From finished, the review or the question, back to what was before, with the same choices.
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
      return phase.kind === 'reviewing' && phase.reviewId === event.reviewId ? { kind: 'form', error: event.message } : phase;

    case 'check': {
      const { checkId, form, tables } = event;
      if (phase.kind === 'form') {
        return { kind: 'checking', checkId, form, tables };
      }
      return phase.kind === 'review' ? { kind: 'checking', checkId, form, tables, reviewed: phase.reviewed } : phase;
    }

    case 'checked':
      return phase.kind === 'checking' && phase.checkId === event.checkId
        ? { kind: 'confirm', form: phase.form, tables: phase.tables, reviewed: phase.reviewed }
        : phase;

    case 'checkFailed':
      if (phase.kind !== 'checking' || phase.checkId !== event.checkId) {
        return phase;
      }
      return phase.reviewed ? { kind: 'review', reviewed: phase.reviewed, error: event.message } : { kind: 'form', error: event.message };

    case 'edited':
      if (phase.kind === 'reviewing' || phase.kind === 'checking') {
        return { kind: 'form' };
      }
      if (phase.kind === 'form' && phase.error !== undefined) {
        return { kind: 'form' };
      }
      return phase.kind === 'review' && phase.error !== undefined ? { kind: 'review', reviewed: phase.reviewed } : phase;

    case 'start':
      // Rows are deleted by this: only the question's answer may start it, with what was checked.
      if (phase.kind === 'confirm') {
        const { form, tables, reviewed } = phase;
        return {
          kind: 'starting', copyId: event.copyId, mode: form.mode, leftOut: leftOutOf(reviewed), tables, reviewed,
          confirm: { form, tables },
        };
      }
      if (event.mode === 'Replace') {
        return phase;
      }
      if (phase.kind === 'review') {
        return phase.reviewed.form.mode !== 'Replace' && phase.reviewed.tables.some(copyable)
          ? {
            kind: 'starting', copyId: event.copyId, mode: event.mode, leftOut: leftOutOf(phase.reviewed), tables: event.tables,
            reviewed: phase.reviewed,
          }
          : phase;
      }
      return phase.kind === 'form'
        ? { kind: 'starting', copyId: event.copyId, mode: event.mode, leftOut: [], tables: event.tables }
        : phase;

    case 'startFailed':
      if (phase.kind !== 'starting') {
        return phase;
      }
      if (phase.confirm) {
        return { kind: 'confirm', ...phase.confirm, reviewed: phase.reviewed };
      }
      return phase.reviewed ? { kind: 'review', reviewed: phase.reviewed } : { kind: 'form' };

    case 'progress': {
      const { copyId, step, index, rowsCopied, estimatedRows, elapsedMs } = event.message;
      const running = runningOf(phase, copyId);
      return running ? { ...running, step, current: { index, rowsCopied, estimatedRows }, elapsedMs } : phase;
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
      return waiting && phase.copyId === event.message.copyId
        ? { kind: 'finished', mode: phase.mode, leftOut: phase.leftOut, result: event.message }
        : phase;
    }

    case 'stop':
      return phase.kind === 'running' ? { ...phase, stopping: true } : phase;

    case 'hubLost':
      return phase.kind === 'starting' || phase.kind === 'running'
        ? { kind: 'lost', copyId: phase.copyId, mode: phase.mode, leftOut: phase.leftOut }
        : phase;

    case 'back':
      if (phase.kind === 'confirm') {
        return phase.reviewed ? { kind: 'review', reviewed: phase.reviewed } : { kind: 'form' };
      }
      // While the review's check runs, its Back button still leads to the form.
      if (phase.kind === 'checking') {
        return phase.reviewed ? { kind: 'form' } : phase;
      }
      return phase.kind === 'finished' || phase.kind === 'review' ? { kind: 'form' } : phase;
  }
}

function leftOutOf(reviewed: ReviewedTables | undefined): LeftOutTable[] {
  return (reviewed?.tables ?? [])
    .filter(item => !copyable(item))
    .map(item => ({ table: item.table, reason: item.review?.blocker ?? item.error ?? 'Unknown error' }));
}

// The running copy a message is about; the first message of a copy that is starting makes it one (a table can fail before its
// rows start, so that needn't be its progress). null for a message of another copy, which changes nothing.
function runningOf(phase: CopyTablesPhase, copyId: string): Running | null {
  if (phase.kind === 'running' && phase.copyId === copyId) {
    return phase;
  }
  if (phase.kind === 'starting' && phase.copyId === copyId) {
    const { mode, leftOut, tables } = phase;
    return {
      kind: 'running', copyId, mode, leftOut, tables, results: tables.map(() => null), step: 'Copying', current: null,
      elapsedMs: 0, stopping: false,
    };
  }
  return null;
}

// Whether a reviewed table can be copied.
export function copyable(review: BatchTableReview): boolean {
  return review.review !== null && review.review.blocker === null;
}

// What the dialog shows, as far as a click meant for one view could land on the other (tableCopyState.ts).
export function shownView(phase: CopyTablesPhase): 'form' | 'review' | 'confirm' | null {
  switch (phase.kind) {
    case 'form':
    case 'reviewing':
      return 'form';
    case 'review':
      return 'review';
    case 'checking':
      return phase.reviewed ? 'review' : 'form';
    case 'confirm':
      return 'confirm';
    case 'starting':
      return phase.confirm ? 'confirm' : phase.reviewed ? 'review' : 'form';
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
