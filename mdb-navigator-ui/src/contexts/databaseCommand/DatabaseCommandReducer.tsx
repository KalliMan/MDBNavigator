import { DatabaseSQLCommandQuery } from "../../models/databaseCommand/query/databaseSQLCommandQuery";
import { DatabaseCommandActions, DatabaseCommandActionTypes } from "./DatabaseCommandActionType";
import { CommandExecutionStatus } from "../../models/databaseCommand/result/commandFinishedResult";
import { ResultSet } from "../../models/databaseCommand/result/resultSet";
import { CellValue } from "../../models/databaseCommand/result/cellValue";
import { HubStatus } from "../../services/commandResultHub";
import type { BatchBuffer } from "./batchBuffer";
import { DatabaseCommandBatchResult } from "../../models/databaseCommand/result/databaseCommandBatchResult";
import type { PlanMode } from "../../models/databaseCommand/query/planMode";
import { MAX_RUN_MESSAGES, RunMessage } from "../../models/databaseCommand/result/runMessage";
import type { RunSource } from "../../models/databaseCommand/query/runSource";

export type DatabaseCommandStats = {
  rowCount: number;
  recordsAffected: number;
  elapsedMs: number;
  truncated: boolean;
}

// Where a run was sent. The status bar compares it with the tab's current target, and MainBar frees results
// whose server was disconnected.
export type RanOn = {
  connectionId: string;
  databaseName: string;
};

// The statement of the script that is running now.
export type RunningStatement = {
  index: number;
  count: number;
};

export type DatabaseCommand = {
  id: string;
  isExecuting: boolean;
  error: string | null;
  // Identifies the current streamed run; messages of older runs are ignored.
  executionId: string | null;
  status: CommandExecutionStatus | null;
  stats: DatabaseCommandStats | null;
  ranOn: RanOn | null;
  runningStatement: RunningStatement | null;
  // Set when the run asked for a plan; the result view then shows the plan instead of a grid.
  plan: PlanMode | null;
  // What the current run sent; kept so a failed run can show where its error is.
  source: RunSource | null;
  // A failed run: index into source.text of the place the database reported; null when it gave none.
  errorOffset: number | null;
  // A failed run: 'NotConnected' when the server no longer had the connection, so the app offers to reconnect.
  errorCode: string | null;

  query: DatabaseSQLCommandQuery | null;
  resultSets: ResultSet[];
  // The Messages tab: per-statement results and what the database said while the run went (at most MAX_RUN_MESSAGES),
  // and how many more arrived than were kept.
  messages: RunMessage[];
  messagesDropped: number;
  // How many statements the current run's script has, from its StatementStarted messages; null until the first one.
  statementCount: number | null;
}

export type DatabaseCommandState = {
  commands: DatabaseCommand[];
  hubStatus: HubStatus;
}

export const initialDatabaseCommandState: DatabaseCommandState = {
  commands: [],
  hubStatus: 'disconnected',
};

export type DatabaseCommandContextType = {
  state: DatabaseCommandState,
  dispatch: React.Dispatch<DatabaseCommandActions>,
  batchBuffer: BatchBuffer,
}

const CONNECTION_LOST_MESSAGE = 'Connection to server lost during execution';

function createCommand(id: string): DatabaseCommand {
  return {
    id,
    isExecuting: false,
    error: null,
    executionId: null,
    status: null,
    stats: null,
    ranOn: null,
    runningStatement: null,
    plan: null,
    source: null,
    errorOffset: null,
    errorCode: null,
    query: null,
    resultSets: [],
    messages: [],
    messagesDropped: 0,
    statementCount: null
  };
}

function isCurrentExecution(command: DatabaseCommand, executionId: string) {
  return command.executionId !== null && command.executionId === executionId;
}

// Appends the rows of several batches with a single copy per result set.
function appendBatches(resultSets: ResultSet[], batches: DatabaseCommandBatchResult[]): ResultSet[] {
  const next = [...resultSets];
  const pendingRows = new Map<number, CellValue[][][]>();

  for (const batch of batches) {
    let index = next.findIndex(rs => rs.resultSetIndex === batch.resultSetIndex);
    if (index === -1) {
      next.push({
        id: batch.id,
        resultSetIndex: batch.resultSetIndex,
        statementIndex: batch.statementIndex,
        fields: batch.fields ?? [],
        rows: [],
        isComplete: false,
        truncated: false,
        skippingRest: false
      });
      index = next.length - 1;
    } else if (batch.fields) {
      // MongoDB: the columns have grown, or one has another type. The rows that are here already stay as they are; a cell they
      // don't have is undefined, which every reader of rows shows as NULL.
      next[index] = { ...next[index], fields: batch.fields };
    }

    const chunks = pendingRows.get(index) ?? [];
    chunks.push(batch.rows);
    pendingRows.set(index, chunks);

    if (batch.isLastBatch) {
      next[index] = { ...next[index], isComplete: true, truncated: batch.truncated, skippingRest: batch.skippingRest };
    }
  }

  pendingRows.forEach((chunks, index) => {
    next[index] = { ...next[index], rows: next[index].rows.concat(...chunks) };
  });

  return next;
}

