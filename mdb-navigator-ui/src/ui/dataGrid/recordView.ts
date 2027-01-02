// The record view shows one row as a list of its columns, in a dialog or in a panel beside the grid.

export type RecordViewForm = 'dialog' | 'panel';

const STORAGE_KEY = 'mdbnavigator.recordView';

// The form used last, which "View record" opens. Only this word is ever stored: never a value from a row.
export function storedRecordView(): RecordViewForm {
  try {
    return localStorage.getItem(STORAGE_KEY) === 'panel' ? 'panel' : 'dialog';
  } catch {
    // Storage blocked (private mode, a browser policy): the dialog, as on the first visit.
    return 'dialog';
  }
}

export function storeRecordView(form: RecordViewForm): void {
  try {
    localStorage.setItem(STORAGE_KEY, form);
  } catch {
    // Not remembered for the next time, but the form on screen still changes.
  }
}

// The columns whose name contains the text (case-insensitive, trimmed), as indexes; all of them for an empty one.
export function matchingColumns(columns: { name: string }[], text: string): number[] {
  const needle = text.trim().toLowerCase();
  const found: number[] = [];
  columns.forEach((column, index) => {
    if (column.name.toLowerCase().includes(needle)) {
      found.push(index);
    }
  });
  return found;
}

// Alt+ArrowUp and Alt+ArrowDown go to another row. The search box and table listen with this, and so does each form
// around them, for a focus on its own buttons; a key handled once is marked so.
export function handleRowKeys(
  e: { key: string; altKey: boolean; defaultPrevented: boolean; preventDefault: () => void },
  onMove: (delta: 1 | -1) => void,
): void {
  if (!e.defaultPrevented && e.altKey && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
    e.preventDefault();
    onMove(e.key === 'ArrowUp' ? -1 : 1);
  }
}
