import { ConnectedResult } from "../../models/connect/connectedResult";
import { ConnectionSettings } from "../../models/connect/connectionSettings";
import { DatabaseConnectActions, DatabaseServerConnectActionTypes } from "./DatabaseServerConnectActionTypes";
import { pickConnectionColor } from "../../utils/connectionColor";
import type { StoredConnection } from "../../features/workspace/storedWorkspace";

export type DatabaseServerConnection = {
  isConnectedToDB: boolean;
  isConnecting: boolean;
  // Set on connect and kept on reconnect: the tree and the query tabs show it, so it must not change while open.
  color: string;
  // Shown in the tree, on query tabs and in the query bar; set on connect and kept on reconnect, like color.
  name: string;

  connectionSettings: ConnectionSettings | null;
  connectedResult: ConnectedResult | null;
  error: string | null;
  // The server no longer has this connection: the banner offers to reconnect it. Cleared by a reconnect.
  expired: boolean;
  // The app is reconnecting an expired connection by itself (it has a remembered password, or is the demo's).
  autoReconnecting: boolean;
  // A demo guest's connection to the sample database, opened by the server with a password the guest never sees.
  // It is reconnected through the demo endpoint, never with the dialog.
  demo: boolean;
}

export type DatabaseConnectState = {
  isConnecting: boolean;
  connectNewDatabaseServer: boolean;
  reconnectDatabaseServer: boolean;
  reconnectDatabaseServerId: string | null;
  error: string | null;
  // After repeated failed connects the server asks for a CAPTCHA (428). The open dialog then shows one for every
  // further attempt, since each needs a new token while the server's wait lasts.
  captchaRequired: boolean;

  databaseServerConnections: DatabaseServerConnection[];
}

// The connection with this id is open again: new server details, no error or expiry; name, color and demo stay.
function withReconnected(connections: DatabaseServerConnection[], result: ConnectedResult): DatabaseServerConnection[] {
  return connections.map(conn =>
    conn.connectedResult?.connectionId === result.connectionId
      ? {
          isConnectedToDB: true,
          isConnecting: false,
          name: conn.name,
          color: conn.color,
          connectionSettings: null,
          error: null,
          connectedResult: result,
          expired: false,
          autoReconnecting: false,
          demo: conn.demo,
        }
      : conn
  );
}

export const initialDatabaseConnectState: DatabaseConnectState = {
  isConnecting: false,
  connectNewDatabaseServer: false,
  reconnectDatabaseServer: false,
  reconnectDatabaseServerId: null,
  error: null,
  captchaRequired: false,
  databaseServerConnections: []
};

// The connections of a restored workspace (1.13), shown as open. Whether the server still has them, the first request
// tells (1.9).
export function restoredConnectState(connections: StoredConnection[]): DatabaseConnectState {
  return {
    ...initialDatabaseConnectState,
    databaseServerConnections: connections.map(({ result, name, color, demo }) => ({
      isConnectedToDB: true,
      isConnecting: false,
      name,
      color,
      connectionSettings: null,
      connectedResult: result,
      error: null,
      expired: false,
      autoReconnecting: false,
      demo,
    })),
  };
}

export type DatabaseServerConnectContextType = {
  state: DatabaseConnectState,
  dispatch: React.Dispatch<DatabaseConnectActions>,
}

export function databaseConnectReducer(state: DatabaseConnectState, action: DatabaseConnectActions): DatabaseConnectState {
  switch(action.type) {
    case DatabaseServerConnectActionTypes.Connecting:
      // The dialog flags stay set: the dialog remains open while connecting and shows the error if it fails.
      return {
        ...state,
        error: null,
        isConnecting: true
      };
    case DatabaseServerConnectActionTypes.Connected:
      return {
        ...state,
        isConnecting: false,
        connectNewDatabaseServer: false,
        reconnectDatabaseServer: false,
        reconnectDatabaseServerId: null,
        captchaRequired: false,
        databaseServerConnections: [...state.databaseServerConnections, {
          isConnectedToDB: true,
          isConnecting: false,
          name: action.display.name || action.payload.serverName,
          color: action.display.color ?? pickConnectionColor(action.payload, state.databaseServerConnections.map(conn => conn.color)),
          connectionSettings: null,
          error: null,
          connectedResult: action.payload,
          expired: false,
          autoReconnecting: false,
          demo: action.demo ?? false,
        }]
      };
    case DatabaseServerConnectActionTypes.Reconnected:
      return {
        ...state,
        isConnecting: false,
        connectNewDatabaseServer: false,
        reconnectDatabaseServer: false,
        reconnectDatabaseServerId: null,
        captchaRequired: false,
        databaseServerConnections: withReconnected(state.databaseServerConnections, action.payload),
      };
    case DatabaseServerConnectActionTypes.ReconnectedSilently:
      // No dialog belongs to this reconnect, so the dialog flags stay: closing the user's open connect dialog, or
      // ending its "Connecting…", because another connection came back in the background would be wrong.
      return {
        ...state,
        databaseServerConnections: withReconnected(state.databaseServerConnections, action.payload),
      };
    case DatabaseServerConnectActionTypes.ConnectionExpired:
      return {
        ...state,
        databaseServerConnections: state.databaseServerConnections.map(conn =>
          conn.connectedResult?.connectionId === action.payload.connectionId
            ? { ...conn, expired: true, autoReconnecting: action.payload.autoReconnecting }
            : conn
        )
      };
    case DatabaseServerConnectActionTypes.AutoReconnectFailed:
      return {
        ...state,
        databaseServerConnections: state.databaseServerConnections.map(conn =>
          conn.connectedResult?.connectionId === action.payload ? { ...conn, autoReconnecting: false } : conn
        )
      };
    case DatabaseServerConnectActionTypes.ConnectNewDatabaseServer:
      return {
        ...state,
        error: null,
        connectNewDatabaseServer: true,
        reconnectDatabaseServer: false,
        reconnectDatabaseServerId: null,
        captchaRequired: false,
      };
    case DatabaseServerConnectActionTypes.Disconnected:
      return {
        ...state,
        isConnecting: false,
        connectNewDatabaseServer: false,
        reconnectDatabaseServer: false,
        reconnectDatabaseServerId: null,
        databaseServerConnections: state.databaseServerConnections.filter(conn => conn.connectedResult?.connectionId !== action.payload)
      };
    case DatabaseServerConnectActionTypes.PromptReconnectWithSettings:
      return {
        ...state,
        error: null,
        connectNewDatabaseServer: false,
        reconnectDatabaseServer: true,
        reconnectDatabaseServerId: action.payload,
        captchaRequired: false,
      };
    case DatabaseServerConnectActionTypes.ConnectDialogCancelled:
      return {
        ...state,
        error: null,
        connectNewDatabaseServer: false,
        reconnectDatabaseServer: false,
        reconnectDatabaseServerId: null,
        captchaRequired: false,
      };
    case DatabaseServerConnectActionTypes.Error:
      // An open connect/reconnect dialog stays open and shows the error.
      return {
        ...state,
        isConnecting: false,
        error: action.payload,
        captchaRequired: state.captchaRequired || !!action.captchaRequired,
      };
      default:
        return state;
  }
}
