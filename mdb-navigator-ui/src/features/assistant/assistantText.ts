import type { AssistantTask } from '../../models/assistant/assistant';
import {
  ASSISTANT_QUESTION_MAX_LENGTH, ASSISTANT_SQL_MAX_LENGTH
} from '../../models/assistant/assistantLimits';
import { writesSql } from '../../models/connect/sqlDialect';
import type { SqlDialect } from '../../models/connect/sqlDialect';

// The dialog's texts that depend on what the server type has: SQL and tables, or MongoDB's commands and collections.
export interface AssistantTexts {
  // The tooltip of the Ask AI button.
  title: string;
  write: string;
  // Whose names are sent, in "your ... names".
  names: string;
  tables: string;
}

const SQL_TEXTS: AssistantTexts = {
  title: 'Ask AI: write SQL from a description, or explain a query', write: 'Write SQL', names: 'table and column', tables: 'tables',
};
const MONGO_TEXTS: AssistantTexts = {
  title: 'Ask AI: write a query from a description, or explain one', write: 'Write query', names: 'collection and field', tables: 'collections',
};

export function assistantTexts(dialect: SqlDialect): AssistantTexts {
  return writesSql(dialect) ? SQL_TEXTS : MONGO_TEXTS;
}

// Under the proposed text. The user can still take it, and correct it in the editor.
export function problemNotice(problem: string): string {
  return `This won't run as it is. ${problem}`;
}

// "Cloudflare Workers AI", "Cloudflare Workers AI or Groq", "A, B or C".
export function providerList(names: string[]): string {
  if (names.length <= 1) {
    return names[0] ?? '';
  }
  return `${names.slice(0, -1).join(', ')} or ${names[names.length - 1]}`;
}

// Above an answer that the AI service stopped at its token limit.
export const CUT_OFF_NOTICE = 'The answer was cut off, so its end is missing.';

// The dialog's notice: what leaves this server, and to whom.
export function sentToNotice(providers: string[], names: string): string {
  return `Your text and this database's ${names} names are sent to ${providerList(providers)}. Check what it suggests before you run it.`;
}

// The same for a query's plan, whose text the dialog shows.
export function planSentToNotice(providers: string[]): string {
  return `The query, the plan text above, and the names, columns and indexes of its tables are sent to ${providerList(providers)}. `
    + "A ? stands for a value that isn't in your query. Check what it suggests before you run it.";
}

// The model sometimes writes spaces that look like one but aren't: U+202F (narrow no-break space), U+00A0 (no-break
// space) and U+2007 (figure space). Pasted into the editor they make PostgreSQL fail with a syntax error at a place
// that looks right. Each becomes a plain space; nothing else is changed.
export function cleanAnswerText(text: string): string {
  return text.replace(/[\u202F\u00A0\u2007]/g, ' ');
}

// Why the send button is disabled, or null when it may be pressed.
export function cannotAsk(task: AssistantTask, input: { question: string; sql: string; error: string }): string | null {
  switch (task) {
    case 'Write':
      if (input.question.trim() === '') return 'Describe the query you want.';
      if (input.question.length > ASSISTANT_QUESTION_MAX_LENGTH) return `At most ${ASSISTANT_QUESTION_MAX_LENGTH} characters.`;
      return null;
    case 'Explain':
      if (input.sql.trim() === '') return 'The editor is empty.';
      if (input.sql.length > ASSISTANT_SQL_MAX_LENGTH) return `Select at most ${ASSISTANT_SQL_MAX_LENGTH} characters to explain.`;
      return null;
    case 'Fix':
      // The error is cut to ASSISTANT_ERROR_MAX_LENGTH by the caller, never refused.
      if (input.sql.length > ASSISTANT_SQL_MAX_LENGTH) return 'The failed query is too long to send.';
      return null;
    case 'ExplainPlan':
      // planText keeps the plan within its limit.
      if (input.sql.length > ASSISTANT_SQL_MAX_LENGTH) return 'The query is too long to send.';
      return null;
  }
}
