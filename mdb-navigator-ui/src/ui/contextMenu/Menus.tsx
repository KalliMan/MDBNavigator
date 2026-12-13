import { useEffect, useRef } from 'react';
import { createPortal } from 'react-dom';
import MenuItem from './MenuItem';
import useOutsideClick from '../../common/sharedHooks/useOutsideClick';
import { CoordPosition, EmptyPosition } from '../../types/coordPosition';
import { MenuItemSeparator } from './MenuItemSeparator';
import { menuItems, moveMenuFocus } from './menuKeys';

export interface Props {
  id: string;
  // The menu's accessible name, e.g. "pagila actions".
  label: string;
  targetPosition: CoordPosition;
  clickedOutside: () => void;
}

function Menus({ children, clickedOutside, targetPosition, label }: React.PropsWithChildren<Props>) {

  const ref = useOutsideClick(() => {
    clickedOutside()
  });
  const listRef = useRef<HTMLUListElement>(null);
  const isOpen = !!targetPosition && targetPosition !== EmptyPosition;

  // Opening moves the focus to the first item, closing gives it back to where it was. A keyboard user lands back on
  // the tree or the grid. When an item opens a dialog, the dialog focuses itself afterwards: its effect runs after
  // this cleanup, so the focus isn't stolen from it.
  useEffect(() => {
    const list = listRef.current;
    if (!isOpen || !list) {
      return;
    }
    const opener = document.activeElement;
    menuItems(list)[0]?.focus();
    return () => {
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
        className="menu flex flex-col overflow-hidden rounded border border-line bg-canvas py-1 shadow-lg"
      >
        {children}
      </ul>
    </div>,
    document.body);
}

Menus.MenuItem = MenuItem;
Menus.MenuItemSeparator = MenuItemSeparator;

export default Menus;
