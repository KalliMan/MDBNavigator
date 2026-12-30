import type { QueryTarget } from '../../models/databaseCommand/query/queryTarget';
import type { TableCopyMode, TableCopyReview } from '../../models/tableCopy/tableCopy';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import ReviewColumns, { Lines } from './ReviewColumns';
import TablePlace from './TablePlace';
import { reviewEnd, reviewRows, summaryText, tableLines } from './tableCopyReview';

interface Props {
  review: TableCopyReview;
  mode: TableCopyMode;
  source: QueryTarget;
  sourceTable: string;
  // The two server types' names, for the table's head.
  sourceType: string;
  target: QueryTarget;
  targetTable: string;
  targetType: string;
  // The copy is being started: nothing can be clicked.
  starting: boolean;
  // A demo guest gets no Copy, and is told why.
  isGuest: boolean;
  onOpenAsScript: (script: string) => void;
  onBack: () => void;
  onCopy: () => void;
}

// The step between the form and a copy to another database type: what becomes of each column, and what is lost.
export default function CopyTableReview({
  review, mode, source, sourceTable, sourceType, target, targetTable, targetType, starting, isGuest, onOpenAsScript, onBack, onCopy,
}: Props) {
  const rows = reviewRows(review);
  const remarks = tableLines(review);
  const { script } = review;
  const { canCopy, notice } = reviewEnd(isGuest, script);
  const isNew = mode === 'Create';

  return (
    // As high as the window allows, as in Import CSV: the title and the buttons stay on screen.
    <div className="flex max-h-[calc(100dvh-6.5rem-3px)] w-[min(860px,calc(100vw-4rem))] flex-col">
      <div className="flex min-h-0 flex-col gap-3 overflow-y-auto px-4 py-3">
        {/* Takes the focus when the review appears, so a screen reader starts here and a second Enter doesn't copy unread. */}
        <h2 data-review-heading tabIndex={-1} className="font-semibold outline-none">
          {isNew ? 'Review the copy into a new table' : 'Review the copy into an existing table'}
        </h2>
        <div className="flex flex-col gap-1">
          <TablePlace label="From" place={source} table={sourceTable} />
          <TablePlace label="To" place={target} table={targetTable} />
        </div>
        {review.blocker !== null && (
          <Notice tone="error">
            <span className="[overflow-wrap:anywhere]">This copy can&apos;t be made. {review.blocker}</span>
          </Notice>
        )}
        {review.notInNewTable !== null && <p className="text-sm text-fg-muted">{review.notInNewTable}</p>}
        {remarks.length > 0 && <div className="text-sm"><Lines lines={remarks} /></div>}
        <p className="text-sm">{summaryText(rows)}</p>
        <ReviewColumns review={review} isNew={isNew} sourceType={sourceType} targetType={targetType} label="Columns of the copy" />
      </div>
      <div data-actions className="flex flex-none flex-wrap items-center justify-end gap-2 border-t border-line px-4 py-3">
        {/* Shrinks to two lines beside the buttons, and gets a line of its own in a narrow window. */}
        {notice !== null && (
          <div className="min-w-0 flex-1 basis-64 text-xs"><Notice tone="info">{notice}</Notice></div>
        )}
        {script !== null && (
          <Button type={ButtonType.secondary} disabled={starting} onClick={() => onOpenAsScript(script)}>Open as script</Button>
        )}
        <Button type={ButtonType.secondary} disabled={starting} onClick={onBack}>Back</Button>
        {canCopy && (
          <Button type={ButtonType.primary} disabled={starting || review.blocker !== null} onClick={onCopy}>
            {starting ? 'Starting…' : 'Copy'}
          </Button>
        )}
      </div>
    </div>
  );
}
