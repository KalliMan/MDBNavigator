import { useEffect, useRef, useState } from 'react';
import DatabaseCommand from './editor/DatabaseCommand';
import { DatabaseCommandResultView } from './results/DatabaseCommandResultView';
import HorisontalSidebar from '../../ui/sidebar/HorisontalSidebar';
import { DatabaseSQLCommandQuery } from '../../models/databaseCommand/query/databaseSQLCommandQuery';
import { DatabaseCommandStatusBar } from './DatabaseCommandStatusBar';
import useDatabaseCommandSelector from '../../contexts/databaseCommand/useDatabaseCommandSelector';
import { QueryTarget } from '../../models/databaseCommand/query/queryTarget';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import { findConnection } from './queryBar/queryTargets';
import { dialectOf, featuresOf, offersFeature } from '../connect/connectionFeatures';
import { changesDocuments } from '../../models/connect/sqlDialect';
import type { SelectionInfo } from '../../ui/dataGrid/selectionTotals';
import { activeResultTabId, executingLabel } from './results/runStatus';
import useRecordRun from '../queryHistory/useRecordRun';
import { NOT_CONNECTED_CODE, reportNotConnected } from '../../services/connectionExpiry';
import useAuth from '../../contexts/auth/useAuth';
import type { ParsedPlan } from '../queryPlan/queryPlan';

interface Props {
  databaseCommandQuery: DatabaseSQLCommandQuery;
  target: QueryTarget;
  onTargetChange: (target: QueryTarget) => void;
  onTextChange: (text: string) => void;
}

export default function DatabaseCommandAndResult({ databaseCommandQuery, target, onTargetChange, onTextChange }: Props) {
  const { command, isExecuting, error, status, stats, hubStatus, resultSets } = useDatabaseCommandSelector(databaseCommandQuery.id);
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  useRecordRun(command, target);

  // Set by the editor once it is mounted: puts the cursor on the failed run's mark. The Error tab's button calls it.
  const goToErrorRef = useRef<(() => void) | null>(null);
  // The same for the Error tab's "Suggest a fix": the editor opens the AI assistant for the failed run.
  const suggestFixRef = useRef<(() => void) | null>(null);
  // And for the plan viewer's "Ask AI".
  const explainPlanRef = useRef<((plan: ParsedPlan) => void) | null>(null);
  const { settings } = useAuth();

  // The tab of the result strip the user clicked last, and the run it was clicked in; null until then. A tab picked in
  // an earlier run counts for nothing: result and Error tabs of that run are gone, but the Messages tab has the same id
  // in every run and would otherwise pull a new run away from its first result as soon as its first message arrives.
  const [picked, setPicked] = useState<{ tabId: string; executionId: string | null } | null>(null);
  const pickedTabId = picked && picked.executionId === (command?.executionId ?? null) ? picked.tabId : null;

  // The grid selection of each result set, so each tab shows its own in the status bar. An entry holds its result's
  // rows (through full), so a result's view takes it back when it goes, as on a new run: the map must not keep the rows
  // of old runs.
  const [selections, setSelections] = useState<Record<string, SelectionInfo>>({});

  function handleSelectionChange(resultSetId: string, selection: SelectionInfo | null) {
    setSelections(previous => {
      // Nothing to take away: the same map, so nothing renders again.
      if (!selection && !(resultSetId in previous)) {
        return previous;
      }
      const next = { ...previous };
      if (selection) {
        next[resultSetId] = selection;
      } else {
        delete next[resultSetId];
      }
      return next;
    });
  }

  // The tab on screen. A new run replaces the result sets, so a picked id that is gone falls back to the first
  // result, or to the Error tab when the run failed.
  const activeTabId = activeResultTabId(resultSets.map(rs => rs.id), pickedTabId, !!error, (command?.messages.length ?? 0) > 0);
  // No fallback: the Error and Messages tabs have no selection.
  const activeResult = resultSets.find(rs => rs.id === activeTabId);
  const selection = (activeResult && selections[activeResult.id]) || null;

  // Only when the results on screen came from somewhere else than the tab now points (1.2d). A failed run shows its error instead.
  const ranOn = command?.ranOn;
  const staleResultsFrom = ranOn && !isExecuting && (status === 'Completed' || status === 'Cancelled')
    && (ranOn.connectionId !== target.connectionId || ranOn.databaseName !== target.databaseName)
    ? `${findConnection(databaseServerConnections, ranOn.connectionId)?.name ?? target.serverName} · ${ranOn.databaseName}`
    : null;
  // In the words of the server the run went to, which may not be the one the tab now points to.
  const documents = changesDocuments(dialectOf(databaseServerConnections, ranOn?.connectionId ?? target.connectionId));
  // Suggest a fix and the plan viewer's Ask AI: only when the assistant is set up, and the run's text is known (a failed start has none), and
  // the server type the run went to has the assistant (an unknown, disconnected one keeps it, as before).
  const canAskAboutRun = !!settings?.assistant && !!command?.source && !!ranOn
    && offersFeature(featuresOf(databaseServerConnections, ranOn.connectionId), 'Assistant');
  const runningLabel = executingLabel(command?.runningStatement ?? null, resultSets, command?.plan ?? null);

  // A run the server could not start because it no longer has the connection: tell the app, which shows one banner
  // and offers to reconnect (or reconnects by itself). Once per run, whatever re-renders follow. The Error tab still
  // shows the message.
  const reportedRunRef = useRef<string | null>(null);
  const expiredRunId = command?.errorCode === NOT_CONNECTED_CODE ? command.executionId : null;
  const expiredConnectionId = ranOn?.connectionId ?? target.connectionId;
  useEffect(() => {
    if (expiredRunId === null || reportedRunRef.current === expiredRunId) return;
    reportedRunRef.current = expiredRunId;
    reportNotConnected(expiredConnectionId);
  }, [expiredRunId, expiredConnectionId]);

  if (!databaseCommandQuery) {
    return null;
  }

  return (
    <div className="flex h-full flex-col">
      <HorisontalSidebar>
        <div className="h-full">
          <DatabaseCommand databaseCommandQuery={databaseCommandQuery} target={target} onTargetChange={onTargetChange} onTextChange={onTextChange} goToErrorRef={goToErrorRef} suggestFixRef={suggestFixRef} explainPlanRef={explainPlanRef} />
        </div>
      </HorisontalSidebar>
      {/* min-h-0: the result grid scrolls itself instead of growing the page */}
      <div className="flex-1 min-h-0 overflow-hidden">
        <DatabaseCommandResultView
          databaseCommandQueryId={databaseCommandQuery.id}
          activeTabId={activeTabId}
          onActiveTabChange={tabId => setPicked({ tabId, executionId: command?.executionId ?? null })}
          onSelectionChange={handleSelectionChange}
          executingLabel={runningLabel}
          documents={documents}
          onGoToError={() => goToErrorRef.current?.()}
          onSuggestFix={canAskAboutRun ? () => suggestFixRef.current?.() : undefined}
          onExplainPlan={canAskAboutRun ? plan => explainPlanRef.current?.(plan) : undefined}
        />
      </div>
      <DatabaseCommandStatusBar 
        isExecuting={isExecuting}
        error={error}
        status={status}
        stats={stats}
        hubStatus={hubStatus}
        target={{ label: `${target.serverName} · ${target.databaseName}`, color: target.color }}
        staleResultsFrom={staleResultsFrom}
        selection={selection}
        resultSetCount={resultSets.length}
        executingLabel={runningLabel}
        truncatedResultCount={resultSets.filter(rs => rs.truncated).length}
        documents={documents}
      />
    </div>
  );
}

