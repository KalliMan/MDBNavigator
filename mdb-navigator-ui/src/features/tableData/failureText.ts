import { AxiosError } from 'axios';
import type { ApplyResult } from '../../models/tableData/tableData';

const MAY_BE_SAVED = 'The changes, or some of them, may have been saved all the same. Load the rows again and check them before you go on.';

// An apply whose answer never came (a timeout, a lost network) or came from a server that had lost its way (5xx, a proxy's
// included) may have been done. Applying again could then add the same rows twice, so the dialog must not stay open for it.
// Only a 4xx is sure: it was given before anything ran.
export function isOutcomeUnknown(error: unknown): boolean {
  const status = error instanceof AxiosError ? error.response?.status : undefined;
  return status === undefined || status < 400 || status >= 500;
}

export const NO_ANSWER_TEXT = `No answer came back that says whether the changes were saved. ${MAY_BE_SAVED}`;

// What to say about an apply that did not go through. total: the number of changes that were sent.
export function failureText(result: ApplyResult, total: number): string {
  const error = (result.error ?? 'The change was refused.').trim();
  // The server's text for a changed row says it too, about its own run. An earlier one may have saved the changes.
  const reason = result.mayBeSaved ? error.replace(/\s*Nothing was saved\b[^.]*\./i, '') : error;
  const sentence = /[.!?]$/.test(reason) ? reason : `${reason}.`;
  // Never "Nothing was saved" when the server can't promise it. The server's own text for a row changed since it was
  // loaded already says it.
  const saved = result.mayBeSaved
    ? ` ${MAY_BE_SAVED}`
    : /nothing was saved/i.test(reason) ? '' : ' Nothing was saved.';
  // No index: it was the commit, for all the changes together.
  if (result.failedChange === null) {
    if (result.mayBeSaved) {
      return `${sentence}${saved}`;
    }
    // On PostgreSQL a deferred constraint.
    return `The changes failed when they were committed: ${sentence}${saved}`;
  }
  return `Change ${result.failedChange + 1} of ${total} failed: ${sentence}${saved}`;
}
