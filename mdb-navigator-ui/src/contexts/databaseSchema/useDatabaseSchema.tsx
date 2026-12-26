import { createContext, useContext, useCallback } from "react";
import { DatabaseConnectContextType } from "./DatabaseSchemaReducer";
import { DatabaseSchemaActions, DatabaseSchemaActionTypes, DatabaseSchemaErrorScope } from "./DatabaseSchemaActionTypes";
import agent from "../../services/apiAgent";
import { getErrorMessage } from "../../utils/errorMessage";

export const DatabaseSchemaContext = createContext<DatabaseConnectContextType | null>(null);

// Loads the database list of a connection; used by the provider for new connections and by fetchDatabases.
export async function loadDatabases(dispatch: React.Dispatch<DatabaseSchemaActions>, connectionId: string) {
  dispatch({
    type: DatabaseSchemaActionTypes.DatabasesLoading,
    payload: connectionId,
  });

  try {
    const result = await agent.databaseSchemaApi.fetchDatabases(connectionId);

    dispatch({
      type: DatabaseSchemaActionTypes.FetchedDatabases,
      payload: result
    });
  } catch (error: unknown) {
    dispatch({
      type: DatabaseSchemaActionTypes.Error,
      payload: {
        message: getErrorMessage(error),
        connectionId,
        scope: DatabaseSchemaErrorScope.Databases,
      },
    });
  }
}

// Loads a database's tables, procedures, functions or views: the same steps for each of them. `fetched` asks the server and gives the
// action that takes the answer; `scope` says which of the lists an error belongs to. Returns that action, or null after an error.
async function loadObjects<TAction extends DatabaseSchemaActions>(
  dispatch: React.Dispatch<DatabaseSchemaActions>, connectionId: string, databaseName: string, scope: DatabaseSchemaErrorScope,
  fetched: () => Promise<TAction>,
): Promise<TAction | null> {
  dispatch({
    type: DatabaseSchemaActionTypes.Loading,
  });

  try {
    const action = await fetched();
    dispatch(action);
    return action;
  } catch (error: unknown) {
    dispatch({
      type: DatabaseSchemaActionTypes.Error,
      payload: {
        message: getErrorMessage(error),
        connectionId,
        databaseName,
        scope,
      },
    });
    return null;
  }
}

export default function useDatabaseSchemaContext() {
  const context = useContext(DatabaseSchemaContext);
  if (!context) {
    throw new Error('useDatabaseSchema must be used within a DatabaseSchemaProvider');
  }

  const dispatch = context.dispatch;

  const fetchDatabases = useCallback(
    (connectionId: string) => loadDatabases(dispatch, connectionId),
    [dispatch]
  );

  const fetchTables = useCallback((connectionId: string, databaseName: string) =>
    loadObjects(dispatch, connectionId, databaseName, DatabaseSchemaErrorScope.Tables, async () => ({
      type: DatabaseSchemaActionTypes.FetchedTables,
      payload: await agent.databaseSchemaApi.fetchTables(connectionId, databaseName),
    })), [dispatch]);

  const fetchTableDefinition = useCallback(async (connectionId: string, databaseName: string, schema: string, table: string) => {
    dispatch({
      type: DatabaseSchemaActionTypes.Loading,
    });
    try {
      const result = await agent.databaseSchemaApi.tableDefinition(connectionId, databaseName, schema, table);
      dispatch({
        type: DatabaseSchemaActionTypes.FetchedTableDefinition,
        payload: result
      });
    }
    catch (error: unknown) {
      dispatch({
        type: DatabaseSchemaActionTypes.Error,
        payload: {
          message: getErrorMessage(error),
          connectionId,
          databaseName,
          tableName: table,
          databaseSchema: schema,
          scope: DatabaseSchemaErrorScope.TableDefinition,
        },
      });
    }
  }, [dispatch]);

  const fetchStoredProcedures = useCallback((connectionId: string, databaseName: string) =>
    loadObjects(dispatch, connectionId, databaseName, DatabaseSchemaErrorScope.Procedures, async () => ({
      type: DatabaseSchemaActionTypes.FetchedStoredProcedures,
      payload: await agent.databaseSchemaApi.fetchStoredProcedures(connectionId, databaseName),
    })), [dispatch]);

  const fetchFunctions = useCallback((connectionId: string, databaseName: string) =>
    loadObjects(dispatch, connectionId, databaseName, DatabaseSchemaErrorScope.Functions, async () => ({
      type: DatabaseSchemaActionTypes.FetchedFunctions,
      payload: await agent.databaseSchemaApi.fetchFunctions(connectionId, databaseName),
    })), [dispatch]);

  const fetchViews = useCallback((connectionId: string, databaseName: string) =>
    loadObjects(dispatch, connectionId, databaseName, DatabaseSchemaErrorScope.Views, async () => ({
      type: DatabaseSchemaActionTypes.FetchedViews,
      payload: await agent.databaseSchemaApi.fetchViews(connectionId, databaseName),
    })), [dispatch]);

  const resetTables = useCallback((connectionId: string, databaseName: string) => {
    dispatch({
      type: DatabaseSchemaActionTypes.ResetTables,
      payload: { connectionId, databaseName }
    });
  }, [dispatch]);

  const resetStoredProcedures = useCallback((connectionId: string, databaseName: string) => {
    dispatch({
      type: DatabaseSchemaActionTypes.ResetStoredProcedures,
      payload: { connectionId, databaseName }
    });
  }, [dispatch]);

  const resetFunctions = useCallback((connectionId: string, databaseName: string) => {
    dispatch({
      type: DatabaseSchemaActionTypes.ResetFunctions,
      payload: { connectionId, databaseName }
    });
  }, [dispatch]);

  const resetViews = useCallback((connectionId: string, databaseName: string) => {
    dispatch({
      type: DatabaseSchemaActionTypes.ResetViews,
      payload: { connectionId, databaseName }
    });
  }, [dispatch]);

  const {isLoading, databaseSchemas} = context.state;

  return {
    isLoading,
    databaseSchemas,
    // error,
    fetchDatabases,

    fetchTables,
    fetchTableDefinition,

    fetchStoredProcedures,
    fetchFunctions,
    fetchViews,
    resetTables,
    resetStoredProcedures,
    resetFunctions,
    resetViews,
  };
};