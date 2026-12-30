import { useEffect, useLayoutEffect, useRef } from 'react';

// How long clicks do nothing after two views of a dialog changed places.
const VIEW_SETTLE_MS = 500;

// view: what the dialog shows, as far as a click meant for one view could land on another; null for views it doesn't
// guard. Used by the Copy Table, the Copy Tables and the Convert to… dialogs.
// A click meant for the view that was on screen must not act on the one that replaced it: the next view often arrives
// between the two clicks of a double click (on Review, say), and the second would land on a button of it (Copy, Open as
// script) or outside the dialog, before anything was read. So for a moment after the views change places, clicks do
// nothing. Keyboard "clicks" (Enter or Space on a button) have detail 0 and are let through: the dialogs' focus rules
// cover those.
export default function useViewSettle(view: string | null): void {
  const previousView = useRef(view);
  const viewChangedAt = useRef(Number.NEGATIVE_INFINITY);
  // A layout effect: the time is set before the new view can be painted and clicked.
  useLayoutEffect(() => {
    if (previousView.current !== view) {
      if (previousView.current !== null && view !== null) {
        viewChangedAt.current = performance.now();
      }
      previousView.current = view;
    }
  }, [view]);
  useEffect(() => {
    const swallow = (e: MouseEvent) => {
      if (e.detail > 0 && performance.now() - viewChangedAt.current < VIEW_SETTLE_MS) {
        e.stopPropagation();
        e.preventDefault();
      }
    };
    // On the window and capturing, so it comes before ModalWindow's outside click, which listens on the document.
    window.addEventListener('click', swallow, true);
    return () => window.removeEventListener('click', swallow, true);
  }, []);
}
