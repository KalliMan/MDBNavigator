import { useCallback, useEffect, useRef, useState } from 'react';
import agent from '../../services/apiAgent';
import { getErrorMessage } from '../../utils/errorMessage';
import type { LocksResult, SessionsResult, TableSizesResult } from '../../models/activity/serverActivity';
import useDatabaseSchemaContext from '../../contexts/databaseSchema/useDatabaseSchema';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import { databaseList, findConnection } from '../databaseCommand/queryBar/queryTargets';
import { dialectOf, featuresOf, offersFeature } from '../connect/connectionFeatures';
import { hasSchemas } from '../../models/connect/sqlDialect';
import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import Checkbox from '../../ui/common/Checkbox';
import Notice from '../../ui/common/Notice';
import LocksPanel from './LocksPanel';
import SessionsPanel from './SessionsPanel';
import TableSizesPanel from './TableSizesPanel';
import useAutoRefresh from './useAutoRefresh';
import { openDatabaseOf } from '../../models/connect/connectedResult';

interface Props {
  connectionId: string;
}

type ActivityTab = 'sessions' | 'locks' | 'sizes';

const TABS: { tab: ActivityTab; label: string }[] = [
  { tab: 'sessions', label: 'Sessions' },
  { tab: 'locks', label: 'Locks' },
  { tab: 'sizes', label: 'Table sizes' },
];

const REFRESH_MS = 5000;
// Every request keeps the connection's cached password alive on the server: a view nobody uses stops asking.
const IDLE_LIMIT_MS = 15 * 60 * 1000;
// The server's limit on the table list (PostgresActivityReader, SqlServerActivityReader, MySqlActivityReader, OracleTableSizes).
const TABLE_LIMIT = 200;

interface Loaded<T> {
  data: T | null;
  error: string | null;
  updatedAt: Date | null;
}

// One list of the view: its latest data, its latest error (the data of an earlier load is kept) and the loader. The
// loader rejects when the call fails, so useAutoRefresh can switch refreshing off. A slow answer that arrives after a
// newer request was made is dropped.
function useLoaded<T>(fetchData: () => Promise<T>) {
  const [state, setState] = useState<Loaded<T>>({ data: null, error: null, updatedAt: null });
  const latest = useRef(0);

  const load = useCallback(async () => {
    const mine = ++latest.current;
    try {
      const data = await fetchData();
      if (mine === latest.current) {
        setState({ data, error: null, updatedAt: new Date() });
      }
    } catch (error: unknown) {
      if (mine === latest.current) {
        setState(previous => ({ ...previous, error: getErrorMessage(error) }));
      }
      throw error;
    }
  }, [fetchData]);

  return { state, load };
}

function timeText(date: Date | null): string {
  return date ? date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false }) : '';
}

