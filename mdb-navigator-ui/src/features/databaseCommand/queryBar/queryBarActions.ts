import type { DatabaseFeature } from '../../../models/connect/databaseFeature';
import { ServerType } from '../../../types/serverTypeOptions';
import { notAvailableText, offersFeature } from '../../connect/connectionFeatures';
import { hasAnalyze, sqlDialect } from '../../../models/connect/sqlDialect';

export interface QueryBarState {
  // The tab's connection's features; null when the connection is unknown (disconnected).
  features: ReadonlySet<DatabaseFeature> | null;
  serverType: ServerType | null;
  isServerConnected: boolean;
  // The result hub is connecting or reconnecting.
  isHubBusy: boolean;
  isExecuting: boolean;
  // The server has an assistant set up (settings.assistant).
  assistantOn: boolean;
  // The tooltip for a disconnected tab (DatabaseCommand's disconnectedMessage).
  disconnectedMessage: string;
}

export interface QueryBarActions {
  // Run (and Ctrl+Enter) can start a run now.
  canExecute: boolean;
  // Why Run is disabled, for its tooltip: disconnected, then hub busy, then "Not available for ..."; undefined when
  // nothing but a run in progress keeps it from running.
  executeDisabledReason: string | undefined;
  // Why the tab can't reach its server now (disconnected or hub busy); Explain, Analyze and Ask AI use it.
  connectionDisabledReason: string | undefined;
  // Explain is rendered, and F7 works. Analyze has a rule of its own: offersAnalyze.
  showPlan: boolean;
  // Ask AI is rendered.
  showAsk: boolean;
  // Completion asks the server for the schema.
  canComplete: boolean;
}

// Which query bar actions a tab offers. An unknown connection (disconnected) hides nothing: the actions stay, disabled
// by connectionDisabledReason, as before 2.8. A known server type hides what it can't do (Explain/Analyze, Ask AI) and
// keeps Run visible but disabled with "Not available for ...", since Run is the tab's main action.
export function queryBarActions(state: QueryBarState): QueryBarActions {
  const canRunQueries = offersFeature(state.features, 'RunQueries');
  const connectionDisabledReason = !state.isServerConnected
    ? state.disconnectedMessage
    : state.isHubBusy ? 'Connecting to the server...' : undefined;
  return {
    canExecute: !state.isExecuting && !state.isHubBusy && state.isServerConnected && canRunQueries,
    executeDisabledReason: connectionDisabledReason ?? (canRunQueries ? undefined : notAvailableText(state.serverType)),
    connectionDisabledReason,
    showPlan: offersFeature(state.features, 'Plan'),
    showAsk: state.assistantOn && offersFeature(state.features, 'Assistant'),
    canComplete: state.isServerConnected && offersFeature(state.features, 'Autocomplete'),
  };
}

// Analyze is rendered, and Shift+F7 works: where Explain is, but not for a server type without Explain Analyze (SQLite).
export function offersAnalyze(features: ReadonlySet<DatabaseFeature> | null, serverType: ServerType | null): boolean {
  return offersFeature(features, 'Plan') && hasAnalyze(sqlDialect(serverType));
}
