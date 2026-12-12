import { RefObject, useCallback, useEffect, useRef, useState } from 'react';

interface Options {
  intervalMs: number;
  // After this long without touch() the calls stop (paused) until the next touch.
  idleLimitMs: number;
  // The view's root element: an inactive tab is display: none, which is how the view knows it is not on screen.
  rootRef: RefObject<HTMLElement | null>;
  // false: no calls at all (the list this refreshes is not the one shown). Default true.
  enabled?: boolean;
  // Whether refreshing starts switched on. Default true.
  initialAuto?: boolean;
}

// Calls load every intervalMs while the view is on screen and in use, for lists that change by the second (the
// server's sessions). It does not run in a hidden browser tab or an inactive workspace tab, and it stops after
// idleLimitMs without use: every request keeps the server-side connection alive, so a forgotten tab must not keep
// the connection's cached password in memory for ever. A load that rejects turns refreshing off, so a failing
// server is not asked every few seconds (the load shows its own error).
export default function useAutoRefresh(load: () => Promise<unknown>, options: Options) {
  const { intervalMs, idleLimitMs, rootRef, enabled = true, initialAuto = true } = options;
  const [auto, setAuto] = useState(initialAuto);
  const [paused, setPaused] = useState(false);
  const lastTouch = useRef(Date.now());
  const pausedRef = useRef(false);
  const inFlight = useRef(false);
  const loadRef = useRef(load);

  useEffect(() => {
    loadRef.current = load;
  }, [load]);

  // One call at a time: a tick that finds the last one still running is skipped.
  const run = useCallback(() => {
    if (inFlight.current) {
      return;
    }
    inFlight.current = true;
    loadRef.current()
      .catch(() => setAuto(false))
      .finally(() => { inFlight.current = false; });
  }, []);

  const touch = useCallback(() => {
    lastTouch.current = Date.now();
    if (pausedRef.current) {
      pausedRef.current = false;
      setPaused(false);
      // The list is as old as the pause: show it fresh now instead of up to a tick later.
      run();
    }
  }, [run]);

  useEffect(() => {
    if (!auto || !enabled) {
      return;
    }
    const timer = setInterval(() => {
      if (Date.now() - lastTouch.current > idleLimitMs) {
        if (!pausedRef.current) {
          pausedRef.current = true;
          setPaused(true);
        }
        return;
      }
      const root = rootRef.current;
      if (document.visibilityState !== 'visible' || !root || root.offsetParent === null) {
        return;
      }
      run();
    }, intervalMs);
    return () => clearInterval(timer);
  }, [auto, enabled, intervalMs, idleLimitMs, rootRef, run]);

  return { auto, setAuto, paused: paused && auto && enabled, touch };
}
