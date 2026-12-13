// What the assistant is asked to do: write SQL from a request, explain a query, or fix the SQL of a failed run.
export type AssistantTask = 'Write' | 'Explain' | 'Fix';

// POST /api/assistant/{connectionId}. Write needs question, Explain needs sql, Fix needs sql and error.
export interface AssistantRequest {
  database: string;
  task: AssistantTask;
  question?: string;
  sql?: string;
  error?: string;
}

export interface AssistantAnswer {
  // Prose: the explanation, or the notes that come with SQL. May be empty.
  text: string;
  // The SQL the answer proposes; null for Explain and when the model gave none. Never run by the app.
  sql: string | null;
  // The name of the AI service that answered.
  provider: string;
  // True when only part of the database's tables and views was sent.
  schemaTruncated: boolean;
}
