// What the assistant is asked to do: write SQL (or MongoDB's commands; the names below say sql for both) from a request, explain a query, fix the
// SQL of a failed run, or say what is slow in a query's plan.
export type AssistantTask = 'Write' | 'Explain' | 'Fix' | 'ExplainPlan';

// POST /api/assistant/{connectionId}. Write needs question, Explain needs sql, Fix needs sql and error, ExplainPlan needs sql and plan.
export interface AssistantRequest {
  database: string;
  task: AssistantTask;
  question?: string;
  sql?: string;
  error?: string;
  // The plan as planText.ts writes it.
  plan?: string;
}

export interface AssistantAnswer {
  // Prose: the explanation, or the notes that come with SQL. May be empty.
  text: string;
  // The SQL the answer proposes; null for Explain and when the model gave none. Never run by the app.
  sql: string | null;
  // Why the app can't run it as it is, in a sentence. Only from MongoDB, whose commands the app reads itself; missing: nothing speaks against it.
  problem?: string;
  // The name of the AI service that answered.
  provider: string;
  // True when only part of the database's tables and views was sent.
  schemaTruncated: boolean;
  // The service stopped at its token limit, so the end of the answer is missing; missing: it isn't.
  cutOff?: boolean;
}
