namespace MDBNavigator.Connections.Contracts
{
    public class NotConnectedException : Exception
    {
        // What the error answer and CommandFinished carry as their code.
        public const string Code = "NotConnected";

        public NotConnectedException(string message, string? connectionId = null) : base(message)
        {
            ConnectionId = connectionId;
        }

        // The connection the server no longer knows; the browser offers to reconnect it.
        public string? ConnectionId { get; }
    }
}
