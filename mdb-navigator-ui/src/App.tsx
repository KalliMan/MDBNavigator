import { useEffect, useRef, useState } from "react";
import { ToastContainer } from "react-toastify";
import useAuth from "./contexts/auth/useAuth";
import useDatabaseServerConnectContext from "./contexts/databaseServerConnect/useDatabaseServerConnect";
import ConnectToServer from "./features/connect/ConnectToServer";
import QueryHistoryButton from "./features/queryHistory/QueryHistoryButton";
import Mainbar from "./layout/MainBar";
import NavBar from "./layout/NavBar";
import TopBar from "./layout/TopBar";
import SavedQueriesButton from "./features/savedQueries/SavedQueriesButton";
import Loader from "./ui/loader/Loader";
import ModalWindow from "./ui/modalWindow/ModalWindow";
import VerticalSidebar from "./ui/sidebar/VerticalSidebar";
import useDatabaseCommandContext from "./contexts/databaseCommand/useDatabaseCommandContext";
import useCommandBatchResultNotifications from "./common/sharedHooks/useCommandBatchResultNotifications";
import ExpiredConnectionsBanner from "./features/connect/ExpiredConnectionsBanner";
import { setNotConnectedHandler } from "./services/connectionExpiry";
import useTreeRefreshAfterRun from "./features/databaseTreeView/useTreeRefreshAfterRun";
import useWorkspaceStore from "./contexts/workspaceStore/useWorkspaceStore";
import { needsDemoConnect } from "./features/workspace/guestWorkspace";

interface Props {
  // False while another page (sign-in, account) is shown. The workspace then stays mounted but hidden, and its
  // dialogs, which render into document.body, must not show either.
  active: boolean;
}

