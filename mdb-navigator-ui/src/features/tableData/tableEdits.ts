import type { TableChange, TableData } from '../../models/tableData/tableData';

// The changes made in the Edit Data tab, kept beside the rows as they were loaded. Nothing here touches React or the
// network; the tab turns an EditState into the list the server applies (buildChanges). Every function returns a new
// state and leaves the one it was given as it was.

export interface EditState {
  // rowIndex → (columnIndex → new value); null means SQL NULL. A row with no edits is not in the map.
  edits: Map<number, Map<number, string | null>>;
  deleted: Set<number>;
  // Added rows, in the order added. values: columnIndex → value; a column not in the map gets its DEFAULT.
  added: { id: number; values: Map<number, string | null> }[];
  nextAddedId: number;
}

export const emptyEdits: EditState = { edits: new Map(), deleted: new Set(), added: [], nextAddedId: 1 };

// Where a change in the list sent to the server came from, so an error naming change n can point at the row.
export type ChangeOrigin = { kind: 'row'; rowIndex: number } | { kind: 'added'; addedId: number };

// Whether a display position still names a cell of the grid. A remembered position can outlive its row: a successful
// apply clears the added rows at once, while the reload that brings them back as loaded rows arrives later.
export function isCellInGrid(data: TableData, state: EditState, position: { row: number; column: number }): boolean {
  return position.row >= 0 && position.row < data.rows.length + state.added.length
    && position.column >= 0 && position.column < data.columns.length;
}

// The grid shows the loaded rows first, then the added ones; a display row index counts both. The index must be
// inside the grid (isCellInGrid).
export function rowOrigin(data: TableData, state: EditState, displayIndex: number): ChangeOrigin {
  return displayIndex < data.rows.length
    ? { kind: 'row', rowIndex: displayIndex }
    : { kind: 'added', addedId: state.added[displayIndex - data.rows.length].id };
}

// The inverse of rowOrigin: where a row stands in the grid; -1 when it is gone (an added row that was removed).
export function displayIndexOf(data: TableData, state: EditState, origin: ChangeOrigin): number {
  if (origin.kind === 'row') {
    return origin.rowIndex;
  }
  const index = state.added.findIndex(a => a.id === origin.addedId);
  return index === -1 ? -1 : data.rows.length + index;
}

// What a cell shows now. 'default': a cell of an added row nobody set; its value stays null and the INSERT leaves it out.
export interface CellView {
  value: string | null;
  kind: 'loaded' | 'edited' | 'new' | 'default';
}

export function cellView(data: TableData, state: EditState, origin: ChangeOrigin, columnIndex: number): CellView {
  if (origin.kind === 'row') {
    const edited = state.edits.get(origin.rowIndex);
    return edited?.has(columnIndex)
      ? { value: edited.get(columnIndex) ?? null, kind: 'edited' }
      : { value: loadedValue(data, origin.rowIndex, columnIndex), kind: 'loaded' };
  }
  const added = state.added.find(a => a.id === origin.addedId);
  return added?.values.has(columnIndex)
    ? { value: added.values.get(columnIndex) ?? null, kind: 'new' }
    : { value: null, kind: 'default' };
}

// The toolbar's and the menu's name for what deleting this row does.
export function deleteActionLabel(state: EditState, origin: ChangeOrigin): string {
  if (origin.kind === 'added') {
    return 'Remove row';
  }
  return state.deleted.has(origin.rowIndex) ? 'Restore row' : 'Delete row';
}

function loadedValue(data: TableData, rowIndex: number, columnIndex: number): string | null {
  return data.rows[rowIndex]?.values[columnIndex] ?? null;
}

// Whether a column can be written at all (not generated, not an identity ALWAYS column, not binary).
export function canEditColumn(data: TableData, columnIndex: number): boolean {
  return data.hasPrimaryKey && data.columns[columnIndex]?.readOnly === null;
}

// A row can be changed or deleted when it can be named exactly: the table has a primary key and none of the key's
// values was cut for size.
export function canEditRow(data: TableData, rowIndex: number): boolean {
  if (!data.hasPrimaryKey) {
    return false;
  }
  const cut = data.rows[rowIndex]?.cut;
  if (!cut) {
    return true;
  }
  return !data.columns.some((c, index) => c.keyPosition !== null && cut.includes(index));
}

// False: no primary key, a read-only column, a cut value, or a row whose key value is cut.
export function canEditCell(data: TableData, rowIndex: number, columnIndex: number): boolean {
  return canEditRow(data, rowIndex)
    && canEditColumn(data, columnIndex)
    && !(data.rows[rowIndex].cut?.includes(columnIndex) ?? false);
}

// canEditCell for a row as the grid shows it (loaded or added): a deleted row takes no edits, an added row only needs
// a writable column.
export function canEditDisplayCell(data: TableData, state: EditState, origin: ChangeOrigin, columnIndex: number): boolean {
  if (origin.kind === 'added') {
    return canEditColumn(data, columnIndex);
  }
  return !state.deleted.has(origin.rowIndex) && canEditCell(data, origin.rowIndex, columnIndex);
}

