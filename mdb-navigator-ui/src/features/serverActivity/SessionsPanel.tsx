import { Fragment, useMemo, useState } from 'react';
import { toast } from 'react-toastify';
import agent from '../../services/apiAgent';
import type { ServerSession } from '../../models/activity/serverActivity';
import { blockingPids, durationText } from './activityFormat';
import TerminateConfirm from './TerminateConfirm';

interface Props {
  connectionId: string;
  sessions: ServerSession[];
  // The server type can cancel another session's query (CancelQuery); otherwise only End session is offered. True while
  // the connection is unknown, so a disconnected view keeps its disabled buttons.
  canCancelQuery: boolean;
  // Ending a session can take long (SqlDialect.slowRollback).
  slowRollback: boolean;
  // The permission the user needs to see other users' sessions; null when they are listed. MySQL and MariaDB still list the
  // user's own.
  missingPermission: string | null;
  // Called after Cancel or End session, to show the new state.
  onChanged: () => void;
}

const HEADERS = ['PID', 'Database', 'User', 'Application', 'Client', 'State', 'Waiting for', 'Query time', 'Transaction time', 'Blocked by', 'Query', ''];

// What the server answers for a query the database user may not see.
const NO_PRIVILEGE = '<insufficient privilege>';

function stateClass(state: string | null): string {
  if (state === 'active') {
    return 'text-accent';
  }
  return state === 'idle in transaction' || state === 'rolling back' ? 'text-warning' : 'text-fg-muted';
}

function summaryText(sessions: ServerSession[]): string {
  const active = sessions.filter(s => s.state === 'active').length;
  // Waiting for another session; a session waiting on the client (an idle one) is not what this counts.
  const waiting = sessions.filter(s => s.blockedBy.length > 0).length;
  return `${sessions.length} ${sessions.length === 1 ? 'session' : 'sessions'}, ${active} active, ${waiting} waiting`;
}

