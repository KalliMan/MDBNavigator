import type { QueryTarget } from '../../models/databaseCommand/query/queryTarget';

interface Props {
  // "From", "To".
  label: string;
  // The server, its color and the database.
  place: QueryTarget;
  // The table, with its schema where there is one (objectText). A copy of several tables has their schema here, if any.
  table?: string;
  // On a ground of its own color (the form's "To" line): the quieter texts take the line's color too.
  highlighted?: boolean;
}

// One end of a copy, on one line.
export default function TablePlace({ label, place, table, highlighted = false }: Props) {
  const quiet = highlighted ? '' : 'text-fg-muted';
  return (
    <p className="flex min-w-0 flex-wrap items-center gap-x-2 text-sm">
      {/* As wide as "From", so the servers of two lines start at the same place. */}
      <span className={`min-w-8 ${highlighted ? 'font-semibold' : quiet}`}>{label}</span>
      <span className="size-2.5 flex-none rounded-[2px]" style={{ backgroundColor: place.color }} aria-hidden="true" />
      <span className="font-medium">{place.serverName}</span>
      <span className={`min-w-0 break-all font-mono text-xs ${quiet}`}>{table ? `${place.databaseName} · ${table}` : place.databaseName}</span>
    </p>
  );
}
