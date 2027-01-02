import { useEffect, useLayoutEffect, useRef } from 'react';
import { createPortal } from 'react-dom';
import MenuItem from './MenuItem';
import useOutsideClick from '../../common/sharedHooks/useOutsideClick';
import { CoordPosition, EmptyPosition } from '../../types/coordPosition';
import { clampMenuPosition } from '../dataGrid/gridGeometry';
import { MenuItemSeparator } from './MenuItemSeparator';
import { menuItems, moveMenuFocus } from './menuKeys';

export interface Props {
  id: string;
  // The menu's accessible name, e.g. "pagila actions".
  label: string;
  targetPosition: CoordPosition;
  // Closes the menu: a click outside it, Esc, Tab, or a scroll of what it was opened on.
  clickedOutside: () => void;
}

function Menus({ children, clickedOutside, targetPosition, label }: React.PropsWithChildren<Props>) {

  const ref = useOutsideClick(() => {
    clickedOutside()
  });
  const listRef = useRef<HTMLUListElement>(null);
  const isOpen = !!targetPosition && targetPosition !== EmptyPosition;

  // The listener below is bound once per opening and calls the latest handler.
  const closeRef = useRef(clickedOutside);
  useEffect(() => {
    closeRef.current = clickedOutside;
  });

  // Keeps the menu inside the window, whatever its size: the page would otherwise grow a scrollbar to reach the last
  // items, and scrolling closes the menu. It writes the DOM directly, not state.
  useLayoutEffect(() => {
    const menu = ref.current;
    if (!isOpen || !menu) {
      return;
    }
    const position = clampMenuPosition(targetPosition.x, targetPosition.y, { width: menu.offsetWidth, height: menu.offsetHeight }, {
      scrollX: window.scrollX,
      scrollY: window.scrollY,
      innerWidth: window.innerWidth,
      innerHeight: window.innerHeight,
    });
    menu.style.left = `${position.x}px`;
    menu.style.top = `${position.y}px`;
  }, [isOpen, targetPosition, ref]);

  // Opening moves the focus to the first item, closing gives it back to where it was. A keyboard user lands back on
  // the tree or the grid. When an item opens a dialog, the dialog focuses itself afterwards: its effect runs after
  // this cleanup, so the focus isn't stolen from it.
  useEffect(() => {
    const list = listRef.current;
    if (!isOpen || !list) {
      return;
    }
    const opener = document.activeElement;
    menuItems(list)[0]?.focus({ preventScroll: true });

    // The menu stays where it was opened, so once the tree, the grid or the tab strip scrolls it would stand beside
    // another row than its own: it closes, as the menus of the system do. Only for what holds the opener: another
    // panel may scroll by itself (new messages), and that is no reason to close. Capturing, as scroll doesn't bubble.
    function handleScroll(e: Event) {
      if (opener && e.target instanceof Node && e.target.contains(opener)) {
        closeRef.current();
      }
    }
    document.addEventListener('scroll', handleScroll, true);
    return () => {
      document.removeEventListener('scroll', handleScroll, true);
      const active = document.activeElement;
      const focusLost = !active || active === document.body || list.contains(active);
      if (focusLost && opener instanceof HTMLElement && opener.isConnected) {
        opener.focus({ preventScroll: true });
      }
    };
  }, [isOpen]);

  if (!isOpen) {
    return null;
  }

  // Stopping the key here keeps it from the opener: the menu is rendered in a portal, but React still sends its key
  // events up through the component that rendered it (the grid would move its selection on an arrow key).
  function handleKeyDown(e: React.KeyboardEvent<HTMLUListElement>) {
    if (moveMenuFocus(e.currentTarget, e.key)) {
      e.preventDefault();
      e.stopPropagation();
    } else if (e.key === 'Escape') {
      // preventDefault: ModalWindow ignores an Esc that was already handled, so a menu over a dialog closes alone.
      e.preventDefault();
      e.stopPropagation();
      clickedOutside();
    } else if (e.key === 'Tab') {
      e.preventDefault();
      e.stopPropagation();
      clickedOutside();
    }
  }

  const styleCss = {
    left: targetPosition.x,
    top: targetPosition.y,
  };

  return createPortal(
    <div ref={ref} id="contextMenu" className="absolute z-40" style={styleCss}>
      <ul
        ref={listRef}
        role="menu"
        aria-label={label}
        onKeyDown={handleKeyDown}
        className="menu flex max-h-[calc(100vh-1rem)] flex-col overflow-x-hidden overflow-y-auto rounded border border-line bg-canvas py-1 shadow-lg"
      >
        {children}
      </ul>
    </div>,
    document.body);
}

Menus.MenuItem = MenuItem;
Menus.MenuItemSeparator = MenuItemSeparator;

export default Menus;
