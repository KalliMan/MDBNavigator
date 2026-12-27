import { runResultText } from '../databaseCommand/results/runStatus';
import { HistoryEntry } from './historyEntry';

function durationText(ms: number): string {
  return ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(1)} s`;
}

// What the run returned; for documents also what it changed, for there every write answers with a row of its own and "1 row" alone would
// hide the 5,000 documents it changed (see runResultText).
function resultText({ rowCount, recordsAffected, documents }: HistoryEntry): string | null {
  if (documents) {
    return runResultText({ rowCount: rowCount ?? 0, recordsAffected: recordsAffected ?? -1 }, 1, true);
  }
  return rowCount !== null && rowCount > 0 ? `${rowCount.toLocaleString('en-US')} ${rowCount === 1 ? 'row' : 'rows'}` : null;
}

// Where and when it ran, and how it ended, for one muted line.
export function historyDetail(entry: HistoryEntry): string[] {
  const parts = [new Date(entry.ranAtUtc).toLocaleString(), `${entry.serverName} · ${entry.databaseName}`];
  if (entry.plan) {
    parts.push('Explain');
  }
  if (entry.elapsedMs !== null) {
    parts.push(durationText(entry.elapsedMs));
  }
  const result = resultText(entry);
  if (result !== null) {
    parts.push(result);
  }
  return parts;
}
