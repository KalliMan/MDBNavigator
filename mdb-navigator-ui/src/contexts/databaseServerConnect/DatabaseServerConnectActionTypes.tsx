import { ConnectedResult } from "../../models/connect/connectedResult";
import { ConnectionSettings } from "../../models/connect/connectionSettings";

export enum DatabaseServerConnectActionTypes {
  Connecting = 'database/connecting',
  Connected = 'database/connected',
  ConnectNewDatabaseServer = 'database/connectNewDatabaseServer',
  PromptReconnectWithSettings = 'database/promptReconnectWithSettings',
  Reconnected = 'database/reconnected',
  ReconnectedSilently = 'database/reconnectedSilently',
  ConnectionExpired = 'database/connectionExpired',
  AutoReconnectFailed = 'database/autoReconnectFailed',
  Disconnected = 'database/disconnected',
  ConnectDialogCancelled = 'database/connectDialogCancelled',
  Error = 'database/error'
}

export type DatabaseConnectDialogCancelledAction = {
  type: DatabaseServerConnectActionTypes.ConnectDialogCancelled;
};

export type DatabaseConnectingAction = {
  type: DatabaseServerConnectActionTypes.Connecting;
  // Null for a demo guest's connection, whose settings only the server knows.
  payload: ConnectionSettings | null;
};

// Chosen in the connect dialog: the name shown for the connection (null: the server name) and its color
// (null: picked from the server's address).
export type ConnectionDisplay = { name: string | null; color: string | null };

export type DatabaseConnectedAction = {
  type: DatabaseServerConnectActionTypes.Connected;
  payload: ConnectedResult;
  display: ConnectionDisplay;
  // Opened by the demo endpoint (connectDemo).
  demo?: boolean;
};

export type DatabaseConnectNewDatabaseServerAction = {
  type: DatabaseServerConnectActionTypes.ConnectNewDatabaseServer;
};

export type DatabaseDisconnectedAction = {
  type: DatabaseServerConnectActionTypes.Disconnected;
  payload: string; // connectionId
};

export type DatabasePromptReconnectWithSettingsAction = {
  type: DatabaseServerConnectActionTypes.PromptReconnectWithSettings;
  payload: string; // connectionId
};

export type DatabaseReconnectedAction = {
  type: DatabaseServerConnectActionTypes.Reconnected;
  payload: ConnectedResult;
};

// Reconnected in the background (a remembered password, a demo connection): only that connection changes. A connect
// or reconnect dialog the user may have open meanwhile, and its "Connecting…" state, stay as they are.
export type DatabaseReconnectedSilentlyAction = {
  type: DatabaseServerConnectActionTypes.ReconnectedSilently;
  payload: ConnectedResult;
};

// The server no longer has this connection (it restarted, or the connection sat unused). autoReconnecting: the app
// is reconnecting it with its remembered password; the banner then says so instead of offering buttons.
export type DatabaseConnectionExpiredAction = {
  type: DatabaseServerConnectActionTypes.ConnectionExpired;
  payload: { connectionId: string; autoReconnecting: boolean };
};

// The silent reconnect failed; the connection stays expired and the banner offers the dialog.
export type DatabaseAutoReconnectFailedAction = {
  type: DatabaseServerConnectActionTypes.AutoReconnectFailed;
  payload: string; // connectionId
};

export type DatabaseErrorAction = {
  type: DatabaseServerConnectActionTypes.Error;
  payload: string;
  // The server answered 428: connecting needs a CAPTCHA from now on.
  captchaRequired?: boolean;
};

export type DatabaseConnectActions = DatabaseConnectingAction
| DatabaseConnectedAction
| DatabaseDisconnectedAction
| DatabaseConnectNewDatabaseServerAction
| DatabaseErrorAction
| DatabasePromptReconnectWithSettingsAction
| DatabaseReconnectedAction
| DatabaseReconnectedSilentlyAction
| DatabaseConnectionExpiredAction
| DatabaseAutoReconnectFailedAction
| DatabaseConnectDialogCancelledAction;