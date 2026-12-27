import type { CompletionSchema } from '../../../models/schema/completion/completionSchema';
import agent from '../../../services/apiAgent';

export const COMPLETION_SCHEMA_MAX_AGE_MS = 5 * 60 * 1000;
// A failed load is kept this long before the next call tries again. Completion asks on nearly every keystroke, and
// without a pause an expired or unreachable connection would get a request (and an error) each time. A reconnect
// clears it at once (invalidateCompletionSchema). A list that lacks columns only for the moment is kept as long.
export const COMPLETION_SCHEMA_RETRY_AFTER_FAILURE_MS = 15 * 1000;

interface Entry {
  promise: Promise<CompletionSchema>;
  // When the load finished; null while it is still running.
  loadedAt: number | null;
  // The load failed, or its list lacks columns that the next one may have.
  retrySoon: boolean;
}

const entries = new Map<string, Entry>();
const keyOf = (connectionId: string, databaseName: string) => `${connectionId}\u0000${databaseName}`;

// One load per connection and database at a time. A loaded schema is kept for the maximum age, a failed load for the
// retry pause, and then the next call loads again.
export function getCompletionSchema(
  connectionId: string,
  databaseName: string,
  load: (connectionId: string, databaseName: string) => Promise<CompletionSchema> = agent.databaseSchemaApi.fetchCompletionSchema,
  now: () => number = Date.now,
): Promise<CompletionSchema> {
  const key = keyOf(connectionId, databaseName);
  const existing = entries.get(key);
  if (existing && (existing.loadedAt === null
      || now() - existing.loadedAt < (existing.retrySoon ? COMPLETION_SCHEMA_RETRY_AFTER_FAILURE_MS : COMPLETION_SCHEMA_MAX_AGE_MS))) {
    return existing.promise;
  }

  const entry: Entry = { promise: load(connectionId, databaseName), loadedAt: null, retrySoon: false };
  entries.set(key, entry);
  entry.promise.then(
    schema => {
      entry.retrySoon = schema.columnsMissingForNow === true;
      entry.loadedAt = now();
    },
    () => {
      entry.retrySoon = true;
      entry.loadedAt = now();
    });
  return entry.promise;
}

// Called when the user reads the names again (Refresh in the tree), or may have made new ones. Without a database: everything of that connection.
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
