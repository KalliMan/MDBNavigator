import { describe, expect, it } from 'vitest';
import type { TableData, TableDataColumn } from '../../models/tableData/tableData';
import {
  addRow, buildChanges, canEditCell, canEditRow, cellView, changeCount, clearAddedCell, displayIndexOf, emptyEdits,
  isCellInGrid, removeAddedRow, revertCell, rowOrigin, setAddedCell, setCell, toggleDeleted, typedValue,
} from './tableEdits';

function column(name: string, extra: Partial<TableDataColumn> = {}): TableDataColumn {
  return {
    name, dataTypeName: 'text', category: 'Text', isNullable: true, keyPosition: null, hasDefault: false, readOnly: null,
    ...extra,
  };
}

// id (key), name, note (nullable), total (generated), in four rows.
function table(overrides: Partial<TableData> = {}): TableData {
  return {
    connectionId: 'c', dataSource: 'ds', databaseName: 'db', schema: 'public', table: 't',
    columns: [
      column('id', { keyPosition: 1, isNullable: false, category: 'Number' }),
      column('name'),
      column('note'),
      column('total', { readOnly: 'Generated' }),
    ],
    hasPrimaryKey: true,
    rows: [
      { values: ['1', 'one', null, '2'], cut: null },
      { values: ['2', 'two', '', '4'], cut: null },
      { values: ['3', 'three', 'x', '6'], cut: null },
      { values: ['4', 'four', 'y', '8'], cut: null },
    ],
    hasMore: false,
    ...overrides,
  };
}

describe('setCell', () => {
  it('records a new value and counts the row once', () => {
    const data = table();
    let state = setCell(emptyEdits, data, 0, 1, 'uno');
    state = setCell(state, data, 0, 2, 'n');
    expect(state.edits.get(0)?.get(1)).toBe('uno');
    expect(changeCount(state)).toBe(1);
  });

  it('removes an edit that is equal to the loaded value, and the row with its last edit', () => {
    const data = table();
    let state = setCell(emptyEdits, data, 0, 1, 'uno');
    state = setCell(state, data, 0, 1, 'one');
    expect(state.edits.size).toBe(0);
    expect(changeCount(state)).toBe(0);
  });

  it('tells NULL and the empty string apart', () => {
    const data = table();
    // Row 0's note is NULL, row 1's is ''.
    expect(setCell(emptyEdits, data, 0, 2, '').edits.get(0)?.get(2)).toBe('');
    expect(setCell(emptyEdits, data, 0, 2, null).edits.size).toBe(0);
    expect(setCell(emptyEdits, data, 1, 2, null).edits.get(1)?.get(2)).toBeNull();
    expect(setCell(emptyEdits, data, 1, 2, '').edits.size).toBe(0);
  });

  it('does not change the state it was given', () => {
    const data = table();
    const before = setCell(emptyEdits, data, 0, 1, 'uno');
    setCell(before, data, 0, 1, 'eins');
    expect(before.edits.get(0)?.get(1)).toBe('uno');
    expect(emptyEdits.edits.size).toBe(0);
  });

  it('ignores a deleted row', () => {
    const data = table();
    const state = setCell(toggleDeleted(emptyEdits, 0), data, 0, 1, 'uno');
    expect(state.edits.size).toBe(0);
  });
});

describe('typedValue', () => {
  const row = (rowIndex: number) => ({ kind: 'row' as const, rowIndex });

  it('makes NULL of an empty text on Oracle only', () => {
    expect(typedValue(table(), row(0), 1, '', true)).toBeNull();
    expect(typedValue(table(), { kind: 'added', addedId: 1 }, 1, '', true)).toBeNull();
    expect(typedValue(table(), row(0), 1, '', false)).toBe('');
    expect(typedValue(table(), row(0), 1, ' ', true)).toBe(' ');
    expect(typedValue(table(), row(0), 1, null, true)).toBeNull();
  });

  it('keeps an empty text that was loaded, such as an empty CLOB', () => {
    expect(typedValue(table(), row(1), 2, '', true)).toBe('');
  });
});

describe('revertCell', () => {
  it('drops one edit and the row when it was the last', () => {
    const data = table();
    let state = setCell(setCell(emptyEdits, data, 0, 1, 'uno'), data, 0, 2, 'n');
    state = revertCell(state, 0, 1);
    expect(state.edits.get(0)?.has(1)).toBe(false);
    expect(changeCount(state)).toBe(1);
    state = revertCell(state, 0, 2);
    expect(changeCount(state)).toBe(0);
  });
});

