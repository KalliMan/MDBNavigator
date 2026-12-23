import type { IconType } from 'react-icons';
import { LuCircleAlert, LuCircleX, LuInfo, LuTriangleAlert } from 'react-icons/lu';
import type { QueryTarget } from '../../models/databaseCommand/query/queryTarget';
import type { TableCopyMode, TableCopyReview } from '../../models/tableCopy/tableCopy';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import TablePlace from './TablePlace';
import { reviewEnd, reviewRows, summaryText, tableLines, type ReviewLine, type ReviewLineKind } from './tableCopyReview';

// Each kind has its own word and shape, not only its color. Most columns have a note or a check, so only what needs a decision
// has a color.
const LINES: Record<ReviewLineKind, { label: string; icon: IconType; className: string }> = {
  Fact: { label: 'Note', icon: LuInfo, className: 'text-fg-muted' },
  Loss: { label: 'Loss', icon: LuTriangleAlert, className: 'text-warning' },
  Stops: { label: 'Check', icon: LuCircleAlert, className: 'text-fg-muted' },
  Blocks: { label: 'Problem', icon: LuCircleX, className: 'text-danger' },
};

function Lines({ lines }: { lines: ReviewLine[] }) {
  return (
    <ul className="flex flex-col gap-1">
      {lines.map((line, i) => {
        const { label, icon: Icon, className } = LINES[line.kind];
        return (
          // Two remarks can have the same text; the list never changes.
          <li key={i} className="flex items-start gap-1.5">
            <Icon size={14} aria-hidden="true" className={`mt-[3px] flex-none ${className}`} />
            <span className="min-w-0 [overflow-wrap:anywhere]">
              <span className={`font-semibold ${className}`}>{label}:</span> {line.text}
            </span>
          </li>
        );
      })}
    </ul>
  );
}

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

const HEAD = 'border-b border-line px-2 py-1.5 font-semibold';
// Names and types have no limit that fits a column, and no blanks to wrap at.
const CELL = 'px-2 py-1.5 align-top [overflow-wrap:anywhere]';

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
        <div
          // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable table: focusable so the keyboard can scroll it
          tabIndex={0}
          role="region"
          aria-label="Columns of the copy"
          className="max-h-[50vh] min-h-24 flex-none overflow-auto rounded-[3px] border border-line outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
        >
          <table className="w-full min-w-[640px] table-fixed border-collapse text-left text-sm">
            <thead className="sticky top-0 z-10 bg-chrome">
              <tr>
                <th scope="col" className={`${HEAD} ${isNew ? 'w-[20%]' : 'w-[16%]'}`}>Column</th>
                <th scope="col" className={`${HEAD} ${isNew ? 'w-[19%]' : 'w-[16%]'}`}>{sourceType} type</th>
                {!isNew && <th scope="col" className={`${HEAD} w-[16%]`}>Target column</th>}
                <th scope="col" className={`${HEAD} ${isNew ? 'w-[19%]' : 'w-[16%]'}`}>{targetType} type</th>
                <th scope="col" className={HEAD}>Remarks</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((row, i) => (
                // By place: the names are the server's, and nothing is ever moved.
                <tr key={i} className="border-b border-line-subtle last:border-b-0">
                  <th scope="row" className={`${CELL} font-medium`}>{row.name}</th>
                  <td className={`${CELL} font-mono text-[13px]`}>{row.sourceType}</td>
                  {row.target === null ? (
                    <td colSpan={isNew ? 1 : 2} className={`${CELL} text-fg-muted`}>Not copied</td>
                  ) : (
                    <>
                      {!isNew && <td className={CELL}>{row.target.name}</td>}
                      <td className={`${CELL} font-mono text-[13px]`}>{row.target.type}</td>
                    </>
                  )}
                  <td className={CELL}>{row.lines.length > 0 && <Lines lines={row.lines} />}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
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
