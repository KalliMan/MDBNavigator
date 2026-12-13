import { useId } from 'react';
import type { KeyboardEvent } from 'react';
import { LuPlus, LuTrash2 } from 'react-icons/lu';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import { MAX_CHANGES, MAX_FILTER_LENGTH } from '../../models/tableData/tableDataLimits';

interface Props {
  filter: string;
  onFilterChange: (filter: string) => void;
  loading: boolean;
  onLoad: () => void;
  // False for a table without a primary key: the edit controls are not shown at all.
  editable: boolean;
  onAddRow: () => void;
  // "Delete row" on a loaded row, "Restore row" on a deleted one, "Remove row" on an added one.
  deleteLabel: string;
  deleteDisabled: boolean;
  onDeleteRow: () => void;
  setNullDisabled: boolean;
  setNullTitle: string | undefined;
  onSetNull: () => void;
  changeCount: number;
  onDiscard: () => void;
  onReview: () => void;
}

const ghostButton = 'flex h-7 flex-none items-center gap-1.5 rounded-[3px] px-2 font-medium text-fg hover:bg-hover '
  + 'disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer '
  + 'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-accent';

// The strip above the grid: the filter, the row actions and what to do with the changes made so far. The look of the
// query tab's bar.
export default function TableDataToolbar({
  filter, onFilterChange, loading, onLoad, editable, onAddRow, deleteLabel, deleteDisabled, onDeleteRow,
  setNullDisabled, setNullTitle, onSetNull, changeCount, onDiscard, onReview,
}: Props) {
  const filterId = useId();
  const tooMany = changeCount > MAX_CHANGES;

  function handleFilterKeyDown(e: KeyboardEvent<HTMLInputElement>) {
    if (e.key === 'Enter') {
      e.preventDefault();
      onLoad();
    }
  }

  return (
    <div className="flex h-9 flex-none items-center gap-1.5 border-b border-line-subtle pl-2 pr-3 text-[13px]">
      <label htmlFor={filterId} className="flex-none font-medium text-fg-muted">Filter</label>
      <input
        id={filterId}
        type="text"
        value={filter}
        maxLength={MAX_FILTER_LENGTH}
        placeholder="WHERE condition, e.g. rental_rate > 2"
        spellCheck={false}
        autoComplete="off"
        onChange={e => onFilterChange(e.target.value)}
        onKeyDown={handleFilterKeyDown}
        className="h-7 min-w-24 max-w-[28rem] flex-1 rounded-[3px] border border-line bg-canvas px-2 font-mono text-[13px] text-fg outline-none placeholder:text-fg-faint focus:border-accent focus:ring-2 focus:ring-accent/30"
      />
      <Button type={ButtonType.secondary} disabled={loading} onClick={onLoad}>Load</Button>
      {editable && (
        <>
          <span className="mx-1 h-[18px] w-px bg-line" aria-hidden="true" />
          <button type="button" className={ghostButton} onClick={onAddRow} disabled={loading}>
            <LuPlus size={14} aria-hidden="true" />
            Add row
          </button>
          <button type="button" className={ghostButton} onClick={onDeleteRow} disabled={deleteDisabled}>
            <LuTrash2 size={14} aria-hidden="true" />
            {deleteLabel}
          </button>
          {/* The span carries the tooltip: a disabled button shows none in some browsers. */}
          <span className="flex" title={setNullTitle}>
            <button type="button" className={ghostButton} onClick={onSetNull} disabled={setNullDisabled}>
              Set NULL
            </button>
          </span>
        </>
      )}
      <span className="flex-1" />
      {editable && (
        <>
          <span className="flex-none text-xs text-fg-muted" aria-live="polite">
            {changeCount === 1 ? '1 change' : `${changeCount} changes`}
          </span>
          <Button type={ButtonType.secondary} disabled={changeCount === 0} onClick={onDiscard}>Discard</Button>
          <Button
            type={ButtonType.primary}
            disabled={changeCount === 0 || tooMany}
            title={tooMany ? `At most ${MAX_CHANGES} changes at a time; apply some first.` : undefined}
            onClick={onReview}
          >
            Review changes
          </Button>
        </>
      )}
    </div>
  );
}
