import type { BatchTableResult, TableCopyBatchFinished } from '../../models/tableCopy/tableCopyBatch';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import { resultSummary, tableFailureText } from './copyTablesState';
import { progressText } from './tableCopyState';

interface Props {
  result: TableCopyBatchFinished;
  onBack: () => void;
  onClose: () => void;
}

function ResultRow({ result }: { result: BatchTableResult }) {
  const isCopied = result.status === 'Completed';
  return (
    <li className="border-b border-line-subtle px-3 py-1.5 text-sm [overflow-wrap:anywhere] last:border-b-0">
      <span className="font-medium">{result.table}</span>{' '}
      <span className={`whitespace-pre-wrap ${result.status === 'Failed' ? 'text-danger' : 'text-fg-muted'}`}>
        {isCopied ? progressText(result.rowsCopied, null) : tableFailureText(result)}
      </span>
      {result.notes.length > 0 && (
        <details className="mt-1">
          <summary className="w-fit cursor-pointer outline-none focus-visible:outline-2 focus-visible:outline-accent">Good to know ({result.notes.length})</summary>
          <ul className="mt-1 flex list-disc flex-col gap-1 pl-5">
            {/* Two notes can have the same text; the list never changes. */}
            {result.notes.map((note, i) => <li key={i}>{note}</li>)}
          </ul>
        </details>
      )}
    </li>
  );
}

// What became of each table: those that failed first, because they need the user, then those that weren't begun.
export default function CopyTablesResult({ result, onBack, onClose }: Props) {
  const rows = [
    ...result.tables.filter(t => t.status === 'Failed' || t.status === 'Cancelled'),
    ...result.tables.filter(t => t.status === 'NotStarted'),
    ...result.tables.filter(t => t.status === 'Completed'),
  ];
  const isComplete = result.status === 'Completed';
  return (
    <>
      <div className="flex flex-col gap-3 px-4 py-3">
        <Notice tone={isComplete ? 'success' : result.status === 'Cancelled' ? 'info' : 'error'}>{resultSummary(result)}</Notice>
        <div
          // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable list: focusable so the keyboard can scroll it
          tabIndex={0}
          role="region"
          aria-label="Tables"
          className="max-h-[40vh] overflow-y-auto rounded-[3px] border border-line outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
        >
          <ul>{rows.map(table => <ResultRow key={table.table} result={table} />)}</ul>
        </div>
      </div>
      <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
        {!isComplete && <Button type={ButtonType.secondary} onClick={onBack}>Back</Button>}
        <Button type={isComplete ? ButtonType.primary : ButtonType.secondary} onClick={onClose}>Close</Button>
      </div>
    </>
  );
}
