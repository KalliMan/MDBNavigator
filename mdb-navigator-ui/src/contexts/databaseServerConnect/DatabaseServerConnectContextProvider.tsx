import { useReducer } from "react";
import { databaseConnectReducer, initialDatabaseConnectState, restoredConnectState } from "./DatabaseServerConnectReducer";
import useWorkspaceStore from "../workspaceStore/useWorkspaceStore";
import { DatabaseServerConnectContext } from "./useDatabaseServerConnect";

export default function DatabaseServerConnectContextProvider({ children }: React.PropsWithChildren) {
  // The connections that were open before a reload (1.13).
  const { restored } = useWorkspaceStore();
  const [state, dispatch] = useReducer(databaseConnectReducer, restored,
    stored => (stored ? restoredConnectState(stored.connections) : initialDatabaseConnectState));

  return ( <DatabaseServerConnectContext.Provider value={{ state, dispatch }}>
      {children}
    </DatabaseServerConnectContext.Provider>
  );
}
