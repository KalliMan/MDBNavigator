import type { QueryTarget } from '../../models/databaseCommand/query/queryTarget';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import { tablesText } from './copyTablesState';
import TablePlace from './TablePlace';

interface Props {
  // Those whose rows will be deleted: the ones that were checked.
  tables: string[];
  target: QueryTarget;
  // Undefined where a database has no schemas.
  targetSchema?: string;
  starting: boolean;
  onBack: () => void;
  onConfirm: () => void;
}

// The question before a copy that deletes the old rows. A view of the dialog, not a second window over it.
export default function ReplaceConfirm({ tables, target, targetSchema, starting, onBack, onConfirm }: Props) {
  return (
    <>
      <div className="flex flex-col gap-3 px-4 py-3">
        {/* Takes the focus, so a screen reader starts here and a second Enter confirms nothing. */}
        <h2 data-review-heading tabIndex={-1} className="font-semibold outline-none">Delete all rows of {tablesText(tables.length)}?</h2>
        <div className="rounded-[3px] border border-line bg-selected px-3 py-1.5 text-on-selected">
          <TablePlace label="To" place={target} table={targetSchema} highlighted />
        </div>
        <div
          // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable list: focusable so the keyboard can scroll it
          tabIndex={0}
          role="region"
          aria-label="Tables to empty"
          className="max-h-[40vh] overflow-y-auto rounded-[3px] border border-line outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-accent"
        >
          <ul>
            {tables.map(table => (
              <li key={table} className="border-b border-line-subtle px-3 py-1.5 text-sm [overflow-wrap:anywhere] last:border-b-0">{table}</li>
            ))}
          </ul>
        </div>
        <p className="leading-5">
          All rows of these tables are deleted, and then the source&apos;s rows are copied in. This can&apos;t be undone. If a copy
          fails or is stopped after the deletion, its table stays empty until you copy it again.
        </p>
      </div>
      <div data-actions className="flex justify-end gap-2 border-t border-line px-4 py-3">
        <Button type={ButtonType.secondary} disabled={starting} onClick={onBack}>Back</Button>
        <Button type={ButtonType.danger} disabled={starting} onClick={onConfirm}>{starting ? 'Starting…' : 'Delete and copy'}</Button>
      </div>
    </>
  );
}
