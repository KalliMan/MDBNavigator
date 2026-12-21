namespace MDBNavigator.Providers.Abstractions.Activity
{
    // The server's client sessions, without the one that asks, and what keeps the others hidden, if anything does.
    public class ServerSessions
    {
        public required IReadOnlyList<ServerSession> Sessions { get; init; }
        // The permission the connection's user needs to see other users' sessions; null when it has it. Only for a server that
        // hides them without a word: SQL Server shows a login without VIEW SERVER STATE nothing but its own session, so an
        // empty list would look like an idle server; MySQL and MariaDB show a user without PROCESS only their own sessions.
        // PostgreSQL lists every session and hides only the query text.
        public string? MissingPermission { get; init; }
    }
}
