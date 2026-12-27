import { useEffect, useRef } from 'react';
import { v4 as uuidv4 } from 'uuid';
import type { DatabaseCommand } from '../../contexts/databaseCommand/DatabaseCommandReducer';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import { QueryTarget } from '../../models/databaseCommand/query/queryTarget';
import { changesDocuments } from '../../models/connect/sqlDialect';
import { dialectOf } from '../connect/connectionFeatures';
import { queryTargetFor } from '../databaseCommand/queryBar/queryTargets';
import { HistoryEntry } from './historyEntry';
import { addEntry, loadHistory, saveHistory } from './historyStore';
import useHistoryStorage from './useHistoryStorage';

// Records one history entry when a run of this tab ends, with how it ended. The only place that writes to the
// history on a run; the dialog reads the list when it opens, so nothing here goes through React state.
export default function useRecordRun(command: DatabaseCommand | undefined, target: QueryTarget) {
  const history = useHistoryStorage();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  // One entry per run. Starts at the run the tab already shows, so a remount never records it a second time.
  const lastRecorded = useRef<string | null>(command?.executionId ?? null);

  useEffect(() => {
    if (!command || command.isExecuting || !command.executionId || command.executionId === lastRecorded.current) {
      return;
    }
    // stats comes only from the server's final message. A run the server refused (the request failed) or one
    // cut off by a lost connection has a Failed status but no stats: nothing ran to completion, so no entry.
    if (!command.status || !command.stats) {
      return;
    }
    lastRecorded.current = command.executionId;

    const text = command.source?.text ?? '';
    if (!history || text.trim().length === 0) {
      return;
    }

    try {
      // Where it ran, not where the tab points now. A disconnected server is no longer found by id, so the
      // tab's own copy of the names stands in when it is the same connection.
      const ranOn = command.ranOn;
      const resolved = ranOn ? queryTargetFor(ranOn.connectionId, ranOn.databaseName, databaseServerConnections) : target;
      const where = resolved.address === '' && ranOn?.connectionId === target.connectionId
        ? { ...target, databaseName: ranOn.databaseName }
        : resolved;

      const documents = changesDocuments(dialectOf(databaseServerConnections, ranOn?.connectionId ?? target.connectionId));
      const entry: HistoryEntry = {
        id: uuidv4(),
        text,
        ranAtUtc: new Date().toISOString(),
        serverName: where.serverName,
        address: where.address,
        databaseName: where.databaseName,
        status: command.status,
        elapsedMs: command.stats.elapsedMs,
        rowCount: command.stats.rowCount,
        recordsAffected: command.stats.recordsAffected,
        plan: command.plan !== null,
        ...(documents ? { documents } : {}),
      };
      // Read, change, write every time: another browser tab of the app may have added entries since.
      const entries = addEntry(loadHistory(history.storage, history.key), entry);
      saveHistory(history.storage, history.key, entries);
    } catch {
      // History is a convenience; whatever goes wrong here must never touch the run.
    }
  }, [command, history, target, databaseServerConnections]);
}
