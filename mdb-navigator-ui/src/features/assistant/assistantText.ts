import type { AssistantTask } from '../../models/assistant/assistant';
import {
  ASSISTANT_QUESTION_MAX_LENGTH, ASSISTANT_SQL_MAX_LENGTH
} from '../../models/assistant/assistantLimits';

// "Cloudflare Workers AI", "Cloudflare Workers AI or Groq", "A, B or C".
export function providerList(names: string[]): string {
  if (names.length <= 1) {
    return names[0] ?? '';
  }
  return `${names.slice(0, -1).join(', ')} or ${names[names.length - 1]}`;
}

// The dialog's notice: what leaves this server, and to whom.
export function sentToNotice(providers: string[]): string {
  return `Your text and this database's table and column names are sent to ${providerList(providers)}. Check what it suggests before you run it.`;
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
  }
}
