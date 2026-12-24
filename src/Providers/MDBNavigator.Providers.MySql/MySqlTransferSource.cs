using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MySqlConnector;
using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // A table of MySQL or MariaDB opened by MySqlTransferReader: its definition is held, and the one SELECT sees one moment.
    internal sealed class MySqlTransferSource : ITableTransferSource
    {
        // As on the other servers. The driver has a whole row in memory before the app sees it.
        internal const int MaxRowChars = 32 * 1024 * 1024;

        private readonly MySqlClient _client;
        private readonly MySqlSourceSession _session;
        private readonly MySqlSourceDefinition _definition;
        private bool _isRead;

        public MySqlTransferSource(MySqlClient client, MySqlSourceSession session, MySqlSourceDefinition definition)
        {
            _client = client;
            _session = session;
            _definition = definition;
        }

        public SharedTable Table => _definition.Table;

        // The review says beforehand what a storage engine can't do.
        public IReadOnlyList<TransferRemark> RowRemarks => [];

        // Not an iterator itself, so that a wrong call fails here and not at the first row.
        public IAsyncEnumerable<string?[]> ReadRows(IReadOnlyList<SharedColumn> columns, CancellationToken ct = default)
        {
            var reads = columns.Select(column => _definition.Columns.FirstOrDefault(read => ReferenceEquals(read.Shared, column))).OfType<MySqlSourceColumn>().ToList();
            if (columns.Count == 0 || reads.Count != columns.Count)
            {
                throw new ArgumentException("The columns must be some of the table's.", nameof(columns));
            }
            if (_isRead)
            {
                throw new InvalidOperationException("The rows can be read once.");
            }
            _isRead = true;
            return RowsAsync(columns, reads, ct);
        }

        private async IAsyncEnumerable<string?[]> RowsAsync(IReadOnlyList<SharedColumn> columns, List<MySqlSourceColumn> reads, [EnumeratorCancellation] CancellationToken ct)
        {
            await using var stop = new MySqlSourceStop(_client, ct);
            await FromServerAsync(async () =>
            {
                // Every text as the bytes that the table has. As text, the driver would put U+FFFD in the place of bytes that are none.
                await _session.ExecuteAsync("SET SESSION character_set_results = binary", stop);
                return true;
            }, ct);
            // No time limit: a big table takes as long as it takes, and the user has Stop.
            await using var command = new MySqlCommand(Select(Table.Name, reads), _client.Connection) { CommandTimeout = 0 };
            var reader = await FromServerAsync(() => stop.WaitAsync(command.ExecuteReaderAsync(stop.Token)), ct);
            await using var cancelling = stop.CancelOnStop(command);
            var isDone = false;
            try
            {
                var number = 0L;
                while (await FromServerAsync(() => stop.WaitAsync(reader.ReadAsync(CancellationToken.None)), ct))
                {
                    // Rows that are here already would come for a while after a stop.
                    ct.ThrowIfCancellationRequested();
                    yield return Row(reader, columns, reads, ++number);
                }
                isDone = true;
            }
            finally
            {
                await CloseAsync(command, reader, isDone);
            }
        }

        // Each column, then each check, then the size of the values without a small limit. When that is more than a row may have, they and
        // their checks are NULL, so that nobody has to hold them.
        internal static string Select(string table, IReadOnlyList<MySqlSourceColumn> reads)
        {
            var sizes = reads.Where(read => read.Size is not null).Select(read => $"COALESCE({read.Size}, 0)").ToList();
            var size = sizes.Count == 0 ? "0" : string.Join(" + ", sizes);
            string Limited(MySqlSourceColumn read, string value) => read.Size is null ? value
                : string.Create(CultureInfo.InvariantCulture, $"IF({size} <= {MaxRowChars}, {value}, NULL)");
            var values = reads.Select(read => Limited(read, read.Select))
                .Concat(reads.Where(read => read.Check is not null).Select(read => Limited(read, read.Check!)))
                .Append(size);
            return $"SELECT {string.Join(", ", values)} FROM {Quote(table)}";
        }

        private string?[] Row(MySqlDataReader reader, IReadOnlyList<SharedColumn> columns, List<MySqlSourceColumn> reads, long number)
        {
            var chars = reader.GetInt64(reader.FieldCount - 1);
            var row = new string?[reads.Count];
            (int Column, string Problem)? refused = null;
            var checks = reads.Count;
            // To the end also after a problem: the message names the row by its key, which can come later.
            for (var i = 0; i < row.Length && chars <= MaxRowChars; i++)
            {
                var check = reads[i].Check is null ? null : reader.GetValue(checks++);
                var hasText = !reader.IsDBNull(i);
                // NULL is the column's own only when its check is NULL too, or when it has none and may be NULL. Any other is a value that
                // the server didn't give, and must not arrive as NULL.
                if (!hasText && (reads[i].Check is null ? columns[i].IsNullable : check is DBNull))
                {
                    continue;
                }
                if (hasText && reads[i].Form == MySqlSourceForm.Double)
                {
                    row[i] = columns[i].Type.Kind == SharedTypeKind.Float32 ? SharedValue.FromSingle((float)reader.GetDouble(i)) : SharedValue.FromDouble(reader.GetDouble(i));
                    continue;
                }
                var bytes = reader.GetValue(i) switch
                {
                    DBNull => null,
                    byte[] value => value,
                    // MySQL's json, whatever character_set_results is.
                    string text => Encoding.UTF8.GetBytes(text),
                    var other => throw new InvalidOperationException($"The driver gave a {other.GetType().Name} for the column {columns[i].Name}.")
                };
                if (reads[i].Form == MySqlSourceForm.Json && bytes is { Length: 0 })
                {
                    // MySQL writes the text of a json when it is asked for, and gives an empty one, with only a warning, when that is
                    // longer than max_allowed_packet.
                    throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                        $"Row {number} is too long: the text of the json in column {columns[i].Name} has more bytes than the source server's max_allowed_packet."));
                }
                var (textOf, problem, shown) = MySqlSourceValues.Read(reads[i], bytes, check);
                row[i] = textOf ?? shown;
                if (problem is not null)
                {
                    refused ??= (i, problem);
                }
            }
            if (chars > MaxRowChars || row.Sum(value => (long)(value?.Length ?? 0)) > MaxRowChars)
            {
                throw new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                    $"Row {number} is too long: as text it has more than {MaxRowChars:N0} characters, the most that a copy to another database type takes in a row (binary data has two a byte)."));
            }
            return refused is not { } first ? row : throw new TransferValueException(Table, columns, row, number, first.Column, first.Problem);
        }

        // Not read to the end, the SELECT is ended first: disposing the reader reads the rest of the table.
        private async Task CloseAsync(MySqlCommand command, MySqlDataReader reader, bool isDone)
        {
            // A read that didn't end in time still has the reader.
            if (_client.IsBusy)
            {
                return;
            }
            async Task EndAsync()
            {
                try
                {
                    if (!isDone)
                    {
                        // KILL QUERY over a second connection.
                        await MySqlSourceStop.OnOwnThread(command.Cancel);
                    }
                    await reader.DisposeAsync();
                }
                catch (Exception)
                {
                    // What went wrong first is what the user learns.
                }
            }
            // On another thread, also when all rows are read. When a cancel is under way, the driver asks the server something before the
            // reader is closed, and waits for the answer on the thread that closes it, without a time limit. With a silent server that
            // would hold this method for ever, before it comes to its own limit.
            var closing = Task.Run(EndAsync);
            if (await Task.WhenAny(closing, Task.Delay(MySqlSourceStop.Patience)) != closing)
            {
                _client.DisposeAfter(closing);
            }
        }

        // The driver's text doesn't say which of the two connections broke. An error of the statement itself is the server's own refusal
        // and goes on as it is.
        private async ValueTask<T> FromServerAsync<T>(Func<ValueTask<T>> call, CancellationToken ct)
        {
            try
            {
                return await call();
            }
            // Whatever comes after a stop comes from it.
            catch (Exception ex) when (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException("The copy was stopped.", ex, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && (MySqlConnectionLostException.IsLost(ex) || _client.Connection.State != ConnectionState.Open))
            {
                throw new InvalidScriptException("The connection to the source server broke during the copy.", ex);
            }
        }

        public async ValueTask DisposeAsync() => await _session.EndAsync();
    }
}
