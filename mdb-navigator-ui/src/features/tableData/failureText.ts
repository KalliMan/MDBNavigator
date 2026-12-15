import type { ApplyResult } from '../../models/tableData/tableData';

// What to say about an apply that did not go through. total: the number of changes that were sent.
export function failureText(result: ApplyResult, total: number): string {
  const reason = (result.error ?? 'The change was refused.').trim();
  const sentence = /[.!?]$/.test(reason) ? reason : `${reason}.`;
  // Never "Nothing was saved" when the server can't promise it. The server's own text for a row changed since it was
  // loaded already says it.
  const saved = result.mayBeSaved
    ? ' The changes, or some of them, may have been saved all the same. Load the rows again and check them before you go on.'
    : /nothing was saved/i.test(reason) ? '' : ' Nothing was saved.';
  // No index: the commit failed, for all the changes together (on PostgreSQL a deferred constraint).
  if (result.failedChange === null) {
    return `The changes failed when they were committed: ${sentence}${saved}`;
  }
  return `Change ${result.failedChange + 1} of ${total} failed: ${sentence}${saved}`;
}
