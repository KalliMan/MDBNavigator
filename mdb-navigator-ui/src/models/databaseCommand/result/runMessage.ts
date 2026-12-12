// One entry of a run's Messages tab: what a statement did, or what the database said while it ran.
export type StatementMessage = {
  kind: 'statement';
  statementIndex: number;
  line: number;
  // Index into the text that ran (RunSource.text).
  offset: number;
  rowCount: number;
  // 0 for a statement that sent no result set (DDL, an update without RETURNING).
  resultSetCount: number;
  // -1 when the statement changes no rows.
  recordsAffected: number;
  elapsedMs: number;
};

export type NoticeMessage = {
  kind: 'notice';
  statementIndex: number;
  severity: string;
  message: string;
  detail: string | null;
  hint: string | null;
};

export type RunMessage = StatementMessage | NoticeMessage;

// Most messages a tab keeps; the rest are counted, not kept. The server caps notices at 1,000 per run, but a script of
// thousands of statements sends one line for each.
export const MAX_RUN_MESSAGES = 5000;
