import { clearHistory, historyKey } from './historyStore';

// A demo guest's history lives in sessionStorage (useHistoryStorage), which outlives the session: the tab stays open
// on the "session has ended" page, and the next session in that tab, maybe another person's on a shared computer,
// would list the earlier one's queries. So it goes when a session ends and before one starts.
export function forgetGuestHistory(): void {
  try {
    clearHistory(window.sessionStorage, historyKey('guest'));
  } catch {
    // The browser refuses its storage: nothing was kept.
  }
}
