import { useCallback, useEffect, useRef, useState } from 'react';
import { toast } from 'react-toastify';
import agent from '../../services/apiAgent';
import { getErrorMessage } from '../../utils/errorMessage';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import useWorkspaceViews from '../../contexts/workspaceViews/useWorkspaceViews';
import { copyText } from '../../utils/clipboard';
import type { ApplyResult, TableChange, TableData } from '../../models/tableData/tableData';
import { MAX_ROWS, MAX_VALUE_CHARS } from '../../models/tableData/tableDataLimits';
import { emptyTextIsNull, sqlDialect } from '../../models/connect/sqlDialect';
import type { CellPosition } from '../../ui/dataGrid/selection';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import DiscardChangesConfirm from '../../layout/DiscardChangesConfirm';
import { serverTypeOf } from '../connect/connectionFeatures';
import CellEditDialog from './CellEditDialog';
import EditGrid from './EditGrid';
import { failureText, isOutcomeUnknown, NO_ANSWER_TEXT } from './failureText';
import ReviewChangesDialog from './ReviewChangesDialog';
import TableDataToolbar from './TableDataToolbar';
import { tableDataViewKey } from './tableDataViewKey';
import {
  addRow, buildChanges, canEditDisplayCell, canEditRow, cellView, changeCount, clearAddedCell, deleteActionLabel,
  emptyEdits, isCellInGrid, removeAddedRow, revertCell, rowOrigin, setAddedCell, setCell, toggleDeleted, typedValue,
} from './tableEdits';
import type { ChangeOrigin, EditState } from './tableEdits';
import { valueHint } from './valueHint';

interface Props {
  connectionId: string;
  databaseName: string;
  schema: string;
  table: string;
}

// What was sent for review, kept as it was: the dialog shows and applies exactly this, whatever happens to the grid meanwhile.
interface Review {
  changes: TableChange[];
  origins: ChangeOrigin[];
}

// An apply that did not go through: which row to outline and what to say.
interface Failure {
  text: string;
  row: ChangeOrigin | null;
}

