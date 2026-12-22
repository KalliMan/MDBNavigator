import { useState } from 'react';
import type { ServerLock } from '../../models/activity/serverActivity';
import Checkbox from '../../ui/common/Checkbox';

interface Props {
  locks: ServerLock[];
  // The server lists a lock only while some session waits for it (LocksResult.onlyWaitedFor).
  onlyWaitedFor: boolean;
}

const HEADERS = ['PID', 'User', 'Database', 'Type', 'Mode', 'Granted', 'Relation', 'Query'];

// The locks held and waited for. The server lists those not granted first, so a wait is the first thing seen.
export default function LocksPanel({ locks, onlyWaitedFor }: Props) {
  const [onlyWaiting, setOnlyWaiting] = useState(false);
  const shown = onlyWaiting ? locks.filter(l => !l.granted) : locks;
  const waiting = locks.filter(l => !l.granted).length;

  return (
    <div className="flex h-full flex-col">
      <div className="flex flex-none items-center gap-4 px-3 py-1.5 text-xs">
        <span className="text-fg-muted">{locks.length} {locks.length === 1 ? 'lock' : 'locks'}, {waiting} waiting</span>
        <Checkbox checked={onlyWaiting} onChange={setOnlyWaiting}>Only waiting</Checkbox>
        {onlyWaitedFor && <span className="text-fg-muted">This server lists a lock only while a session waits for it.</span>}
      </div>
      {shown.length === 0 ? (
        <div className="p-4 text-fg-muted">{onlyWaiting || onlyWaitedFor ? 'No lock is waiting.' : 'No locks are held by other sessions.'}</div>
      ) : (
        <div className="min-h-0 flex-1 overflow-auto">
          <table className="w-full min-w-[1000px] border-collapse text-left text-xs">
            <thead className="sticky top-0 z-10 bg-chrome">
              <tr>
                {HEADERS.map(h => (
                  <th key={h} className="whitespace-nowrap border-b border-line px-2 py-1.5 font-semibold">{h}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {shown.map((l, i) => (
                <tr key={i} className="border-b border-line-subtle hover:bg-hover">
                  <td className="whitespace-nowrap px-2 py-1 tabular-nums">{l.pid}</td>
                  <td className="whitespace-nowrap px-2 py-1">{l.userName}</td>
                  <td className="whitespace-nowrap px-2 py-1">{l.database}</td>
                  <td className="whitespace-nowrap px-2 py-1">{l.lockType}</td>
                  <td className="whitespace-nowrap px-2 py-1">{l.mode}</td>
                  <td className="whitespace-nowrap px-2 py-1">
                    {l.granted ? 'yes' : <span className="font-semibold text-danger">waiting</span>}
                  </td>
                  <td className="whitespace-nowrap px-2 py-1">{l.relation}</td>
                  <td
                    title={l.query ?? ''}
                    className={`w-full max-w-0 truncate px-2 py-1 font-mono text-[13px] ${l.query === '<insufficient privilege>' ? 'italic text-fg-faint' : ''}`}
                  >
                    {l.query}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}
