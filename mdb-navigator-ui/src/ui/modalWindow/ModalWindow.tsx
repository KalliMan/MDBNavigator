import { SyntheticEvent, cloneElement, useContext, useEffect, useId, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { LuX } from 'react-icons/lu';

import CloseButton from '../common/CloseButton';
import { focusableIn } from './focusable';
import { WorkspaceVisibleContext } from './workspaceVisible';

interface Props {
  name: string;
  title: string;
  canClose?: boolean;
  // When set, closing (X / Esc) is reported to the parent, which decides whether to unmount the modal.
  onClose?: () => void;
}

// The open dialogs, the newest last: Esc closes only that one (a confirmation over another dialog, not both).
const openDialogs: symbol[] = [];

 /* eslint-disable @typescript-eslint/no-explicit-any */
export default function ModalWindow({ children, name, title, canClose = true, onClose }: React.PropsWithChildren<Props>) {
  const [openName, setOpenName] = useState(name);
  // A click beside the dialog does nothing: it is easily made by accident, and would throw away what was typed or a
  // result that took a while (a conversion). The X, Esc and the dialog's own buttons close it.
  const ref = useRef<HTMLDivElement>(null);
  const titleId = useId();
  // Hidden with the workspace, and shown again when it comes back (see workspaceVisible.ts).
  const visible = useContext(WorkspaceVisibleContext);

  // Esc closes the dialog from wherever the focus is, like its X (and not at all when it can't be closed or isn't on
  // screen). The listener is bound once and calls the latest close through a ref, so it never works with an older
  // render's state.
  const closeRef = useRef(close);
  const visibleRef = useRef(visible);
  useEffect(() => {
    closeRef.current = close;
    visibleRef.current = visible;
  });
  useEffect(() => {
    const me = Symbol(name);
    openDialogs.push(me);
    const handleKeyDown = (e: KeyboardEvent) => {
      const isNewest = visibleRef.current && openDialogs[openDialogs.length - 1] === me;
      // defaultPrevented: something inside the dialog used the key itself.
      if (e.key === 'Escape' && !e.defaultPrevented && isNewest) {
        closeRef.current(null);
      } else if (e.key === 'Tab' && isNewest) {
        // The dialog is modal, so Tab goes round inside it. The top bar is part of the round because it sits above
        // dialogs and the mouse can reach it (a mandatory connect dialog must not lock Log out away from the keyboard).
        const dialog = ref.current;
        const cycle = [...focusableIn(document.querySelector('[data-above-dialogs]')), ...focusableIn(dialog)];
        e.preventDefault();
        if (cycle.length === 0) {
          dialog?.focus();
          return;
        }
        const active = document.activeElement;
        const index = cycle.indexOf(active as HTMLElement);
        if (index !== -1) {
          cycle[(index + (e.shiftKey ? -1 : 1) + cycle.length) % cycle.length].focus();
        } else if (dialog && active && active !== dialog && dialog.contains(active)) {
          // The focus is in the dialog on something Tab doesn't stop at (a heading that took the focus to be read): go
          // on from there, not from an end.
          const next = cycle.findIndex(el => dialog.contains(el) && (active.compareDocumentPosition(el) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0);
          const to = e.shiftKey ? (next === -1 ? cycle.length - 1 : (next - 1 + cycle.length) % cycle.length) : (next === -1 ? 0 : next);
          cycle[to].focus();
        } else {
          // The focus is outside the cycle (on the page behind, or on the dialog itself): enter it at an end.
          cycle[e.shiftKey ? cycle.length - 1 : 0].focus();
        }
      }
    };
    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('keydown', handleKeyDown);
      openDialogs.splice(openDialogs.indexOf(me), 1);
    };
  }, [name, ref]);

  // Focus moves into the dialog when it opens and goes back to where it came from when it closes, so a keyboard user
  // doesn't start again from the top of the page. An autoFocus child takes the focus while React commits, before
  // this effect runs, so where the focus was is also read while rendering, when it is still on the opener.
  const [renderTimeFocus] = useState(() => document.activeElement);
  useEffect(() => {
    const dialog = ref.current;
    // A menu item that opens this dialog closes its menu first, which puts the focus back on the tree: that, not
    // the item, is the opener. Only when an autoFocus child already has the focus does the render-time value win.
    const opener = dialog?.contains(document.activeElement) ? renderTimeFocus : document.activeElement;
    if (dialog && !dialog.contains(document.activeElement)) {
      // Not the title bar's X: Enter right after opening would close the dialog again.
      const first = focusableIn(dialog).find(el => !el.closest('[data-dialog-titlebar]'));
      (first ?? dialog).focus();
    }
    return () => {
      // Only when the focus has nowhere better to be: if the user (or the next dialog) put it elsewhere, leave it.
      const active = document.activeElement;
      const lost = !active || active === document.body || !!dialog?.contains(active);
      if (opener instanceof HTMLElement && opener.isConnected && lost) {
        opener.focus();
      }
    };
  }, [ref, renderTimeFocus]);

  if (!openName || !visible) {
    return null;
  }

  function close(e: SyntheticEvent | null) {
    if (!canClose) return;
    e?.preventDefault();
    if (onClose) {
      onClose();
    } else {
      setOpenName('');
    }
  }

  return createPortal (
    // The backdrop scrolls and the dialog is centred with auto margins: a dialog taller than the window (an error
    // message, a CAPTCHA) still has its buttons within reach, which a fixed top offset would push off the screen.
    // The top padding also clears the top bar (h-9 and its border), which sits above dialogs: a tall dialog's title
    // would otherwise be under it.
    <div className="fixed inset-0 z-50 flex overflow-y-auto bg-black/40 p-4 pt-[calc(2.25rem+1px+1rem)]">
      <div ref={ref} role="dialog" aria-modal="true" aria-labelledby={titleId} tabIndex={-1} className="m-auto rounded border border-line bg-canvas text-fg shadow-xl outline-none">
        <div data-dialog-titlebar className="flex h-9 items-center gap-2 rounded-t border-b border-line bg-chrome pl-4 pr-1.5">
          <div id={titleId} className="font-semibold">
            {title}
          </div>
          {canClose && (
            <CloseButton onClick={close}>
              <LuX size={15} aria-hidden="true" />
            </CloseButton>
          )}
        </div>
        {cloneElement(children as React.ReactElement<any>, { onCloseModal: close }) }
      </div>
    </div>,
    document.body
  )
}
