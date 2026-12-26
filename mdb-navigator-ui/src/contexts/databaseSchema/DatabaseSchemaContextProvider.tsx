import { useEffect, useReducer, useRef } from "react";
import { databaseSchemaReducer, initialDatabaseConnectState } from "./DatabaseSchemaReducer";
import { DatabaseSchemaContext, loadDatabases } from "./useDatabaseSchema";
import { DatabaseSchemaActionTypes } from "./DatabaseSchemaActionTypes";
import useDatabaseConnectContext from "../databaseServerConnect/useDatabaseServerConnect";
import type { ConnectedResult } from "../../models/connect/connectedResult";

export default function DatabaseSchemaContextProvider({ children }: React.PropsWithChildren) {
  const [state, dispatch] = useReducer(databaseSchemaReducer, initialDatabaseConnectState);
  const { databaseServerConnections } = useDatabaseConnectContext();
  // Connections whose databases were already requested (guards against StrictMode double effects), each with the
  // connect result seen last: a reconnect brings a new one.
  const loadedConnections = useRef(new Map<string, ConnectedResult>());

  // Keeps one schema per server connection. Lives in the provider so it runs once,
  // no matter how many components use useDatabaseSchemaContext.
  useEffect(() => {
    const results = databaseServerConnections
      .map(c => c.connectedResult)
      .filter((result): result is ConnectedResult => !!result);

    // Disconnected servers: drop their schema.
    loadedConnections.current.forEach((_, id) => {
      if (!results.some(r => r.connectionId === id)) {
        loadedConnections.current.delete(id);
        dispatch({ type: DatabaseSchemaActionTypes.RemovedSchema, payload: id });
      }
    });

    results.forEach(result => {
      const id = result.connectionId;
      const seen = loadedConnections.current.get(id);
      if (seen === result) {
        return;
      }
      loadedConnections.current.set(id, result);
      if (!seen) {
        // A new connection: add a schema and load its databases.
        dispatch({
          type: DatabaseSchemaActionTypes.AddedSchema,
          payload: { connectionId: id, isLoading: false, error: null, databasesDetails: null }
        });
      } else if (state.databaseSchemas?.some(s => s.connectionId === id && s.databasesDetails)) {
        // Reconnected with its list in place: the tree keeps what it has.
        return;
      }
      // Also after a reconnect without a list (1.13): a connection restored after the server forgot it failed to load
      // its databases, and nothing else would ask again.
      // Fire and forget: loadDatabases reports failures through the Error action.
      void loadDatabases(dispatch, id);
    });
  }, [databaseServerConnections, state.databaseSchemas]);

  return ( <DatabaseSchemaContext.Provider value={{ state, dispatch }}>
      {children}
    </DatabaseSchemaContext.Provider>
  );
}
