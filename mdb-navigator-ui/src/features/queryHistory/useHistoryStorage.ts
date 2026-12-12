import { useMemo } from 'react';
import useAuth from '../../contexts/auth/useAuth';
import { HistoryStorage, historyKey } from './historyStore';

// Where the signed-in user's history is kept, or null when there is none to keep: not signed in, or the browser
// refuses its storage (then history is quietly off).
// A demo guest's list is in sessionStorage, so it ends with the browser tab on what may be a shared computer.
export default function useHistoryStorage(): { storage: HistoryStorage; key: string } | null {
  const { status, user } = useAuth();
  const isGuest = !!user?.guest;
  const email = user?.email;

  return useMemo(() => {
    try {
      if (isGuest) {
        return { storage: window.sessionStorage, key: historyKey('guest') };
      }
      if (status === 'local') {
        return { storage: window.localStorage, key: historyKey('local') };
      }
      if (status === 'signedIn' && email) {
        return { storage: window.localStorage, key: historyKey(email.toLowerCase()) };
      }
    } catch {
      // The browser refuses its storage (blocked site data): no history.
    }
    return null;
  }, [status, isGuest, email]);
}
