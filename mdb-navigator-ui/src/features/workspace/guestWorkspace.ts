import { clearWorkspace, workspaceKey } from './workspaceStore';
import type { StoredWorkspace } from './storedWorkspace';

// A demo guest's workspace is in sessionStorage, which outlives the session: as their history (guestHistory), it goes
// when a session ends and before one starts, or the next guest in this browser tab would see it. Saving isn't stopped:
// the session that starts after it keeps its own.
export function forgetGuestWorkspace(): void {
  try {
    clearWorkspace(window.sessionStorage, workspaceKey('guest'));
  } catch {
    // The browser refuses its storage: nothing was kept.
  }
}

// Whether the server must open the guest's sample connections. Not after a reload that brings a demo connection back:
// it would add a second one.
export function needsDemoConnect(isGuest: boolean, restored: StoredWorkspace | null): boolean {
  return isGuest && !restored?.connections.some(c => c.demo);
}
