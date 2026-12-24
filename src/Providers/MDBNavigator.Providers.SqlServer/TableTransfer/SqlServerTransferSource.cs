using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.SqlServer
{
    // A SQL Server table opened by SqlServerTransferReader. The rows come from one SELECT.
    internal sealed class SqlServerTransferSource : ITableTransferSource
    {
        // Rows are handed over in pages: a thread for each row would cost more than the row. A page is full at any of these. The
        // time is for a server that is slow with every row: progress goes on, and a stop is seen.
        private const int PageRows = 1000;
        private const long PageChars = 1024 * 1024;
        private static readonly TimeSpan PageTime = TimeSpan.FromMilliseconds(100);

        // The table changed since the snapshot. The others can say the same, also without one (a column or the table is gone, or a
        // column's new type can't become bytes), but a computed column's function has them too.
        private const int ChangedSinceSnapshot = 3961;
        private const int NoSuchColumn = 207;
        private const int NoSuchTable = 208;
        private const int NoSuchConversion = 529;
        private const int CommandTimedOut = -2;

        private readonly SqlServerSourceConnection _connection;
        private readonly SqlServerSourceDefinition _definition;
        private bool _isRead;

        // connection: with the snapshot begun, when the server gives one.
        public SqlServerTransferSource(SqlServerSourceConnection connection, SqlServerSourceDefinition definition)
        {
            _connection = connection;
            _definition = definition;
        }

        public SharedTable Table => _definition.Table;

        public IReadOnlyList<TransferRemark> RowRemarks { get; private set; } = [];

        // Not an iterator itself, so that a wrong call fails here and not at the first row.
        public IAsyncEnumerable<string?[]> ReadRows(IReadOnlyList<SharedColumn> columns, CancellationToken ct = default)
        {
            if (columns.Count == 0 || columns.Any(column => !_definition.Sources.ContainsKey(column)))
            {
                throw new ArgumentException("The columns must be some of the table's.", nameof(columns));
            }
            if (_isRead)
            {
                throw new InvalidOperationException("The rows can be read once.");
            }
            _isRead = true;
            return RowsAsync(columns, ct);
        }

        private async IAsyncEnumerable<string?[]> RowsAsync(IReadOnlyList<SharedColumn> columns, [EnumeratorCancellation] CancellationToken ct)
        {
            var sources = columns.Select(column => _definition.Sources[column]).ToList();
            var select = new RunningSelect(_connection.Connection, Table, columns, sources, ct);
            var isEnded = false;
            // Nothing else can run on the connection before the SELECT has ended, and a stop must not cancel what does. After an error it
            // is ended before the end of the rows, so the second call does nothing.
            async Task EndSelectAsync()
            {
                if (!isEnded)
                {
                    isEnded = true;
                    await _connection.FinishAsync(select.EndAsync);
                }
            }
            try
            {
                while (true)
                {
                    Page page;
                    try
                    {
                        page = await FromServerAsync(select.NextPage, ct);
                    }
                    // A cast: without a snapshot, a column of another type than the catalog had.
                    catch (Exception ex) when (ex is InvalidCastException or SqlException { Number: NoSuchColumn or NoSuchTable or NoSuchConversion })
                    {
                        await EndSelectAsync();
                        if (await IsChangedAfterAllAsync(ct))
                        {
                            throw Changed(ex);
                        }
                        // As it is: the server's own words, or a fault of this app, which has to come into the log as one.
                        throw;
                    }
                    foreach (var row in page.Rows)
                    {
                        // Rows that are here already would come for a while after a stop.
                        ct.ThrowIfCancellationRequested();
                        yield return row;
                    }
                    if (page.IsLast)
                    {
                        break;
                    }
                }
            }
            finally
            {
                await EndSelectAsync();
            }
            ct.ThrowIfCancellationRequested();
            // However long it takes: there are no rows without it.
            await _connection.Work;
            if (!IsWhole(select.Sent, select.Rows))
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                    $"The source server sent {select.Sent?.ToString(CultureInfo.InvariantCulture) ?? "an unknown number of"} rows, but {select.Rows} arrived."));
            }
            await CheckDefinitionAsync(ct);
            // A policy that hides rows can itself be hidden from the login, whatever it may see of the table: a right to the policy is
            // needed. Then only the catalog's count gives it away.
            if (!_definition.HasRowFilter && select.Rows < _definition.CatalogRows)
            {
                RowRemarks = [new TransferRemark(TransferRemarkWeight.Loss, SqlServerTableCopySql.FewerRowsNote(select.Rows, _definition.CatalogRows))];
            }
        }

        // sent: the server's count. SqlClient keeps only the lower half of its 64 bits, so there is nothing to compare for more rows
        // than an int counts.
        internal static bool IsWhole(int? sent, long rows) => rows > int.MaxValue || sent == rows;

        // SQL Server's catalog has no snapshots. With one of the rows, a table that was changed before the SELECT is refused by the
        // server itself (3961), a TRUNCATE included; but not a right or a security policy that was taken away or added, and without a
        // snapshot nothing is. While the SELECT runs nobody can change the table.
        private async Task CheckDefinitionAsync(CancellationToken ct)
        {
            bool isChanged;
            try
            {
                isChanged = await IsChangedAsync(ct);
            }
            catch (SqlException ex) when (ex.Number == CommandTimedOut)
            {
                throw new InvalidScriptException($"The source server didn't answer in time when the definition of table {Table.Schema}.{Table.Name} was checked after its rows. Someone may be changing the table. Try again.", ex);
            }
            catch (Exception ex) when (_connection.IsBroken(ex))
            {
                throw Broken(ex);
            }
            if (isChanged)
            {
                throw Changed(null);
            }
        }

        private async Task<bool> IsChangedAsync(CancellationToken ct)
        {
            try
            {
                return !(await SqlServerSourceDefinition.ReadAsync(_connection, Table.Schema, Table.Name, ct)).IsSame(_definition);
            }
            catch (DatabaseObjectNotFoundException)
            {
                return true;
            }
        }

        // The SELECT failed as it does when somebody changed the table, and has ended. false also when that can't be known: what the
        // server said about the SELECT is true in any case.
        private async Task<bool> IsChangedAfterAllAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!_connection.Work.IsCompleted)
            {
                return false;
            }
            try
            {
                return await IsChangedAsync(ct);
            }
            catch (Exception ex) when (_connection.IsBroken(ex))
            {
                throw Broken(ex);
            }
            catch (SqlException)
            {
                return false;
            }
        }

        private InvalidScriptException Changed(Exception? inner)
            => new($"Someone changed the definition of table {Table.Schema}.{Table.Name} during the copy. Try again.", inner);

        // The driver's text doesn't say which of the two connections broke.
        private static InvalidScriptException Broken(Exception ex) => new("The connection to the source server broke during the copy.", ex);

        // An error of the statement itself (no right to read, a computed column that divides by zero) is the server's own refusal and
        // goes on as it is.
        private async Task<T> FromServerAsync<T>(Func<T> read, CancellationToken ct)
        {
            try
            {
                return await _connection.RunAsync(read, ct);
            }
            catch (SqlException ex) when (ex.Number == ChangedSinceSnapshot)
            {
                throw Changed(ex);
            }
            catch (Exception ex) when (_connection.IsBroken(ex))
            {
                throw Broken(ex);
            }
        }

        public async ValueTask DisposeAsync() => await _connection.EndAsync();

        private sealed record Page(IReadOnlyList<string?[]> Rows, bool IsLast);

        // The SELECT while it runs. NextPage is called on a thread of its own, one call after the other.
        private sealed class RunningSelect
        {
            private readonly SqlCommand _command;
            private readonly SqlServerStopOnCancel _stop;
            private readonly SqlServerSourceValues _values;
            private SqlDataReader? _reader;
            private bool _isDone;

            public RunningSelect(SqlConnection connection, SharedTable table, IReadOnlyList<SharedColumn> columns, IReadOnlyList<SqlServerSourceColumnRow> sources, CancellationToken ct)
            {
                _values = new SqlServerSourceValues(table, columns, sources);
                // No time limit: the server waits while the target writes, and a big table takes as long as it takes. The user has Stop.
                _command = new SqlCommand("SET NOCOUNT OFF; " + SqlServerSourceValues.Select(table, sources), connection) { CommandTimeout = 0 };
                _command.StatementCompleted += (_, e) => Sent = e.RecordCount;
                _stop = new SqlServerStopOnCancel(_command, ct);
            }

            // The rows as the server counted them; null before the end.
            public int? Sent { get; private set; }
            public long Rows => _values.Rows;

            public Page NextPage()
            {
                _reader ??= _command.ExecuteReader(CommandBehavior.SequentialAccess);
                var rows = new List<string?[]>();
                var time = Stopwatch.StartNew();
                for (var chars = 0L; rows.Count < PageRows && chars < PageChars && time.Elapsed < PageTime; )
                {
                    if (_values.Next(_reader) is not { } row)
                    {
                        // An error can still come after the last row.
                        while (_reader.NextResult())
                        {
                        }
                        _isDone = true;
                        return new Page(rows, true);
                    }
                    rows.Add(row);
                    chars += _values.RowChars;
                }
                return new Page(rows, false);
            }

            // page: the last one, which is still being read when the server doesn't answer to a stop.
            public Task EndAsync(Task page) => Task.Run(async () =>
            {
                try
                {
                    await page;
                }
                catch (Exception)
                {
                    // Told to the user already.
                }
                try
                {
                    // Not read to the end, the SELECT is cancelled first: disposing would read the rest of the table.
                    if (!_isDone)
                    {
                        _command.Cancel();
                    }
                    _reader?.Dispose();
                }
                catch (Exception)
                {
                    // The cancel's own error, or the one that ended the rows and is on its way to the user.
                }
                await _stop.DisposeAsync();
                _command.Dispose();
            });
        }
    }
}
