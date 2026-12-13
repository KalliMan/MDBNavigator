// What the keyboard can reach with Tab. tabindex="-1" is left out on purpose: those elements take focus from code or the
// mouse, not from Tab.
export const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

// The focusable elements inside root that are on screen and not inside an [inert] element, in DOM order. An element
// with no layout boxes (display: none, or inside such a parent) can't take focus, so it is skipped; getClientRects
// rather than offsetParent, because a fixed element has no offsetParent but is on screen.
export function focusableIn(root: Element | null): HTMLElement[] {
  if (!root) return [];
  return Array.from(root.querySelectorAll<HTMLElement>(FOCUSABLE)).filter(
    el => el.getClientRects().length > 0 && !el.closest('[inert]')
  );
}