// The server's client sessions. Cancel stops the running query (where the server type can); End session closes the
// connection (after asking).
export default function SessionsPanel({ connectionId, sessions, canCancelQuery, slowRollback, missingPermission, onChanged }: Props) {
  const [openPid, setOpenPid] = useState<number | null>(null);
  const [ending, setEnding] = useState<ServerSession | null>(null);
  const blocking = useMemo(() => blockingPids(sessions), [sessions]);

  // Takes the session as the user saw it, not its pid alone: the list may have changed since, and the pid with it.
  async function signal(session: ServerSession, kind: 'cancel' | 'terminate') {
    try {
      const result = kind === 'cancel'
        ? await agent.serverActivityApi.cancel(connectionId, session.pid, session.sessionKey ?? null)
        : await agent.serverActivityApi.terminate(connectionId, session.pid, session.sessionKey ?? null);
      if (!result.done) {
        // With a key the pid may still be there: for another session, or (SQL Server) a pooled connection that was taken
        // out again. Only MySQL, MariaDB and Oracle cancel with a key, and there a pooled connection keeps its key.
        toast.info(!session.sessionKey ? 'That session had already ended.'
          : kind === 'cancel' ? 'That session has ended since the list was read. Nothing was cancelled.'
          : 'That session has ended or started new work since the list was read. Nothing was ended.');
      } else {
        toast.success(kind === 'cancel' ? 'Asked the server to cancel the query.'
          : slowRollback ? 'Asked the server to end the session. It stays listed while its transaction is rolled back.'
          : 'Session ended.');
      }
    } catch {
      // The API layer already showed the server's message (for example that the user may not do this).
    }
    onChanged();
  }

  if (missingPermission && sessions.length === 0) {
    return (
      <div className="p-4 text-fg-muted">
        The server shows this user no other sessions. To see them, the user needs the permission {missingPermission}.
      </div>
    );
  }
  if (sessions.length === 0) {
    return <div className="p-4 text-fg-muted">No other sessions are connected.</div>;
  }

  return (
    <div className="flex h-full flex-col">
      <div className="flex-none px-3 py-1.5 text-xs text-fg-muted">
        {summaryText(sessions)}
        {missingPermission && `. Only this user's own sessions are shown: to see the others, the user needs the permission ${missingPermission}.`}
      </div>
      <div className="min-h-0 flex-1 overflow-auto">
        <table className="w-full min-w-[1200px] border-collapse text-left text-xs">
          <thead className="sticky top-0 z-10 bg-chrome">
            <tr>
              {HEADERS.map((h, i) => (
                <th key={i} className="whitespace-nowrap border-b border-line px-2 py-1.5 font-semibold">{h}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {sessions.map(s => {
              const open = openPid === s.pid;
              const query = s.query ?? '';
              return (
                <Fragment key={s.pid}>
                  <tr
                    className="cursor-pointer border-b border-line-subtle hover:bg-hover"
                    onClick={() => setOpenPid(open ? null : s.pid)}
                  >
                    <td className="whitespace-nowrap px-2 py-1 tabular-nums">
                      {s.pid}
                      {blocking.has(s.pid) && (
                        <span className="ml-1.5 rounded-full border border-danger/40 px-1.5 text-[11px] text-danger">blocking</span>
                      )}
                    </td>
                    <td className="whitespace-nowrap px-2 py-1">{s.database}</td>
                    <td className="whitespace-nowrap px-2 py-1">{s.userName}</td>
                    <td className="whitespace-nowrap px-2 py-1">{s.applicationName}</td>
                    <td className="whitespace-nowrap px-2 py-1">{s.clientAddress}</td>
                    <td className={`whitespace-nowrap px-2 py-1 ${stateClass(s.state)}`}>{s.state}</td>
                    <td className="whitespace-nowrap px-2 py-1">{s.waitEvent}</td>
                    <td className="whitespace-nowrap px-2 py-1 tabular-nums">{durationText(s.querySeconds)}</td>
                    <td className="whitespace-nowrap px-2 py-1 tabular-nums">{durationText(s.transactionSeconds)}</td>
                    <td className="whitespace-nowrap px-2 py-1 tabular-nums text-danger">{s.blockedBy.join(', ')}</td>
                    <td
                      title={query}
                      className={`w-full max-w-0 truncate px-2 py-1 font-mono text-[13px] ${query === NO_PRIVILEGE ? 'italic text-fg-faint' : ''}`}
                    >
                      {query}
                    </td>
                    <td className="whitespace-nowrap px-2 py-1">
                      <div className="flex gap-1.5">
                        {canCancelQuery && (
                          <button
                            type="button"
                            disabled={s.state !== 'active'}
                            title={s.state === 'active' ? 'Cancel the running query' : 'This session is not running a query'}
                            onClick={e => { e.stopPropagation(); void signal(s, 'cancel'); }}
                            className="h-6 rounded-[3px] border border-line px-2 text-fg hover:bg-hover disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer"
                          >
                            Cancel
                          </button>
                        )}
                        <button
                          type="button"
                          title="End the session: its transaction is rolled back and its connection closed"
                          onClick={e => { e.stopPropagation(); setEnding(s); }}
                          className="h-6 rounded-[3px] border border-danger/40 px-2 text-danger hover:bg-hover cursor-pointer"
                        >
                          End session
                        </button>
                      </div>
                    </td>
                  </tr>
                  {open && (
                    <tr className="border-b border-line-subtle bg-surface">
                      <td colSpan={HEADERS.length} className="px-3 py-2">
                        <pre className="select-text whitespace-pre-wrap break-words font-mono text-[13px]">{query || '(no query text)'}</pre>
                      </td>
                    </tr>
                  )}
                </Fragment>
              );
            })}
          </tbody>
        </table>
      </div>
      {ending && (
        <TerminateConfirm
          pid={ending.pid}
          userName={ending.userName}
          slowRollback={slowRollback}
          onClose={() => setEnding(null)}
          onConfirm={() => {
            const session = ending;
            setEnding(null);
            void signal(session, 'terminate');
          }}
        />
      )}
    </div>
  );
}
