// What the keyboard can reach with Tab. tabindex="-1" is left out on purpose: those elements take focus from code or the
// mouse, not from Tab.
export const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), summary, [tabindex]:not([tabindex="-1"])';

// The focusable elements inside root that are on screen and not inside an [inert] element, in DOM order. An element
// with no layout boxes (display: none, or inside such a parent) can't take focus, so it is skipped; getClientRects
// rather than offsetParent, because a fixed element has no offsetParent but is on screen.
export function focusableIn(root: Element | null): HTMLElement[] {
  if (!root) return [];
  const found = Array.from(root.querySelectorAll<HTMLElement>(FOCUSABLE)).filter(
    el => el.getClientRects().length > 0 && !el.closest('[inert]')
  );
  // A radio group is one tab stop, as in the browser: its checked radio (or its first when none is checked), and the
  // arrow keys move inside it. Without this the dialog's own Tab cycle would stop on every radio of the group.
  return found.filter(el => {
    if (!(el instanceof HTMLInputElement) || el.type !== 'radio' || !el.name) return true;
    const group = found.filter((o): o is HTMLInputElement => o instanceof HTMLInputElement && o.type === 'radio' && o.name === el.name && o.form === el.form);
    return el === (group.find(o => o.checked) ?? group[0]);
  });
}
