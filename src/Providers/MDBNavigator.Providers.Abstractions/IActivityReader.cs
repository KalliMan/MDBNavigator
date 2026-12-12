using MDBNavigator.Providers.Abstractions.Activity;

namespace MDBNavigator.Providers.Abstractions
{
    // What the server is doing: sessions, locks, table sizes, and the two ways to stop a session. Everything is done as
    // the connection's own database user, so the server decides what is visible and allowed.
    public interface IActivityReader
    {
        Task<IReadOnlyList<ServerSession>> GetSessions(CancellationToken ct = default);
        Task<IReadOnlyList<ServerLock>> GetLocks(CancellationToken ct = default);
        // Of the database the client is connected to, largest first.
        Task<IReadOnlyList<TableSize>> GetTableSizes(CancellationToken ct = default);
        // False when the session had already gone. A database error when the user may not do it.
        Task<bool> CancelQuery(int pid, CancellationToken ct = default);
        Task<bool> TerminateSession(int pid, CancellationToken ct = default);
    }
}
