using MDBNavigator.Providers.Abstractions;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // A read of one file that SQLite may need any amount of memory and time for, as a virtual table's columns. On a SqliteWork, like a query, and
    // the request waits only for a while: for a place too. When the time is up, the thread keeps its place until SQLite's last call is over.
    internal sealed record SqliteWorkReads(SqliteWorkPlaces Places, SqliteFolder Folder, string Database)
    {
        internal const string NoPlace = "The columns of a virtual table are read like a query, and all of this server's places for SQLite queries are taken (Sqlite:MaxConcurrentQueries). "
            + "Try again in a moment.";

        internal const string TooSlow = "SQLite needs too long to work out this table's columns, so nobody waits for them any more.";

        internal const string TooLarge = "SQLite needs too much memory to work out this table's columns.";

        // From the request to the answer. Another value only in a test.
        internal TimeSpan Time { get; init; } = SqliteReads.Limit;

        internal async Task<T> RunAsync<T>(Func<SqliteWork, T> read, CancellationToken ct)
        {
            using var ends = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ends.CancelAfter(Time);
            T result = default!;
            SqliteWork work;
            try
            {
                work = await SqliteWork.StartAsync(Places, Folder, Database, own => result = read(own), null, ends.Token);
            }
            catch (Exception ex) when (ex is SqliteNoPlaceException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                throw new SqliteFileException(NoPlace, raw.SQLITE_ERROR);
            }
            try
            {
                await work.Done.WaitAsync(ends.Token);
                return result;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new SqliteFileException(TooSlow, raw.SQLITE_ERROR);
            }
            // SqliteVirtualTable.SwitchOff.
            catch (SqliteFileException ex) when (ex.Message.StartsWith("access to view ", StringComparison.Ordinal))
            {
                throw new SqliteFileException(SqliteVirtualTable.Refusal, raw.SQLITE_ERROR);
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_NOMEM)
            {
                throw new SqliteFileException(TooLarge, raw.SQLITE_NOMEM);
            }
            finally
            {
                if (!work.Done.IsCompleted)
                {
                    work.Stop();
                }
            }
        }

        // The rows of a query about one virtual table, ?1.
        internal Task<List<T>> RowsAsync<T>(string sql, string table, Func<sqlite3_stmt, T> row, CancellationToken ct) => RunAsync(work =>
        {
            SqliteVirtualTable.SwitchOff(work.Database);
            var rows = new List<T>();
            using var statement = work.Prepare(System.Text.Encoding.UTF8.GetBytes(sql), 0, out _);
            work.Must(raw.sqlite3_bind_text(statement, 1, table));
            int result;
            while ((result = raw.sqlite3_step(statement)) == raw.SQLITE_ROW)
            {
                work.Stopping.ThrowIfCancellationRequested();
                rows.Add(row(statement));
            }
            work.Must(result);
            return rows;
        }, ct);
    }
}
