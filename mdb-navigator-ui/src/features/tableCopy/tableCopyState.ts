import type { TableCopyFinished, TableCopyProgress, TableCopyReview } from '../../models/tableCopy/tableCopy';
import type { CopyForm } from './tableCopyForm';

// A review together with what it was asked for: Copy sends exactly this form.
export interface ReviewedCopy {
  form: CopyForm;
  review: TableCopyReview;
}

// Where the Copy Table dialog is. Pure, so the transitions have unit tests.
export type CopyPhase =
  // reviewError: why the last review failed.
  | { kind: 'form'; reviewError?: string }
  // To another database type only: the review was asked for. The form is still on screen and can be changed, which cancels it.
  | { kind: 'reviewing'; reviewId: string }
  // The review is on screen instead of the form, so the form can't change under it. Back drops it: it is asked for again.
  | { kind: 'review'; reviewed: ReviewedCopy }
  // reviewed: the copy was started from its review, which stays on screen.
  | { kind: 'starting'; copyId: string; reviewed?: ReviewedCopy }
  | { kind: 'running'; copyId: string; rowsCopied: number; estimatedRows: number | null; elapsedMs: number; stopping: boolean }
  | { kind: 'finished'; result: TableCopyFinished }
  // The hub connection dropped while the copy ran: its outcome can't be known here.
  | { kind: 'lost'; copyId: string };

export type CopyEvent =
  | { type: 'review'; reviewId: string }
  | { type: 'reviewed'; reviewId: string; reviewed: ReviewedCopy }
  | { type: 'reviewFailed'; reviewId: string; message: string }
  // The form was changed: the review that is on its way, or the error of the last one, is not about it any more.
  | { type: 'edited' }
  | { type: 'start'; copyId: string }
  // The POST failed (the API layer's toast says why): back to where the copy was started.
  | { type: 'startFailed' }
  | { type: 'progress'; message: TableCopyProgress }
  | { type: 'finished'; message: TableCopyFinished }
  // Stop was clicked.
  | { type: 'stop' }
  | { type: 'hubLost' }
  // From finished, or from the review, to the form, with the same choices.
  | { type: 'back' };

export function copyReducer(phase: CopyPhase, event: CopyEvent): CopyPhase {
  switch (event.type) {
    case 'review':
      return phase.kind === 'form' ? { kind: 'reviewing', reviewId: event.reviewId } : phase;

    case 'reviewed':
      return phase.kind === 'reviewing' && phase.reviewId === event.reviewId ? { kind: 'review', reviewed: event.reviewed } : phase;

    case 'reviewFailed':
      return phase.kind === 'reviewing' && phase.reviewId === event.reviewId ? { kind: 'form', reviewError: event.message } : phase;

    case 'edited':
      return phase.kind === 'reviewing' || (phase.kind === 'form' && phase.reviewError !== undefined) ? { kind: 'form' } : phase;

    case 'start':
      if (phase.kind === 'review') {
        return phase.reviewed.review.blocker === null
          ? { kind: 'starting', copyId: event.copyId, reviewed: phase.reviewed }
          : phase;
      }
      return phase.kind === 'form' ? { kind: 'starting', copyId: event.copyId } : phase;

    case 'startFailed':
      if (phase.kind !== 'starting') {
        return phase;
      }
      return phase.reviewed ? { kind: 'review', reviewed: phase.reviewed } : { kind: 'form' };

    case 'progress': {
      // A message of another copy (an earlier one, still finishing on the server) changes nothing.
      const { message } = event;
      if (phase.kind === 'starting' && phase.copyId === message.copyId) {
        return {
          kind: 'running', copyId: message.copyId, rowsCopied: message.rowsCopied,
          estimatedRows: message.estimatedRows, elapsedMs: message.elapsedMs, stopping: false,
        };
      }
      if (phase.kind === 'running' && phase.copyId === message.copyId) {
        return {
          ...phase, rowsCopied: message.rowsCopied, estimatedRows: message.estimatedRows, elapsedMs: message.elapsedMs,
        };
      }
      return phase;
    }

    case 'finished': {
      // Also from 'starting' (the copy ended before the first progress message was seen) and from 'lost' (the
      // connection came back and the outcome arrived after all).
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

// What the dialog shows, as far as a click meant for one view could land on the other: reviewing keeps the form
// on screen, and starting keeps the view it began in. null for the running copy and its outcome.
export function shownView(phase: CopyPhase): 'form' | 'review' | null {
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

// What the dialog says about a copy that failed.
export function failureText(result: TableCopyFinished): string {
  if (result.errorCode === 'NotConnected') {
    return 'A server is no longer connected. Nothing was written.';
  }
  const error = sentence(result.error ?? 'Unknown error');
  // Then "nothing was written" may be wrong, and the error says what to look at.
  return result.errorCode === 'OutcomeUnknown' ? error : `The copy failed: ${error} Nothing was written.`;
}

// A database's own text ends without a full stop at times.
export function sentence(text: string): string {
  return /[.!?]$/.test(text) ? text : `${text}.`;
}

// "12,345 rows", or "12,345 of about 1,000,000 rows" with an estimate. en-US grouping, like the rest of the app's counts.
export function progressText(rowsCopied: number, estimatedRows: number | null): string {
  const rows = rowsCopied.toLocaleString('en-US');
  if (estimatedRows !== null) {
    return `${rows} of about ${estimatedRows.toLocaleString('en-US')} rows`;
  }
  return `${rows} ${rowsCopied === 1 ? 'row' : 'rows'}`;
}

// 0..1 for the bar, null without an estimate. Never 1 before the copy has finished: the estimate comes from the
// catalog and the real count may be higher.
export function progressFraction(rowsCopied: number, estimatedRows: number | null): number | null {
  if (estimatedRows === null || estimatedRows <= 0) {
    return null;
  }
  return Math.min(0.99, Math.max(0, rowsCopied / estimatedRows));
}

// "3.2 s" under 10 s, "42 s" under a minute, else "2:05". Rounded down, so the text never runs ahead of the clock.
export function formatElapsed(ms: number): string {
  const total = Math.max(0, ms);
  if (total < 10_000) {
    return `${(Math.floor(total / 100) / 10).toFixed(1)} s`;
  }
  const seconds = Math.floor(total / 1000);
  if (seconds < 60) {
    return `${seconds} s`;
  }
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}
