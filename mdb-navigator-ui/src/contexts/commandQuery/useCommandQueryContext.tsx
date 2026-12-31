import { createContext, useContext } from "react";
import { CommandQueryContextType } from "./CommandQueryReducer";
import { v4 as uuidv4 } from 'uuid';
import agent from "../../services/apiAgent";
import { CommandQueryActionTypes } from "./CommandQueryActionType";
import { newQueryText } from "./newQueryText";
import useDatabaseServerConnectContext from "../databaseServerConnect/useDatabaseServerConnect";
import { scriptTitle } from "./scriptTitle";
import { dialectOf } from "../../features/connect/connectionFeatures";
import { changesDocuments, hasSlowDefinitions, lineComment } from "../../models/connect/sqlDialect";
import { openDatabaseOf } from '../../models/connect/connectedResult';

export const CommandQueryContext = createContext<CommandQueryContextType | null>(null);

const api = agent.databaseCommandApi;

export default function useCommandQueryContext(){
  const context = useContext(CommandQueryContext);
  if (!context) {
    throw new Error('useCommandQueryContext must be used within a CommandQueryContext');
  }

  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const title = (connectionId: string, schema: string, name: string) => scriptTitle(databaseServerConnections, connectionId, schema, name);

  // How long to wait for the definition of a table or view.
  const isSlow = (connectionId: string) => hasSlowDefinitions(dialectOf(databaseServerConnections, connectionId));

  // Every tree action ends here: a new query becomes a new tab (see MainBar).
  function openQueryTab(connectionId: string, databaseName: string, name: string, cmdQuery: string, executeImmediately = false) {
    context!.dispatch({
      type: CommandQueryActionTypes.Queried,
      payload: { connectionId, id: uuidv4(), databaseName, name, cmdQuery, executeImmediately }
    });
  }

  // Databases. The tab opens on `database`; `name` is the one the script is about, and the tab's own name.
  async function queryCommandCreateDatabaseScript(connectionId: string, database: string) {
    openQueryTab(connectionId, database, 'DatabaseName', await api.getCreateDatabaseScript(connectionId, database));
  }

  async function queryCommandRenameDatabaseScript(connectionId: string, database: string, name: string) {
    openQueryTab(connectionId, database, name, withReconnectHint(connectionId, name, await api.getRenameDatabaseScript(connectionId, database, name)));
  }

  async function queryCommandDropDatabaseScript(connectionId: string, database: string, name: string) {
    openQueryTab(connectionId, database, name, withReconnectHint(connectionId, name, await api.getDropDatabaseScript(connectionId, database, name)));
  }

  // The connection opens its own database first, which won't be there after the script.
  function withReconnectHint(connectionId: string, name: string, script: string): string {
    const own = openDatabaseOf(databaseServerConnections.find(c => c.connectedResult?.connectionId === connectionId)?.connectedResult);
    return name === own
      ? `${lineComment(dialectOf(databaseServerConnections, connectionId))} This connection opens this database first. After running this, use Reconnect with another database.\n${script}`
      : script;
  }

  // Tables
  async function queryCommandGetTopNTableRecords(connectionId: string, databaseName: string, schema: string, table: string, recordsNumber: number) {
    const script = await api.getTopNTableRecordsScript(connectionId, databaseName, schema, table, recordsNumber);
    openQueryTab(connectionId, databaseName, title(connectionId, schema, table), script, true);
  }

  // No request involved: opens an editable query template. No name: the tab is numbered ("Query 3").
  function queryForDatabase(connectionId: string, databaseName: string, schema: string) {
    openQueryTab(connectionId, databaseName, '', newQueryText(dialectOf(databaseServerConnections, connectionId), schema));
  }

  async function queryCommandCreateNewTableScript(connectionId: string, databaseName: string, schema: string) {
    const name = changesDocuments(dialectOf(databaseServerConnections, connectionId)) ? 'CollectionName' : 'TableName';
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getCreateNewTableScript(connectionId, databaseName, schema));
  }

  async function queryCommandCreateTableScript(connectionId: string, databaseName: string, schema: string, table: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, table), await api.getCreateTableScript(connectionId, databaseName, schema, table, isSlow(connectionId)));
  }

  async function queryCommandInsertTableScript(connectionId: string, databaseName: string, schema: string, table: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, table), await api.getInsertTableScript(connectionId, databaseName, schema, table));
  }

  async function queryCommandDropTableScript(connectionId: string, databaseName: string, schema: string, table: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, table), await api.getDropTableScript(connectionId, databaseName, schema, table));
  }

  // Collections
  async function queryCommandCountDocuments(connectionId: string, databaseName: string, schema: string, table: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, table), await api.getCountDocumentsScript(connectionId, databaseName, schema, table), true);
  }

  async function queryCommandRenameTableScript(connectionId: string, databaseName: string, schema: string, table: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, table), await api.getRenameTableScript(connectionId, databaseName, schema, table));
  }

  async function queryCommandCreateNewIndexScript(connectionId: string, databaseName: string, schema: string, table: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, table), await api.getCreateNewIndexScript(connectionId, databaseName, schema, table));
  }

  async function queryCommandIndexDefinition(connectionId: string, databaseName: string, schema: string, table: string, name: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getIndexDefinition(connectionId, databaseName, schema, table, name));
  }

  async function queryCommandDropIndexScript(connectionId: string, databaseName: string, schema: string, table: string, name: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getDropIndexScript(connectionId, databaseName, schema, table, name));
  }

  // Procedures and functions
  async function queryCommandProcedureDefinition(connectionId: string, databaseName: string, schema: string, name: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getProcedureDefinition(connectionId, databaseName, schema, name));
  }

  async function queryCommandCreateStoredProcedureScript(connectionId: string, databaseName: string, schema: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, 'ProcedureName'), await api.getCreateStoredProcedureScript(connectionId, databaseName, schema));
  }

  async function queryCommandCreateFunctionScript(connectionId: string, databaseName: string, schema: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, 'FunctionName'), await api.getCreateFunctionScript(connectionId, databaseName, schema));
  }

  async function queryCommandDropProcedureScript(connectionId: string, databaseName: string, schema: string, name: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getDropProcedureScript(connectionId, databaseName, schema, name));
  }

  // Packages
  async function queryCommandPackageDefinition(connectionId: string, databaseName: string, schema: string, name: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getPackageDefinition(connectionId, databaseName, schema, name));
  }

  async function queryCommandCreatePackageScript(connectionId: string, databaseName: string, schema: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, 'PackageName'), await api.getCreatePackageScript(connectionId, databaseName, schema));
  }

  async function queryCommandDropPackageScript(connectionId: string, databaseName: string, schema: string, name: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getDropPackageScript(connectionId, databaseName, schema, name));
  }

  // Views
  async function queryCommandViewDefinition(connectionId: string, databaseName: string, schema: string, name: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getViewDefinition(connectionId, databaseName, schema, name, isSlow(connectionId)));
  }

  async function queryCommandCreateViewScript(connectionId: string, databaseName: string, schema: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, 'ViewName'), await api.getCreateViewScript(connectionId, databaseName, schema));
  }

  async function queryCommandDropViewScript(connectionId: string, databaseName: string, schema: string, name: string) {
    openQueryTab(connectionId, databaseName, title(connectionId, schema, name), await api.getDropViewScript(connectionId, databaseName, schema, name));
  }

  // The tree reports the database of every node clicked; the empty workspace's "New query" opens there.
  function rememberTreeDatabase(connectionId: string, databaseName: string) {
    context!.dispatch({ type: CommandQueryActionTypes.TreeDatabasePicked, payload: { connectionId, databaseName } });
  }

  const { databaseCommandQueries } = context.state;

  return {
    databaseCommandQueries,
    lastTreeDatabase: context.state.lastTreeDatabase,
    rememberTreeDatabase,
    queryCommandGetTopNTableRecords: catchErrors(queryCommandGetTopNTableRecords),
    queryForDatabase,
    openQueryTab,
    queryCommandProcedureDefinition: catchErrors(queryCommandProcedureDefinition),
    queryCommandCreateStoredProcedureScript: catchErrors(queryCommandCreateStoredProcedureScript),
    queryCommandCreateFunctionScript: catchErrors(queryCommandCreateFunctionScript),
    queryCommandPackageDefinition: catchErrors(queryCommandPackageDefinition),
    queryCommandCreatePackageScript: catchErrors(queryCommandCreatePackageScript),
    queryCommandDropPackageScript: catchErrors(queryCommandDropPackageScript),
    queryCommandViewDefinition: catchErrors(queryCommandViewDefinition),
    queryCommandCreateViewScript: catchErrors(queryCommandCreateViewScript),
    queryCommandCreateNewTableScript: catchErrors(queryCommandCreateNewTableScript),
    queryCommandCreateTableScript: catchErrors(queryCommandCreateTableScript),
    queryCommandInsertTableScript: catchErrors(queryCommandInsertTableScript),
    queryCommandDropTableScript: catchErrors(queryCommandDropTableScript),
    queryCommandCountDocuments: catchErrors(queryCommandCountDocuments),
    queryCommandRenameTableScript: catchErrors(queryCommandRenameTableScript),
    queryCommandCreateNewIndexScript: catchErrors(queryCommandCreateNewIndexScript),
    queryCommandIndexDefinition: catchErrors(queryCommandIndexDefinition),
    queryCommandDropIndexScript: catchErrors(queryCommandDropIndexScript),
    queryCommandDropProcedureScript: catchErrors(queryCommandDropProcedureScript),
    queryCommandDropViewScript: catchErrors(queryCommandDropViewScript),
    queryCommandCreateDatabaseScript: catchErrors(queryCommandCreateDatabaseScript),
    queryCommandRenameDatabaseScript: catchErrors(queryCommandRenameDatabaseScript),
    queryCommandDropDatabaseScript: catchErrors(queryCommandDropDatabaseScript),
  };
}

// Failed requests are already shown as a toast by the api agent; this only keeps
// a failed script request from becoming an unhandled promise rejection.
function catchErrors<TArgs extends unknown[]>(fn: (...args: TArgs) => Promise<void>) {
  return async (...args: TArgs): Promise<void> => {
    try {
      await fn(...args);
    } catch (error) {
      console.error(error);
    }
  };
}
