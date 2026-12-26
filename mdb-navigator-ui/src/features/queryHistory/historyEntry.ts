// One run in the query history (1.8). The history lives in the browser only: the server never sees it.
export interface HistoryEntry {
  id: string;                 // uuid
  text: string;               // what ran: the selection, or the whole editor
  ranAtUtc: string;           // ISO 8601, when the run ended
  serverName: string;         // the connection's name, as shown in the query bar
  address: string;            // user@host:port, identifies the server across sessions
  databaseName: string;
  status: string;             // the run's final status as the command state has it (Completed, Failed, Cancelled, …)
  elapsedMs: number | null;
  rowCount: number | null;
  recordsAffected: number | null;
  plan: boolean;              // an Explain or Explain Analyze run
  documents?: true;           // what it changed are documents (MongoDB); missing: records
}

export const HISTORY_MAX_ENTRIES = 200;
export const HISTORY_MAX_TEXT_LENGTH = 50_000;
// The whole list as JSON; past this the oldest entries go first.
export const HISTORY_MAX_BYTES = 2_000_000;
