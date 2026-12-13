import Button from '../../ui/common/Button';
import { ButtonType } from '../../ui/common/ButtonType.enum';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';

// One calm place for "the server no longer has this connection" (it restarted, or the connection sat unused), instead
// of an error toast for every click. Nothing when no connection is expired. It never opens the reconnect dialog by
// itself: the user may be in the middle of typing.
export default function ExpiredConnectionsBanner() {
  const { databaseServerConnections, promptReconnectWithSettings, disconnect } = useDatabaseServerConnectContext();
  const expired = databaseServerConnections.filter(conn => conn.expired && conn.connectedResult);
  if (expired.length === 0) {
    return null;
  }

  return (
    // A labelled section is a landmark, so the banner is not content outside every landmark. aria-live replaces the
    // old role="status", which would have turned the section back into a plain live region (no landmark).
    <section aria-label="Expired connections" aria-live="polite" className="flex-none border-b border-warning/30 bg-warning/10">
      {expired.map(conn => {
        const connectionId = conn.connectedResult!.connectionId;
        return (
          <div key={connectionId} className="flex items-center gap-2 px-3 py-1">
            <span className="inline-block size-2.5 flex-none rounded-[2px]" style={{ backgroundColor: conn.color }} />
            {conn.autoReconnecting
              ? <span className="truncate">Reconnecting to <strong>{conn.name}</strong>…</span>
              : <>
                  <span className="truncate">
                    The server no longer has the connection to <strong>{conn.name}</strong> (it restarted, or the connection was unused for too long).
                  </span>
                  <Button type={ButtonType.secondary} onClick={() => promptReconnectWithSettings(connectionId)}>Reconnect</Button>
                  <Button type={ButtonType.secondary} onClick={() => void disconnect(connectionId)}>Disconnect</Button>
                </>}
          </div>
        );
      })}
    </section>
  );
}
