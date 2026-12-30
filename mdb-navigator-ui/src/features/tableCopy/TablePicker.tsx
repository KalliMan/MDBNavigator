import { useState } from 'react';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Checkbox from '../../ui/common/Checkbox';
import TextField from '../../ui/common/TextField';
import { effectiveSelection, filterTables } from './copyTablesForm';

interface Props {
  // Of the source schema, in the order they are copied.
  tables: string[];
  selected: ReadonlySet<string>;
  // Those that can't be ticked, and why: the target has the name already, or has no table of it.
  blocked: ReadonlySet<string>;
  blockedText: 'already there' | 'not there';
  // The target's list of names was cut, so `blocked` may be wrong.
  truncated: boolean;
  // What a source without tables is called: its schema, or its database where that has no schemas.
  emptyText: string;
  disabled: boolean;
  onChange: (selected: ReadonlySet<string>) => void;
}

// The tables to copy, to tick.
export default function TablePicker({ tables, selected, blocked, blockedText, truncated, emptyText, disabled, onChange }: Props) {
  const [filter, setFilter] = useState('');
  const shown = filterTables(tables, filter);
  const free = shown.filter(table => !blocked.has(table));

  function change(names: string[], isTicked: boolean) {
    const next = new Set(selected);
    names.forEach(name => (isTicked ? next.add(name) : next.delete(name)));
    onChange(next);
  }

  if (tables.length === 0) {
    return <p className="text-sm text-fg-muted">{emptyText}</p>;
  }

  return (
    <div className="flex min-w-0 flex-col gap-2">
      <div className="grid grid-cols-[max-content_minmax(0,1fr)] gap-x-3">
        <TextField
          label="Filter"
          type="text"
          layout="side"
          value={filter}
          onChange={setFilter}
          autoComplete="off"
          // It is inside the form: without this, Enter after a search would start the copy.
          onKeyDown={e => {
            if (e.key === 'Enter') {
              e.preventDefault();
            }
          }}
        />
      </div>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-fg-muted" aria-live="polite">
          {effectiveSelection(tables, selected, blocked).length} of {tables.length} picked
        </p>
        {/* Both act on what the filter shows. */}
        <div className="flex gap-2">
          <Button type={ButtonType.secondary} disabled={disabled || free.length === 0} onClick={() => change(free, true)}>Select all</Button>
          <Button type={ButtonType.secondary} disabled={disabled || shown.length === 0} onClick={() => change(shown, false)}>Select none</Button>
        </div>
      </div>
      <fieldset disabled={disabled} className="m-0 min-w-0 border-0 p-0">
        <legend className="mb-1 p-0 font-semibold">Tables</legend>
        {shown.length === 0 ? (
          <p className="text-sm text-fg-muted">No table matches the filter.</p>
        ) : (
          <div
            // With a box to tick in it, the keyboard gets there and scrolls the list by itself.
            tabIndex={free.length === 0 ? 0 : undefined}
            role="region"
            aria-label="List of tables"
            className="flex max-h-[40vh] flex-col gap-1.5 overflow-y-auto rounded-[3px] border border-line px-3 py-2 outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
          >
            {shown.map(table => {
              const isBlocked = blocked.has(table);
              return (
                <Checkbox key={table} checked={!isBlocked && selected.has(table)} disabled={disabled || isBlocked} onChange={isTicked => change([table], isTicked)}>
                  <span className="min-w-0 [overflow-wrap:anywhere]">
                    {table}
                    {isBlocked && <span className="text-fg-muted"> {blockedText}</span>}
                  </span>
                </Checkbox>
              );
            })}
          </div>
        )}
      </fieldset>
      {truncated && (
        <p className="text-xs text-fg-muted">
          {blockedText === 'already there'
            ? 'The target has more names than are read here, so a table that is already there may not be marked. It would fail, and the others are copied.'
            : 'The target has more names than are read here, so a table that is there may be marked as missing.'}
        </p>
      )}
    </div>
  );
}
