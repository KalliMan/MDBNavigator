import { DatabaseSQLCommandQuery } from "../../models/databaseCommand/query/databaseSQLCommandQuery";
import { CommandFinishedResult } from "../../models/databaseCommand/result/commandFinishedResult";
import { HubStatus } from "../../services/commandResultHub";
import { DatabaseCommandBatchResult } from "../../models/databaseCommand/result/databaseCommandBatchResult";
import { StatementStartedResult } from "../../models/databaseCommand/result/statementStartedResult";
import type { RunMessage } from "../../models/databaseCommand/result/runMessage";
import type { RanOn } from "./DatabaseCommandReducer";
import type { PlanMode } from "../../models/databaseCommand/query/planMode";
import type { RunSource } from "../../models/databaseCommand/query/runSource";

export enum DatabaseCommandActionTypes {
  Executing = 'command/executing',
  Queried = 'command/queried',
  RowsAppended = 'command/rowsAppended',
  StatementStarted = 'command/statementStarted',
  MessagesAppended = 'command/messagesAppended',
  CommandFinished = 'command/finished',
  CommandRemoved = 'command/removed',
  HubStatusChanged = 'command/hubStatusChanged',
  Error = 'command/error'
}

export type ExecutingAction = {
  type: DatabaseCommandActionTypes.Executing;
  // ranOn: where this run goes. The tab's target can change afterwards (1.2d), so the run keeps its own copy.
  // plan: the run asks for the plan of one statement instead of running the script; null for a normal run.
  // source: the text that was sent and where it started in the editor, for the error's place.
  payload: { commandId: string; executionId: string; ranOn: RanOn; plan: PlanMode | null; source: RunSource };
};

export type CommandQueriedAction = {
  type: DatabaseCommandActionTypes.Queried;
  payload: DatabaseSQLCommandQuery;
}

// A group of batches (possibly of several commands), collected by batchBuffer.
export type RowsAppendedAction = {
  type: DatabaseCommandActionTypes.RowsAppended;
  payload: DatabaseCommandBatchResult[];
}

// The latest StatementStarted message of a run, collected by batchBuffer.
export type StatementStartedAction = {
  type: DatabaseCommandActionTypes.StatementStarted;
  payload: StatementStartedResult;
}

// Statement lines and notices of one run, collected by batchBuffer. Ignored unless executionId is the command's current run.
export type MessagesAppendedAction = {
  type: DatabaseCommandActionTypes.MessagesAppended;
  payload: { id: string; executionId: string; messages: RunMessage[] };
}

export type CommandFinishedAction = {
  type: DatabaseCommandActionTypes.CommandFinished;
  payload: CommandFinishedResult;
}

export type CommandRemovedAction = {
  type: DatabaseCommandActionTypes.CommandRemoved;
  payload: string;
}

export type HubStatusChangedAction = {
  type: DatabaseCommandActionTypes.HubStatusChanged;
  payload: HubStatus;
}

export type ErrorAction = {
  type: DatabaseCommandActionTypes.Error;
  payload: { commandId: string; message: string };
};

export type DatabaseCommandActions = ExecutingAction
| CommandQueriedAction
| RowsAppendedAction
| StatementStartedAction
| MessagesAppendedAction
| CommandFinishedAction
| CommandRemovedAction
| HubStatusChangedAction
| ErrorAction;
