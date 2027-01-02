import { createContext, useContext, useCallback } from "react";
import { DatabaseConnectContextType } from "./DatabaseSchemaReducer";
import { DatabaseSchemaActions, DatabaseSchemaActionTypes, DatabaseSchemaErrorScope } from "./DatabaseSchemaActionTypes";
import agent from "../../services/apiAgent";
import { getErrorMessage } from "../../utils/errorMessage";
import { loadObjects } from "./loadObjects";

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
    loadObjects(dispatch, { connectionId, databaseName, scope: DatabaseSchemaErrorScope.Tables }, async () => ({
      type: DatabaseSchemaActionTypes.FetchedTables,
      payload: await agent.databaseSchemaApi.fetchTables(connectionId, databaseName),
    })), [dispatch]);

  const fetchTableDefinition = useCallback((connectionId: string, databaseName: string, databaseSchema: string, tableName: string) =>
    loadObjects(dispatch, { connectionId, databaseName, scope: DatabaseSchemaErrorScope.TableDefinition, databaseSchema, tableName }, async () => ({
      type: DatabaseSchemaActionTypes.FetchedTableDefinition,
      payload: await agent.databaseSchemaApi.tableDefinition(connectionId, databaseName, databaseSchema, tableName),
    })), [dispatch]);

  const fetchStoredProcedures = useCallback((connectionId: string, databaseName: string) =>
    loadObjects(dispatch, { connectionId, databaseName, scope: DatabaseSchemaErrorScope.Procedures }, async () => ({
      type: DatabaseSchemaActionTypes.FetchedStoredProcedures,
      payload: await agent.databaseSchemaApi.fetchStoredProcedures(connectionId, databaseName),
    })), [dispatch]);

  const fetchFunctions = useCallback((connectionId: string, databaseName: string) =>
    loadObjects(dispatch, { connectionId, databaseName, scope: DatabaseSchemaErrorScope.Functions }, async () => ({
      type: DatabaseSchemaActionTypes.FetchedFunctions,
      payload: await agent.databaseSchemaApi.fetchFunctions(connectionId, databaseName),
    })), [dispatch]);

  const fetchPackages = useCallback((connectionId: string, databaseName: string) =>
    loadObjects(dispatch, { connectionId, databaseName, scope: DatabaseSchemaErrorScope.Packages }, async () => ({
      type: DatabaseSchemaActionTypes.FetchedPackages,
      payload: await agent.databaseSchemaApi.fetchPackages(connectionId, databaseName),
    })), [dispatch]);

  const fetchViews = useCallback((connectionId: string, databaseName: string) =>
    loadObjects(dispatch, { connectionId, databaseName, scope: DatabaseSchemaErrorScope.Views }, async () => ({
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

  const resetPackages = useCallback((connectionId: string, databaseName: string) => {
    dispatch({
      type: DatabaseSchemaActionTypes.ResetPackages,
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
    fetchPackages,
    fetchViews,
    resetTables,
    resetStoredProcedures,
    resetFunctions,
    resetPackages,
    resetViews,
  };
};