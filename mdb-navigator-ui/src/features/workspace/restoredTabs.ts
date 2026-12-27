import { v4 as uuidv4 } from 'uuid';
import type { StoredWorkspace } from './storedWorkspace';

// The query tabs of a restored workspace (1.13), as MainBar keeps them. Nothing runs by itself.
export function restoredTabs(restored: StoredWorkspace | null) {
  return (restored?.queryTabs ?? []).map(({ id, title, name, target, openedAt, text, edited }) => ({
    id,
    title,
    target,
    openedAt,
    startText: text ?? '',
    restoredEdited: edited,
    databaseCommandQuery: {
      // A new id: the run state of the old one is gone with the page.
      id: uuidv4(),
      name,
      connectionId: target.connectionId,
      databaseName: target.databaseName,
      cmdQuery: text ?? '',
      executeImmediately: false,
    },
  }));
}

// What to tell about the tabs whose text was too long to keep; null when there is none.
export function lostTextsWarning(restored: StoredWorkspace | null): string | null {
  const titles = (restored?.queryTabs ?? []).filter(t => t.text === null).map(t => t.title);
  if (titles.length === 0) {
    return null;
  }
  if (titles.length === 1) {
    return `The text of "${titles[0]}" was too long to keep over a reload.`;
  }
  const named = titles.slice(0, 5).join(', ') + (titles.length > 5 ? ', …' : '');
  return `The texts of ${titles.length} tabs were too long to keep over a reload: ${named}.`;
}