export function databaseCommandReducer(state: DatabaseCommandState, action: DatabaseCommandActions): DatabaseCommandState {
  switch(action.type) {
    case DatabaseCommandActionTypes.Executing: {
      const { commandId, executionId, ranOn, plan, source } = action.payload;
      const running: Partial<DatabaseCommand> = {
        isExecuting: true,
        executionId,
        status: null,
        stats: null,
        ranOn,
        runningStatement: null,
        plan,
        source,
        errorOffset: null,
        errorCode: null,
        resultSets: [],
        messages: [],
        messagesDropped: 0,
        statementCount: null,
        error: null
      };
      const existingCommand = state.commands.find(c => c.id === commandId);

      if (existingCommand) {
        return {
          ...state,
          commands: state.commands.map(c =>
            c.id === commandId ? { ...c, ...running } : c
          )
        };
      } else {
        return {
          ...state,
          commands: [...state.commands, { ...createCommand(commandId), ...running }]
        };
      }
    }

    case DatabaseCommandActionTypes.Queried: {
      const query = action.payload;
      const existingCommand = state.commands.find(c => c.id === query.id);

      if (existingCommand) {
        return {
          ...state,
          commands: state.commands.map(c =>
            c.id === query.id
              ? { ...c, query, resultSets: [], messages: [], messagesDropped: 0, statementCount: null, error: null, errorOffset: null, errorCode: null }
              : c
          )
        };
      } else {
        return {
          ...state,
          commands: [...state.commands, { ...createCommand(query.id), query }]
        };
      }
    }

    case DatabaseCommandActionTypes.RowsAppended: {
      const batches = action.payload;
      return {
        ...state,
        commands: state.commands.map(c => {
          const own = batches.filter(b => isCurrentExecution(c, b.executionId));
          // isExecuting stays true until CommandFinished arrives.
          return own.length > 0 ? { ...c, resultSets: appendBatches(c.resultSets, own) } : c;
        })
      };
    }

    case DatabaseCommandActionTypes.StatementStarted: {
      const started = action.payload;
      return {
        ...state,
        commands: state.commands.map(c =>
          isCurrentExecution(c, started.executionId)
            ? { ...c, runningStatement: { index: started.statementIndex, count: started.statementCount }, statementCount: started.statementCount }
            : c
        )
      };
    }

    case DatabaseCommandActionTypes.MessagesAppended: {
      const { id, executionId, messages } = action.payload;
      return {
        ...state,
        commands: state.commands.map(c => {
          if (c.id !== id || !isCurrentExecution(c, executionId)) {
            return c;
          }
          const room = Math.max(MAX_RUN_MESSAGES - c.messages.length, 0);
          const kept = messages.slice(0, room);
          return {
            ...c,
            messages: kept.length > 0 ? c.messages.concat(kept) : c.messages,
            messagesDropped: c.messagesDropped + (messages.length - kept.length)
          };
        })
      };
    }

    case DatabaseCommandActionTypes.CommandFinished: {
      const finished = action.payload;
      return {
        ...state,
        commands: state.commands.map(c =>
          isCurrentExecution(c, finished.executionId)
            ? {
                ...c,
                isExecuting: false,
                runningStatement: null,
                status: finished.status,
                error: finished.status === 'Failed' ? finished.error ?? 'Query execution failed' : null,
                errorOffset: finished.status === 'Failed' ? finished.errorOffset ?? null : null,
                errorCode: finished.status === 'Failed' ? finished.errorCode ?? null : null,
                stats: {
                  rowCount: finished.rowCount,
                  recordsAffected: finished.recordsAffected,
                  elapsedMs: finished.elapsedMs,
                  truncated: finished.truncated
                }
              }
            : c
        )
      };
    }

    case DatabaseCommandActionTypes.CommandRemoved: {
      const commandId = action.payload;
      return {
        ...state,
        commands: state.commands.filter(c => c.id !== commandId)
      };
    }

    case DatabaseCommandActionTypes.HubStatusChanged: {
      const hubStatus = action.payload;
      const connectionLost = hubStatus === 'reconnecting' || hubStatus === 'disconnected';

      return {
        hubStatus,
        // Batches sent while the hub is down are lost, so running streamed executions cannot complete.
        commands: connectionLost
          ? state.commands.map(c =>
              c.isExecuting && c.executionId !== null
                ? { ...c, isExecuting: false, runningStatement: null, status: 'Failed', error: CONNECTION_LOST_MESSAGE, errorOffset: null, errorCode: null }
                : c
            )
          : state.commands
      };
    }

    case DatabaseCommandActionTypes.Error: {
      const { commandId, message } = action.payload;
      return {
        ...state,
        commands: state.commands.map(c =>
          c.id === commandId
            ? { ...c, isExecuting: false, runningStatement: null, status: 'Failed', error: message, errorOffset: null, errorCode: null }
            : c
        )
      };
    }

    default:
      return state;
  }
}
