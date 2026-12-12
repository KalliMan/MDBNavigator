import { SavedQuerySummary } from '../../models/savedQuery/savedQuery';

// Names are unique per user ignoring case and outer spaces; the server compares them the same way
// (SavedQueryMapping.NormalizeName).
export function normalizeName(name: string): string {
  return name.trim().toUpperCase();
}

// The saved query a typed name would replace, or undefined. An empty name matches nothing.
export function findByName(list: SavedQuerySummary[], name: string): SavedQuerySummary | undefined {
  const wanted = normalizeName(name);
  if (!wanted) {
    return undefined;
  }
  return list.find(q => normalizeName(q.name) === wanted);
}
