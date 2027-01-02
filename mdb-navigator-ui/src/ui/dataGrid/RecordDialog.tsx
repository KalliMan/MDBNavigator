import { useEffect, useRef } from "react";
import { LuChevronLeft, LuChevronRight, LuPanelRight } from "react-icons/lu";
import ModalWindow from "../modalWindow/ModalWindow";
import Button from "../common/Button";
import { ButtonType } from "../common/ButtonType.enum";
import RecordFields from "./RecordFields";
import { handleRowKeys } from "./recordView";
import type { DataGridColumn } from "./DataGrid";
import { CellValue } from "../../models/databaseCommand/result/cellValue";

interface BodyProps {
  columns: DataGridColumn[];
  row: CellValue[];
  // The number the grid shows for the row.
  rowNumber: number;
  // At an end of the view there is no row to go to.
  isFirst: boolean;
  isLast: boolean;
  onMove: (delta: 1 | -1) => void;
  onCopyText: (text: string) => void;
  onShowBeside: () => void;
  onClose: () => void;
}

// ModalWindow hands onCloseModal to its child, which must therefore be a component; the dialog closes through
// its own onClose and doesn't need it.
function RecordDialogBody({ columns, row, rowNumber, isFirst, isLast, onMove, onCopyText, onShowBeside, onClose }: BodyProps & { onCloseModal?: () => void }) {
  const bodyRef = useRef<HTMLDivElement>(null);
  const shownRow = useRef(rowNumber);

  // Previous and Next are disabled at the ends, and a button that just became disabled loses the focus to the page,
  // where Alt+arrows aren't heard any more. The dialog takes it instead.
  useEffect(() => {
    if (shownRow.current === rowNumber) {
      return;
    }
    shownRow.current = rowNumber;
    const active = document.activeElement;
    if (!active || active === document.body || (active instanceof HTMLButtonElement && active.disabled)) {
      bodyRef.current?.focus();
    }
  }, [rowNumber]);

  return (
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions -- a shortcut for the controls inside; Previous and Next do the same
    <div
      ref={bodyRef}
      tabIndex={-1}
      className="flex w-[min(720px,calc(100vw-4rem))] flex-col outline-none"
      onKeyDown={e => handleRowKeys(e, onMove)}
    >
      <RecordFields
        columns={columns}
        row={row}
        rowNumber={rowNumber}
        showTypes
        onCopyText={onCopyText}
        onMove={onMove}
        scrollClassName="max-h-[60vh]"
        actions={
          <div className="ml-auto flex flex-none gap-2">
            <Button type={ButtonType.secondary} disabled={isFirst} onClick={() => onMove(-1)}>
              <LuChevronLeft size={14} aria-hidden="true" />
              Previous
            </Button>
            <Button type={ButtonType.secondary} disabled={isLast} onClick={() => onMove(1)}>
              Next
              <LuChevronRight size={14} aria-hidden="true" />
            </Button>
          </div>
        }
      />

      <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 border-t border-line px-4 py-3">
        <span className="text-xs text-fg-muted">Alt+↑ and Alt+↓ go to another row</span>
        <div className="ml-auto flex flex-none gap-2">
          {/* In the footer, not the title bar as in the mock-up: ModalWindow's title bar takes no buttons. */}
          <Button type={ButtonType.secondary} onClick={onShowBeside}>
            <LuPanelRight size={14} aria-hidden="true" />
            Show beside the grid
          </Button>
          <Button type={ButtonType.primary} onClick={onClose}>
            Close
          </Button>
        </div>
      </div>
    </div>
  );
}

// One row as a record, in a dialog. The grid owns the row shown (its selected cell) and the clipboard's caller.
export default function RecordDialog({ totalRows, ...body }: BodyProps & { totalRows: number }) {
  const title = `Row ${body.rowNumber.toLocaleString('en-US')} of ${totalRows.toLocaleString('en-US')}`;
  return (
    <ModalWindow name="recordView" title={title} onClose={body.onClose}>
      <RecordDialogBody {...body} />
    </ModalWindow>
  );
}
