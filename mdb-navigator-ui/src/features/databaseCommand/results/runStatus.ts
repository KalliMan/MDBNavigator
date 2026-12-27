import { RunningStatement } from "../../../contexts/databaseCommand/DatabaseCommandReducer";
import { ResultSet } from "../../../models/databaseCommand/result/resultSet";
import type { PlanMode } from "../../../models/databaseCommand/query/planMode";

// The status bar's text while a run is going.
export function executingLabel(
  statement: RunningStatement | null,
  resultSets: Pick<ResultSet, 'statementIndex' | 'skippingRest'>[],
  plan: PlanMode | null = null
): string {
  // A plan run is one statement and one result: no statement counter, nothing skipped.
  if (plan === 'Estimate') {
    return 'Explaining...';
  }
  if (plan === 'Analyze') {
    return 'Running EXPLAIN ANALYZE...';
  }
  if (statement) {
    // A result set's last batch says the server is skipping its remaining rows; the statement that is running
    // is then that result set's own, so a flag left on an earlier result set never shows here.
    // The running statement's latest result set: only it can still be skipping rows (a statement may return several).
    let position = -1;
    for (let i = resultSets.length - 1; i >= 0; i--) {
      if (resultSets[i].statementIndex === statement.index) {
        position = i;
        break;
      }
    }
    if (position !== -1 && resultSets[position].skippingRest) {
      // Tabs are numbered by their position in the strip.
      return `Skipping the remaining rows of Result ${position + 1} (row limit reached)...`;
    }
    if (statement.count > 1) {
      return `Executing statement ${statement.index + 1} of ${statement.count}...`;
    }
  }
  return 'Executing query...';
}

// "1 record affected", "1,234 records affected"; of a server type whose records are documents, "1 document affected".
export function recordsAffectedText(count: number, documents = false): string {
  const noun = documents ? 'document' : 'record';
  return `${count.toLocaleString('en-US')} ${count === 1 ? noun : `${noun}s`} affected`;
}

// The status bar's text for what a finished run returned and changed; null when it reports neither.
// Rows win over records affected (INSERT ... RETURNING). Not for documents: there every write answers with a row of its own,
// so "1 row" alone would hide that it changed 5,000 documents.
export function runResultText(
  stats: { rowCount: number; recordsAffected: number }, resultSetCount: number, documents: boolean
): string | null {
  const affected = stats.recordsAffected >= 0 ? recordsAffectedText(stats.recordsAffected, documents) : null;
  if (stats.rowCount === 0) {
    return affected;
  }
  const count = `${stats.rowCount.toLocaleString('en-US')} ${stats.rowCount === 1 ? 'row' : 'rows'}`;
  const rows = resultSetCount > 1 ? `${count} in ${resultSetCount} results` : count;
  return documents && affected ? `${rows}, ${affected}` : rows;
}

// The id of the Error tab in a result strip; result sets have their own ids.
export const ERROR_TAB_ID = 'error';

// The id of the Messages tab, always the last in the strip.
export const MESSAGES_TAB_ID = '__messages';

// Which tab of the result strip shows. picked: the tab the user clicked last (null: none yet).
// A failed run opens its Error tab by itself: its result sets are new, so a tab picked in an earlier run no
// longer exists. Without an error, a tab that is gone falls back to the first result. The Messages tab never takes
// the place of a result or an error: it shows by itself only when the run has neither (an UPDATE, a DO block).
// null: nothing to show.
export function activeResultTabId(
  resultSetIds: string[], picked: string | null, hasError: boolean, hasMessages: boolean
): string | null {
  if (picked === ERROR_TAB_ID && hasError) {
    return ERROR_TAB_ID;
  }
  if (picked === MESSAGES_TAB_ID && hasMessages) {
    return MESSAGES_TAB_ID;
  }
  if (picked !== null && resultSetIds.includes(picked)) {
    return picked;
  }
  if (hasError) {
    return ERROR_TAB_ID;
  }
  if (resultSetIds.length > 0) {
    return resultSetIds[0];
  }
  return hasMessages ? MESSAGES_TAB_ID : null;
}

export interface RunError {
  // null for a single statement, or an error that is not about a statement (a lost connection).
  statement: { number: number; count: number; line: number } | null;
  message: string;
}

// Splits the server's "Statement 2 of 3 (line 2): <message>" (ExecuteQueryHandler.AtStatement) into its parts.
export function parseRunError(error: string): RunError {
  const match = /^Statement (\d+) of (\d+) \(line (\d+)\): ([\s\S]*)$/.exec(error);
  if (!match) {
    return { statement: null, message: error };
  }
  return {
    statement: { number: Number(match[1]), count: Number(match[2]), line: Number(match[3]) },
    message: match[4],
  };
}

// What happened to the other statements of a script whose statement `number` (from 1) failed.
// anyRan: a statement before it was reported as finished. Without one a later statement failed before the first one ran: MongoDB's
// commands are all read before anything is sent.
export function statementsAroundFailure(number: number, count: number, anyRan: boolean): string {
  if (number > 1 && !anyRan) {
    return 'No statement was run: the script is checked as a whole first.';
  }
  const parts: string[] = [];
  const before = number - 1;
  if (before === 1) {
    parts.push('Statement 1 ran.');
  } else if (before > 1) {
    parts.push(`Statements 1 to ${before} ran.`);
  }
  const after = count - number;
  if (after === 1) {
    parts.push(`Statement ${count} was not run.`);
  } else if (after > 1) {
    parts.push(`Statements ${number + 1} to ${count} were not run.`);
  }
  return parts.join(' ');
}

// The status bar's text for a finished run with results that stopped at the row limit; null when none did.
export function rowLimitText(rowCount: number, resultSetCount: number, truncatedCount: number): string | null {
  if (truncatedCount === 0) {
    return null;
  }
  const rows = rowCount.toLocaleString('en-US');
  if (resultSetCount === 1) {
    return `Showing first ${rows} rows (row limit reached). Sort and filter cover these rows only.`;
  }
  return `${rows} rows in ${resultSetCount} results. Row limit reached in ${truncatedCount} ${truncatedCount === 1 ? 'result' : 'results'}; sort and filter cover the loaded rows only.`;
}
