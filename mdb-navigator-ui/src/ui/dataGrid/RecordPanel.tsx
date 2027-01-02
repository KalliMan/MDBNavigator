import { LuAppWindow, LuX } from "react-icons/lu";
import Button from "../common/Button";
import { ButtonType } from "../common/ButtonType.enum";
import RecordFields from "./RecordFields";
import { handleRowKeys } from "./recordView";
import type { DataGridColumn } from "./DataGrid";
import { CellValue } from "../../models/databaseCommand/result/cellValue";

interface Props {
  columns: DataGridColumn[];
  // The selected cell's row; null when nothing is selected. rowNumber is the one the grid shows for it.
  record: { row: CellValue[]; rowNumber: number; totalRows: number } | null;
  onMove: (delta: 1 | -1) => void;
  onCopyText: (text: string) => void;
  onShowDialog: () => void;
  onClose: () => void;
}

// One row as a record, beside the grid: it follows the selected cell. A section, not an aside: a complementary
// landmark inside main is an accessibility fault.
export default function RecordPanel({ columns, record, onMove, onCopyText, onShowDialog, onClose }: Props) {
  return (
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- a shortcut for the controls inside; the grid's arrows do the same
    <section
      aria-label="Record"
      className="flex h-full w-[350px] max-w-[50%] flex-none flex-col border-l border-line bg-canvas text-[13px]"
      onKeyDown={e => handleRowKeys(e, onMove)}
    >
      <div className="flex h-9 flex-none items-center gap-2 border-b border-line bg-chrome pl-3 pr-1.5">
        <div className="min-w-0 truncate font-semibold">
          {record ? `Row ${record.rowNumber.toLocaleString('en-US')} of ${record.totalRows.toLocaleString('en-US')}` : 'Record'}
        </div>
        <div className="ml-auto flex flex-none items-center gap-1">
          <Button type={ButtonType.secondary} disabled={!record} onClick={onShowDialog}>
            <LuAppWindow size={14} aria-hidden="true" />
            Show as dialog
          </Button>
          <button
            type="button"
            aria-label="Close the record panel"
            onClick={onClose}
            className="flex size-7 items-center justify-center rounded-[3px] text-fg-muted hover:bg-hover hover:text-fg cursor-pointer"
          >
            <LuX size={15} aria-hidden="true" />
          </button>
        </div>
      </div>
      {record ? (
        <RecordFields
          columns={columns}
          row={record.row}
          rowNumber={record.rowNumber}
          showTypes={false}
          onCopyText={onCopyText}
          onMove={onMove}
          scrollClassName="min-h-0 flex-1"
        />
      ) : (
        <p className="px-3 py-2 text-fg-muted">Select a cell to see its row here.</p>
      )}
    </section>
  );
}
