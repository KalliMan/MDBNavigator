using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using Oracle.ManagedDataAccess.Client;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace MDBNavigator.Providers.Oracle
{
    // A table opened by OracleTransferReader: one read-only transaction, in which the one SELECT sees the same moment as the definition.
    internal sealed class OracleTransferSource : ITableTransferSource
    {
        // As on the other servers.
        internal const int MaxRowChars = 32 * 1024 * 1024;

        private readonly OracleClient _client;
        private readonly OracleGuardedTransaction _transaction;
        private readonly string _from;
        private readonly IReadOnlyList<OracleSourceColumn> _columns;
        private bool _isRead;

        // from: the table as it is written in SQL.
        internal OracleTransferSource(OracleClient client, OracleGuardedTransaction transaction, string from, IReadOnlyList<OracleSourceColumn> columns, SharedTable table)
        {
            _client = client;
            _transaction = transaction;
            _from = from;
            _columns = columns;
            Table = table;
        }

        public SharedTable Table { get; }

        public IReadOnlyList<TransferRemark> RowRemarks => [];

        // Not an iterator itself, so that a wrong call fails here and not at the first row.
        public IAsyncEnumerable<string?[]> ReadRows(IReadOnlyList<SharedColumn> columns, CancellationToken ct = default)
        {
            var reads = columns.Select(column => _columns.FirstOrDefault(read => ReferenceEquals(read.Shared, column))).OfType<OracleSourceColumn>().ToList();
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

        private async IAsyncEnumerable<string?[]> RowsAsync(IReadOnlyList<SharedColumn> columns, List<OracleSourceColumn> reads, [EnumeratorCancellation] CancellationToken ct)
        {
            var command = _transaction.Command(Select(_from, reads, _client.Session), []);
            command.InitialLOBFetchSize = OracleCopyReader.LobPrefetch;
            command.InitialLONGFetchSize = -1;
            command.FetchSize = OracleCopyReader.FetchBytes;
            await using var reading = await OracleTransferReader.FromSourceAsync(() => _transaction.OpenAsync(command, ct));
            var number = 0L;
            for (var isLast = false; !isLast;)
            {
                (var rows, isLast, var failure) = await OracleTransferReader.FromSourceAsync(() => reading.ReadAsync((running, reader) => Next(running, reader, columns, reads, ref number)));
                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    yield return row;
                }
                // After the rows before it: the writing half may find something wrong with one of those, and the first problem is the one to report.
                if (failure is not null)
                {
                    throw failure;
                }
            }
            ct.ThrowIfCancellationRequested();
        }

        // The columns, and after them the server's hash of each text that the app can check.
        internal static string Select(string from, IReadOnlyList<OracleSourceColumn> reads, OracleSession session)
            => $"SELECT {string.Join(", ", reads.Select(read => read.Select).Concat(reads.Where(read => IsHashed(read, session)).Select(read => $"STANDARD_HASH({read.Source.Written}, 'SHA256')")))} FROM {from}";

        private static bool IsHashed(OracleSourceColumn read, OracleSession session) => OracleTableCopySql.IsHashed(read.Source, session);

        // A piece of the rows, in one call to the driver. Failure: why the row after them can't be copied. As an exception it would take them with it.
        private (List<string?[]> Rows, bool IsLast, Exception? Failure) Next(OracleRunningStatement running, OracleDataReader reader, IReadOnlyList<SharedColumn> columns, List<OracleSourceColumn> reads, ref long number)
        {
            var rows = new List<string?[]>();
            for (long chars = 0; rows.Count < OracleRowWriter.MaxRows && chars < OracleRowWriter.MaxBytes;)
            {
                if (running.IsStopping || !reader.Read())
                {
                    return (rows, true, null);
                }
                number++;
                var (row, size, failure) = Row(reader, columns, reads, number);
                if (failure is not null)
                {
                    return (rows, true, failure);
                }
                rows.Add(row);
                chars += size;
            }
            return (rows, false, null);
        }

        private (string?[] Row, long Chars, Exception? Failure) Row(OracleDataReader reader, IReadOnlyList<SharedColumn> columns, List<OracleSourceColumn> reads, long number)
        {
            var row = new string?[reads.Count];
            var chars = 0L;
            var hash = reads.Count;
            (int Column, string Problem)? refused = null;
            // To the end also after a problem: the message names the row by its key, which can come later.
            for (var i = 0; i < row.Length; i++)
            {
                string? problem = null;
                var isHashed = IsHashed(reads[i], _client.Session);
                var stored = isHashed && !reader.IsDBNull(hash) ? reader.GetOracleBinary(hash).Value : null;
                hash += isHashed ? 1 : 0;
                if (reader.IsDBNull(i))
                {
                    // A text that a policy hides is NULL, and its hash isn't that of a NULL.
                    if (isHashed && !OracleTableCopySql.IsAsStored(null, stored, reads[i].Source.Edit.IsNational, _client.Session))
                    {
                        problem = OracleSourceValues.NotAsStored;
                    }
                }
                else
                {
                    (row[i], problem) = OracleSourceValues.Read(reader, i, reads[i], stored, MaxRowChars - chars, _client.Session);
                    chars += row[i]?.Length ?? 0;
                    if (row[i] is null || chars > MaxRowChars)
                    {
                        return (row, 0, new InvalidScriptException(string.Create(CultureInfo.InvariantCulture,
                            $"Row {number} is too long: as text it has more than {MaxRowChars:N0} characters, the most that a copy to another database type takes in a row (binary data has two a byte).")));
                    }
                }
                if (problem is not null)
                {
                    refused ??= (i, problem);
                }
            }
            return (row, chars, refused is { } first ? new TransferValueException(Table, columns, row, number, first.Column, first.Problem) : null);
        }

        public async ValueTask DisposeAsync() => await OracleTransferReader.EndAsync(_client, _transaction);
    }
}
