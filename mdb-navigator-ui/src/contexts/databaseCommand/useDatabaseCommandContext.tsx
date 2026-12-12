import { createContext, useContext } from "react";
import { v4 as uuidv4 } from 'uuid';
import { DatabaseCommandContextType } from "./DatabaseCommandReducer";
import agent from "../../services/apiAgent";
import { DatabaseSQLCommandQuery } from "../../models/databaseCommand/query/databaseSQLCommandQuery";
import { DatabaseCommandActionTypes } from "./DatabaseCommandActionType";
import { DatabaseCommandBatchResult } from "../../models/databaseCommand/result/databaseCommandBatchResult";
import { StatementStartedResult } from "../../models/databaseCommand/result/statementStartedResult";
import { StatementFinishedResult } from "../../models/databaseCommand/result/statementFinishedResult";
import { NoticeResult } from "../../models/databaseCommand/result/noticeResult";
import { CommandFinishedResult } from "../../models/databaseCommand/result/commandFinishedResult";
import { HubStatus, waitUntilConnected } from "../../services/commandResultHub";
import { getErrorMessage } from "../../utils/errorMessage";
import type { PlanMode } from "../../models/databaseCommand/query/planMode";

export const DatabaseCommandContext = createContext<DatabaseCommandContextType | null>(null);

// The server knows a run only by its executionId; which tab (command) it belongs to is tracked here.
export default function useDatabaseCommandContext(){
  const context = useContext(DatabaseCommandContext);
  if (!context) {
    throw new Error('useDatabaseCommandContext must be used within a DatabaseCommandContextProvider');
  }

  async function cancelExecution(executionId: string) {
    try {
      // The outcome is reported by the CommandFinished message (status Cancelled).
      await agent.databaseCommandApi.cancel(executionId);
    } catch {
      // Errors are already shown by the api agent interceptor.
    }
  }

  // plan: ask for the plan of one statement (Explain, Explain Analyze) instead of running the script.
  // startsAt: where cmdQuery.cmdQuery starts in the editor (Explain on a selection); the whole editor starts at 1, 1.
  async function executeDatabaseSQLCommand(
    cmdQuery: DatabaseSQLCommandQuery,
    plan: PlanMode | null = null,
    startsAt: { line: number; column: number } = { line: 1, column: 1 }
  ) {
    // A tab runs one query at a time: a still running previous run is stopped on the server.
    const previous = context!.state.commands.find(c => c.id === cmdQuery.id);
    if (previous?.isExecuting && previous.executionId) {
      void cancelExecution(previous.executionId);
    }

    const executionId = uuidv4();
    context!.dispatch({
      type: DatabaseCommandActionTypes.Executing,
      payload: {
        commandId: cmdQuery.id,
        executionId,
        ranOn: { connectionId: cmdQuery.connectionId, databaseName: cmdQuery.databaseName },
        plan,
        source: { text: cmdQuery.cmdQuery, line: startsAt.line, column: startsAt.column },
      }
    });

    try {
      // Results arrive only via SignalR, so the hub must be connected before the server starts streaming.
      await waitUntilConnected();
      await agent.databaseCommandApi.execute({
        connectionId: cmdQuery.connectionId,
        databaseName: cmdQuery.databaseName,
        cmdQuery: cmdQuery.cmdQuery,
        executionId,
        ...(plan ? { plan } : {})
      });
      // data arrives via SignalR BatchCommandResult, the run ends with CommandFinished
    } catch (error) {
      context!.dispatch({
        type: DatabaseCommandActionTypes.Error,
        payload: { commandId: cmdQuery.id, message: getErrorMessage(error) }
      });
    }
  }

  function cancelDatabaseSQLCommand(commandId: string) {
    const command = context!.state.commands.find(c => c.id === commandId);
    if (command?.isExecuting && command.executionId) {
      void cancelExecution(command.executionId);
    }
  }

  // Drops the command and its rows (e.g. when its tab is closed); a running query is cancelled first.
  function removeDatabaseSQLCommand(commandId: string) {
    const command = context!.state.commands.find(c => c.id === commandId);
    if (command?.isExecuting) {
      cancelDatabaseSQLCommand(commandId);
    }
    context!.dispatch({
      type: DatabaseCommandActionTypes.CommandRemoved,
      payload: commandId
    });
  }

  function onBatchCommandResult(result: DatabaseCommandBatchResult): void {
    context!.batchBuffer.push(result);
  }

  function onStatementStarted(result: StatementStartedResult): void {
    context!.batchBuffer.pushStatement(result);
  }

  // The tab a run belongs to is looked up by its executionId, as the reducer does for the other messages.
  function onStatementFinished(result: StatementFinishedResult): void {
    const command = context!.state.commands.find(c => c.executionId === result.executionId);
    if (command) {
      context!.batchBuffer.pushMessage(command.id, result.executionId, {
        kind: 'statement',
        statementIndex: result.statementIndex,
        line: result.line,
        offset: result.offset,
        rowCount: result.rowCount,
        resultSetCount: result.resultSetCount,
        recordsAffected: result.recordsAffected,
        elapsedMs: result.elapsedMs
      });
    }
  }

  function onNotice(result: NoticeResult): void {
    const command = context!.state.commands.find(c => c.executionId === result.executionId);
    if (command) {
      context!.batchBuffer.pushMessage(command.id, result.executionId, {
        kind: 'notice',
        statementIndex: result.statementIndex,
        severity: result.severity,
        message: result.message,
        detail: result.detail ?? null,
        hint: result.hint ?? null
      });
    }
  }

  function onCommandFinished(result: CommandFinishedResult): void {
    // Rows still waiting in the buffer must be applied before the run is marked finished.
    context!.batchBuffer.flush();
    context!.dispatch({
      type: DatabaseCommandActionTypes.CommandFinished,
      payload: result
    });
  }

  function onHubStatusChanged(status: HubStatus): void {
    context!.dispatch({
      type: DatabaseCommandActionTypes.HubStatusChanged,
      payload: status
    });
  }

  return {
    commands: context.state.commands,
    hubStatus: context.state.hubStatus,
    executeDatabaseSQLCommand,
    cancelDatabaseSQLCommand,
    removeDatabaseSQLCommand,
    onBatchCommandResult,
    onStatementStarted,
    onStatementFinished,
    onNotice,
    onCommandFinished,
    onHubStatusChanged,
  };
}
