import { forgetWorkspace } from './workspaceStore';
import type { StoredWorkspace } from './storedWorkspace';

// A demo guest's workspace is in sessionStorage, which outlives the session: as their history (guestHistory), it goes
// when a session ends and before one starts, or the next guest in this browser tab would see it. Saving stops too:
// the start page can be opened while an earlier session still runs, with that session's workspace mounted behind it,
// and its save on the way out would hand the earlier tabs to the new session. A session always starts with a new page,
// which stores again.
export function forgetGuestWorkspace(): void {
  forgetWorkspace('guest');
}

// Whether the server must open the guest's sample connections. Not after a reload that brings a demo connection back:
// it would add a second one.
export function needsDemoConnect(isGuest: boolean, restored: StoredWorkspace | null): boolean {
  return isGuest && !restored?.connections.some(c => c.demo);
}
