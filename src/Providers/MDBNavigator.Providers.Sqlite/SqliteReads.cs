using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    internal static class SqliteReads
    {
        // The slowest read of an ordinary file takes well under a second. A file can be made to need far more, and the request's thread
        // is held meanwhile.
        internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

        private const int StepsBetweenChecks = 100;

        // Kept in a static field: SQLite calls it for as long as a connection lives, and the garbage collector must not take it.
        // It must not throw: SQLite calls it from native code.
        private static readonly delegate_progress Check = watch => ((Watch)watch).MustStop ? 1 : 0;

        // Asked by SQLite, so it also ends a statement that begins after the time is up or the request is gone, where an interrupt
        // would have come between two statements and been forgotten.
        private sealed record Watch(long Ends, CancellationToken Token)
        {
            public bool TimeIsUp => Environment.TickCount64 >= Ends;
            public bool MustStop => TimeIsUp || Token.IsCancellationRequested;
        }

        // Runs reads of the file's catalog. The driver has no real async and ignores a CancellationToken, so the work runs on the
        // request's own thread, and an abandoned request ends it with SQLite's interrupt, which may come from any thread. A read that
        // takes too long is ended too (Limit). A wait for a file that another program has locked counts towards it, so the message
        // names both.
        // Only for the catalog: a user's SQL and a table's rows get a thread of their own (docs/specs/sqlite.md, decision 14).
        // limit: another one than the usual only in a test.
        internal static Task<T> Run<T>(SqliteConnection connection, Func<SqliteConnection, T> read, CancellationToken ct, TimeSpan? limit = null)
        {
            ct.ThrowIfCancellationRequested();
            var time = limit ?? Limit;
            var watch = new Watch(Environment.TickCount64 + (long)time.TotalMilliseconds, ct);
            raw.sqlite3_progress_handler(connection.Handle, StepsBetweenChecks, Check, watch);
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
            catch (SqliteException ex) when (ex.SqliteErrorCode == raw.SQLITE_INTERRUPT && watch.TimeIsUp)
            {
                throw new SqliteFileException($"Reading the file's tables took longer than {time.TotalSeconds:0.#} seconds (reading, or waiting for a program that has the file locked), so it was stopped.", raw.SQLITE_INTERRUPT);
            }
            catch (SqliteException ex)
            {
                throw SqliteFileException.From(ex);
            }
            finally
            {
                raw.sqlite3_progress_handler(connection.Handle, 0, null, null);
            }
        }
    }
}
