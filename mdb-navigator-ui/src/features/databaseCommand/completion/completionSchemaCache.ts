import type { CompletionSchema } from '../../../models/schema/completion/completionSchema';
import agent from '../../../services/apiAgent';

export const COMPLETION_SCHEMA_MAX_AGE_MS = 5 * 60 * 1000;

interface Entry {
  promise: Promise<CompletionSchema>;
  // When the load finished; null while it is still running.
  loadedAt: number | null;
}

const entries = new Map<string, Entry>();
const keyOf = (connectionId: string, databaseName: string) => `${connectionId}\u0000${databaseName}`;

// One load per connection and database at a time; a failed load is forgotten so the next call tries again.
export function getCompletionSchema(
  connectionId: string,
  databaseName: string,
  load: (connectionId: string, databaseName: string) => Promise<CompletionSchema> = agent.databaseSchemaApi.fetchCompletionSchema,
  now: () => number = Date.now,
): Promise<CompletionSchema> {
  const key = keyOf(connectionId, databaseName);
  const existing = entries.get(key);
  if (existing && (existing.loadedAt === null || now() - existing.loadedAt < COMPLETION_SCHEMA_MAX_AGE_MS)) {
    return existing.promise;
  }

  const entry: Entry = { promise: load(connectionId, databaseName), loadedAt: null };
  entries.set(key, entry);
  entry.promise.then(
    () => { entry.loadedAt = now(); },
    () => {
      // Only if it is still the current entry: an invalidate and a newer load may have replaced it meanwhile.
      if (entries.get(key) === entry) {
        entries.delete(key);
      }
    });
  return entry.promise;
}

// Without a database: everything of that connection.
export function invalidateCompletionSchema(connectionId: string, databaseName?: string): void {
  if (databaseName !== undefined) {
    entries.delete(keyOf(connectionId, databaseName));
    return;
  }
  const prefix = `${connectionId}\u0000`;
  for (const key of [...entries.keys()]) {
    if (key.startsWith(prefix)) {
      entries.delete(key);
    }
  }
}
