import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import useAuth from '../auth/useAuth';
import { becomeKeeper } from '../../features/workspace/workspaceKeeper';
import { isEmptyWorkspace, StoredWorkspace } from '../../features/workspace/storedWorkspace';
import {
  clearWorkspace, forgottenElsewhere, isSavingStopped, loadWorkspace, saveWorkspace, WorkspaceStorage, workspaceKey,
} from '../../features/workspace/workspaceStore';
import Loader from '../../ui/loader/Loader';
import { WorkspaceStoreContext } from './WorkspaceStoreContext';

// How long to wait for the lock's answer before going on with an empty workspace, so a browser that never answers
// can't block the app.
const KEEPER_TIMEOUT_MS = 1500;

interface Start {
  owner: string;
  key: string;
  // null: the browser refuses its storage.
  session: WorkspaceStorage | null;
  // null for a demo guest: a shared computer must not keep their queries (as query history does).
  local: WorkspaceStorage | null;
  restored: StoredWorkspace | null;
  // false while the lock is asked whether the localStorage copy is this tab's to read.
  ready: boolean;
}

function startFor(owner: string, guest: boolean): Start {
  const key = workspaceKey(owner);
  try {
    const session = window.sessionStorage;
    const local = guest ? null : window.localStorage;
    const restored = loadWorkspace(session, key);
    return { owner, key, session, local, restored, ready: restored !== null || local === null };
  } catch {
    // Blocked site data: nothing is kept.
    return { owner, key, session: null, local: null, restored: null, ready: true };
  }
}

// Keeps the workspace in the browser over a reload (1.13). Around the whole workspace, which starts from `restored`.
export default function WorkspaceStoreProvider({ children }: React.PropsWithChildren) {
  const { status, user } = useAuth();
  // Read once: the owner doesn't change while the workspace is mounted (another user reloads the page), and after a
  // session ends the user is null for a while.
  const [start, setStart] = useState<Start>(() => {
    const guest = !!user?.guest;
    const owner = guest ? 'guest' : status === 'local' ? 'local' : (user?.email ?? '').toLowerCase();
    return startFor(owner, guest);
  });
  const isKeeper = useRef(false);
  // Whether the localStorage copy is this tab's: it was the keeper from its start, or it has written there. A tab that
  // became the keeper later (the keeper was closed or reloaded) and has nothing open must not remove what the other
  // one stored: that is the workspace a restart of the browser should bring back.
  const ownsLocal = useRef(false);
  const asked = useRef(false);

  useEffect(() => {
    // Once, also when React runs effects twice in development. No clean-up: the answer is wanted whatever re-renders.
    if (asked.current || !start.local) {
      return;
    }
    asked.current = true;
    const local = start.local;
    const keeper = becomeKeeper(start.owner, () => { isKeeper.current = true; });
    void keeper.then(isNow => {
      isKeeper.current ||= isNow;
      ownsLocal.current ||= isNow;
    });
    if (start.ready) {
      return;
    }
    const timeout = new Promise<boolean>(resolve => window.setTimeout(() => resolve(false), KEEPER_TIMEOUT_MS));
    void Promise.race([keeper, timeout]).then(isNow => {
      const restored = isNow ? loadWorkspace(local, start.key) : null;
      setStart(s => ({ ...s, restored, ready: true }));
    });
  }, [start]);

  const { session, local, key, owner } = start;
  const save = useCallback((workspace: StoredWorkspace) => {
    if (!session || isSavingStopped()) {
      return;
    }
    if (local && forgottenElsewhere(local, owner)) {
      // Logged out in another browser tab: this tab's copy goes too, and nothing is stored until the owner signs in
      // here again. The localStorage copy is left alone: it may be a newer one, of a page they signed in to since.
      clearWorkspace(session, key);
      return;
    }
    saveWorkspace(session, key, workspace);
    if (local && isKeeper.current && (ownsLocal.current || !isEmptyWorkspace(workspace))) {
      ownsLocal.current = true;
      saveWorkspace(local, key, workspace);
    }
  }, [session, local, key, owner]);

  const value = useMemo(() => ({ restored: start.restored, save }), [start.restored, save]);

  if (!start.ready) {
    return <Loader />;
  }
  return <WorkspaceStoreContext.Provider value={value}>{children}</WorkspaceStoreContext.Provider>;
}
