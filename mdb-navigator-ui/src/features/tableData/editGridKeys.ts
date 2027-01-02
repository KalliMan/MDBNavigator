// What a key does in the Edit Data grid when no cell is being edited. Pure, so it can be tested without a browser.

export type GridKeyAction =
  // Arrows; Tab and Shift+Tab move one cell right or left.
  | { type: 'move'; rowDelta: number; columnDelta: number }
  // Enter, F2: edit the active cell (in place, or in the dialog when its value needs one).
  | { type: 'edit' }
  // Shift+F2: edit the active cell in the dialog, whatever its value.
  | { type: 'editInDialog' }
  // Ctrl+C: the active cell's value to the clipboard.
  | { type: 'copy' }
  | { type: 'none' };

const NONE: GridKeyAction = { type: 'none' };

// ctrlKey: with Ctrl (or Cmd, which the caller passes the same way) the browser's and the grid's own shortcuts apply, so
// the key means nothing here, except Ctrl+C: the grid has no text selection for the browser to copy. With Shift it stays
// the browser's, as one cell has no headers to copy along.
export function gridKeyAction(key: string, shiftKey: boolean, ctrlKey: boolean): GridKeyAction {
  if (ctrlKey) {
    // 'C' too: Caps Lock gives the capital.
    return !shiftKey && (key === 'c' || key === 'C') ? { type: 'copy' } : NONE;
  }
  switch (key) {
    case 'ArrowUp': return { type: 'move', rowDelta: -1, columnDelta: 0 };
    case 'ArrowDown': return { type: 'move', rowDelta: 1, columnDelta: 0 };
    case 'ArrowLeft': return { type: 'move', rowDelta: 0, columnDelta: -1 };
    case 'ArrowRight': return { type: 'move', rowDelta: 0, columnDelta: 1 };
    case 'Tab': return { type: 'move', rowDelta: 0, columnDelta: shiftKey ? -1 : 1 };
    case 'Enter': return { type: 'edit' };
    case 'F2': return shiftKey ? { type: 'editInDialog' } : { type: 'edit' };
    default: return NONE;
  }
}

// A value longer than this is edited in the dialog, not in the cell.
const MAX_IN_PLACE_LENGTH = 200;

// Whether a value is edited in the dialog rather than in place: a text input drops line breaks, and a long value
// doesn't fit a cell.
export function needsDialog(value: string | null): boolean {
  return value !== null && (/[\r\n]/.test(value) || value.length > MAX_IN_PLACE_LENGTH);
}
