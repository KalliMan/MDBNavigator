using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Npgsql;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // A PostgreSQL table opened by PostgresTransferReader: nobody can change its definition, and the transaction's snapshot is taken.
    internal sealed class PostgresTransferSource : ITableTransferSource
    {
        // How long the server may take to end the COPY when it is asked to, before the connection is given up.
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);

        private const int ReaderBufferBytes = 64 * 1024;

        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;
        private readonly IReadOnlySet<string> _charColumns;
        private bool _isRead;

        // charColumns: the names of the char(n) columns, which a SharedColumn doesn't tell apart.
        public PostgresTransferSource(NpgsqlConnection connection, NpgsqlTransaction transaction, SharedTable table, IReadOnlySet<string> charColumns)
        {
            _connection = connection;
            _transaction = transaction;
            _charColumns = charColumns;
            Table = table;
        }

        public SharedTable Table { get; }

        // With the snapshot and the lock there is nothing that only the rows could tell.
        public IReadOnlyList<TransferRemark> RowRemarks => [];

        // Not an iterator itself, so that a wrong call fails here and not at the first row.
        public IAsyncEnumerable<string?[]> ReadRows(IReadOnlyList<SharedColumn> columns, CancellationToken ct = default)
        {
            if (columns.Count == 0 || columns.Any(column => !Table.Columns.Contains(column)))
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
            var sql = PostgresTableCopySql.CopyOut(Table.Schema, Table.Name, columns.Select(column => column.Name).ToList());
            // The server answers a COPY only with its first rows, and Npgsql gives that wait the connection's command timeout: it has
            // no time limit of its own for the start of a COPY. So a query without a limit, which the user can stop, first waits for
            // the first row that the login can see. The pages it passed are in memory then, and the COPY's first rows come quickly.
            await FromServerAsync(() => WaitForFirstRowAsync(ct), ct);
            // A stop from here to the first rows breaks the connection: there is nothing to cancel yet.
            var export = await FromServerAsync(() => StartAsync(sql, ct), ct);
            // The server waits while the target writes, and a big table takes as long as it takes. The user has Stop.
            export.Timeout = Timeout.Infinite;

            // Stop asks the server to end the COPY: the read that waits for it fails then, and the connection stays in order. A token
            // given to Npgsql's read would break the connection and leave the server at work. giveUp does that, for a server that
            // doesn't answer any more.
            using var giveUp = new CancellationTokenSource();
            Task? cancelling = null;
            var stop = ct.Register(() =>
            {
                giveUp.CancelAfter(Patience);
                cancelling = CancelAsync(export);
            });
            var isDone = false;
            try
            {
                // Not export itself: it is a StreamReader too, but a derived one, and for those .NET ignores the token.
                using var reader = new StreamReader(export.BaseStream, new UTF8Encoding(false), false, ReaderBufferBytes, leaveOpen: true);
                var text = new PostgresCopyText(reader, columns.Select(FormOf).ToList());
                while (await FromServerAsync(() => text.NextAsync(giveUp.Token), ct) is { } row)
                {
                    // Rows that are here already would come for a while after a stop.
                    ct.ThrowIfCancellationRequested();
                    ToShared(row, columns, text.Rows);
                    yield return row;
                }
                isDone = true;
            }
            finally
            {
                // First: it waits for a stop that is being handled, so that cancelling is set and its request is awaited.
                await stop.DisposeAsync();
                await EndAsync(export, isDone, cancelling);
            }
        }

        private async ValueTask<bool> WaitForFirstRowAsync(CancellationToken ct)
        {
            var sql = $"select from {PostgresTableCopySql.QualifiedName(Table.Schema, Table.Name)} limit 1";
            await using var command = new NpgsqlCommand(sql, _connection, _transaction) { CommandTimeout = 0 };
            await command.ExecuteNonQueryAsync(ct);
            return true;
        }

        // A row-level security policy that is slow for every row delays the COPY as much as the query before it.
        private async ValueTask<NpgsqlCopyTextReader> StartAsync(string sql, CancellationToken ct)
        {
            try
            {
                return await _connection.BeginTextExportAsync(sql, ct);
            }
            catch (NpgsqlException ex) when (ex.InnerException is TimeoutException && !ct.IsCancellationRequested)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                    $"The source server took more than {_connection.CommandTimeout} seconds to send the first rows, so the copy was given up. A row-level security policy that is slow for every row can cause that."), ex);
            }
        }

        private PostgresCopyForm FormOf(SharedColumn column) => column.Type.Kind switch
        {
            SharedTypeKind.Boolean => PostgresCopyForm.Boolean,
            SharedTypeKind.Binary => PostgresCopyForm.Binary,
            SharedTypeKind.Instant => PostgresCopyForm.Instant,
            SharedTypeKind.Text when _charColumns.Contains(column.Name) => PostgresCopyForm.Char,
            _ => PostgresCopyForm.Plain
        };

        // Every value goes through SharedValue.Read, also where PostgreSQL's text is the shared form already: it costs about a
        // second for a million rows, and then nothing else can come out of here.
        private void ToShared(string?[] row, IReadOnlyList<SharedColumn> columns, long number)
        {
            (int Column, string Problem)? refused = null;
            // To the end also after a problem: the message names the row by its key, which can come later.
            for (var i = 0; i < row.Length; i++)
            {
                if (row[i] is not { } text)
                {
                    continue;
                }
                var (value, problem) = SharedValue.Read(columns[i].Type, text);
                if (problem is null)
                {
                    row[i] = value;
                }
                else
                {
                    refused ??= (i, problem);
                }
            }
            if (refused is { } first)
            {
                throw new TransferValueException(Table, columns, row, number, first.Column, first.Problem);
            }
        }

        // The driver's text doesn't say which of the two connections broke. An error of the statement itself (no right to read, a
        // statement_timeout) is the server's own refusal and goes on as it is.
        private static async ValueTask<T> FromServerAsync<T>(Func<ValueTask<T>> read, CancellationToken ct)
        {
            try
            {
                return await read();
            }
            // Whatever comes after a stop comes from it.
            catch (Exception ex) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException("The copy was stopped.", ex, ct);
            }
            catch (Exception ex) when (ex is IOException or NpgsqlException and not PostgresException { InvariantSeverity: "ERROR" })
            {
                throw new InvalidScriptException("The connection to the source server broke during the copy.", ex);
            }
        }

        // Asks the server, over a connection of its own, to end the COPY. On another thread: Npgsql does it without await, and who
        // stops shouldn't wait for it.
        private static Task CancelAsync(NpgsqlCopyTextReader export) => Task.Run(() =>
        {
            // The COPY may be ending by itself at this moment.
            try { export.Cancel(); } catch { }
        });

        // Not read to the end, the COPY is cancelled first: disposing would read the rest of the table.
        private static async Task EndAsync(NpgsqlCopyTextReader export, bool isDone, Task? cancelling)
        {
            try
            {
                // Before anything else is sent: a cancel that arrives late would hit that.
                if (cancelling is not null)
                {
                    await cancelling;
                }
                if (!isDone)
                {
                    // Throws when the COPY has ended with an error, and does nothing the second time.
                    await Task.Run(export.Cancel);
                    export.Timeout = (int)Patience.TotalMilliseconds;
                }
                export.Dispose();
            }
            catch (ObjectDisposedException)
            {
                // Nothing is left of it.
            }
        }

        public async ValueTask DisposeAsync() => await PostgresTransferReader.EndAsync(_transaction);
    }
}
