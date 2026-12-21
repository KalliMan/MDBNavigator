using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.Abstractions
{
    // What the server is doing: sessions, locks, table sizes, and the two ways to stop a session. Everything is done as
    // the connection's own database user, so the server decides what is visible and allowed.
    public interface IActivityReader
    {
        Task<ServerSessions> GetSessions(CancellationToken ct = default);
        Task<ServerLocks> GetLocks(CancellationToken ct = default);
        // Of the database the client is connected to, largest first. Tables locked exclusively by another session are
        // not listed (see TableSizes.LockedTables). A lock wait of more than 3 seconds is a database error.
        Task<TableSizes> GetTableSizes(CancellationToken ct = default);
        // False when the session had already gone. A database error when the user may not do it. sessionKey: as for
        // TerminateSession.
        Task<bool> CancelQuery(int pid, string? sessionKey, CancellationToken ct = default);
        // sessionKey: the session's SessionKey from the list. A server that has one ends the session only when it is still the
        // same, requires it (ArgumentException), and answers false for another session under the same id.
        Task<bool> TerminateSession(int pid, string? sessionKey, CancellationToken ct = default);
    }
}