describe('toggleDeleted', () => {
  it('drops the row\'s edits and toggles back', () => {
    const data = table();
    let state = setCell(emptyEdits, data, 1, 1, 'zwei');
    state = toggleDeleted(state, 1);
    expect(state.deleted.has(1)).toBe(true);
    expect(state.edits.size).toBe(0);
    expect(changeCount(state)).toBe(1);
    state = toggleDeleted(state, 1);
    expect(state.deleted.size).toBe(0);
    expect(changeCount(state)).toBe(0);
  });
});

describe('added rows', () => {
  it('gives each its own id, with no values until one is set', () => {
    let state = addRow(addRow(emptyEdits));
    expect(state.added.map(a => a.id)).toEqual([1, 2]);
    expect(state.added[0].values.size).toBe(0);
    expect(changeCount(state)).toBe(2);
    state = setAddedCell(state, 2, 1, 'new');
    expect(state.added[1].values.get(1)).toBe('new');
    expect(state.added[0].values.size).toBe(0);
  });

  it('keeps NULL as a value and goes back to DEFAULT with clearAddedCell', () => {
    let state = setAddedCell(addRow(emptyEdits), 1, 2, null);
    expect(state.added[0].values.has(2)).toBe(true);
    state = clearAddedCell(state, 1, 2);
    expect(state.added[0].values.has(2)).toBe(false);
  });

  it('removes a row, and does not reuse its id', () => {
    let state = removeAddedRow(addRow(addRow(emptyEdits)), 1);
    expect(state.added.map(a => a.id)).toEqual([2]);
    state = addRow(state);
    expect(state.added.map(a => a.id)).toEqual([2, 3]);
  });
});

describe('changeCount', () => {
  it('adds deleted rows, edited rows and added rows', () => {
    const data = table();
    let state = setCell(setCell(emptyEdits, data, 0, 1, 'uno'), data, 0, 2, 'n');
    state = toggleDeleted(state, 2);
    state = addRow(addRow(state));
    expect(changeCount(state)).toBe(4);
  });
});

describe('canEditCell and canEditRow', () => {
  it('allows an ordinary cell', () => {
    const data = table();
    expect(canEditRow(data, 0)).toBe(true);
    expect(canEditCell(data, 0, 1)).toBe(true);
  });

  it('refuses a read-only column', () => {
    expect(canEditCell(table(), 0, 3)).toBe(false);
  });

  it('refuses a cut value but not the rest of its row', () => {
    const data = table();
    data.rows[0] = { values: ['1', 'one', 'cut text', '2'], cut: [2] };
    expect(canEditCell(data, 0, 2)).toBe(false);
    expect(canEditCell(data, 0, 1)).toBe(true);
    expect(canEditRow(data, 0)).toBe(true);
  });

  it('refuses the whole row when a key value is cut', () => {
    const data = table();
    data.rows[0] = { values: ['1', 'one', null, '2'], cut: [0] };
    expect(canEditRow(data, 0)).toBe(false);
    expect(canEditCell(data, 0, 1)).toBe(false);
  });

  it('refuses everything without a primary key', () => {
    const data = table({ hasPrimaryKey: false });
    expect(canEditRow(data, 0)).toBe(false);
    expect(canEditCell(data, 0, 1)).toBe(false);
  });
});