// The value a typed text stands for. emptyIsNull: on Oracle an empty text is NULL, and the grid shows it before it is applied. Only a loaded empty value
// stays one: an empty CLOB isn't NULL.
export function typedValue(data: TableData, origin: ChangeOrigin, columnIndex: number, text: string | null, emptyIsNull: boolean): string | null {
  return emptyIsNull && text === '' && !(origin.kind === 'row' && loadedValue(data, origin.rowIndex, columnIndex) === '') ? null : text;
}

export function setCell(state: EditState, data: TableData, rowIndex: number, columnIndex: number, value: string | null): EditState {
  // A deleted row has no edits (toggleDeleted dropped them); it must not get new ones.
  if (state.deleted.has(rowIndex)) {
    return state;
  }
  const edits = new Map(state.edits);
  const row = new Map(edits.get(rowIndex));
  if (value === loadedValue(data, rowIndex, columnIndex)) {
    // Back to what was loaded: not a change any more. (NULL and the empty string are different values.)
    row.delete(columnIndex);
  } else {
    row.set(columnIndex, value);
  }
  if (row.size === 0) {
    edits.delete(rowIndex);
  } else {
    edits.set(rowIndex, row);
  }
  return { ...state, edits };
}

export function revertCell(state: EditState, rowIndex: number, columnIndex: number): EditState {
  const row = state.edits.get(rowIndex);
  if (!row?.has(columnIndex)) {
    return state;
  }
  const edits = new Map(state.edits);
  const next = new Map(row);
  next.delete(columnIndex);
  if (next.size === 0) {
    edits.delete(rowIndex);
  } else {
    edits.set(rowIndex, next);
  }
  return { ...state, edits };
}

// Deleting a row also drops its edits, so a change list never holds both an update and a delete of the same row.
export function toggleDeleted(state: EditState, rowIndex: number): EditState {
  const deleted = new Set(state.deleted);
  if (deleted.has(rowIndex)) {
    deleted.delete(rowIndex);
    return { ...state, deleted };
  }
  deleted.add(rowIndex);
  const edits = new Map(state.edits);
  edits.delete(rowIndex);
  return { ...state, deleted, edits };
}

export function addRow(state: EditState): EditState {
  return {
    ...state,
    added: [...state.added, { id: state.nextAddedId, values: new Map() }],
    nextAddedId: state.nextAddedId + 1,
  };
}

export function removeAddedRow(state: EditState, addedId: number): EditState {
  return { ...state, added: state.added.filter(a => a.id !== addedId) };
}

export function setAddedCell(state: EditState, addedId: number, columnIndex: number, value: string | null): EditState {
  return {
    ...state,
    added: state.added.map(a => (a.id === addedId ? { ...a, values: new Map(a.values).set(columnIndex, value) } : a)),
  };
}

// Back to DEFAULT: the column is left out of the INSERT.
export function clearAddedCell(state: EditState, addedId: number, columnIndex: number): EditState {
  return {
    ...state,
    added: state.added.map(a => {
      if (a.id !== addedId || !a.values.has(columnIndex)) {
        return a;
      }
      const values = new Map(a.values);
      values.delete(columnIndex);
      return { ...a, values };
    }),
  };
}

// Deleted rows + rows with edits + added rows: what the toolbar counts and what the server is asked to do.
export function changeCount(state: EditState): number {
  return state.deleted.size + state.edits.size + state.added.length;
}

// The changes to send, in the order the server runs them (deletes, then updates, then inserts; each by row order or
// the order added), with where each came from.
export function buildChanges(data: TableData, state: EditState): { changes: TableChange[]; origins: ChangeOrigin[] } {
  const changes: TableChange[] = [];
  const origins: ChangeOrigin[] = [];
  const byNumber = (a: number, b: number) => a - b;

  // The row's primary key as loaded, in the key's own order (a two-column key is not in column order necessarily).
  const keyColumns = data.columns
    .map((column, index) => ({ index, position: column.keyPosition }))
    .filter((c): c is { index: number; position: number } => c.position !== null)
    .sort((a, b) => a.position - b.position);
  const keyOf = (rowIndex: number) => keyColumns.map(c => loadedValue(data, rowIndex, c.index) ?? '');

  for (const rowIndex of [...state.deleted].sort(byNumber)) {
    changes.push({ kind: 'Delete', key: keyOf(rowIndex), cells: [] });
    origins.push({ kind: 'row', rowIndex });
  }

  for (const rowIndex of [...state.edits.keys()].sort(byNumber)) {
    const row = state.edits.get(rowIndex)!;
    changes.push({
      kind: 'Update',
      key: keyOf(rowIndex),
      cells: [...row.keys()].sort(byNumber).map(columnIndex => ({
        column: data.columns[columnIndex].name,
        value: row.get(columnIndex) ?? null,
        original: loadedValue(data, rowIndex, columnIndex),
      })),
    });
    origins.push({ kind: 'row', rowIndex });
  }

  for (const added of state.added) {
    changes.push({
      kind: 'Insert',
      key: null,
      cells: [...added.values.keys()].sort(byNumber).map(columnIndex => ({
        column: data.columns[columnIndex].name,
        value: added.values.get(columnIndex) ?? null,
        original: null,
      })),
    });
    origins.push({ kind: 'added', addedId: added.id });
  }

  return { changes, origins };
}
