import { RunMessage, StatementMessage } from '../../../models/databaseCommand/result/runMessage';
import { recordsAffectedText } from './runStatus';

// By statement. Inside a statement the notices come first, in the order they arrived, then the statement's own line:
// what the database said while it ran reads before the summary of how it ended. A notice can reach the browser after
// its statement's line (they travel separately), so the arrival order alone is not enough.
export function orderMessages(messages: RunMessage[]): RunMessage[] {
  const rank = (message: RunMessage) => (message.kind === 'statement' ? 1 : 0);
  // Array.prototype.sort is stable, so equal keys keep their arrival order.
  return [...messages].sort((a, b) => a.statementIndex - b.statementIndex || rank(a) - rank(b));
}

// What a statement did: "3 rows", "1 row", "0 rows", "5 records affected", or "Done" when it reports neither (DDL).
// A result set wins over records affected (INSERT ... RETURNING); the server's resultSetCount is what gives the statement
// a result tab, so this text and the tabs agree. documents: the server type's records are documents, and a write that changes
// them also answers with a row, so both are said ("1 row, 5 documents affected"; see runResultText).
export function statementResultText(
  message: Pick<StatementMessage, 'rowCount' | 'recordsAffected' | 'resultSetCount'>, documents = false
): string {
  // A statement that sent a result set returned rows, even if none ("0 rows"); one that sent none changed rows or just ran.
  if (message.resultSetCount > 0) {
    const rows = `${message.rowCount.toLocaleString('en-US')} ${message.rowCount === 1 ? 'row' : 'rows'}`;
    return documents && message.recordsAffected >= 0 ? `${rows}, ${recordsAffectedText(message.recordsAffected, true)}` : rows;
  }
  if (message.recordsAffected >= 0) {
    return recordsAffectedText(message.recordsAffected, documents);
  }
  return 'Done';
}

// Whether a statement's header says which statement it is ("Statement 2 · ..."). A script of one statement needs no
// number. statementCount is from the run's StatementStarted messages; null when none was seen, and then a list that
// mentions only statement 0 is taken as one statement.
export function showStatementNumber(statementCount: number | null, messages: Pick<RunMessage, 'statementIndex'>[]): boolean {
  if (statementCount !== null) {
    return statementCount !== 1;
  }
  return messages.some(message => message.statementIndex !== 0);
}

// "12 ms" below a second, "1.24 s" below a minute, "2 min 5 s" above. Cut, never rounded up, so 59,999 ms is
// never "60.00 s".
export function elapsedText(elapsedMs: number): string {
  const ms = Math.max(Math.floor(elapsedMs), 0);
  if (ms < 1000) {
    return `${ms} ms`;
  }
  if (ms < 60_000) {
    return `${(Math.floor(ms / 10) / 100).toFixed(2)} s`;
  }
  return `${Math.floor(ms / 60_000)} min ${Math.floor((ms % 60_000) / 1000)} s`;
}

export const PREVIEW_MAX = 80;
// How far from the statement's start the preview looks for its first line with text. A script can be one line of
// megabytes, and a preview is made for every statement, so the scan must not run to the end of the line.
const PREVIEW_LOOK_AHEAD = 1000;

// The statement's first line with text, trimmed and cut to PREVIEW_MAX characters; '' when the offset is outside the text.
// offset is an index into the text that ran (RunSource.text), as the server counts it: UTF-16 units.
export function statementPreview(sourceText: string, offset: number): string {
  if (offset < 0 || offset >= sourceText.length) {
    return '';
  }

  let position = offset;
  while (position < sourceText.length) {
    const limit = Math.min(position + PREVIEW_LOOK_AHEAD, sourceText.length);
    let end = position;
    while (end < limit && sourceText[end] !== '\n' && sourceText[end] !== '\r') {
      end++;
    }
    const line = sourceText.slice(position, end).trim();
    if (line) {
      return cutPreview(line);
    }
    position = end + 1;
  }
  return '';
}

function cutPreview(line: string): string {
  if (line.length <= PREVIEW_MAX) {
    return line;
  }
  let cut = PREVIEW_MAX - 1;
  // Half of a surrogate pair at the cut is not a character.
  if (/[\uD800-\uDBFF]/.test(line[cut - 1])) {
    cut--;
  }
  return `${line.slice(0, cut).trimEnd()}…`;
}

// The colour of a notice's level. PostgreSQL writes WARNING, MySQL Warning and Error.
export function severityClass(severity: string): string {
  switch (severity.toUpperCase()) {
    case 'WARNING': return 'text-warning';
    case 'ERROR': return 'text-danger';
    default: return 'text-fg-muted';
  }
}
