import { createContext, useContext, useEffect, useRef } from "react";
import { toast } from "react-toastify";
import { DatabaseServerConnectContextType } from "./DatabaseServerConnectReducer";
import { ConnectionSettings } from "../../models/connect/connectionSettings";
import { ConnectionDisplay, DatabaseServerConnectActionTypes } from "./DatabaseServerConnectActionTypes";
import agent, { isCaptchaRequired } from "../../services/apiAgent";
import { getErrorMessage } from "../../utils/errorMessage";
import { formFromConnected, toConnectionSettings } from "../../features/connect/savedConnectionForm";

export const DatabaseServerConnectContext = createContext<DatabaseServerConnectContextType | null>(null);

export default function useDatabaseServerConnectContext() {
  const context = useContext(DatabaseServerConnectContext);
  if (!context) {
    throw new Error('useDatabaseConnect must be used within a DatabaseServerConnectProvider');
  }

  // captchaToken: set once the server asked for a CAPTCHA (state.captchaRequired).
  // Resolves true once connected, false on every error (the dialog shows it). The connect dialog uses that to
  // save the connection only after it worked.
  async function connect(connectionSettings: ConnectionSettings, captchaToken: string | null | undefined, display: ConnectionDisplay): Promise<boolean> {
    context!.dispatch( {
      type: DatabaseServerConnectActionTypes.Connecting,
      payload: connectionSettings
    });

    try{
      const result = await agent.databaseConnectionApi.connect(connectionSettings, captchaToken);
      if (result){
        context!.dispatch({
          type: DatabaseServerConnectActionTypes.Connected,
          payload: result,
          display
        });
        return true;
      }
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.Error,
        payload: `Cannot connect to ${connectionSettings.serverName}`
      });
    } catch (error: unknown) {
      const errorMessage = getErrorMessage(error);
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.Error,
        payload: errorMessage,
        captchaRequired: isCaptchaRequired(error)
      });
    }
    return false;
  }

  // A demo guest: the server opens its connection to the sample database. Resolves false on an error, which the
  // connect dialog then shows.
  async function connectDemo(name: string): Promise<boolean> {
    context!.dispatch({ type: DatabaseServerConnectActionTypes.Connecting, payload: null });
    try {
      const result = await agent.demoApi.connect();
      context!.dispatch({ type: DatabaseServerConnectActionTypes.Connected, payload: result, display: { name, color: null } });
      return true;
    } catch (error: unknown) {
      context!.dispatch({ type: DatabaseServerConnectActionTypes.Error, payload: getErrorMessage(error) });
      return false;
    }
  }

  // Only opens the reconnect dialog; the request happens in reconnect().
  function promptReconnectWithSettings(connectionId: string) {
    context!.dispatch({
      type: DatabaseServerConnectActionTypes.PromptReconnectWithSettings,
      payload: connectionId
    });
  }

  async function reconnect(connectionId: string, connectionSettings: ConnectionSettings, captchaToken?: string | null): Promise<boolean> {
    try {
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.Connecting,
        payload: connectionSettings
      });

      const result = await agent.databaseConnectionApi.reconnect(connectionId, connectionSettings, captchaToken);
      if (result) {
        context!.dispatch({
          type: DatabaseServerConnectActionTypes.Reconnected,
          payload: result
        });
        return true;
      }
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.Error,
        payload: `Cannot reconnect to ${connectionSettings.serverName}`
      });
    } catch (error: unknown) {
      const errorMessage = getErrorMessage(error);
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.Error,
        payload: errorMessage,
        captchaRequired: isCaptchaRequired(error)
      });
    }
    return false;
  }

  function connectNewDatabase() {
    context!.dispatch({
      type: DatabaseServerConnectActionTypes.ConnectNewDatabaseServer,
    });
  }

  function cancelConnectDialog() {
    context!.dispatch({
      type: DatabaseServerConnectActionTypes.ConnectDialogCancelled,
    });
  }

  async function disconnect(connectionId: string) {
    try {
      await agent.databaseConnectionApi.disconnect(connectionId);
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.Disconnected,
        payload: connectionId
      });
    } catch (error: unknown) {
      const errorMessage = getErrorMessage(error);
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.Error,
        payload: errorMessage
      });
    }
  }

  // The latest state for code that runs after an await: the user may have disconnected meanwhile.
  const latestState = useRef(context.state);
  useEffect(() => {
    latestState.current = context.state;
  }, [context.state]);
  // Connections being reconnected silently right now. Reports for one connection come in bursts (the tree loads
  // several nodes at once), and the state only shows the first one after the next render.
  const silentlyReconnecting = useRef(new Set<string>());

  // The server no longer has this connection (reported by the API layer or by a query tab). With a remembered
  // password the app reconnects at once; otherwise the banner offers the reconnect dialog. It opens no dialog by
  // itself (the user may be typing) and never repeats the action that failed: a statement that changes data must not
  // be sent a second time unless the user asks.
  async function connectionExpired(connectionId: string) {
    const connection = context!.state.databaseServerConnections.find(conn => conn.connectedResult?.connectionId === connectionId);
    const connected = connection?.connectedResult;
    if (!connection || !connected || connection.expired || connection.isConnecting || silentlyReconnecting.current.has(connectionId)) {
      return;
    }

    // The server used a remembered password for this connection, so it can use it again: nothing to type.
    const rememberedId = connected.savedConnectionId ?? null;
    if (!rememberedId) {
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.ConnectionExpired,
        payload: { connectionId, autoReconnecting: false }
      });
      return;
    }

    silentlyReconnecting.current.add(connectionId);
    context!.dispatch({
      type: DatabaseServerConnectActionTypes.ConnectionExpired,
      payload: { connectionId, autoReconnecting: true }
    });
    try {
      // An empty password and the saved connection's id, as the reconnect dialog sends for a remembered password.
      const result = await agent.databaseConnectionApi.reconnect(connectionId, toConnectionSettings(formFromConnected(connected), rememberedId));
      // Disconnected while the request was under way: nothing left to update.
      if (!latestState.current.databaseServerConnections.some(conn => conn.connectedResult?.connectionId === connectionId)) {
        return;
      }
      context!.dispatch({ type: DatabaseServerConnectActionTypes.Reconnected, payload: result });
      toast.success(`Reconnected to ${connection.name}. Run it again.`);
    } catch {
      // The interceptor has shown the error; the banner now offers the dialog.
      context!.dispatch({ type: DatabaseServerConnectActionTypes.AutoReconnectFailed, payload: connectionId });
    } finally {
      silentlyReconnecting.current.delete(connectionId);
    }
  }

  const {isConnecting, error, captchaRequired, connectNewDatabaseServer, databaseServerConnections, reconnectDatabaseServer, reconnectDatabaseServerId } = context.state;

  return {
    isConnecting,
    error,
    captchaRequired,
    connectNewDatabaseServer,
    databaseServerConnections,
    reconnectDatabaseServer,
    reconnectDatabaseServerId,
    connect,
    connectDemo,
    connectNewDatabase,
    cancelConnectDialog,
    disconnect,
    promptReconnectWithSettings,
    reconnect,
    connectionExpired,
  };
};