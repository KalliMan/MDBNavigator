import { ReactNode, useEffect, useMemo, useRef, useState } from "react";
import { LuTable2 } from "react-icons/lu";
import { toast } from "react-toastify";
import { ResultSet } from "../../../models/databaseCommand/result/resultSet";
import EmptyState from "../../../ui/common/EmptyState";
import DataGrid, { DataGridColumn } from "../../../ui/dataGrid/DataGrid";
import { assignColors, changeColor, colorRows, countValues, findColoredColumn, RowColorChoice } from "../../../ui/dataGrid/rowColors";
import { buildSearchText, buildView, SortState } from "../../../ui/dataGrid/rowView";
import { SelectionRange, sizeOfRange } from "../../../ui/dataGrid/selection";
import { AUTO_TOTALS_MAX_CELLS, fullTotals, quickTotals, SelectionInfo, TotalsInput } from "../../../ui/dataGrid/selectionTotals";
import { copyText } from "../../../utils/clipboard";
import { downloadBlob, downloadText } from "../../../utils/download";
import ResultCsvView from "./ResultCsvView";
import { exportFileName, ExportFormat, toCsv, toJson } from "./resultExport";
import ResultToolbar, { ResultMode } from "./ResultToolbar";
import RowColorLegend from "./RowColorLegend";
import { cutWarning, toXlsx } from "./resultXlsx";

interface Props {
  resultSet: ResultSet;
  // Whether the run is still going; a result set that never got its last batch (cancelled or failed run) is final too.
  isExecuting: boolean;
  // This result's tab is the one on screen. Hidden results stay mounted to keep their filter, sort and widths,
  // but they build no CSV text.
  isActive: boolean;
  // Starts at 1; used in the export's note and file name.
  resultNumber: number;
  tabs: ReactNode;
  mode: ResultMode;
  onModeChange: (mode: ResultMode) => void;
  // The database the run went to, for the export's file name.
  databaseName: string;
  onSelectionChange: (resultSetId: string, selection: SelectionInfo | null) => void;
  // The record panel beside the grid, one setting for all of the query tab's results.
  recordPanelOpen: boolean;
  onRecordPanelOpenChange: (open: boolean) => void;
  // Which column colors this result's rows and with which colors; the caller keeps it, so that a new run finds it.
  colorChoice: RowColorChoice | undefined;
  onColorChoiceChange: (choice: RowColorChoice | undefined) => void;
}

// How long after the last keystroke the filter is applied.
const FILTER_DELAY_MS = 200;
// How long the selection rests before its sum and average are worked out, so a drag stays smooth.
const TOTALS_DELAY_MS = 150;

