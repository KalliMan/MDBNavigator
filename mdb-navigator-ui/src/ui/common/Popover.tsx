import { KeyboardEvent, ReactNode, FocusEvent, useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { focusableIn } from '../modalWindow/focusable';

interface Props {
  // Names the popup, e.g. "Totals of the selection".
  ariaLabel: string;
  // The button's content.
  trigger: ReactNode;
  // The button's own name, where its content doesn't say what it does.
  triggerLabel?: string;
  triggerClassName: string;
  // The button's tooltip.
  title?: string;
  placement: 'above' | 'below';
  // What is in the box. It gets a function that closes it.
  children: (close: () => void) => ReactNode;
}

// Where the button was when the box opened: the box starts at its left edge, and grows away from it.
interface Anchor {
  left: number;
  top?: number;
  bottom?: number;
}

// A button that opens a small dialog beside it. Like Dropdown it renders in a portal, so nothing can clip it, but what
// is inside is the caller's: text to read, or controls of its own.
export default function Popover({ ariaLabel, trigger, triggerLabel, triggerClassName, title, placement, children }: Props) {
  // null: closed.
  const [anchor, setAnchor] = useState<Anchor | null>(null);
  const open = anchor !== null;
  const triggerRef = useRef<HTMLButtonElement>(null);
  const boxRef = useRef<HTMLDivElement>(null);

  const close = useCallback((returnFocus: boolean) => {
    setAnchor(null);
    if (returnFocus) {
      triggerRef.current?.focus();
    }
  }, []);

  function show() {
    const rect = triggerRef.current!.getBoundingClientRect();
    // Above is placed by its bottom edge, so a box whose content grows after it opened still ends at the button.
    setAnchor(placement === 'above'
      ? { left: rect.left, bottom: document.documentElement.clientHeight - rect.top + 4 }
      : { left: rect.left, top: rect.bottom + 4 });
  }

  useEffect(() => {
    const box = boxRef.current;
    if (open && box) {
      (focusableIn(box)[0] ?? box).focus();
    }
  }, [open]);

  // Outside clicks and a resized window close the box (the stored position would be stale).
  useEffect(() => {
    if (!open) {
      return;
    }
    function handleMouseDown(e: MouseEvent) {
      const target = e.target as Node;
      // Clicks on the button are left to its own click handler, which toggles.
      if (!boxRef.current?.contains(target) && !triggerRef.current?.contains(target)) {
        close(false);
      }
    }
    function handleResize() {
      close(false);
    }
    document.addEventListener('mousedown', handleMouseDown);
    window.addEventListener('resize', handleResize);
    return () => {
      document.removeEventListener('mousedown', handleMouseDown);
      window.removeEventListener('resize', handleResize);
    };
  }, [open, close]);

  // Keeps the box 8 px inside the window, also when its content changes its width. It writes the DOM directly, not state.
  useLayoutEffect(() => {
    const box = boxRef.current;
    if (!anchor || !box) {
      return;
    }
    const keepInside = () => {
      const last = document.documentElement.clientWidth - 8 - box.offsetWidth;
      box.style.left = `${Math.max(8, Math.min(anchor.left, last))}px`;
    };
    keepInside();
    const observer = new ResizeObserver(keepInside);
    observer.observe(box);
    return () => observer.disconnect();
  }, [anchor]);

  function handleEscape(e: KeyboardEvent) {
    // Neither a grid nor a dialog behind may act on it too (ModalWindow leaves a handled Esc alone).
    e.preventDefault();
    e.stopPropagation();
    close(true);
  }

  function handleBoxKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (e.key === 'Escape') {
      handleEscape(e);
    } else if (e.key === 'Tab') {
      // The box is at the end of the page (a portal), so Tab out of it would go to the browser's own bar and leave the
      // box open. It goes on from the button instead: the focus moves there first, and the browser takes the next step.
      const inside = focusableIn(e.currentTarget);
      const edge = e.shiftKey ? inside[0] : inside[inside.length - 1];
      if (!edge || e.target === edge || (e.shiftKey && e.target === e.currentTarget)) {
        close(true);
      }
    }
  }

  // The focus leaving the button and the box closes it, and stays where it went.
  function handleBlur(e: FocusEvent) {
    // A null relatedTarget is a click, which the document mousedown listener already handles.
    const next = e.relatedTarget;
    if (next && !boxRef.current?.contains(next) && !triggerRef.current?.contains(next)) {
      close(false);
    }
  }

  return (
    <>
      <button
        ref={triggerRef}
        type="button"
        aria-haspopup="dialog"
        aria-expanded={open}
        aria-label={triggerLabel}
        title={title}
        className={triggerClassName}
        onClick={() => (open ? close(true) : show())}
        onKeyDown={e => {
          if (e.key === 'Escape' && open) {
            handleEscape(e);
          }
        }}
        onBlur={handleBlur}
      >
        {trigger}
      </button>
      {anchor && createPortal(
        // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- Esc and Tab close the dialog, from whatever is in it
        <div
          ref={boxRef}
          role="dialog"
          aria-label={ariaLabel}
          tabIndex={-1}
          className="fixed z-40 w-max max-w-[calc(100vw-16px)] rounded border border-line bg-canvas py-1 shadow-lg outline-none"
          style={{ left: anchor.left, top: anchor.top, bottom: anchor.bottom }}
          onKeyDown={handleBoxKeyDown}
          onBlur={handleBlur}
        >
          {children(() => close(true))}
        </div>,
        document.body,
      )}
    </>
  );
}
