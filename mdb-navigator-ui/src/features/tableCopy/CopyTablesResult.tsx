import { useId } from 'react';
import type { BatchCopyMode, TableCopyBatchFinished } from '../../models/tableCopy/tableCopyBatch';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Notice from '../../ui/common/Notice';
import { copyReport, type LeftOutTable, type ReportLine } from './copyTablesReport';

interface Props {
  result: TableCopyBatchFinished;
  mode: BatchCopyMode;
  leftOut: LeftOutTable[];
  onBack: () => void;
  onClose: () => void;
}

const ROW = 'border-b border-line-subtle px-3 py-1.5 text-sm [overflow-wrap:anywhere] last:border-b-0';
const HEADING = 'border-b border-line bg-surface px-3 py-1.5 text-sm font-semibold';

function ReportRow({ line }: { line: ReportLine }) {
  return (
    <li className={ROW}>
      <span className="font-medium">{line.table}</span>{' '}
      <span className={`whitespace-pre-wrap ${line.tone === 'danger' ? 'text-danger' : 'text-fg-muted'}`}>{line.text}</span>
      {line.notes.length > 0 && (
        <details className="mt-1">
          <summary className="w-fit cursor-pointer outline-none focus-visible:outline-2 focus-visible:outline-accent">Good to know ({line.notes.length})</summary>
          <ul className="mt-1 flex list-disc flex-col gap-1 pl-5">
            {/* Two notes can have the same text; the list never changes. */}
            {line.notes.map((note, i) => <li key={i}>{note}</li>)}
          </ul>
        </details>
      )}
    </li>
  );
}

// What was done and what was not: the latter first, because it needs the user.
export default function CopyTablesResult({ result, mode, leftOut, onBack, onClose }: Props) {
  const ids = useId();
  const { tone, summary, notDone, deleted, done } = copyReport(result, mode, leftOut);
  const isComplete = notDone.length === 0;
  return (
    <>
      <div className="flex flex-col gap-3 px-4 py-3">
        <Notice tone={tone}><span className="whitespace-pre-wrap [overflow-wrap:anywhere]">{summary}</span></Notice>
        <div
          // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable list: focusable so the keyboard can scroll it
          tabIndex={0}
          role="region"
          aria-label="Report"
          className="max-h-[40vh] overflow-y-auto rounded-[3px] border border-line outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
        >
          {notDone.length > 0 && (
            <>
              <h2 id={`${ids}-not-done`} className={HEADING}>Not done ({notDone.length})</h2>
              <ul aria-labelledby={`${ids}-not-done`}>{notDone.map(line => <ReportRow key={line.table} line={line} />)}</ul>
            </>
          )}
          {(done.length > 0 || deleted !== null) && (
            <>
              <h2 id={`${ids}-done`} className={`${HEADING} ${notDone.length > 0 ? 'border-t' : ''}`}>
                {done.length > 0 ? `Done (${done.length})` : 'Done'}
              </h2>
              <ul aria-labelledby={`${ids}-done`}>
                {deleted !== null && <li className={`${ROW} text-fg-muted`}>{deleted}</li>}
                {done.map(line => <ReportRow key={line.table} line={line} />)}
              </ul>
            </>
          )}
        </div>
      </div>
      <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
        {!isComplete && <Button type={ButtonType.secondary} onClick={onBack}>Back</Button>}
        <Button type={isComplete ? ButtonType.primary : ButtonType.secondary} onClick={onClose}>Close</Button>
      </div>
    </>
  );
}
