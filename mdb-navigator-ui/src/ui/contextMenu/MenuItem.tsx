import { JSX } from "react";

interface Props {
  icon?: JSX.Element;
  disabled?: boolean;
  onClick?: () => void;
}

export default function MenuItem({ children, icon, disabled, onClick }: React.PropsWithChildren<Props>) {
  // Cursor and hover styles come from enabledCss/disabledCss, so a disabled item doesn't show a pointer.
  const baseCss = 'relative flex h-7 w-full min-w-[180px] items-center gap-2 px-3';
  // focus: the item the keyboard is on looks like the one the mouse is on.
  const enabledCss = ' text-fg cursor-pointer outline-none hover:bg-selected hover:text-on-selected focus:bg-selected focus:text-on-selected';
  const disabledCss = ' text-fg-faint cursor-not-allowed';

  const liCSS = `${baseCss}${disabled ? disabledCss : enabledCss}`;

  function handleClick() {
    if (!disabled) {
      onClick?.();
    }
  }

  return (
    // tabIndex -1: the menu moves the focus with the arrow keys (Menus), Tab doesn't walk through the items. A
    // disabled item is marked aria-disabled, not removed, so a screen reader still announces it.
    <li
      role="menuitem"
      tabIndex={-1}
      aria-disabled={disabled || undefined}
      className={liCSS}
      onClick={handleClick}
      onKeyDown={e => {
        if (e.key === 'Enter' || e.key === ' ') {
          // stopPropagation: the grid would also treat the Enter as "open the cell" (the menu is in a portal, but
          // React still sends its key events up to the component that rendered it).
          e.preventDefault();
          e.stopPropagation();
          handleClick();
        }
      }}
    >
      {icon && <span className="flex flex-none items-center">{icon}</span>}
      {children}
    </li>
  );
}
