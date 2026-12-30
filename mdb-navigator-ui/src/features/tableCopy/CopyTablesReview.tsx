import { useState } from 'react';
import type { QueryTarget } from '../../models/databaseCommand/query/queryTarget';
import type { BatchCopyMode, BatchTableReview } from '../../models/tableCopy/tableCopyBatch';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import { copyable, reviewLabel, tablesText } from './copyTablesState';
import ReviewColumns, { Lines } from './ReviewColumns';
import TablePlace from './TablePlace';
import { tableLines } from './tableCopyReview';

const TONES = { danger: 'text-danger', warning: 'text-warning', muted: 'text-fg-muted' };

interface ItemProps {
  item: BatchTableReview;
  sourceType: string;
  targetType: string;
  // Into new tables: the columns keep their names.
  isNew: boolean;
}

function ReviewedTable({ item, sourceType, targetType, isNew }: ItemProps) {
  // The inside is there only while it is open: 200 tables of columns are too much for the page.
  const [isOpen, setIsOpen] = useState(false);
  const label = reviewLabel(item);
  const { review } = item;
  const lines = review ? tableLines(review) : [];
  const problem = review ? review.blocker : item.error;
  return (
    <details onToggle={e => setIsOpen(e.currentTarget.open)} className="rounded-[3px] border border-line">
      <summary className="cursor-pointer px-3 py-1.5 outline-none [overflow-wrap:anywhere] focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent">
        <span className="font-medium">{item.table}</span>
        <span className={`ml-2 text-sm ${TONES[label.tone]}`}>{label.text}</span>
      </summary>
      {isOpen && (
        <div className="flex flex-col gap-3 border-t border-line px-3 py-2 text-sm">
          {problem !== null && <p className="whitespace-pre-wrap [overflow-wrap:anywhere]">{problem}</p>}
          {lines.length > 0 && <Lines lines={lines} />}
          {review && <ReviewColumns review={review} isNew={isNew} sourceType={sourceType} targetType={targetType} label={`Columns of ${item.table}`} />}
        </div>
      )}
    </details>
  );
}

interface Props {
  tables: BatchTableReview[];
  source: QueryTarget;
  // Undefined where a database has no schemas.
  sourceSchema?: string;
  // The two server types' names, for the heads of the tables of columns.
  sourceType: string;
  target: QueryTarget;
  targetSchema?: string;
  targetType: string;
  mode: BatchCopyMode;
  // The copy is being started: nothing can be clicked.
  starting: boolean;
  // Replace only: the foreign keys are being checked, or why they refuse it.
  checking: boolean;
  error?: string;
  onBack: () => void;
  // The tables that can be copied. For Replace this checks them first.
  onCopy: (tables: string[]) => void;
}

// The step between the form and a copy of several tables to another database type: what becomes of each, and what is lost.
export default function CopyTablesReview({
  tables, source, sourceSchema, sourceType, target, targetSchema, targetType, mode, starting, checking, error, onBack, onCopy,
}: Props) {
  const good = tables.filter(copyable);
  const bad = tables.filter(item => !copyable(item));
  const notInNewTable = tables.find(item => item.review?.notInNewTable)?.review?.notInNewTable;
  const count = good.length === 0 ? '' : ` ${tablesText(good.length)}`;
  const action = mode === 'Replace' ? `Replace rows${count === '' ? '' : ` of${count}`}…` : `Copy${count}`;

  return (
    // As high as the window allows, as the review of one table: the title and the buttons stay on screen.
    <div className="flex max-h-[calc(100dvh-6.5rem-3px)] w-[min(860px,calc(100vw-4rem))] flex-col">
      <div className="flex min-h-0 flex-col gap-3 overflow-y-auto px-4 py-3">
        {/* Takes the focus when the review appears, so a screen reader starts here and a second Enter doesn't copy unread. */}
        <h2 data-review-heading tabIndex={-1} className="font-semibold outline-none">Review the copy of {tablesText(tables.length)}</h2>
        <div className="flex flex-col gap-1">
          <TablePlace label="From" place={source} table={sourceSchema} />
          <TablePlace label="To" place={target} table={targetSchema} />
        </div>
        {bad.length > 0 && (good.length === 0
          ? <Notice tone="error">None of these tables can be copied.</Notice>
          : <Notice tone="info">{bad.length} of {tablesText(tables.length)} can&apos;t be copied and {bad.length === 1 ? 'is' : 'are'} left out.</Notice>)}
        {notInNewTable && <p className="text-sm text-fg-muted">{notInNewTable}</p>}
        <div className="flex flex-col gap-1.5">
          {[...bad, ...good].map(item => <ReviewedTable key={item.table} item={item} sourceType={sourceType} targetType={targetType} isNew={mode === 'Create'} />)}
        </div>
      </div>
      {error !== undefined && (
        <div className="flex-none px-4 pb-3">
          <Notice tone="error"><span className="whitespace-pre-wrap [overflow-wrap:anywhere]">{error}</span></Notice>
        </div>
      )}
      <div data-actions className="flex flex-none flex-wrap items-center justify-end gap-2 border-t border-line px-4 py-3">
        <Button type={ButtonType.secondary} disabled={starting} onClick={onBack}>Back</Button>
        <Button type={ButtonType.primary} disabled={starting || checking || good.length === 0} onClick={() => onCopy(good.map(item => item.table))}>
          {starting ? 'Starting…' : checking ? 'Checking…' : action}
        </Button>
      </div>
    </div>
  );
}
