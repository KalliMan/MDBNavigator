// The enabled items of a menu, in order. A disabled item is marked aria-disabled, so the keys skip it.
export function menuItems(menu: HTMLElement): HTMLElement[] {
  return Array.from(menu.querySelectorAll<HTMLElement>('[role="menuitem"]:not([aria-disabled="true"])'));
}

// ArrowDown/ArrowUp (wrapping), Home and End move the focus between the items of a menu, as the ARIA menu pattern
// asks. Returns true when the key was handled, so the caller can stop the browser (scrolling) and other handlers.
export function moveMenuFocus(menu: HTMLElement, key: string): boolean {
  if (key !== 'ArrowDown' && key !== 'ArrowUp' && key !== 'Home' && key !== 'End') {
    return false;
  }
  const items = menuItems(menu);
  if (items.length === 0) {
    return false;
  }
  const current = items.findIndex(item => item === document.activeElement);
  let next: number;
  if (key === 'Home') {
    next = 0;
  } else if (key === 'End') {
    next = items.length - 1;
  } else if (key === 'ArrowDown') {
    // Nothing focused yet (current is -1): Down starts at the first item, Up at the last.
    next = current < 0 ? 0 : (current + 1) % items.length;
  } else {
    next = current < 0 ? items.length - 1 : (current - 1 + items.length) % items.length;
  }
  items[next].focus();
  return true;
}
