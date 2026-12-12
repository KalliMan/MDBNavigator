// Sent by the server for what the database said while a statement ran (SignalR "Notice"): RAISE NOTICE, warnings.
export interface NoticeResult {
  executionId: string;
  statementIndex: number;
  // The database's own untranslated word (PostgreSQL: NOTICE, WARNING, INFO, LOG, DEBUG).
  severity: string;
  message: string;
  detail?: string | null;
  hint?: string | null;
}