function App({ active }: Props) {

  const {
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
    reconnect,
    connectionExpired,
    cancelConnectDialog
  } = useDatabaseServerConnectContext();
  const { onBatchCommandResult, onStatementStarted, onStatementFinished, onNotice, onCommandFinished, onHubStatusChanged } = useDatabaseCommandContext();
  const { user, settings } = useAuth();

  const refreshTree = useTreeRefreshAfterRun();

  useCommandBatchResultNotifications({
    onBatchCommandResult, onStatementStarted, onStatementFinished, onNotice, onHubStatusChanged,
    onCommandFinished: result => {
      onCommandFinished(result);
      refreshTree(result);
    },
  });
  const hasConnections = databaseServerConnections.length > 0;

  // A demo guest starts connected to the sample database, opened by the server. Only if that fails does the connect
  // dialog show (with the error). The workspace is mounted once per page load, and a guest's session is a page load,
  // except after a reload, when the connection comes back with the workspace (1.13).
  const isGuest = !!user?.guest;
  const { restored } = useWorkspaceStore();
  const [connectsDemo] = useState(() => needsDemoConnect(isGuest, restored));
  const [demoConnect, setDemoConnect] = useState<'none' | 'pending' | 'done'>(connectsDemo ? 'pending' : 'none');
  const demoConnectStarted = useRef(false);
  const demoConnectionName = settings?.demo?.connectionName ?? 'Sample database';
  const demoOtherSamples = settings?.demo?.otherSamples;
  useEffect(() => {
    // Once, even when React runs effects twice in development.
    if (!connectsDemo || demoConnectStarted.current) {
      return;
    }
    demoConnectStarted.current = true;
    void connectDemo(demoConnectionName).then(() => {
      setDemoConnect('done');
      // After PostgreSQL, so that it comes first in the tree. All at once, not one after the other: a stopped SQL
      // Server would hold the next one up until its connect times out.
      for (const sample of demoOtherSamples ?? []) {
        void connectDemoSample(sample);
      }
    });
  }, [connectsDemo, connectDemo, connectDemoSample, demoConnectionName, demoOtherSamples]);

  // The API layer and the query tabs report connections the server no longer has; this is where they land. The handler
  // is registered once and calls the latest connectionExpired through a ref. Registering it again on every render would
  // leave a gap in each commit (React runs every cleanup before any new effect, and a query tab reports from its own
  // effect), so a report could find no handler.
  const connectionExpiredRef = useRef(connectionExpired);
  useEffect(() => {
    connectionExpiredRef.current = connectionExpired;
  });
  useEffect(() => {
    setNotConnectedHandler(connectionId => void connectionExpiredRef.current(connectionId));
    return () => setNotConnectedHandler(null);
  }, []);

  // Without any connection the connect dialog is mandatory; otherwise it can be cancelled.
  const showConnectModal = active && (connectNewDatabaseServer || (!hasConnections && demoConnect !== 'pending'));
  const showReconnectModal = active && reconnectDatabaseServer && reconnectDatabaseServerId;
  const reconnectedSettings = showReconnectModal
    ? databaseServerConnections.find(conn => conn.connectedResult?.connectionId === reconnectDatabaseServerId)?.connectedResult
    : null;

  return (
    <div>
      {/* An open dialog shows its own "Connecting…" state */}
      {isConnecting && !showConnectModal && !showReconnectModal && <Loader />}
      {showConnectModal &&
        <ModalWindow name="Connect to a server" title="Connect to a server"
          canClose={hasConnections && !isConnecting} onClose={cancelConnectDialog}>
          <ConnectToServer
            allowSaved
            error={error}
            isConnecting={isConnecting}
            captchaRequired={captchaRequired}
            onCancel={hasConnections ? cancelConnectDialog : undefined}
            onOk={(settings, captchaToken, display) => connect(settings, captchaToken, display)}
          />
        </ModalWindow>
      }

      {showReconnectModal && reconnectedSettings?.connectionId &&
        <ModalWindow name="Reconnect to the server" title="Reconnect to the server"
          canClose={!isConnecting} onClose={cancelConnectDialog}>
          <ConnectToServer
            initialConnection={reconnectedSettings}
            error={error}
            isConnecting={isConnecting}
            captchaRequired={captchaRequired}
            onCancel={cancelConnectDialog}
            // The display is ignored: a reconnect keeps the connection's name and color.
            onOk={(settings, captchaToken) => reconnect(reconnectedSettings.connectionId, settings, captchaToken)}
          />
        </ModalWindow>
      }

      <div className="flex h-screen w-screen flex-col overflow-hidden bg-canvas text-fg">
        {/* The first Tab stop: past the top bar and the tree, straight to the editor and results. */}
        <a
          href="#main-content"
          // preventDefault: no #main-content in the address; the router would see a location change.
          onClick={e => { e.preventDefault(); document.getElementById('main-content')?.focus(); }}
          className="sr-only focus:not-sr-only focus:fixed focus:left-2 focus:top-2 focus:z-[70] focus:rounded focus:bg-canvas focus:px-3 focus:py-2 focus:shadow-lg focus:outline-2 focus:outline-accent"
        >
          Skip to the query area
        </a>
        <TopBar tools={<><QueryHistoryButton /><SavedQueriesButton /></>} />
        <ExpiredConnectionsBanner />
        {/* The row is pinned to the available height (minmax(0, 1fr)). An implicit auto row grows to fit a long tree,
            so the sidebar was clipped here instead of scrolling inside NavBar. */}
        <div className="grid min-h-0 flex-1 grid-cols-[max-content_auto] grid-rows-[minmax(0,1fr)] overflow-hidden">
          <VerticalSidebar>
            <NavBar />
          </VerticalSidebar>
          <main id="main-content" tabIndex={-1} className="h-full min-h-0 overflow-hidden outline-none">
            <h1 className="sr-only">MDB Navigator</h1>
            <Mainbar />
          </main>
        </div>
      </div>
      {/* Last in the page, so the toasts (they take focus) come after the skip link and the rest in Tab order. */}
      <section aria-label="Notifications">
        <ToastContainer position='bottom-right' hideProgressBar theme='colored' />
      </section>
    </div>
  );
}

export default App;