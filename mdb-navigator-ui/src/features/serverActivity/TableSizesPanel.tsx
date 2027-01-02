import type { TableSize } from '../../models/activity/serverActivity';
import Select from '../../ui/common/Select';
import { bytesText, countText } from './activityFormat';

interface Props {
  databases: string[];
  database: string;
  onDatabaseChange: (database: string) => void;
  // The server's own limit on the list (the largest tables only).
  limit: number;
  // null until this database's sizes have loaded.
  tables: TableSize[] | null;
  lockedTables: number;
  // The sizes are estimates, and so many tables have none (TableSizesResult.isEstimate): only Oracle.
  isEstimate: boolean;
  unknownTables: number;
  // Off where a database has no schemas inside it (SqlDialect.hasSchemas): the column would repeat the database.
  showSchema: boolean;
  // Whether the Locks tab shows what keeps a left-out table locked (SqlDialect.lockedTablesInLocks).
  lockedTablesInLocks: boolean;
}

// The second Table is the table's own storage (data and TOAST), without its indexes; Total is Table plus Indexes.
const HEADERS = [
  { text: 'Schema', numeric: false },
  { text: 'Table', numeric: false },
  { text: 'Rows (estimate)', numeric: true },
  { text: 'Table', numeric: true },
  { text: 'Indexes', numeric: true },
  { text: 'Total', numeric: true },
];

// The largest tables of one database, with a bar in the Total cell as long as the table is against the largest.
export default function TableSizesPanel(
  { databases, database, onDatabaseChange, limit, tables, lockedTables, isEstimate, unknownTables, showSchema, lockedTablesInLocks }: Props,
) {
  const headers = showSchema ? HEADERS : HEADERS.slice(1);
  const largest = tables && tables.length > 0 ? Math.max(...tables.map(t => t.totalBytes)) : 0;

  // Measuring a table waits for a session that holds an exclusive lock on it, so those tables are not listed.
  const lockedLine = lockedTables > 0 && (
    <div className="px-3 py-2 text-xs text-fg-muted">
      {lockedTables === 1 ? '1 table is' : `${lockedTables} tables are`} locked exclusively and {lockedTables === 1 ? 'is' : 'are'} not listed.{lockedTablesInLocks && ' See Locks.'}
    </div>
  );

  const estimateLine = isEstimate && (
    <div className="flex-none px-3 pb-1.5 text-xs text-fg-muted">
      Estimates from the tables&apos; last statistics, without large values that are stored apart. For the real sizes of another user&apos;s tables,
      the user needs to read DBA_SEGMENTS, which the role SELECT_CATALOG_ROLE allows.
      {unknownTables > 0 && ` ${unknownTables === 1 ? '1 table has' : `${unknownTables} tables have`} no statistics yet and ${unknownTables === 1 ? 'is' : 'are'} not listed.`}
    </div>
  );

  return (
    <div className="flex h-full flex-col">
      <div className="flex flex-none items-center gap-2 px-3 py-1.5 text-xs">
        <label htmlFor="activityDatabase" className="text-fg-muted">Database</label>
        <div className="w-56">
          <Select
            id="activityDatabase"
            value={database}
            values={databases.map(d => ({ text: d, value: d }))}
            onChange={onDatabaseChange}
          />
        </div>
      </div>
      {estimateLine}
      {tables === null ? (
        <div className="p-4 text-fg-muted">Loading…</div>
      ) : tables.length === 0 ? (
        lockedTables > 0
          ? lockedLine
          : unknownTables === 0 && <div className="p-4 text-fg-muted">This database has no tables.</div>
      ) : (
        <div className="min-h-0 flex-1 overflow-auto">
          <table className="w-full min-w-[800px] border-collapse text-left text-xs">
            <thead className="sticky top-0 z-10 bg-chrome">
              <tr>
                {headers.map((h, i) => (
                  <th key={i} className={`whitespace-nowrap border-b border-line px-2 py-1.5 font-semibold ${h.numeric ? 'text-right' : ''}`}>{h.text}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {tables.map(t => (
                <tr key={`${t.schema}.${t.name}`} className="border-b border-line-subtle hover:bg-hover">
                  {showSchema && <td className="whitespace-nowrap px-2 py-1">{t.schema}</td>}
                  <td className="whitespace-nowrap px-2 py-1">{t.name}</td>
                  <td className="whitespace-nowrap px-2 py-1 text-right tabular-nums">{countText(t.estimatedRows)}</td>
                  <td className="whitespace-nowrap px-2 py-1 text-right tabular-nums">{bytesText(t.tableBytes)}</td>
                  <td className="whitespace-nowrap px-2 py-1 text-right tabular-nums">{bytesText(t.indexBytes)}</td>
                  <td className="w-48 px-2 py-1 text-right tabular-nums">
                    {bytesText(t.totalBytes)}
                    <div className="mt-0.5 h-1 rounded-full bg-line-subtle" aria-hidden="true">
                      <div className="h-1 rounded-full bg-accent" style={{ width: `${largest > 0 ? (t.totalBytes / largest) * 100 : 0}%` }} />
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          {tables.length >= limit && <div className="px-3 py-2 text-xs text-fg-muted">The {limit} largest tables.</div>}
          {lockedLine}
        </div>
      )}
    </div>
  );
}
