import { useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from 'react';
import type { KeyboardEvent, MouseEvent, PointerEvent } from 'react';
import { useVirtualizer } from '@tanstack/react-virtual';
import { LuKeyRound } from 'react-icons/lu';
import Menus from '../../ui/contextMenu/Menus';
import { CELL_PADDING, computeColumnWidths, headerWidths } from '../../ui/dataGrid/columnWidths';
import type { DataGridColumn } from '../../ui/dataGrid/DataGrid';
import { formatCell } from '../../ui/dataGrid/formatCell';
import { clampMenuPosition, columnOffsets, HEADER_HEIGHT, ROW_HEIGHT, scrollToReveal } from '../../ui/dataGrid/gridGeometry';
import type { CellPosition } from '../../ui/dataGrid/selection';
import { MAX_VALUE_CHARS } from '../../models/tableData/tableDataLimits';
import type { ColumnReadOnlyReason, TableData } from '../../models/tableData/tableData';
import type { CoordPosition } from '../../types/coordPosition';
import { gridKeyAction, needsDialog } from './editGridKeys';
import {
  canEditDisplayCell, canEditRow, cellView, deleteActionLabel, displayIndexOf, rowOrigin,
} from './tableEdits';
import type { ChangeOrigin, EditState } from './tableEdits';

interface Props {
  data: TableData;
  edits: EditState;
  // The active cell, in display rows: the loaded rows first, then the added ones.
  active: CellPosition | null;
  onActiveChange: (position: CellPosition | null) => void;
  // A cell edited in place was finished with this text.
  onCommit: (position: CellPosition, text: string) => void;
  onEditInDialog: (position: CellPosition) => void;
  onCopy: (position: CellPosition) => void;
  onSetNull: (position: CellPosition) => void;
  onRevert: (position: CellPosition) => void;
  onToggleDelete: (position: CellPosition) => void;
  // The row an apply failed on: outlined, and scrolled into view when it is set.
  failedRow: ChangeOrigin | null;
}

const OVERSCAN = 20;
// The context menu's size, for keeping it inside the window (six items and two separators).
const MENU_SIZE = { width: 250, height: 228 };

const READ_ONLY_TEXT: Record<ColumnReadOnlyReason, string> = {
  Generated: 'A generated column: the database computes it.',
  Identity: 'An identity column: the database numbers it.',
  Binary: 'Binary data: not edited here.',
  Hidden: 'Encrypted, or masked for this login: what you see is not the value, so it is not edited here.',
  Unsupported: 'Values of this type are not edited here.',
};

// What a pointer event is over: a row-number cell (column null) or a data cell, or neither.
function cellFromTarget(target: EventTarget): { row: number; column: number | null } | null {
  const element = target instanceof Element ? target.closest<HTMLElement>('[data-row]') : null;
  if (!element) {
    return null;
  }
  return {
    row: Number(element.dataset.row),
    column: element.dataset.col === undefined ? null : Number(element.dataset.col),
  };
}

interface CellInputProps {
  initial: string;
  label: string;
  numeric: boolean;
  // keyboard: the user finished with a key, so the focus goes back to the grid (a click elsewhere keeps the focus
  // where the user put it). text is null when nothing was typed or the edit was cancelled.
  onFinish: (text: string | null, move: 'none' | 'next' | 'previous', keyboard: boolean) => void;
}

// The text box that replaces a cell while it is edited in place. Enter finishes and stays, Tab and Shift+Tab finish and
// move, Escape cancels, and leaving it (a click elsewhere) finishes too.
function CellInput({ initial, label, numeric, onFinish }: CellInputProps) {
  const ref = useRef<HTMLInputElement>(null);
  const [text, setText] = useState(initial);
  // Whether the user typed anything: a NULL cell opened and left again stays NULL, not an empty string.
  const touched = useRef(false);
  // Finishing by key unmounts the input, which some browsers answer with a blur: it must not finish a second time.
  const done = useRef(false);

  useEffect(() => {
    ref.current?.focus();
    ref.current?.select();
  }, []);

  function finish(cancel: boolean, move: 'none' | 'next' | 'previous', keyboard: boolean) {
    if (done.current) {
      return;
    }
    done.current = true;
    onFinish(!cancel && touched.current ? text : null, move, keyboard);
  }

  function handleKeyDown(e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === 'Enter') {
      e.preventDefault();
      finish(false, 'none', true);
    } else if (e.key === 'Escape') {
      e.preventDefault();
      finish(true, 'none', true);
    } else if (e.key === 'Tab') {
      e.preventDefault();
      finish(false, e.shiftKey ? 'previous' : 'next', true);
    }
    // Any key stays in the input: the grid must not also act on it.
    e.stopPropagation();
  }

  return (
    <input
      ref={ref}
      type="text"
      aria-label={label}
      value={text}
      spellCheck={false}
      autoComplete="off"
      onChange={e => { touched.current = true; setText(e.target.value); }}
      onKeyDown={handleKeyDown}
      onBlur={() => finish(false, 'none', false)}
      className={`block h-full w-full bg-canvas px-2 font-mono text-[13px] leading-6 text-fg outline-2 -outline-offset-2 outline-accent ${numeric ? 'text-right' : ''}`}
    />
  );
}

