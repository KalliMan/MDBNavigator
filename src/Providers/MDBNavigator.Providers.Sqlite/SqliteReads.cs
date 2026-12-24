using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    internal static class SqliteReads
    {
        // Runs reads of the file's catalog. The driver has no real async and ignores a CancellationToken, so the work runs on the
        // request's own thread, and an abandoned request ends it with SQLite's interrupt, which may come from any thread.
        // Only for the catalog: a user's SQL and a table's rows get a thread of their own (docs/specs/sqlite.md, decision 14).
        internal static Task<T> Run<T>(SqliteConnection connection, Func<SqliteConnection, T> read, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            // Disposed here, before the caller can close the connection. Disposing waits for a callback that is running, so
            // SQLite never gets an interrupt for a connection that is gone.
            using var stop = ct.Register(() => raw.sqlite3_interrupt(connection.Handle));
            try
            {
                return Task.FromResult(read(connection));
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == raw.SQLITE_INTERRUPT && ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ex.Message, ex, ct);
            }
            catch (SqliteException ex)
            {
                throw SqliteFileException.From(ex);
            }
        }
    }
}