export function DatabaseCommandSingleResultView({
  resultSet, isExecuting, isActive, resultNumber, tabs, mode, onModeChange, databaseName, onSelectionChange,
  recordPanelOpen, onRecordPanelOpenChange, colorChoice, onColorChoiceChange,
}: Props) {
  // Rows stop arriving when the result set's last batch came, or when the run is over (a cancelled or failed run
  // never sends a last batch). Only then can the rows be sorted and filtered: sorting a growing list makes rows jump.
  const canArrange = resultSet.isComplete || !isExecuting;

  // What the filter box shows, and what is applied (after a short pause, so typing stays fluid on large results).
  const [filterText, setFilterText] = useState('');
  const [filter, setFilter] = useState('');
  const [sort, setSort] = useState<SortState | null>(null);
  const filterTimer = useRef<number | undefined>(undefined);

  useEffect(() => () => window.clearTimeout(filterTimer.current), []);

  const gridRef = useRef<HTMLDivElement>(null);
  const totalsTimer = useRef<number | undefined>(undefined);
  // The latest callback, for the cleanup below, which must run when the result goes and not on every render.
  const reportSelection = useRef(onSelectionChange);
  useEffect(() => {
    reportSelection.current = onSelectionChange;
  });
  // What was reported holds the rows (to work out totals on a click), so it is taken back when the result goes, as a
  // new run does: the status bar's owner would otherwise keep the rows of every old run.
  useEffect(() => () => {
    window.clearTimeout(totalsTimer.current);
    reportSelection.current(resultSet.id, null);
  }, [resultSet.id]);

  const columns = useMemo<DataGridColumn[]>(
    () => resultSet.fields.map(f => ({ name: f.fieldName, typeName: f.dataTypeName, category: f.category })),
    [resultSet.fields]
  );
  const categories = useMemo(() => resultSet.fields.map(f => f.category), [resultSet.fields]);
  const columnNames = useMemo(() => resultSet.fields.map(f => f.fieldName), [resultSet.fields]);
  const exportColumns = useMemo(
    () => resultSet.fields.map(f => ({ name: f.fieldName, category: f.category })),
    [resultSet.fields]
  );

  // Built once, when a filter is first used; the rows no longer change by then, so typing never rebuilds it.
  const searchText = useMemo(
    () => (canArrange && filter.trim() ? buildSearchText(resultSet.rows) : null),
    [canArrange, filter, resultSet.rows]
  );
  // A list of row indexes: the rows themselves are never copied or reordered. null: all rows, original order.
  const view = useMemo(
    () => (canArrange ? buildView(resultSet.rows, categories, searchText, filter, sort) : null),
    [canArrange, resultSet.rows, categories, searchText, filter, sort]
  );

  // The colored column in this result; -1 when none is chosen or this run doesn't have it (the choice then stays, for
  // the run after it).
  const coloredColumn = colorChoice ? findColoredColumn(columns, colorChoice) : -1;
  // Counted over all rows, so filtering never changes a color; not while rows arrive, as the counts would keep changing.
  const coloring = useMemo(
    () => (canArrange && colorChoice && coloredColumn >= 0
      ? colorRows(resultSet.rows, coloredColumn, colorChoice.colors)
      : null),
    [canArrange, colorChoice, coloredColumn, resultSet.rows]
  );

  // The CSV view shows the rows in view as text. Not built for a hidden result or while rows arrive: rebuilding
  // megabytes of text several times a second would stall the page.
  const csvText = useMemo(
    () => (isActive && mode === 'csv' && canArrange ? toCsv(columnNames, resultSet.rows, view) : null),
    [isActive, mode, canArrange, columnNames, resultSet.rows, view]
  );

  // The selection goes up to the status bar at once, and again with its sum and average once it has rested.
  function handleSelectionChange(range: SelectionRange | null) {
    window.clearTimeout(totalsTimer.current);
    if (!range) {
      onSelectionChange(resultSet.id, null);
      return;
    }
    const size = sizeOfRange(range);
    const rows = resultSet.rows;
    const input: TotalsInput = { range, columns, getRow: index => rows[view ? view[index] : index] };
    const full = () => fullTotals(input);
    onSelectionChange(resultSet.id, { size, quick: null, full });

    const cells = size.rows * size.columns;
    if (cells > 1 && cells <= AUTO_TOTALS_MAX_CELLS) {
      totalsTimer.current = window.setTimeout(
        () => onSelectionChange(resultSet.id, { size, quick: quickTotals(input), full }),
        TOTALS_DELAY_MS,
      );
    }
  }

  function applyFilter(text: string) {
    setFilter(text);
    // The rows under the grid's selection move, so the selection (and its totals in the status bar) is dropped.
    handleSelectionChange(null);
  }

  // The timer starts here, in the handler, rather than in an effect that watches the text.
  function handleFilterChange(text: string) {
    setFilterText(text);
    window.clearTimeout(filterTimer.current);
    if (text === '') {
      applyFilter(text);
    } else {
      filterTimer.current = window.setTimeout(() => applyFilter(text), FILTER_DELAY_MS);
    }
  }

  function handleSortChange(next: SortState | null) {
    setSort(next);
    handleSelectionChange(null);
  }

  function handleColorRows(column: number | null) {
    if (column === null) {
      onColorChoiceChange(undefined);
      return;
    }
    // The colors are stored as they are given out now, so that the next run starts from them.
    const colors = assignColors(countValues(resultSet.rows, column), new Map());
    onColorChoiceChange({ columnName: columns[column].name, columnIndex: column, colors });
  }

  function handleColorChange(value: string, color: number | null) {
    if (colorChoice && coloring) {
      onColorChoiceChange({ ...colorChoice, colors: changeColor(colorChoice.colors, coloring.legend, value, color) });
    }
  }

  // The grid produces the text; the clipboard (and the explanation when it is unavailable) belongs here.
  function handleCopyText(text: string) {
    void copyText(text).catch(() => toast.error("Couldn't copy to the clipboard. It needs HTTPS or localhost."));
  }

  async function downloadExcel(fileName: string) {
    if (typeof CompressionStream === 'undefined') {
      toast.error("This browser can't write Excel files. Update it, or download CSV.");
      return;
    }
    try {
      const result = await toXlsx(exportColumns, resultSet.rows, view, new Date());
      downloadBlob(fileName, result.blob);
      const warning = cutWarning(result);
      if (warning) {
        toast.warn(warning);
      }
    } catch {
      toast.error("Couldn't write the Excel file.");
    }
  }

  // Export uses the rows already in the browser: the loaded ones, with the current sort and filter.
  function handleExport(format: ExportFormat) {
    const fileName = exportFileName(databaseName, resultNumber, new Date(), format);
    if (format === 'csv') {
      // The byte order mark makes Excel read the file as UTF-8.
      downloadText(fileName, '\uFEFF' + toCsv(columnNames, resultSet.rows, view), 'text/csv;charset=utf-8');
    } else if (format === 'json') {
      downloadText(fileName, toJson(exportColumns, resultSet.rows, view), 'application/json');
    } else {
      void downloadExcel(fileName);
    }
  }

  const shown = view ? view.length : resultSet.rows.length;
  // MongoDB names no fields when it finds no documents, and a grid without even a header would look broken.
  const isNothing = resultSet.fields.length === 0 && resultSet.rows.length === 0;
  const shownText = shown.toLocaleString('en-US');
  const exportNote = view
    ? `Result ${resultNumber}: the ${shownText} ${shown === 1 ? 'row' : 'rows'} in view, with the current sort and filter.`
    : `Result ${resultNumber}: all ${shownText} ${shown === 1 ? 'row' : 'rows'}.`;

  return (
    <div className="flex h-full flex-col">
      <ResultToolbar
        tabs={tabs}
        // In Table view only: the CSV text has no colors to explain.
        legend={mode === 'table' && coloring ? (
          <RowColorLegend
            columnName={columns[coloring.column].name}
            coloring={coloring}
            onColorChange={handleColorChange}
            onStop={() => handleColorRows(null)}
            onFocusLost={() => gridRef.current?.querySelector<HTMLElement>('[role="grid"]')?.focus({ preventScroll: true })}
          />
        ) : undefined}
        rowCount={resultSet.rows.length}
        shownCount={shown}
        enabled={canArrange}
        filter={filterText}
        filterApplied={filter === filterText}
        onFilterChange={handleFilterChange}
        mode={mode}
        onModeChange={onModeChange}
        onExport={handleExport}
        exportNote={exportNote}
      />
      <div className="min-h-0 flex-1">
        {/* Hidden, not unmounted, in CSV mode: column widths, selection and scroll position survive the switch. */}
        <div ref={gridRef} className={mode === 'table' ? 'h-full' : 'hidden'}>
          {isNothing ? (
            <EmptyState icon={<LuTable2 size={32} strokeWidth={1.5} aria-hidden="true" />} title="No rows">
              The statement ran and found nothing.
            </EmptyState>
          ) : (
            <DataGrid
              columns={columns}
              rows={resultSet.rows}
              view={view}
              sort={sort}
              onSortChange={handleSortChange}
              canSort={canArrange}
              highlight={canArrange ? filter : ''}
              onCopyText={handleCopyText}
              onSelectionChange={handleSelectionChange}
              recordPanelOpen={recordPanelOpen}
              onRecordPanelOpenChange={onRecordPanelOpenChange}
              coloring={coloring}
              onColorRows={handleColorRows}
              canColor={canArrange}
            />
          )}
        </div>
        {mode === 'csv' && csvText !== null && <ResultCsvView text={csvText} />}
        {mode === 'csv' && !canArrange && (
          <div className="p-3 text-fg-muted">The CSV text appears when the query finishes. Switch to Table to watch the rows arrive.</div>
        )}
      </div>
    </div>
  );
}