// The Edit Data tab's grid: virtualized rows (the loaded rows, then the added ones), one active cell moved with the
// keys, and a cell edited in place. It only shows state and reports what the user did; the tab owns the changes
// (tableEdits.ts). A separate component from the result grid on purpose: that one is read-only and shared.
export default function EditGrid({
  data, edits, active, onActiveChange, onCommit, onEditInDialog, onCopy, onSetNull, onRevert, onToggleDelete, failedRow,
}: Props) {
  const scrollRef = useRef<HTMLDivElement>(null);
  // Set while a click focuses the grid. The grid's focus handler runs inside the click's own handler, before React has
  // rendered the clicked cell as active, so without this it would see no active cell and make the first one active.
  const clickFocus = useRef(false);
  const gridId = useId();
  const [editing, setEditing] = useState<CellPosition | null>(null);
  const [menu, setMenu] = useState<CoordPosition | null>(null);

  const columns = data.columns;
  const rowCount = data.rows.length + edits.added.length;

  // Measured once per load (the tab keys the grid by its load): columns stay put while the user edits.
  const widths = useMemo(() => {
    const gridColumns: DataGridColumn[] = data.columns.map(c => ({ name: c.name, typeName: c.dataTypeName, category: c.category }));
    return data.rows.length > 0
      ? computeColumnWidths(gridColumns, data.rows.map(r => r.values))
      : headerWidths(gridColumns);
  }, [data]);
  const rowNumberWidth = Math.max(44, String(rowCount).length * 8 + CELL_PADDING);
  const totalWidth = rowNumberWidth + widths.reduce((sum, w) => sum + w, 0);
  const offsets = useMemo(() => columnOffsets(widths, rowNumberWidth), [widths, rowNumberWidth]);

  const virtualizer = useVirtualizer({
    count: rowCount,
    getScrollElement: () => scrollRef.current,
    estimateSize: () => ROW_HEIGHT,
    overscan: OVERSCAN,
  });
  const columnVirtualizer = useVirtualizer({
    horizontal: true,
    count: columns.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: index => widths[index],
    paddingStart: rowNumberWidth,
    overscan: 3,
  });
  const visibleColumns = columnVirtualizer.getVirtualItems().map(item => item.index);
  useLayoutEffect(() => {
    columnVirtualizer.measure();
  }, [columnVirtualizer, widths, rowNumberWidth]);

  // Rows have a fixed height, so where a cell is follows from arithmetic (as in the result grid).
  const revealCell = useCallback((position: CellPosition) => {
    const container = scrollRef.current;
    if (!container) {
      return;
    }
    const next = scrollToReveal(
      {
        scrollTop: container.scrollTop,
        scrollLeft: container.scrollLeft,
        clientWidth: container.clientWidth,
        clientHeight: container.clientHeight,
      },
      { top: HEADER_HEIGHT + position.row * ROW_HEIGHT, left: offsets[position.column], width: widths[position.column], height: ROW_HEIGHT },
      { top: HEADER_HEIGHT, left: rowNumberWidth },
    );
    if (next.scrollTop !== container.scrollTop) {
      container.scrollTop = next.scrollTop;
    }
    if (next.scrollLeft !== container.scrollLeft) {
      container.scrollLeft = next.scrollLeft;
    }
  }, [offsets, widths, rowNumberWidth]);

  // The active cell can be moved from outside too (a row was added): it is always brought into view.
  useEffect(() => {
    if (active) {
      revealCell(active);
    }
  }, [active, revealCell]);

  const failedIndex = failedRow ? displayIndexOf(data, edits, failedRow) : -1;
  useEffect(() => {
    if (failedIndex >= 0) {
      virtualizer.scrollToIndex(failedIndex, { align: 'center' });
    }
  }, [failedIndex, virtualizer]);

  function focusGrid() {
    scrollRef.current?.focus({ preventScroll: true });
  }

  function originOf(row: number): ChangeOrigin {
    return rowOrigin(data, edits, row);
  }

  function isDeleted(row: number): boolean {
    const origin = originOf(row);
    return origin.kind === 'row' && edits.deleted.has(origin.rowIndex);
  }

  function canEditAt(position: CellPosition): boolean {
    return canEditDisplayCell(data, edits, originOf(position.row), position.column);
  }

  function startEdit(position: CellPosition, inDialog: boolean) {
    if (!canEditAt(position)) {
      return;
    }
    const { value } = cellView(data, edits, originOf(position.row), position.column);
    if (inDialog || needsDialog(value)) {
      onEditInDialog(position);
    } else {
      setEditing(position);
    }
  }

  function moveActive(rowDelta: number, columnDelta: number): boolean {
    if (!active) {
      return false;
    }
    const next = {
      row: Math.min(rowCount - 1, Math.max(0, active.row + rowDelta)),
      column: Math.min(columns.length - 1, Math.max(0, active.column + columnDelta)),
    };
    if (next.row === active.row && next.column === active.column) {
      return false;
    }
    onActiveChange(next);
    return true;
  }

  function openMenuAtCell(cell: CellPosition) {
    const container = scrollRef.current;
    if (!container) {
      return;
    }
    const element = container.querySelector(`[data-row="${cell.row}"][data-col="${cell.column}"]`);
    // A cell scrolled out of view isn't in the DOM (the grid is virtualized): use the grid's first cell instead.
    const rect = element
      ? element.getBoundingClientRect()
      : (() => {
        const grid = container.getBoundingClientRect();
        return { left: grid.left + rowNumberWidth, bottom: grid.top + HEADER_HEIGHT };
      })();
    setMenu(clampMenuPosition(rect.left + window.scrollX, rect.bottom + window.scrollY, MENU_SIZE, {
      scrollX: window.scrollX,
      scrollY: window.scrollY,
      innerWidth: window.innerWidth,
      innerHeight: window.innerHeight,
    }));
  }

  function handleKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    // Keys from inside (the cell's text box, an open menu) are theirs: React also sends events of portals up to here.
    if (e.target !== e.currentTarget || rowCount === 0 || columns.length === 0) {
      return;
    }
    if (e.key === 'ContextMenu' || (e.shiftKey && e.key === 'F10')) {
      e.preventDefault();
      const current = active ?? { row: virtualizer.range?.startIndex ?? 0, column: 0 };
      if (!active) {
        onActiveChange(current);
      }
      openMenuAtCell(current);
      return;
    }
    if (e.key === 'Escape' && menu) {
      e.preventDefault();
      setMenu(null);
      return;
    }
    const action = gridKeyAction(e.key, e.shiftKey, e.ctrlKey || e.metaKey);
    if (action.type === 'none') {
      return;
    }
    // Before the branch below: with no active cell there is nothing to copy, and the key stays the browser's.
    if (action.type === 'copy') {
      if (active) {
        e.preventDefault();
        onCopy(active);
      }
      return;
    }
    // The first key with nothing active only picks the first visible cell (as in the result grid).
    if (!active) {
      e.preventDefault();
      onActiveChange({ row: virtualizer.range?.startIndex ?? 0, column: 0 });
      return;
    }
    if (action.type === 'move') {
      // Tab at the grid's last (or first) cell leaves the grid: it is a way out, not a trap.
      const moved = moveActive(action.rowDelta, action.columnDelta);
      if (moved || e.key !== 'Tab') {
        e.preventDefault();
      }
    } else {
      e.preventDefault();
      startEdit(active, action.type === 'editInDialog');
    }
  }

  function handlePointerDown(e: PointerEvent<HTMLDivElement>) {
    // A press in the open text box places the caret; it must not end the edit.
    if (e.button !== 0 || e.target instanceof HTMLInputElement) {
      return;
    }
    const cell = cellFromTarget(e.target);
    if (!cell) {
      return;
    }
    onActiveChange({ row: cell.row, column: cell.column ?? active?.column ?? 0 });
    clickFocus.current = true;
    focusGrid();
    clickFocus.current = false;
  }

  function handleDoubleClick(e: MouseEvent<HTMLDivElement>) {
    const cell = cellFromTarget(e.target);
    if (cell && cell.column !== null) {
      const position = { row: cell.row, column: cell.column };
      onActiveChange(position);
      startEdit(position, false);
    }
  }

  function handleContextMenu(e: MouseEvent<HTMLDivElement>) {
    e.preventDefault();
    const cell = cellFromTarget(e.target);
    if (!cell) {
      return;
    }
    onActiveChange({ row: cell.row, column: cell.column ?? active?.column ?? 0 });
    setMenu(clampMenuPosition(e.pageX, e.pageY, MENU_SIZE, {
      scrollX: window.scrollX,
      scrollY: window.scrollY,
      innerWidth: window.innerWidth,
      innerHeight: window.innerHeight,
    }));
  }

  function finishEdit(position: CellPosition, text: string | null, move: 'none' | 'next' | 'previous', keyboard: boolean) {
    setEditing(null);
    if (text !== null) {
      onCommit(position, text);
    }
    if (keyboard) {
      focusGrid();
    }
    if (move !== 'none') {
      const column = Math.min(columns.length - 1, Math.max(0, position.column + (move === 'next' ? 1 : -1)));
      onActiveChange({ row: position.row, column });
    }
  }

  function closeMenu() {
    setMenu(null);
    focusGrid();
  }

  // The menu's items act on the active cell, which a right-click or the menu key has just set.
  function renderMenu() {
    if (!menu || !active) {
      return null;
    }
    const origin = originOf(active.row);
    const writable = canEditAt(active);
    const view = cellView(data, edits, origin, active.column);
    const column = columns[active.column];
    const reverts = view.kind === 'edited' || view.kind === 'new';
    const deletable = origin.kind === 'added' || canEditRow(data, origin.rowIndex);
    const run = (action: () => void) => () => {
      action();
      closeMenu();
    };
    return (
      <Menus id="editGridContextMenu" label="Cell actions" targetPosition={menu} clickedOutside={closeMenu}>
        <Menus.MenuItem onClick={run(() => onCopy(active))}>
          Copy<span className="ml-auto pl-8 text-xs opacity-70">Ctrl+C</span>
        </Menus.MenuItem>
        <Menus.MenuItemSeparator />
        <Menus.MenuItem disabled={!writable} onClick={run(() => startEdit(active, false))}>
          Edit<span className="ml-auto pl-8 text-xs opacity-70">Enter</span>
        </Menus.MenuItem>
        <Menus.MenuItem disabled={!writable} onClick={run(() => startEdit(active, true))}>
          Edit in dialog<span className="ml-auto pl-8 text-xs opacity-70">Shift+F2</span>
        </Menus.MenuItem>
        <Menus.MenuItem disabled={!writable || !column.isNullable} onClick={run(() => onSetNull(active))}>
          Set NULL
        </Menus.MenuItem>
        <Menus.MenuItem disabled={!reverts} onClick={run(() => onRevert(active))}>
          {origin.kind === 'added' ? 'Back to DEFAULT' : 'Revert cell'}
        </Menus.MenuItem>
        <Menus.MenuItemSeparator />
        <Menus.MenuItem disabled={!deletable} onClick={run(() => onToggleDelete(active))}>
          {deleteActionLabel(edits, origin)}
        </Menus.MenuItem>
      </Menus>
    );
  }

  const activeCellId = active && visibleColumns.includes(active.column)
    && virtualizer.getVirtualItems().some(item => item.index === active.row)
    ? `${gridId}-${active.row}-${active.column}` : undefined;

  return (
    // isolate: the sticky header/row-number z-indexes stay inside the grid and never cover menus or popups.
    // select-none: the browser's own text selection would fight the cell editing.
    <div
      ref={scrollRef}
      tabIndex={0}
      role="grid"
      aria-label={`Rows of ${data.table}`}
      aria-rowcount={rowCount + 1}
      aria-colcount={columns.length}
      aria-activedescendant={activeCellId}
      className="isolate rounded-scrollbar h-full select-none overflow-auto bg-canvas font-mono text-[13px] outline-none"
      onKeyDown={handleKeyDown}
      onFocus={e => {
        // Reaching the grid with Tab makes the first visible cell active, so the arrow keys have somewhere to start.
        if (e.target === e.currentTarget && !active && !clickFocus.current && rowCount > 0 && columns.length > 0) {
          onActiveChange({ row: virtualizer.range?.startIndex ?? 0, column: 0 });
        }
      }}
      onScroll={() => {
        if (menu) {
          setMenu(null);
        }
      }}
    >
      <div className="relative min-w-full" style={{ width: totalWidth }}>
        <div
          role="row"
          aria-rowindex={1}
          className="sticky top-0 z-10 h-7 min-w-full border-b border-line bg-chrome font-sans font-semibold"
          style={{ width: totalWidth }}
        >
          <div
            role="columnheader"
            className="sticky left-0 z-[3] h-full border-r border-line bg-chrome"
            style={{ width: rowNumberWidth }}
          >
            <span className="sr-only">Row</span>
          </div>
          {visibleColumns.map(c => {
            const column = columns[c];
            return (
              <div
                key={c}
                role="columnheader"
                aria-colindex={c + 1}
                className={`absolute top-0 flex h-full items-center gap-1 border-r border-line px-2 ${column.category === 'Number' ? 'flex-row-reverse' : ''}`}
                style={{ left: offsets[c], width: widths[c] }}
                title={`${column.name} (${column.dataTypeName})`}
              >
                <span className={`min-w-0 flex-1 truncate ${column.category === 'Number' ? 'text-right' : ''}`}>{column.name}</span>
                {column.keyPosition !== null && (
                  <>
                    <LuKeyRound size={12} className="flex-none text-fg-muted" aria-hidden="true" />
                    <span className="sr-only">primary key</span>
                  </>
                )}
              </div>
            );
          })}
        </div>

        {/* One handler set for all cells: thousands can be on screen, so none has its own. */}
        <div
          className="relative"
          style={{ height: virtualizer.getTotalSize() }}
          onPointerDown={handlePointerDown}
          onDoubleClick={handleDoubleClick}
          onContextMenu={handleContextMenu}
        >
          {virtualizer.getVirtualItems().map(item => {
            const origin = originOf(item.index);
            const added = origin.kind === 'added';
            const deleted = isDeleted(item.index);
            const failed = failedIndex === item.index;
            const rowNumber = origin.kind === 'row' ? String(origin.rowIndex + 1) : '+';
            return (
              <div
                key={item.key}
                role="row"
                aria-rowindex={item.index + 2}
                className="absolute left-0 min-w-full border-b border-line-subtle"
                // top, not transform: a transform would make each row its own stacking context, and the sticky
                // row number's z-index could then no longer lift it above the cell outline.
                style={{ width: totalWidth, height: ROW_HEIGHT, top: item.start }}
              >
                <div
                  role="rowheader"
                  data-row={item.index}
                  className="sticky left-0 z-[1] h-full truncate border-r border-line bg-surface px-2 text-right leading-6 text-fg-muted"
                  style={{ width: rowNumberWidth }}
                >
                  {rowNumber}
                  {added && <span className="sr-only"> (new row)</span>}
                  {deleted && <span className="sr-only"> (deleted)</span>}
                </div>
                {visibleColumns.map(c => {
                  const position = { row: item.index, column: c };
                  const view = cellView(data, edits, origin, c);
                  const column = columns[c];
                  const numeric = column.category === 'Number';
                  const isActive = active?.row === item.index && active.column === c;
                  const cut = origin.kind === 'row' && (data.rows[origin.rowIndex].cut?.includes(c) ?? false);
                  const writable = canEditAt(position);
                  const readOnlyColumn = column.readOnly !== null;
                  const isEditing = editing?.row === item.index && editing.column === c;

                  let text: string;
                  let faint = false;
                  if (view.kind === 'default') {
                    text = 'DEFAULT';
                    faint = true;
                  } else {
                    const formatted = formatCell(view.value);
                    // A value cut by the server gets the "…" too, unless showing it in full width already did.
                    text = formatted.text + (cut && !formatted.text.endsWith('…') ? '…' : '');
                    faint = formatted.isNull;
                  }

                  // The cell's own tint: an edit, a new row, a column or value that can't be edited.
                  const tint = view.kind === 'edited' ? 'bg-warning/20'
                    : added ? 'bg-success-soft'
                    : readOnlyColumn || cut ? 'bg-surface'
                    : '';
                  const title = cut ? `Cut at ${MAX_VALUE_CHARS.toLocaleString('en-US')} characters; can't be edited here.`
                    : column.readOnly ? READ_ONLY_TEXT[column.readOnly]
                    : view.kind === 'default' ? 'Left out of the INSERT: the column gets its DEFAULT.'
                    : view.value === null ? undefined
                    : text;

                  return (
                    <div
                      key={c}
                      id={`${gridId}-${item.index}-${c}`}
                      role="gridcell"
                      aria-colindex={c + 1}
                      aria-selected={isActive}
                      aria-readonly={!writable && !deleted ? true : undefined}
                      data-row={item.index}
                      data-col={c}
                      className={`absolute top-0 h-full truncate border-r border-line-subtle ${isEditing ? '' : 'px-2'} leading-6 ${numeric ? 'text-right' : ''} ${tint} ${
                        deleted ? 'line-through' : ''
                      } ${deleted || readOnlyColumn || cut ? 'text-fg-muted' : ''} ${faint ? `italic ${tint ? 'text-fg-muted' : 'text-fg-faint'}` : ''} ${
                        isActive && !isEditing ? 'outline-2 -outline-offset-2 outline-accent' : ''
                      }`}
                      style={{ left: offsets[c], width: widths[c] }}
                      title={isEditing ? undefined : title}
                    >
                      {isEditing ? (
                        <CellInput
                          initial={view.value ?? ''}
                          label={`${column.name}, row ${rowNumber}`}
                          numeric={numeric}
                          onFinish={(value, move, keyboard) => finishEdit(position, value, move, keyboard)}
                        />
                      ) : text}
                    </div>
                  );
                })}
                {failed && (
                  <div aria-hidden="true" className="pointer-events-none absolute inset-0 z-[2] border-2 border-danger" />
                )}
              </div>
            );
          })}
        </div>
      </div>

      {renderMenu()}
    </div>
  );
}
