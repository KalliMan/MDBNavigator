// The API layer and the query tabs report here; the connect context listens. A module and not a context, because
// the axios interceptor lives outside React.
type Handler = (connectionId: string) => void;
let handler: Handler | null = null;

// The code the server sends when it no longer has a connection (an error answer, or CommandFinished.errorCode).
export const NOT_CONNECTED_CODE = 'NotConnected';

export function setNotConnectedHandler(next: Handler | null) {
  handler = next;
}

export function reportNotConnected(connectionId: string) {
  handler?.(connectionId);
}
