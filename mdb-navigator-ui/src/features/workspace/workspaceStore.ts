import { isEmptyWorkspace, parseStoredWorkspace, StoredWorkspace } from './storedWorkspace';

// Reading and writing the stored workspace (1.13). The storage is an argument, so the tests use a fake one. Nothing
// here throws: a browser can refuse storage, fill it up or hold broken data, and the workspace then simply isn't kept.

export type WorkspaceStorage = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;

// v1: the stored shape. A change that old data can't be read with gets a new prefix.
export const WORKSPACE_KEY_PREFIX = 'mdbnav.workspace.v1:';

// 'local', 'guest', or the email in lower case: as historyKey.
export function workspaceKey(owner: string): string {
  return `${WORKSPACE_KEY_PREFIX}${owner}`;
}

export function loadWorkspace(storage: WorkspaceStorage, key: string): StoredWorkspace | null {
  try {
    return parseStoredWorkspace(storage.getItem(key));
  } catch {
    return null;
  }
}

// Writes it; an empty workspace removes the key. When the browser refuses (quota), tries once more with every text
// null. Returns whether something was written or removed.
export function saveWorkspace(storage: WorkspaceStorage, key: string, workspace: StoredWorkspace): boolean {
  try {
    if (isEmptyWorkspace(workspace)) {
      storage.removeItem(key);
      return true;
    }
    storage.setItem(key, JSON.stringify(workspace));
    return true;
  } catch {
    try {
      // The texts are almost all of the size; the connections and tabs are worth keeping without them.
      const queryTabs = workspace.queryTabs.map(t => ({ ...t, text: null }));
      storage.setItem(key, JSON.stringify({ ...workspace, queryTabs }));
      return true;
    } catch {
      return false;
    }
  }
}

export function clearWorkspace(storage: WorkspaceStorage, key: string): void {
  try {
    storage.removeItem(key);
  } catch {
    // Nothing to clear if the browser refuses storage.
  }
}

// When the owner's workspace was forgotten (Log out, a deleted account), for their other browser tabs to read.
export const FORGOTTEN_KEY_PREFIX = 'mdbnav.workspace.forgotten:';

let savingStopped = false;
// Since when this page may store a workspace: opened, or signed in to again.
let storingSince = Date.now();

// Log out, a deleted account, a guest's session that ends or starts: removes the owner's workspace from sessionStorage
// and localStorage, and stops every later save in this page (a save on the way out, on pagehide, would put it back).
// Every caller loads a new page next. Another browser tab of the owner can't be reached from here: it has its own
// sessionStorage, and it may be the one that writes localStorage. So the time is left for it (forgottenElsewhere).
// Not for a guest, whose tabs are told apart by nothing, and who has no localStorage copy.
export function forgetWorkspace(owner: string): void {
  savingStopped = true;
  const key = workspaceKey(owner);
  try {
    clearWorkspace(window.sessionStorage, key);
  } catch {
    // Blocked site data: nothing was kept.
  }
  try {
    clearWorkspace(window.localStorage, key);
    if (owner !== 'guest') {
      window.localStorage.setItem(`${FORGOTTEN_KEY_PREFIX}${owner}`, String(Date.now()));
    }
  } catch {
    // The same.
  }
}

// Whether the owner's workspace was forgotten in another browser tab since this page may store one. This page then
// must not store its own: it would bring back what Log out removed.
export function forgottenElsewhere(local: WorkspaceStorage, owner: string, since = storingSince): boolean {
  try {
    const at = Number(local.getItem(`${FORGOTTEN_KEY_PREFIX}${owner}`));
    return Number.isFinite(at) && at > since;
  } catch {
    return false;
  }
}

// The owner signed in to this page again, after their session ended: the workspace they find again is stored again,
// also when the session ended with a Log out in another browser tab.
export function workspaceSignedIn(): void {
  storingSince = Date.now();
}

export function isSavingStopped(): boolean {
  return savingStopped;
}