// Edit Data (2.4): a table's rows (up to 1,000, optionally filtered) in a grid where cells can be changed, rows added
// and deleted. Nothing is written until the changes are reviewed and applied (all in one transaction). The tab stays
// mounted while open, so the pending changes survive a switch to another tab.
export default function TableDataView({ connectionId, databaseName, schema, table }: Props) {
  const { setViewDirty } = useWorkspaceViews();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  // Asked once, when the tab opens: after a disconnect the server type isn't known any more, and the rows stay on the screen.
  const [serverType] = useState(() => serverTypeOf(databaseServerConnections, connectionId));
  const hint = valueHint(serverType);
  const rootRef = useRef<HTMLDivElement>(null);

  const [data, setData] = useState<TableData | null>(null);
  // The grid is keyed by this, so a reload measures its column widths again and starts at the top.
  const [loadId, setLoadId] = useState(0);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  // What is in the field, and what the rows on screen were loaded with (a reload after an apply uses the latter).
  const [filter, setFilter] = useState('');
  const loadedFilter = useRef('');

  const [edits, setEdits] = useState<EditState>(emptyEdits);
  const [activeState, setActive] = useState<CellPosition | null>(null);
  const [dialogCellState, setDialogCell] = useState<CellPosition | null>(null);
  // A remembered cell whose row is gone (an added row cleared by an apply, before the reload arrives) is no cell:
  // everything below reads these, never the raw state, so a stale position can't index past the rows.
  const active = data && activeState && isCellInGrid(data, edits, activeState) ? activeState : null;
  const dialogCell = data && dialogCellState && isCellInGrid(data, edits, dialogCellState) ? dialogCellState : null;
  const [review, setReview] = useState<Review | null>(null);
  const [applying, setApplying] = useState(false);
  const [failure, setFailure] = useState<Failure | null>(null);
  // An apply may have saved the changes that are still pending here. It stays so until the rows are loaded again, whatever
  // a second apply answers.
  const [mayBeSaved, setMayBeSaved] = useState(false);
  const [discardAsk, setDiscardAsk] = useState<'load' | 'discard' | null>(null);

  // A slow answer that arrives after a newer request was made is dropped.
  const latest = useRef(0);
  const runLoad = useCallback((filterText: string) => {
    const mine = ++latest.current;
    return agent.tableDataApi.rows(connectionId, databaseName, schema, table, filterText)
      .then(result => {
        if (mine !== latest.current) {
          return;
        }
        loadedFilter.current = filterText;
        setData(result);
        setLoadId(id => id + 1);
        setEdits(emptyEdits);
        setActive(null);
        setFailure(null);
        setMayBeSaved(false);
        setLoadError(null);
        setLoading(false);
      })
      .catch((error: unknown) => {
        if (mine === latest.current) {
          // The rows and changes on screen stay as they were; the API layer's toast says it too.
          setLoadError(getErrorMessage(error));
          setLoading(false);
        }
      });
  }, [connectionId, databaseName, schema, table]);

  useEffect(() => {
    void runLoad('');
  }, [runLoad]);

  function startLoad(filterText: string) {
    setLoading(true);
    setLoadError(null);
    void runLoad(filterText);
  }

  const count = changeCount(edits);

  // Closing this tab (MainBar) and reloading the page ask first while there is something to lose.
  const viewKey = tableDataViewKey(connectionId, databaseName, schema, table);
  const dirty = count > 0;
  useEffect(() => {
    setViewDirty(viewKey, dirty);
    return () => setViewDirty(viewKey, false);
  }, [viewKey, dirty, setViewDirty]);
  useEffect(() => {
    if (!dirty) {
      return;
    }
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [dirty]);

  // ---- copy ----

  // The cell's value as the grid shows it now, a pending change included.
  function handleCopy(position: CellPosition) {
    if (!data) {
      return;
    }
    const origin = rowOrigin(data, edits, position.row);
    const { value, kind } = cellView(data, edits, origin, position.column);
    if (kind === 'default') {
      toast.info('The cell gets its DEFAULT, so there is no value to copy.');
      return;
    }
    // Only the loaded part of a value that the server cut is here, and whoever pastes it must know.
    const cut = kind === 'loaded' && origin.kind === 'row' && (data.rows[origin.rowIndex].cut?.includes(position.column) ?? false);
    void copyText(value ?? '')
      .then(() => {
        if (cut) {
          toast.warn(`Only the first ${MAX_VALUE_CHARS.toLocaleString('en-US')} characters were copied: the rest of this value isn't loaded here.`);
        }
      })
      .catch(() => toast.error("Couldn't copy to the clipboard. It needs HTTPS or localhost."));
  }

  // ---- changes ----

  function commitText(position: CellPosition, text: string | null) {
    if (!data) {
      return;
    }
    const origin = rowOrigin(data, edits, position.row);
    const value = typedValue(data, origin, position.column, text, emptyTextIsNull(sqlDialect(serverType)));
    setEdits(prev => origin.kind === 'row'
      ? setCell(prev, data, origin.rowIndex, position.column, value)
      : setAddedCell(prev, origin.addedId, position.column, value));
  }

  function handleSetNull(position: CellPosition | null) {
    if (!data || !position) {
      return;
    }
    const origin = rowOrigin(data, edits, position.row);
    if (data.columns[position.column].isNullable && canEditDisplayCell(data, edits, origin, position.column)) {
      commitText(position, null);
    }
  }

  function handleRevert(position: CellPosition) {
    if (!data) {
      return;
    }
    const origin = rowOrigin(data, edits, position.row);
    setEdits(prev => origin.kind === 'row'
      ? revertCell(prev, origin.rowIndex, position.column)
      : clearAddedCell(prev, origin.addedId, position.column));
  }

  function handleToggleDelete(position: CellPosition | null) {
    if (!data || !position) {
      return;
    }
    const origin = rowOrigin(data, edits, position.row);
    if (origin.kind === 'row') {
      if (canEditRow(data, origin.rowIndex)) {
        setEdits(prev => toggleDeleted(prev, origin.rowIndex));
      }
      return;
    }
    // An added row was never saved: removing it just takes it out. The active cell must stay inside the grid.
    setEdits(prev => removeAddedRow(prev, origin.addedId));
    const remaining = data.rows.length + edits.added.length - 1;
    setActive(remaining === 0 ? null : { row: Math.min(position.row, remaining - 1), column: position.column });
  }

  function handleAddRow() {
    if (!data) {
      return;
    }
    const firstWritable = data.columns.findIndex((_, c) => canEditDisplayCell(data, edits, { kind: 'added', addedId: -1 }, c));
    setEdits(prev => addRow(prev));
    setActive({ row: data.rows.length + edits.added.length, column: Math.max(0, firstWritable) });
    // Keyboard users go on typing in the grid: the focus follows the new row there.
    rootRef.current?.querySelector<HTMLElement>('[role="grid"]')?.focus({ preventScroll: true });
  }

  function handleDiscard() {
    setEdits(emptyEdits);
    setFailure(null);
    // An active cell in an added row is gone with it.
    setActive(prev => (prev && data && prev.row < data.rows.length ? prev : null));
    setDiscardAsk(null);
    if (mayBeSaved) {
      // The rows on screen may lack what was saved, and the same row would then be typed again.
      startLoad(loadedFilter.current);
    }
  }

  function handleLoad() {
    if (count > 0) {
      setDiscardAsk('load');
    } else {
      startLoad(filter);
    }
  }

  async function handleApply() {
    if (!review || !data) {
      return;
    }
    const sent = review;
    let result: ApplyResult;
    setApplying(true);
    try {
      result = await agent.tableDataApi.apply(connectionId, databaseName, schema, table, sent.changes);
    } catch (error) {
      // The API layer's toast said what went wrong. After a refused request the dialog stays, to try again.
      if (isOutcomeUnknown(error)) {
        setReview(null);
        setFailure({ text: NO_ANSWER_TEXT, row: null });
        setMayBeSaved(true);
      }
      return;
    } finally {
      setApplying(false);
    }
    setReview(null);
    if (result.applied) {
      toast.success(`Saved ${sent.changes.length} ${sent.changes.length === 1 ? 'change' : 'changes'}.`);
      setEdits(emptyEdits);
      setFailure(null);
      setMayBeSaved(false);
      // The added rows are gone until the reload brings them back as loaded rows; an active cell in one goes with them.
      setActive(prev => (prev && prev.row < data.rows.length ? prev : null));
      // Inserted rows show their generated keys and defaults after the reload.
      startLoad(loadedFilter.current);
    } else {
      const uncertain = mayBeSaved || result.mayBeSaved;
      setMayBeSaved(uncertain);
      setFailure({
        text: failureText({ ...result, mayBeSaved: uncertain }, sent.changes.length),
        row: result.failedChange === null ? null : sent.origins[result.failedChange] ?? null,
      });
    }
  }

  // ---- what the toolbar needs to know about the active cell ----

  const activeOrigin = data && active ? rowOrigin(data, edits, active.row) : null;
  const canNull = !!(data && active && activeOrigin && data.columns[active.column].isNullable
    && canEditDisplayCell(data, edits, activeOrigin, active.column));
  const nullTitle = !active ? 'Select a cell first.'
    : canNull ? undefined
    : data && !data.columns[active.column].isNullable ? 'This column does not allow NULL.'
    : "This cell can't be edited.";
  const deleteDisabled = !activeOrigin
    || (activeOrigin.kind === 'row' && data !== null && !canEditRow(data, activeOrigin.rowIndex));

  // ---- the dialog for long and multi-line values ----

  function renderCellDialog() {
    if (!data || !dialogCell) {
      return null;
    }
    const origin = rowOrigin(data, edits, dialogCell.row);
    const column = data.columns[dialogCell.column];
    const closeDialog = () => setDialogCell(null);
    return (
      <CellEditDialog
        columnName={column.name}
        dataTypeName={column.dataTypeName}
        value={cellView(data, edits, origin, dialogCell.column).value}
        nullable={column.isNullable}
        onOk={text => { commitText(dialogCell, text); closeDialog(); }}
        onSetNull={() => { commitText(dialogCell, null); closeDialog(); }}
        onClose={closeDialog}
      />
    );
  }

  // ---- the body ----

  function body() {
    if (!data) {
      return loadError ? null : <div className="p-4 text-fg-muted">Loading…</div>;
    }
    if (data.rows.length === 0 && edits.added.length === 0) {
      return (
        <div className="p-4 text-fg-muted">
          {loadedFilter.current.trim() ? 'No rows match the filter.' : 'No rows.'}
        </div>
      );
    }
    return (
      <EditGrid
        key={loadId}
        data={data}
        edits={edits}
        active={active}
        onActiveChange={setActive}
        onCommit={commitText}
        onEditInDialog={setDialogCell}
        onCopy={handleCopy}
        onSetNull={handleSetNull}
        onRevert={handleRevert}
        onToggleDelete={handleToggleDelete}
        failedRow={failure?.row ?? null}
      />
    );
  }

  const shownRows = data ? data.rows.length : 0;

  return (
    <div ref={rootRef} className="flex h-full flex-col">
      <TableDataToolbar
        filter={filter}
        onFilterChange={setFilter}
        loading={loading}
        onLoad={handleLoad}
        editable={data?.hasPrimaryKey ?? false}
        onAddRow={handleAddRow}
        deleteLabel={data && activeOrigin ? deleteActionLabel(edits, activeOrigin) : 'Delete row'}
        deleteDisabled={deleteDisabled}
        onDeleteRow={() => handleToggleDelete(active)}
        setNullDisabled={!canNull}
        setNullTitle={nullTitle}
        onSetNull={() => handleSetNull(active)}
        changeCount={count}
        onDiscard={() => setDiscardAsk('discard')}
        onReview={() => data && setReview(buildChanges(data, edits))}
      />
      {data && !data.hasPrimaryKey && (
        <div className="flex-none p-3">
          <Notice tone="info">{data.readOnlyReason ?? "This table has no primary key, so its rows can't be changed here."}</Notice>
        </div>
      )}
      {loadError && (
        <div className="flex flex-none items-start gap-3 p-3">
          <div className="min-w-0 flex-1"><Notice tone="error">{loadError}</Notice></div>
          <Button type={ButtonType.secondary} onClick={() => startLoad(filter)}>Retry</Button>
        </div>
      )}
      {failure && (
        <div className="flex-none p-3"><Notice tone="error">{failure.text}</Notice></div>
      )}
      <div className="min-h-0 flex-1">{body()}</div>
      {data && (
        <div className="flex h-7 flex-none items-center justify-between gap-4 border-t border-line-subtle px-3 text-xs text-fg-muted">
          <span className="flex-none">
            {data.hasMore
              ? `The first ${MAX_ROWS.toLocaleString('en-US')} rows. Use a filter to see others.`
              : `${shownRows.toLocaleString('en-US')} ${shownRows === 1 ? 'row' : 'rows'}`}
          </span>
          {hint && <span className="truncate" title={hint}>{hint}</span>}
        </div>
      )}

      {renderCellDialog()}
      {review && data && (
        <ReviewChangesDialog
          connectionId={connectionId}
          databaseName={databaseName}
          schema={schema}
          table={table}
          changes={review.changes}
          applying={applying}
          mayBeSaved={mayBeSaved}
          onApply={() => void handleApply()}
          onClose={() => setReview(null)}
        />
      )}
      {discardAsk && (
        <DiscardChangesConfirm
          text={mayBeSaved
            ? 'Its changes may have been saved already. They will be removed from this tab.'
            : 'Its changes have not been saved and will be lost.'}
          confirmLabel="Discard"
          onConfirm={() => {
            if (discardAsk === 'load') {
              setDiscardAsk(null);
              startLoad(filter);
            } else {
              handleDiscard();
            }
          }}
          onClose={() => setDiscardAsk(null)}
        />
      )}
    </div>
  );
}
