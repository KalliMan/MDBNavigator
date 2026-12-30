import type { IconType } from 'react-icons';
import { LuCircleAlert, LuCircleX, LuInfo, LuTriangleAlert } from 'react-icons/lu';
import type { TableCopyReview } from '../../models/tableCopy/tableCopy';
import { reviewRows, type ReviewLine, type ReviewLineKind } from './tableCopyReview';

// Each kind has its own word and shape, not only its color. Most columns have a note or a check, so only what needs a decision
// has a color.
const LINES: Record<ReviewLineKind, { label: string; icon: IconType; className: string }> = {
  Fact: { label: 'Note', icon: LuInfo, className: 'text-fg-muted' },
  Loss: { label: 'Loss', icon: LuTriangleAlert, className: 'text-warning' },
  Stops: { label: 'Check', icon: LuCircleAlert, className: 'text-fg-muted' },
  Blocks: { label: 'Problem', icon: LuCircleX, className: 'text-danger' },
};

// What a review says, one remark a line.
export function Lines({ lines }: { lines: ReviewLine[] }) {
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
  // Into a new table: its columns have the source's names, so they need no column of their own.
  isNew: boolean;
  // The two server types' names, for the table's head.
  sourceType: string;
  targetType: string;
  // The region's name.
  label: string;
}

const HEAD = 'border-b border-line px-2 py-1.5 font-semibold';
// Names and types have no limit that fits a column, and no blanks to wrap at.
const CELL = 'px-2 py-1.5 align-top [overflow-wrap:anywhere]';

// What becomes of each column, in a table that scrolls by itself.
export default function ReviewColumns({ review, isNew, sourceType, targetType, label }: Props) {
  const rows = reviewRows(review);
  return (
    <div
      // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable table: focusable so the keyboard can scroll it
      tabIndex={0}
      role="region"
      aria-label={label}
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
  );
}
