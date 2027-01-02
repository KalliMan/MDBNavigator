import { memo, useCallback, useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import { LuCopy, LuSearch } from "react-icons/lu";
import { cellToText, formatCell } from "./formatCell";
import { handleRowKeys, matchingColumns } from "./recordView";
import type { DataGridColumn } from "./DataGrid";
import { CellValue } from "../../models/databaseCommand/result/cellValue";

interface Props {
  columns: DataGridColumn[];
  row: CellValue[];
  // The number the grid shows for the row.
  rowNumber: number;
  // The dialog has room for it, the panel hasn't.
  showTypes: boolean;
  onCopyText: (text: string) => void;
  // Alt+ArrowUp and Alt+ArrowDown.
  onMove: (delta: 1 | -1) => void;
  // Buttons beside the search box (the dialog's Previous and Next).
  actions?: ReactNode;
  // How the table's scroll area gets its height: a fixed limit in the dialog, the rest of the panel in the panel.
  scrollClassName: string;
}

// No column shown in full.
const NONE: ReadonlySet<number> = new Set();

interface RowProps {
  index: number;
  name: string;
  typeName: string;
  value: CellValue | undefined;
  showTypes: boolean;
  expanded: boolean;
  onExpand: (index: number) => void;
  onCopy: (text: string) => void;
}

// Memoised: a result can have 1,600 columns, and going to another row must stay quick.
const RecordRow = memo(function RecordRow({ index, name, typeName, value, showTypes, expanded, onExpand, onCopy }: RowProps) {
  const valueRef = useRef<HTMLDivElement>(null);
  const cell = formatCell(value);
  // formatCell cuts a long value for display; the text is then not the whole one.
  const cut = !cell.isNull && cellToText(value) !== cell.text;
  return (
    <tr className="group border-b border-line-subtle align-top">
      <th scope="row" className="border-r border-line bg-surface px-3 py-1.5 text-left font-semibold [overflow-wrap:anywhere]">
        {name}
      </th>
      {showTypes && <td className="border-r border-line bg-surface px-3 py-1.5 text-fg-muted [overflow-wrap:anywhere]">{typeName}</td>}
      <td className="px-3 py-1.5 font-mono">
        {/* NULL is italic as in the grid, but muted rather than faint: faint text is below 4.5:1 here, as in the cell viewer. */}
        <div
          ref={valueRef}
          tabIndex={cut ? -1 : undefined}
          className={`whitespace-pre-wrap break-words [overflow-wrap:anywhere] ${cell.isNull ? 'italic text-fg-muted' : ''}`}
        >
          {cut && expanded ? cellToText(value) : cell.text}
        </div>
        {cut && !expanded && (
          <button
            type="button"
            // The button goes away: the focus moves to the value first, or it would drop to the page, where Alt+arrows
            // aren't heard.
            onClick={() => {
              valueRef.current?.focus({ preventScroll: true });
              onExpand(index);
            }}
            className="mt-1 rounded-[3px] font-sans text-xs text-accent-strong hover:underline cursor-pointer"
          >
            Show all<span className="sr-only"> of {name}</span>
          </button>
        )}
      </td>
      <td className="py-1 pr-1.5">
        {!cell.isNull && (
          <button
            type="button"
            aria-label={`Copy ${name}`}
            title="Copy the value"
            onClick={() => onCopy(cellToText(value))}
            className="flex size-6 items-center justify-center rounded-[3px] text-fg-muted opacity-0 hover:bg-hover hover:text-fg focus-visible:opacity-100 group-hover:opacity-100 cursor-pointer"
          >
            <LuCopy size={13} aria-hidden="true" />
          </button>
        )}
      </td>
    </tr>
  );
});

// The search box and the table of one row, used by the record dialog and the record panel.
export default function RecordFields({ columns, row, rowNumber, showTypes, onCopyText, onMove, actions, scrollClassName }: Props) {
  // Kept while the row changes: one looks for the same column in the next row.
  const [search, setSearch] = useState('');
  // A value shown in full is cut again on another row (during render, as the grid drops its selection).
  const [expanded, setExpanded] = useState(NONE);
  const [shownRow, setShownRow] = useState(rowNumber);
  if (shownRow !== rowNumber) {
    setShownRow(rowNumber);
    setExpanded(NONE);
  }

  // The rows are memoised, so what they are handed must not change with every render.
  const copyRef = useRef(onCopyText);
  useEffect(() => {
    copyRef.current = onCopyText;
  });
  const copy = useCallback((text: string) => copyRef.current(text), []);
  const expand = useCallback((index: number) => setExpanded(previous => new Set(previous).add(index)), []);

  const found = matchingColumns(columns, search);

  return (
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions -- a shortcut for the controls inside; Previous and Next, or the grid's arrows, do the same
    <div className="flex min-h-0 flex-1 flex-col" onKeyDown={e => handleRowKeys(e, onMove)}>
      <div className="flex flex-none items-center gap-3 border-b border-line px-3 py-2">
        <label className={`flex h-7 min-w-0 flex-1 items-center gap-1.5 rounded-[3px] border border-line bg-canvas px-2 focus-within:border-accent ${actions ? 'max-w-60' : ''}`}>
          <LuSearch size={13} className="flex-none text-fg-faint" aria-hidden="true" />
          <span className="sr-only">Find a column</span>
          <input
            type="text"
            placeholder="Find a column"
            value={search}
            onChange={e => setSearch(e.target.value)}
            className="min-w-0 flex-1 bg-transparent outline-none placeholder:text-fg-faint"
          />
        </label>
        {actions}
      </div>

      <div className={`overflow-auto text-[13px] ${scrollClassName}`}>
        {found.length === 0 ? (
          <p className="px-3 py-2 text-fg-muted" role="status">No column matches &quot;{search.trim()}&quot;.</p>
        ) : (
          <table aria-label={`Row ${rowNumber.toLocaleString('en-US')}`} className="w-full table-fixed border-collapse">
            <colgroup>
              <col className={showTypes ? 'w-48' : 'w-[45%]'} />
              {showTypes && <col className="w-40" />}
              <col />
              <col className="w-9" />
            </colgroup>
            <thead className="sr-only">
              <tr>
                <th scope="col">Column</th>
                {showTypes && <th scope="col">Type</th>}
                <th scope="col">Value</th>
                <th scope="col">Copy</th>
              </tr>
            </thead>
            <tbody>
              {found.map(c => (
                <RecordRow
                  key={c}
                  index={c}
                  name={columns[c].name}
                  typeName={columns[c].typeName}
                  value={row[c]}
                  showTypes={showTypes}
                  expanded={expanded.has(c)}
                  onExpand={expand}
                  onCopy={copy}
                />
              ))}
            </tbody>
          </table>
        )}
      </div>
    </div>
  );
}
