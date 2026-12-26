// Only one browser tab of a user keeps the localStorage copy of the workspace (1.13), the one that holds this Web Lock.
// Two tabs writing it would overwrite each other, and a new tab would open as a copy of the other one with
// connections it doesn't own.

// Never settles: the lock is then held until the page goes.
const forever = () => new Promise<never>(() => {});

// Tries to make this browser tab the keeper of the owner's localStorage copy. Resolves quickly: true when it is the
// keeper now. When another tab is, resolves false and waits in line; onKeeper is called if this tab becomes the
// keeper later (the other tab was closed). Without navigator.locks: resolves false and never calls onKeeper.
export function becomeKeeper(owner: string, onKeeper: () => void): Promise<boolean> {
  return new Promise(resolve => {
    try {
      // Missing on a page served over plain HTTP from another machine.
      const locks: LockManager | undefined = navigator.locks;
      if (!locks) {
        resolve(false);
        return;
      }
      const name = `mdbnav.workspace:${owner}`;
      locks.request(name, { ifAvailable: true }, lock => {
        if (lock) {
          resolve(true);
          return forever();
        }
        resolve(false);
        locks.request(name, () => {
          onKeeper();
          return forever();
        }).catch(() => undefined);
        return undefined;
      }).catch(() => resolve(false));
    } catch {
      resolve(false);
    }
  });
}
