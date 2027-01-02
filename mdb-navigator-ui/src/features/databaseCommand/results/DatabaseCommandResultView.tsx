import { useMemo, useState } from 'react';
import useDatabaseCommandSelector from '../../../contexts/databaseCommand/useDatabaseCommandSelector';
import { DatabaseCommandSingleResultView } from './DatabaseCommandSingleResultView';
import type { SelectionInfo } from '../../../ui/dataGrid/selectionTotals';
import type { RowColorChoice } from '../../../ui/dataGrid/rowColors';
import ResultTabs from './ResultTabs';
import { ResultMode } from './ResultToolbar';
import ResultError from './ResultError';
import ResultPlaceholder from './ResultPlaceholder';
import { ERROR_TAB_ID, MESSAGES_TAB_ID } from './runStatus';
import { locateError } from '../editor/errorLocation';
import type { RunMessage } from '../../../models/databaseCommand/result/runMessage';
import QueryPlanView from '../../queryPlan/QueryPlanView';
import type { ParsedPlan } from '../../queryPlan/queryPlan';
import MessagesView from './MessagesView';

// Stable empty value so a command without messages doesn't look new on every render.
const NO_MESSAGES: RunMessage[] = [];

interface Props {
  databaseCommandQueryId: string;
  // The tab on screen: a result set's id, ERROR_TAB_ID, MESSAGES_TAB_ID, or null. The parent works it out (activeResultTabId),
  // because the status bar shows that result's selection.
  activeTabId: string | null;
  onActiveTabChange: (tabId: string) => void;
  onSelectionChange: (resultSetId: string, selection: SelectionInfo | null) => void;
  executingLabel: string;
  // What the run changed is counted in documents (MongoDB), not in records.
  documents: boolean;
  // The Error tab's "Go to error": the parent passes it on to the editor.
  onGoToError: () => void;
  // The Error tab's "Suggest a fix", passed on to the editor; undefined when the assistant is off or can't help.
  onSuggestFix?: () => void;
  // The plan viewer's "Ask AI", in the same way.
  onExplainPlan?: (plan: ParsedPlan) => void;
}

export function DatabaseCommandResultView({ databaseCommandQueryId, activeTabId, onActiveTabChange, onSelectionChange, executingLabel, documents, onGoToError, onSuggestFix, onExplainPlan }: Props) {
  const { command, isExecuting, error, status, stats, resultSets } = useDatabaseCommandSelector(databaseCommandQueryId);
  // Table or CSV, for all of this query tab's results. It stays when a new run replaces them.
  const [mode, setMode] = useState<ResultMode>('table');
  // The record panel beside the grid: open or not for this query tab, as Table or CSV is.
  const [recordPanelOpen, setRecordPanelOpen] = useState(false);
  // Row colors, by the result's place in the run (0 for Result 1), so that a new run keeps them. Only here, in memory:
  // they hold values from a table, and are gone when the query tab is closed or the page reloaded.
  const [colorChoices, setColorChoices] = useState<Record<number, RowColorChoice>>({});

  function changeColorChoice(index: number, choice: RowColorChoice | undefined) {
    setColorChoices(previous => {
      const next = { ...previous };
      if (choice) {
        next[index] = choice;
      } else {
        delete next[index];
      }
      return next;
    });
  }

  // Where the database says the failed run's error is. Above the early return below: hooks can't follow a return.
  const source = command?.source ?? null;
  const errorOffset = command?.errorOffset ?? null;
  const location = useMemo(
    () => (source && errorOffset !== null ? locateError(source, errorOffset) : null),
    [source, errorOffset]
  );

  const messages = command?.messages ?? NO_MESSAGES;
  const hasMessages = messages.length > 0;

  if (resultSets.length === 0 && !error && !hasMessages) {
    // A run that said nothing at all (no result, no error, no message): the placeholder explains.
    // Statements without a result set (INSERT/UPDATE/DDL) report their records affected in the Messages tab.
    return <ResultPlaceholder isExecuting={isExecuting} executingLabel={executingLabel} status={status} stats={stats} documents={documents} />;
  }

  const errorActive = activeTabId === ERROR_TAB_ID;
  const messagesActive = activeTabId === MESSAGES_TAB_ID;
  const resultsHidden = errorActive || messagesActive;
  // A plan run has one result set, the plan; it gets its own view and a "Plan" tab instead of "Result 1".
  const planResult = command?.plan ? resultSets[0] : undefined;
  const tabs = (
    <ResultTabs
      results={planResult
        ? [{ id: planResult.id, label: 'Plan', rowCount: 1, arriving: false, truncated: false }]
        : resultSets.map(rs => ({ id: rs.id, rowCount: rs.rows.length, arriving: isExecuting && !rs.isComplete, truncated: rs.truncated }))}
      activeId={activeTabId ?? ''}
      hasError={!!error}
      hasMessages={hasMessages}
      onSelect={onActiveTabChange}
    />
  );

  // Every result stays mounted and the inactive ones are hidden (as query tabs do in ui/tabs/Tabs.tsx), because
  // each keeps its own filter, sort and column widths in its component.
  return (
    <div className="flex h-full flex-col">
      {errorActive && error && (
        <>
          {/* The strip the result toolbar draws, with the tabs only: an error has nothing to filter or export. */}
          <div className="flex h-8 flex-none items-center border-b border-line bg-chrome text-xs">{tabs}</div>
          <div className="min-h-0 flex-1">
            <ResultError
              error={error}
              location={location}
              anyStatementRan={messages.some(message => message.kind === 'statement')}
              onGoToError={onGoToError}
              onSuggestFix={onSuggestFix}
            />
          </div>
        </>
      )}
      {messagesActive && hasMessages && (
        <>
          <div className="flex h-8 flex-none items-center border-b border-line bg-chrome text-xs">{tabs}</div>
          <div className="min-h-0 flex-1">
            <MessagesView messages={messages} messagesDropped={command?.messagesDropped ?? 0} statementCount={command?.statementCount ?? null} sourceText={source?.text ?? ''} documents={documents} />
          </div>
        </>
      )}
      {planResult && (
        <div className={!resultsHidden ? 'min-h-0 flex-1' : 'hidden'}>
          <QueryPlanView key={planResult.id} resultSet={planResult} tabs={tabs} isActive={!resultsHidden} onAskAi={onExplainPlan} />
        </div>
      )}
      {!planResult && resultSets.map((resultSet, index) => {
        const shown = !resultsHidden && resultSet.id === activeTabId;
        return (
          <div key={resultSet.id} className={shown ? 'min-h-0 flex-1' : 'hidden'}>
            <DatabaseCommandSingleResultView
              resultSet={resultSet}
              isExecuting={isExecuting}
              isActive={shown}
              resultNumber={index + 1}
              tabs={tabs}
              mode={mode}
              onModeChange={setMode}
              databaseName={command?.ranOn?.databaseName ?? ''}
              onSelectionChange={onSelectionChange}
              recordPanelOpen={recordPanelOpen}
              onRecordPanelOpenChange={setRecordPanelOpen}
              colorChoice={colorChoices[index]}
              onColorChoiceChange={choice => changeColorChoice(index, choice)}
            />
          </div>
        );
      })}
    </div>
  );
}