describe('buildChanges', () => {
  it('orders deletes, then updates, then inserts, and names where each came from', () => {
    const data = table();
    let state = setCell(emptyEdits, data, 2, 1, 'drei');
    state = setCell(state, data, 0, 1, 'uno');
    state = toggleDeleted(toggleDeleted(state, 3), 1);
    state = setAddedCell(addRow(addRow(state)), 2, 1, 'late');
    const { changes, origins } = buildChanges(data, state);
    expect(changes.map(c => c.kind)).toEqual(['Delete', 'Delete', 'Update', 'Update', 'Insert', 'Insert']);
    expect(origins).toEqual([
      { kind: 'row', rowIndex: 1 }, { kind: 'row', rowIndex: 3 },
      { kind: 'row', rowIndex: 0 }, { kind: 'row', rowIndex: 2 },
      { kind: 'added', addedId: 1 }, { kind: 'added', addedId: 2 },
    ]);
  });

  it('sends the loaded value as original, the key as loaded, and no cells for a delete', () => {
    const data = table();
    const state = toggleDeleted(setCell(emptyEdits, data, 0, 1, 'uno'), 2);
    const { changes } = buildChanges(data, state);
    expect(changes[0]).toEqual({ kind: 'Delete', key: ['3'], cells: [] });
    expect(changes[1]).toEqual({
      kind: 'Update', key: ['1'], cells: [{ column: 'name', value: 'uno', original: 'one' }],
    });
  });

  it('keeps NULL as null in value and original', () => {
    const data = table();
    const state = setCell(setCell(emptyEdits, data, 0, 2, 'now text'), data, 2, 2, null);
    const { changes } = buildChanges(data, state);
    expect(changes[0].cells).toEqual([{ column: 'note', value: 'now text', original: null }]);
    expect(changes[1].cells).toEqual([{ column: 'note', value: null, original: 'x' }]);
  });

  it('puts the key values of a two-column key in key order, not column order', () => {
    const data = table({
      columns: [
        column('b', { keyPosition: 2, isNullable: false }),
        column('a', { keyPosition: 1, isNullable: false }),
        column('v'),
      ],
      rows: [{ values: ['bee', 'ay', 'x'], cut: null }],
    });
    const { changes } = buildChanges(data, toggleDeleted(emptyEdits, 0));
    expect(changes[0].key).toEqual(['ay', 'bee']);
  });

  it('writes an added row\'s given cells only, and no cells for a row left alone', () => {
    const data = table();
    let state = addRow(addRow(emptyEdits));
    state = setAddedCell(setAddedCell(state, 1, 2, null), 1, 1, 'new');
    const { changes } = buildChanges(data, state);
    expect(changes[0]).toEqual({
      kind: 'Insert', key: null,
      cells: [{ column: 'name', value: 'new', original: null }, { column: 'note', value: null, original: null }],
    });
    expect(changes[1]).toEqual({ kind: 'Insert', key: null, cells: [] });
  });

  it('gives an empty list for no changes', () => {
    expect(buildChanges(table(), emptyEdits)).toEqual({ changes: [], origins: [] });
  });
});

describe('isCellInGrid', () => {
  it('accepts loaded and added rows, and refuses a row past them', () => {
    const data = table();
    const state = addRow(emptyEdits);
    expect(isCellInGrid(data, state, { row: 3, column: 0 })).toBe(true);
    expect(isCellInGrid(data, state, { row: 4, column: 3 })).toBe(true);
    expect(isCellInGrid(data, state, { row: 5, column: 0 })).toBe(false);
    expect(isCellInGrid(data, state, { row: 0, column: 4 })).toBe(false);
  });

  it('refuses a cell of an added row once the added rows are cleared (an apply before its reload)', () => {
    const data = table();
    expect(isCellInGrid(data, addRow(emptyEdits), { row: 4, column: 1 })).toBe(true);
    expect(isCellInGrid(data, emptyEdits, { row: 4, column: 1 })).toBe(false);
  });
});

describe('rowOrigin and displayIndexOf', () => {
  it('count the loaded rows first, then the added ones, and go back and forth', () => {
    const data = table();
    const state = addRow(addRow(emptyEdits));
    expect(rowOrigin(data, state, 2)).toEqual({ kind: 'row', rowIndex: 2 });
    expect(rowOrigin(data, state, 4)).toEqual({ kind: 'added', addedId: 1 });
    expect(rowOrigin(data, state, 5)).toEqual({ kind: 'added', addedId: 2 });
    expect(displayIndexOf(data, state, { kind: 'row', rowIndex: 3 })).toBe(3);
    expect(displayIndexOf(data, state, { kind: 'added', addedId: 2 })).toBe(5);
    expect(displayIndexOf(data, removeAddedRow(state, 2), { kind: 'added', addedId: 2 })).toBe(-1);
  });
});

describe('cellView', () => {
  it('shows loaded, edited, new and default values', () => {
    const data = table();
    const state = setAddedCell(addRow(setCell(emptyEdits, data, 0, 1, 'uno')), 1, 1, 'fresh');
    expect(cellView(data, state, { kind: 'row', rowIndex: 0 }, 1)).toEqual({ value: 'uno', kind: 'edited' });
    expect(cellView(data, state, { kind: 'row', rowIndex: 0 }, 2)).toEqual({ value: null, kind: 'loaded' });
    expect(cellView(data, state, { kind: 'row', rowIndex: 1 }, 1)).toEqual({ value: 'two', kind: 'loaded' });
    expect(cellView(data, state, { kind: 'added', addedId: 1 }, 1)).toEqual({ value: 'fresh', kind: 'new' });
    expect(cellView(data, state, { kind: 'added', addedId: 1 }, 2)).toEqual({ value: null, kind: 'default' });
  });

  it('keeps an edit to NULL apart from a loaded NULL', () => {
    const data = table();
    const state = setCell(emptyEdits, data, 1, 2, null);
    expect(cellView(data, state, { kind: 'row', rowIndex: 1 }, 2)).toEqual({ value: null, kind: 'edited' });
  });
});