// A server's activity (2.3): its sessions, locks and the largest tables, as the connection's own database user sees
// them. The tab stays mounted while open (and hidden while another tab is in front), so the lists keep their state.
export default function ServerActivityView({ connectionId }: Props) {
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas } = useDatabaseSchemaContext();
  const rootRef = useRef<HTMLDivElement>(null);
  const [tab, setTab] = useState<ActivityTab>('sessions');
  const [pickedDatabase, setPickedDatabase] = useState<string | null>(null);

  // The connection's own database first; another one only when the user picked it (and the server still has it).
  const list = databaseList(databaseSchemas?.find(s => s.connectionId === connectionId));
  const ownDatabase = openDatabaseOf(findConnection(databaseServerConnections, connectionId)?.connectedResult);
  const database = list.state !== 'loaded' ? null
    : pickedDatabase && list.names.includes(pickedDatabase) ? pickedDatabase
    : ownDatabase && list.names.includes(ownDatabase) ? ownDatabase
    : list.names[0] ?? null;

  const fetchSessions = useCallback(() => agent.serverActivityApi.sessions(connectionId), [connectionId]);
  const fetchLocks = useCallback(() => agent.serverActivityApi.locks(connectionId), [connectionId]);
  const fetchSizes = useCallback(
    () => agent.serverActivityApi.tableSizes(connectionId, database ?? ''), [connectionId, database]);
  const sessions = useLoaded<SessionsResult>(fetchSessions);
  const locks = useLoaded<LocksResult>(fetchLocks);
  const sizes = useLoaded<TableSizesResult>(fetchSizes);

  // The sessions refresh by themselves, the locks only when asked to; table sizes never (they change slowly and cost more).
  const sessionsRefresh = useAutoRefresh(sessions.load,
    { intervalMs: REFRESH_MS, idleLimitMs: IDLE_LIMIT_MS, rootRef, enabled: tab === 'sessions', initialAuto: true });
  const locksRefresh = useAutoRefresh(locks.load,
    { intervalMs: REFRESH_MS, idleLimitMs: IDLE_LIMIT_MS, rootRef, enabled: tab === 'locks', initialAuto: false });
  const { touch: touchSessions } = sessionsRefresh;
  const { touch: touchLocks } = locksRefresh;
  const touch = useCallback(() => { touchSessions(); touchLocks(); }, [touchSessions, touchLocks]);

  // Each list loads when it is first shown (table sizes: once per database).
  const requested = useRef<Set<string>>(new Set());
  useEffect(() => {
    const key = tab === 'sizes' ? (database ? `sizes:${database}` : null) : tab;
    if (!key || requested.current.has(key)) {
      return;
    }
    requested.current.add(key);
    const load = tab === 'sessions' ? sessions.load : tab === 'locks' ? locks.load : sizes.load;
    load().catch(() => undefined);
  }, [tab, database, sessions.load, locks.load, sizes.load]);

  const current = tab === 'sessions' ? sessions : tab === 'locks' ? locks : sizes;
  function refreshCurrent() {
    // A failure shows in the list's own error box (and the API layer's toast).
    current.load().catch(() => undefined);
  }

  const refreshing = tab === 'sessions' ? sessionsRefresh : tab === 'locks' ? locksRefresh : null;
  const error = current.state.error;
  const instance = tab === 'sessions' ? sessions.state.data?.instance : tab === 'locks' ? locks.state.data?.instance : null;

  function sizesBody() {
    if (list.state === 'failed') {
      return <div className="p-3"><Notice tone="error">Couldn&apos;t load the databases: {list.message}</Notice></div>;
    }
    if (!database || list.state !== 'loaded') {
      return <div className="p-4 text-fg-muted">Loading…</div>;
    }
    const result = sizes.state.data;
    return (
      <TableSizesPanel
        databases={list.names}
        database={database}
        onDatabaseChange={setPickedDatabase}
        limit={TABLE_LIMIT}
        tables={result && result.databaseName === database ? result.tables : null}
        lockedTables={result && result.databaseName === database ? result.lockedTables : 0}
        isEstimate={result !== null && result.databaseName === database && result.isEstimate}
        unknownTables={result && result.databaseName === database ? result.unknownTables : 0}
        showSchema={hasSchemas(dialectOf(databaseServerConnections, connectionId))}
        lockedTablesInLocks={dialectOf(databaseServerConnections, connectionId).lockedTablesInLocks !== false}
      />
    );
  }

  function body() {
    if (tab === 'sizes') {
      return sizesBody();
    }
    const data = tab === 'sessions' ? sessions.state.data : locks.state.data;
    if (!data) {
      return error ? null : <div className="p-4 text-fg-muted">Loading…</div>;
    }
    return 'sessions' in data
      ? <SessionsPanel connectionId={connectionId} sessions={data.sessions} missingPermission={data.missingPermission}
          onChanged={refreshCurrent} slowRollback={dialectOf(databaseServerConnections, connectionId).slowRollback === true}
          canCancelQuery={offersFeature(featuresOf(databaseServerConnections, connectionId), 'CancelQuery')} />
      : <LocksPanel locks={data.locks} onlyWaitedFor={data.onlyWaitedFor} />;
  }

  return (
    // eslint-disable-next-line jsx-a11y/no-static-element-interactions -- only notices activity (pauses the refresh); not a control
    <div
      ref={rootRef}
      className="flex h-full flex-col"
      onPointerMove={touch}
      onPointerDown={touch}
      onKeyDown={touch}
      onWheel={touch}
    >
      <div className="flex h-9 flex-none items-center gap-3 border-b border-line-subtle pl-2 pr-3 text-xs">
        <div className="flex h-6 flex-none overflow-hidden rounded-[3px] border border-line">
          {TABS.map((t, index) => (
            <button
              key={t.tab}
              type="button"
              aria-pressed={tab === t.tab}
              onClick={() => setTab(t.tab)}
              className={`px-2.5 cursor-pointer ${index > 0 ? 'border-l border-line ' : ''}${
                tab === t.tab ? 'bg-canvas font-semibold text-fg' : 'text-fg-muted hover:bg-hover'
              }`}
            >
              {t.label}
            </button>
          ))}
        </div>
        <span className="flex-1" />
        {refreshing && (
          <>
            {refreshing.paused && <span className="text-fg-muted">Paused. Move the pointer here to go on.</span>}
            <Checkbox checked={refreshing.auto} onChange={refreshing.setAuto}>Refresh every 5 s</Checkbox>
          </>
        )}
        {current.state.updatedAt && <span className="text-fg-muted">Updated {timeText(current.state.updatedAt)}</span>}
        <Button type={ButtonType.secondary} onClick={refreshCurrent}>Refresh</Button>
      </div>
      {error && (
        <div className="flex flex-none items-start gap-3 p-3">
          <div className="min-w-0 flex-1"><Notice tone="error">{error}</Notice></div>
          <Button type={ButtonType.secondary} onClick={refreshCurrent}>Retry</Button>
        </div>
      )}
      {instance && (
        <div className="flex-none px-3 pt-1.5 text-xs text-fg-muted">This server is a cluster. Only the sessions and locks of its instance {instance} are shown.</div>
      )}
      <div className="min-h-0 flex-1">{body()}</div>
    </div>
  );
}
