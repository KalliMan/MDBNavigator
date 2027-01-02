import { Fragment, useEffect, useState } from 'react';
import { LuChevronUp } from 'react-icons/lu';
import Popover from '../../ui/common/Popover';
import { AUTO_TOTALS_MAX_CELLS, TOTALS_MAX_CELLS } from '../../ui/dataGrid/selectionTotals';
import type { FullTotals, SelectionInfo } from '../../ui/dataGrid/selectionTotals';

const formatCount = (count: number) => count.toLocaleString('en-US');

// The popup's content: everything about the selected cells, worked out when it is opened.
function TotalsBox({ cells, full }: { cells: number; full: SelectionInfo['full'] }) {
  // Kept with the selection it belongs to, so the totals of an earlier one are never shown.
  const [done, setDone] = useState<{ full: SelectionInfo['full']; totals: FullTotals } | null>(null);
  const tooMany = cells > TOTALS_MAX_CELLS;

  useEffect(() => {
    if (tooMany) {
      return;
    }
    // In a task of its own, so the box is there before a large selection keeps the browser busy.
    const timer = window.setTimeout(() => setDone({ full, totals: full() }), 0);
    return () => window.clearTimeout(timer);
  }, [full, tooMany]);

  const totals = done?.full === full ? done.totals : null;
  const lines: [string, string | null][] = totals ? [
    ['Count', formatCount(totals.count)],
    ['Distinct', formatCount(totals.distinct)],
    ['NULLs', formatCount(totals.nulls)],
    ['Sum', totals.sum],
    ['Average', totals.average],
    ['Minimum', totals.minimum],
    ['Maximum', totals.maximum],
    ['Median', totals.median],
  ] : [];

  return (
    <div className="px-3 py-1.5 text-xs">
      {tooMany ? (
        <p>Too many cells for totals. Select {formatCount(TOTALS_MAX_CELLS)} or fewer.</p>
      ) : !totals ? (
        <p>Working it out…</p>
      ) : (
        <dl className="grid select-text grid-cols-[auto_auto] gap-x-6 gap-y-1">
          {lines.map(([name, value]) => value !== null && (
            <Fragment key={name}>
              <dt className="text-fg-muted">{name}</dt>
              <dd className="max-w-80 break-all text-right font-mono">{value}</dd>
            </Fragment>
          ))}
        </dl>
      )}
      <p className="mt-1.5 text-fg-muted">Loaded rows only.</p>
    </div>
  );
}

// The selection in the status bar: its size, sum and average, and a click for the rest.
export default function SelectionTotalsButton({ selection }: { selection: SelectionInfo }) {
  const { size, quick, full } = selection;
  const cells = size.rows * size.columns;

  return (
    <Popover
      ariaLabel="Totals of the selection"
      title="Totals of the selected cells"
      placement="above"
      triggerClassName="flex h-5.5 flex-none cursor-pointer items-center gap-3 whitespace-nowrap rounded-[3px] border border-line bg-canvas px-2 text-fg hover:bg-hover aria-expanded:border-accent"
      trigger={
        <>
          <span>
            {formatCount(size.rows)} {size.rows === 1 ? 'row' : 'rows'} × {formatCount(size.columns)} {size.columns === 1 ? 'column' : 'columns'}
          </span>
          {cells > AUTO_TOTALS_MAX_CELLS ? <span>Totals</span> : (
            <>
              {quick && quick.sum !== null && <span>Sum <span className="font-semibold">{quick.sum}</span></span>}
              {quick && quick.average !== null && <span>Avg <span className="font-semibold">{quick.average}</span></span>}
            </>
          )}
          <LuChevronUp size={12} className="opacity-70" aria-hidden="true" />
        </>
      }
    >
      {() => <TotalsBox cells={cells} full={full} />}
    </Popover>
  );
}
