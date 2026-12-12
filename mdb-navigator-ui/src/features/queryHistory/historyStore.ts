import { HISTORY_MAX_BYTES, HISTORY_MAX_ENTRIES, HISTORY_MAX_TEXT_LENGTH, HistoryEntry } from './historyEntry';

// The query history's reading and writing (1.8). Pure: the storage is an argument, so the tests use a fake one.
// Nothing here throws: a browser can refuse storage, fill it up or hold broken data, and history then does
// nothing instead of breaking a run.

export type HistoryStorage = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;

// v1: the entry's shape. A change that old lists can't be read with gets a new prefix.
export const HISTORY_KEY_PREFIX = 'mdbnav.history.v1:';

// 'local' in local mode, 'guest' for a demo guest, else the email in lower case. The key stays in the user's own
// browser; it is never sent anywhere.
export function historyKey(owner: string): string {
  return `${HISTORY_KEY_PREFIX}${owner}`;
}

function isEntry(value: unknown): value is HistoryEntry {
  if (typeof value !== 'object' || value === null) {
    return false;
  }
  const e = value as Record<string, unknown>;
  return typeof e.id === 'string'
    && typeof e.text === 'string'
    && typeof e.ranAtUtc === 'string'
    && typeof e.serverName === 'string'
    && typeof e.address === 'string'
    && typeof e.databaseName === 'string'
    && typeof e.status === 'string'
    && typeof e.plan === 'boolean';
}

// [] when nothing is stored, the JSON is broken, or it is not an array of entries. Never throws.
export function loadHistory(storage: HistoryStorage, key: string): HistoryEntry[] {
  try {
    const json = storage.getItem(key);
    if (!json) {
      return [];
    }
    const parsed: unknown = JSON.parse(json);
    return Array.isArray(parsed) ? parsed.filter(isEntry) : [];
  } catch {
    return [];
  }
}

// Newest first. Same text, address and database as the newest entry: that entry is replaced (running the same
// query again and again, e.g. while tuning it, would otherwise fill the list). Text over the limit: the list is
// returned unchanged. Then cut to HISTORY_MAX_ENTRIES.
export function addEntry(entries: HistoryEntry[], entry: HistoryEntry): HistoryEntry[] {
  if (entry.text.length > HISTORY_MAX_TEXT_LENGTH) {
    return entries;
  }
  const newest = entries[0];
  const rest = newest && newest.text === entry.text && newest.address === entry.address && newest.databaseName === entry.databaseName
    ? entries.slice(1)
    : entries;
  return [entry, ...rest].slice(0, HISTORY_MAX_ENTRIES);
}

export function removeEntry(entries: HistoryEntry[], id: string): HistoryEntry[] {
  return entries.filter(e => e.id !== id);
}

// Drops the oldest entries until the JSON fits HISTORY_MAX_BYTES, then writes. When the browser refuses (quota),
// drops the older half and tries once more; a second refusal is swallowed. Returns what was written ([] when nothing).
export function saveHistory(storage: HistoryStorage, key: string, entries: HistoryEntry[]): HistoryEntry[] {
  let fitting = entries;
  let json = JSON.stringify(fitting);
  // Counted in characters, which is how browsers count their quota too.
  while (json.length > HISTORY_MAX_BYTES && fitting.length > 0) {
    fitting = fitting.slice(0, -1);
    json = JSON.stringify(fitting);
  }

  if (tryWrite(storage, key, fitting)) {
    return fitting;
  }
  const newerHalf = fitting.slice(0, Math.floor(fitting.length / 2));
  return tryWrite(storage, key, newerHalf) ? newerHalf : [];
}

// An empty list removes the key, so a cleared history leaves nothing behind.
function tryWrite(storage: HistoryStorage, key: string, entries: HistoryEntry[]): boolean {
  try {
    if (entries.length === 0) {
      storage.removeItem(key);
    } else {
      storage.setItem(key, JSON.stringify(entries));
    }
    return true;
  } catch {
    return false;
  }
}

export function clearHistory(storage: HistoryStorage, key: string): void {
  try {
    storage.removeItem(key);
  } catch {
    // Nothing to clear if the browser refuses storage.
  }
}

// search: every word must be in the text, the server name or the database name, case ignored. address: only that
// server; null for all.
export function filterHistory(entries: HistoryEntry[], search: string, address: string | null): HistoryEntry[] {
  const words = search.toLowerCase().split(/\s+/).filter(w => w.length > 0);
  return entries.filter(e => {
    if (address !== null && e.address !== address) {
      return false;
    }
    const haystack = `${e.text}\n${e.serverName}\n${e.databaseName}`.toLowerCase();
    return words.every(w => haystack.includes(w));
  });
}

// The distinct servers in the list, by first appearance: for the filter.
export function historyServers(entries: HistoryEntry[]): { address: string; serverName: string }[] {
  const servers: { address: string; serverName: string }[] = [];
  for (const e of entries) {
    if (!servers.some(s => s.address === e.address)) {
      servers.push({ address: e.address, serverName: e.serverName });
    }
  }
  return servers;
}
