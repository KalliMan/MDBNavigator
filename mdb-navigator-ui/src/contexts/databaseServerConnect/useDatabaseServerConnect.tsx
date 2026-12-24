import { createContext, useContext, useEffect, useRef } from "react";
import { toast } from "react-toastify";
import { DatabaseServerConnectContextType, DatabaseServerConnection } from "./DatabaseServerConnectReducer";
import { ConnectionSettings } from "../../models/connect/connectionSettings";
import { ConnectedResult } from "../../models/connect/connectedResult";
import { ConnectionDisplay, DatabaseServerConnectActionTypes } from "./DatabaseServerConnectActionTypes";
import { ServerType, serverTypeText } from "../../types/serverTypeOptions";
import type { DemoSample } from "../../models/auth/auth";
import agent, { isCaptchaRequired } from "../../services/apiAgent";
import { getErrorMessage } from "../../utils/errorMessage";
import { silentReconnectSettings } from "../../features/connect/savedConnectionForm";
import { invalidateCompletionSchema } from "../../features/databaseCommand/completion/completionSchemaCache";

export const DatabaseServerConnectContext = createContext<DatabaseServerConnectContextType | null>(null);

// SQLite has no server name.
const serverText = (settings: ConnectionSettings) => settings.serverName || serverTypeText(settings.serverType);

// The server has forgotten which sample it was.
const reconnectDemo = ({ connectedResult }: DatabaseServerConnection) =>
  agent.demoApi.reconnect(connectedResult!.connectionId, connectedResult!.serverType);

// Connections being reconnected silently right now. Reports for one connection come in bursts (the tree loads several
// nodes at once, a query tab may report too), and the state only shows the first one after the next render. Kept here,
// not in each component's hook, so that reports from different components still start only one reconnect.
const silentlyReconnecting = new Set<string>();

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
        payload: `Cannot connect to ${serverText(connectionSettings)}`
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
      const result = await agent.demoApi.connect(ServerType.PostgreSQL);
      context!.dispatch({ type: DatabaseServerConnectActionTypes.Connected, payload: result, display: { name, color: null }, demo: true });
      return true;
    } catch (error: unknown) {
      context!.dispatch({ type: DatabaseServerConnectActionTypes.Error, payload: getErrorMessage(error) });
      return false;
    }
  }

  // A further sample of the demo, in the background: the guest already works with the first one, so there is no
  // "Connecting…", and when it doesn't answer, the message the API layer shows is all.
  async function connectDemoSample({ serverType, name }: DemoSample): Promise<void> {
    try {
      const result = await agent.demoApi.connect(serverType);
      context!.dispatch({ type: DatabaseServerConnectActionTypes.Connected, payload: result, display: { name, color: null }, demo: true });
    } catch {
      // Shown already.
    }
  }

  // Opens the reconnect dialog; the request happens in reconnect(). A demo connection has no password to type, so
  // it is reconnected at once instead (the tree's Reconnect and the expired-connection banner both come here).
  function promptReconnectWithSettings(connectionId: string) {
    const connection = context!.state.databaseServerConnections.find(conn => conn.connectedResult?.connectionId === connectionId);
    if (connection?.demo) {
      if (connection.expired) {
        // The banner says "Reconnecting…" instead of offering the buttons again.
        context!.dispatch({ type: DatabaseServerConnectActionTypes.ConnectionExpired, payload: { connectionId, autoReconnecting: true } });
      }
      void reconnectSilently(connectionId, connection.name, () => reconnectDemo(connection), connection.expired);
      return;
    }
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
        // Completion may hold a failed load from while the connection was gone: it works again at once.
        invalidateCompletionSchema(connectionId);
        context!.dispatch({
          type: DatabaseServerConnectActionTypes.Reconnected,
          payload: result
        });
        return true;
      }
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.Error,
        payload: `Cannot reconnect to ${serverText(connectionSettings)}`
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

  // The server no longer has this connection (reported by the API layer or by a query tab). With a remembered
  // password, or for SQLite, the app reconnects at once; otherwise the banner offers the reconnect dialog. It opens no dialog by
  // itself (the user may be typing) and never repeats the action that failed: a statement that changes data must not
  // be sent a second time unless the user asks.
  async function connectionExpired(connectionId: string) {
    const connection = context!.state.databaseServerConnections.find(conn => conn.connectedResult?.connectionId === connectionId);
    const connected = connection?.connectedResult;
    if (!connection || !connected || connection.expired || connection.isConnecting || silentlyReconnecting.has(connectionId)) {
      return;
    }

    // Nothing to type: a demo connection is reopened by the server from its own settings, for a remembered password the
    // server uses it again (an empty password and the saved connection's id, as the dialog sends), and SQLite has none.
    const settings = silentReconnectSettings(connected);
    const request = connection.demo
      ? () => reconnectDemo(connection)
      : settings
        ? () => agent.databaseConnectionApi.reconnect(connectionId, settings)
        : null;
    if (!request) {
      context!.dispatch({
        type: DatabaseServerConnectActionTypes.ConnectionExpired,
        payload: { connectionId, autoReconnecting: false }
      });
      return;
    }

    context!.dispatch({
      type: DatabaseServerConnectActionTypes.ConnectionExpired,
      payload: { connectionId, autoReconnecting: true }
    });
    await reconnectSilently(connectionId, connection.name, request, true);
  }

  // Reconnects without the dialog. Success says so, and after an expiry asks to run it again: the action that failed
  // is never repeated by itself. A failure leaves the connection expired, and the banner offers the buttons.
  async function reconnectSilently(connectionId: string, name: string, request: () => Promise<ConnectedResult>, afterExpiry: boolean) {
    if (silentlyReconnecting.has(connectionId)) {
      return;
    }
    silentlyReconnecting.add(connectionId);
    try {
      const result = await request();
      // Disconnected while the request was under way: nothing left to update.
      if (!latestState.current.databaseServerConnections.some(conn => conn.connectedResult?.connectionId === connectionId)) {
        return;
      }
      invalidateCompletionSchema(connectionId);
      context!.dispatch({ type: DatabaseServerConnectActionTypes.ReconnectedSilently, payload: result });
      toast.success(afterExpiry ? `Reconnected to ${name}. Run it again.` : `Reconnected to ${name}.`);
    } catch {
      // The interceptor has shown the error; the banner now offers the buttons.
      context!.dispatch({ type: DatabaseServerConnectActionTypes.AutoReconnectFailed, payload: connectionId });
    } finally {
      silentlyReconnecting.delete(connectionId);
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
    connectDemoSample,
    connectNewDatabase,
    cancelConnectDialog,
    disconnect,
    promptReconnectWithSettings,
    reconnect,
    connectionExpired,
  };
};