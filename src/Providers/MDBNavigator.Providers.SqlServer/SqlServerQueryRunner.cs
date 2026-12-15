using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Data.Common;
using System.Data.SqlTypes;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace MDBNavigator.Providers.SqlServer
{
    // Runs a script batch by batch (SqlServerScriptSplitter), one command per batch, and streams every result set a batch
    // returns, each with its own number in the run (spec decision 15). Mirrors PostgresQueryRunner; what differs:
    // - Errors up to class 16 arrive as InfoMessage events (FireInfoMessageEventOnUserErrors), not as exceptions from the
    //   reader, so a batch that SQL Server goes on with after an error still streams its later result sets in order.
    //   They are thrown together once the batch has ended (SqlServerBatchException): the run stops after the failing
    //   batch (decision 16). SqlClient still throws an error of class 17 to 19 (RAISERROR 17, 701 out of memory, 1105
    //   a full filegroup) and a timeout; InBatchAsync turns them into the batch's last error, after those before them,
    //   and the batch is not read further. Stop and errors of class 20 and up (the connection is gone) stay as they are.
    // - Messages of class 10 or less (PRINT, RAISERROR up to 10, warnings) go to onNotice as INFO, tagged with the batch
    //   that is running; SQL Server's "The statement has been terminated." goes under the error it follows instead
    //   (OnServerMessage).
    // - At the row limit a cancel ends the whole batch on the server, so SqlServerStatementRules allows it only for a batch
    //   that is one SELECT and nothing else.
    // - A transaction the script leaves open is rolled back here, and the isolation level set back: the pool would keep the
    //   transaction, locks included, until the connection is used again, and the isolation level even then.
    // StreamPlan comes in 2.8i (DatabaseFeature.Plan): until then it refuses before anything reaches the server. It is
    // not an iterator, so QueryExecution's try block catches the exception where it calls it.
    internal sealed class SqlServerQueryRunner : IQueryRunner
    {
        // Values of this size or less are always read whole: numbers, dates, short text. Only big values are cut.
        private const int SmallValueBytes = 1024;

        // A batch is sent when it has batchSize rows or its values reach this many bytes.
        private const int BatchTargetBytes = 1024 * 1024;

        // Characters (or bytes) read at a time from a value that may be cut.
        private const int ChunkSize = 4096;

        // What a value other than text and binary counts toward the row's bytes: about what SQL Server sends for most of
        // them (bigint, float, datetime); none is more than 17 bytes, except a sql_variant holding text.
        private const int FixedValueBytes = 8;

        // EndSession at the end of a run that takes longer gives up, and the connection is taken out of the pool instead
        // (RollBackOpenTransactionAsync).
        private const int RollbackTimeoutSeconds = 5;

        // SSMS's header for a column without a name (select 1).
        internal const string NoColumnName = "(No column name)";

        private readonly SqlConnection _connection;

        public SqlServerQueryRunner(SqlConnection connection)
        {
            _connection = connection;
        }

        public async IAsyncEnumerable<QueryStreamItem> StreamQuery(
            string script,
            int batchSize,
            int? commandTimeoutSeconds = null,
            int? maxRowsPerResultSet = null,
            int? maxRowBytes = null,
            QueryStreamStats? stats = null,
            Action<QueryNotice>? onNotice = null,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            var batches = SqlServerScriptSplitter.Split(script);
            var nextResultSetIndex = 0;

            // The running batch's errors: a new collection for each batch, which also keeps the batch, for the error's place.
            // Filled by SqlClient's thread while it reads; only added to there, never thrown from (it runs inside the read).
            var errors = new SqlServerBatchErrors();
            // The batch that is running: SQL Server's messages are tagged with it, as PostgresQueryRunner tags its notices.
            var runningBatch = 0;
            Action<string>? notice = onNotice is null
                ? null
                : text => onNotice(new QueryNotice(runningBatch, NoticeSeverity, text, Detail: null, Hint: null));
            void OnMessage(object sender, SqlInfoMessageEventArgs e)
            {
                foreach (SqlError error in e.Errors)
                {
                    OnServerMessage(SqlServerBatchError.From(error), errors, notice);
                }
            }

            // Only a batch with a word that changes something can leave a transaction open (BEGIN, SET IMPLICIT_TRANSACTIONS,
            // EXEC of a procedure that begins one); the run starts on a connection the pool has reset, with none open.
            var mayHaveOpenedTransaction = false;

            _connection.FireInfoMessageEventOnUserErrors = true;
            _connection.InfoMessage += OnMessage;
            try
            {
                for (var index = 0; index < batches.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();

                    var batch = batches[index];
                    errors = new SqlServerBatchErrors(batch);
                    runningBatch = index;
                    // The transaction is asked about before the batch, and only for a batch the rules would cancel: while
                    // its reader is open the connection can't run anything else (no MARS).
                    var mayCancel = maxRowsPerResultSet.HasValue
                        && SqlServerStatementRules.CanCancelAtRowLimit(batch, inTransaction: false)
                        && !(mayHaveOpenedTransaction && await TransactionOpenAsync(commandTimeoutSeconds, ct));
                    mayHaveOpenedTransaction |= batch.HasNonReadingWord;

                    yield return new StatementStarted { StatementIndex = index, StatementCount = batches.Count, Line = batch.Line, Offset = batch.Offset };

                    await using var command = new SqlCommand(batch.Text, _connection);
                    if (commandTimeoutSeconds.HasValue)
                    {
                        command.CommandTimeout = commandTimeoutSeconds.Value;
                    }
                    // SqlClient's readers of a long value (TextReader, Stream, GetChars) don't look at the token while they
                    // wait for the rest of it, which can stay in SQL Server's buffer until the next statement is done. So
                    // Stop and the run limits cancel the command itself.
                    await using var stop = ct.Register(() => Cancel(command));

                    var batchClock = Stopwatch.StartNew();
                    long batchRows = 0;
                    var resultSetCount = 0;
                    var recordsAffected = -1;
                    var cancelled = false;
                    var readToEnd = false;
                    SqlDataReader? reader = null;
                    try
                    {
                        reader = await InBatchAsync(command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct), errors, ct);
                        do
                        {
                            if (reader.FieldCount == 0)
                            {
                                continue;
                            }

                            var resultSetIndex = nextResultSetIndex++;
                            resultSetCount++;
                            var schema = reader.GetColumnSchema();
                            var columns = new ColumnInfo[reader.FieldCount];
                            var readers = new ColumnReader[reader.FieldCount];
                            for (var i = 0; i < reader.FieldCount; i++)
                            {
                                var typeName = reader.GetDataTypeName(i);
                                var clrType = reader.GetFieldType(i);
                                var name = reader.GetName(i);
                                columns[i] = new ColumnInfo(name.Length == 0 ? NoColumnName : name, CategoryOf(clrType, typeName), DisplayTypeName(typeName));
                                readers[i] = ColumnReaderFor(clrType, typeName, schema[i].ColumnSize);
                            }

                            var batchRowsList = new List<object?[]>(batchSize);
                            long batchBytes = 0;
                            var batchIndex = 0;
                            var isFirstBatch = true;
                            long resultRows = 0;
                            var limitReached = false;

                            while (await InBatchAsync(reader.ReadAsync(ct), errors, ct))
                            {
                                var (row, rowBytes) = await InBatchAsync(ReadRowAsync(reader, readers, maxRowBytes, ct), errors, ct);
                                batchRowsList.Add(row);
                                batchBytes += rowBytes;
                                resultRows++;
                                batchRows++;
                                if (stats != null) stats.RowCount++;

                                if (maxRowsPerResultSet.HasValue && resultRows >= maxRowsPerResultSet.Value)
                                {
                                    limitReached = await InBatchAsync(reader.ReadAsync(ct), errors, ct);
                                    break;
                                }

                                if (batchRowsList.Count == batchSize || batchBytes >= BatchTargetBytes)
                                {
                                    yield return new QueryBatch
                                    {
                                        StatementIndex = index,
                                        ResultSetIndex = resultSetIndex,
                                        IsFirstBatch = isFirstBatch,
                                        IsLastBatch = false,
                                        BatchIndex = batchIndex,
                                        Columns = isFirstBatch ? columns : null,
                                        Rows = batchRowsList.ToArray()
                                    };
                                    isFirstBatch = false;
                                    batchIndex++;
                                    batchRowsList.Clear();
                                    batchBytes = 0;
                                }
                            }

                            var canCancel = limitReached && mayCancel;
                            yield return new QueryBatch
                            {
                                StatementIndex = index,
                                ResultSetIndex = resultSetIndex,
                                IsFirstBatch = isFirstBatch,
                                IsLastBatch = true,
                                BatchIndex = batchIndex,
                                Columns = isFirstBatch ? columns : null,
                                Rows = batchRowsList.ToArray(),
                                Truncated = limitReached,
                                SkippingRest = limitReached && !canCancel
                            };

                            if (limitReached)
                            {
                                if (stats != null) stats.Truncated = true;
                                if (canCancel)
                                {
                                    await StopReaderAsync(command, reader);
                                    cancelled = true;
                                    break;
                                }
                                while (await InBatchAsync(reader.ReadAsync(ct), errors, ct)) { }
                            }
                        }
                        while (await InBatchAsync(reader.NextResultAsync(ct), errors, ct));

                        if (!cancelled)
                        {
                            recordsAffected = reader.RecordsAffected;
                            if (stats != null && recordsAffected >= 0)
                            {
                                stats.RecordsAffected = Math.Max(stats.RecordsAffected, 0) + recordsAffected;
                            }
                        }
                        await reader.DisposeAsync();
                        readToEnd = true;
                    }
                    finally
                    {
                        if (!readToEnd && reader is { IsClosed: false })
                        {
                            await AbandonReaderAsync(command, reader);
                        }
                    }
                    batchClock.Stop();

                    if (errors.Any)
                    {
                        throw errors.ToException();
                    }

                    yield return new StatementFinished
                    {
                        StatementIndex = index,
                        Line = batch.Line,
                        Offset = batch.Offset,
                        RowCount = batchRows,
                        ResultSetCount = resultSetCount,
                        RecordsAffected = recordsAffected,
                        ElapsedMs = batchClock.ElapsedMilliseconds
                    };
                }
            }
            finally
            {
                _connection.InfoMessage -= OnMessage;
                // Reset before the rollback, not after: with the flag set, an error of class 16 or less in the rollback would
                // come as an event nobody listens to any more, and the rollback would look as if it had worked. Reset, it
                // throws, and RollBackOpenTransactionAsync clears the pool.
                _connection.FireInfoMessageEventOnUserErrors = false;
                await RollBackOpenTransactionAsync();
            }
        }

        public IAsyncEnumerable<QueryStreamItem> StreamPlan(
            string script,
            bool analyze,
            int? commandTimeoutSeconds = null,
            int? maxRowBytes = null,
            CancellationToken ct = default)
            => throw new FeatureNotAvailableException(ServerType.MSSQLServer, DatabaseFeature.Plan);

        private async Task<bool> TransactionOpenAsync(int? commandTimeoutSeconds, CancellationToken ct)
        {
            await using var command = new SqlCommand("SELECT @@TRANCOUNT", _connection);
            if (commandTimeoutSeconds.HasValue)
            {
                command.CommandTimeout = commandTimeoutSeconds.Value;
            }
            return await command.ExecuteScalarAsync(ct) is not int count || count > 0;
        }

        // Puts the session back as the next run expects it. The pool resets most of a session, but only when it uses the
        // connection again, and never the isolation level. NOEXEC and FMTONLY come first: with one of them on, SQL Server
        // answers the rollback with success and doesn't run it.
        private const string EndSession =
            "SET FMTONLY OFF; SET NOEXEC OFF; IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION; SET TRANSACTION ISOLATION LEVEL READ COMMITTED";

        // Runs in every outcome, Stop and the run limits included: a cancelled batch leaves its transaction open too.
        // CancellationToken.None, because the run's token may be cancelled by then. When the connection is no longer
        // open, the server has already ended the session and rolled back.
        private async Task RollBackOpenTransactionAsync()
        {
            if (_connection.State != ConnectionState.Open)
            {
                return;
            }
            try
            {
                await using var command = new SqlCommand(EndSession, _connection)
                {
                    CommandTimeout = RollbackTimeoutSeconds
                };
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch (Exception)
            {
                // The rollback failed or took too long, so the transaction and its locks may still be open. ClearPool marks
                // this connection to be closed instead of pooled when the client disposes it; the server then ends the
                // session and rolls back. (It also closes the pool's idle connections for the same connection string,
                // which only costs their reopening.) Nothing is thrown: the run's own outcome is what the user sees.
                SqlConnection.ClearPool(_connection);
            }
        }

        // Turns an error SqlClient throws while it reads a batch into the batch's error, after the ones the batch raised
        // before it: class 17 to 19, which SqlClient doesn't send as events, and a timeout. Left alone: Stop and the run
        // limits (the token is cancelled; QueryExecution decides by it, decision 14), SqlClient's own cancel error, and
        // class 20 and up, which end the connection.
        private static async Task<T> InBatchAsync<T>(Task<T> operation, SqlServerBatchErrors errors, CancellationToken ct)
        {
            try
            {
                return await operation;
            }
            catch (SqlException ex) when (!ct.IsCancellationRequested && ex.Class < 20 && !SqlServerErrorDescriber.IsCancellation(ex.Errors.Cast<SqlError>().Select(e => (e.Number, e.Class, e.State))))
            {
                throw errors.ToException(ex.Errors.Cast<SqlError>().Select(SqlServerBatchError.From));
            }
        }

        // SQL Server rates a message by a number (class 0 to 10 for these), not by a word like PostgreSQL's NOTICE or
        // WARNING, so every one is INFO (spec, errors and messages).
        internal const string NoticeSeverity = "INFO";

        // Where one message SQL Server sent while a batch ran goes: an error (class 11 and up) to the batch's errors; "The
        // statement has been terminated." under the error it follows, as SSMS shows it; anything else (PRINT, RAISERROR up
        // to 10, warnings such as "Null value is eliminated by an aggregate", "Changed database context to ...", SET
        // STATISTICS IO output) to the Messages tab. Runs inside SqlClient's read: it only adds and queues, never throws.
        internal static void OnServerMessage(SqlServerBatchError message, SqlServerBatchErrors errors, Action<string>? notice)
        {
            if (message.Class >= 11)
            {
                errors.Add(message);
                return;
            }
            if (message.Number == SqlServerBatchErrors.StatementTerminated && errors.TryAddFollowUp(message.Message))
            {
                return;
            }
            notice?.Invoke(message.Message);
        }

        private static void Cancel(SqlCommand command)
        {
            try
            {
                command.Cancel();
            }
            catch (Exception)
            {
                // The batch is over or the connection is gone; an exception here would come out of the token's Cancel.
            }
        }

        private static async Task StopReaderAsync(SqlCommand command, SqlDataReader reader)
        {
            try
            {
                command.Cancel();
                await reader.DisposeAsync();
            }
            catch (SqlException ex) when (SqlServerErrorDescriber.IsCancellation(ex.Errors.Cast<SqlError>().Select(e => (e.Number, e.Class, e.State))))
            {
                // The cancel this method asked for: the result ends here on purpose, and the script goes on.
            }
            catch (OperationCanceledException)
            {
                // The same, as SqlClient reports it when the read was waiting.
            }
        }

        // The batch already failed or was stopped, and that exception is on its way to QueryExecution; this only stops
        // the server from going on with the batch and frees the reader (disposing it alone would read every remaining row).
        private static async Task AbandonReaderAsync(SqlCommand command, SqlDataReader reader)
        {
            try
            {
                command.Cancel();
                await reader.DisposeAsync();
            }
            catch (Exception)
            {
                // Whatever the cancel or the dispose throws must not replace the exception that brought us here.
            }
        }

        // How a column's values are read. SequentialAccess allows one read per value, so the way is chosen per column:
        // - Value: GetFieldValueAsync<object>, then SqlServerCellValue (int, bigint, float, bit, datetime..., rowversion).
        // - Decimal, Money: as SqlDecimal and SqlMoney, since decimal(38) is more than a .NET decimal holds.
        // - Date: as DateOnly; SqlClient's DateTime would add a time.
        // - Variant: GetSqlValue, which keeps a sql_variant's decimal(38) too (GetValue overflows); at most 8,016 bytes.
        // - Text, Xml, Binary: in chunks when the value may be cut, whole otherwise.
        // BytesPerChar: what a character of the type takes as SQL Server sends it (2 for the n-types and xml).
        // CanBeLarge: the type can hold more than SmallValueBytes, so MaxRowBytes may cut it.
        internal enum ValueKind { Value, Decimal, Money, Date, Variant, Text, Xml, Binary }

        internal sealed record ColumnReader(ValueKind Kind, int BytesPerChar, bool CanBeLarge);

        // clrType null: a CLR type (hierarchyid, geometry, geography, a user's own), which SqlClient can turn into a value
        // only with Microsoft.SqlServer.Types (not open source, not shipped): read as its bytes (spec, cell values).
        // columnSize: characters for the text types, bytes otherwise; int.MaxValue (or about) for the max types.
        internal static ColumnReader ColumnReaderFor(Type? clrType, string typeName, int? columnSize)
        {
            if (clrType is null)
            {
                return new ColumnReader(ValueKind.Binary, 1, (columnSize ?? int.MaxValue) > SmallValueBytes);
            }
            var size = (long)(columnSize ?? int.MaxValue);
            return typeName switch
            {
                "decimal" or "numeric" => new ColumnReader(ValueKind.Decimal, 1, false),
                "money" or "smallmoney" => new ColumnReader(ValueKind.Money, 1, false),
                "date" => new ColumnReader(ValueKind.Date, 1, false),
                "sql_variant" => new ColumnReader(ValueKind.Variant, 1, false),
                "char" or "varchar" or "text" => new ColumnReader(ValueKind.Text, 1, size > SmallValueBytes),
                "nchar" or "nvarchar" or "ntext" => new ColumnReader(ValueKind.Text, 2, size * 2 > SmallValueBytes),
                "xml" => new ColumnReader(ValueKind.Xml, 2, true),
                "binary" or "varbinary" or "image" => new ColumnReader(ValueKind.Binary, 1, size > SmallValueBytes),
                _ => new ColumnReader(ValueKind.Value, 1, false),
            };
        }

        // The shared mapper, corrected where SQL Server knows better: json is Json (SqlClient gives a string), time is a
        // time of day (SqlClient gives a TimeSpan, which the mapper calls Other), vector is Other, a CLR type is Binary.
        internal static DbTypeCategory CategoryOf(Type? clrType, string typeName) => typeName switch
        {
            "json" => DbTypeCategory.Json,
            "time" => DbTypeCategory.DateTime,
            "vector" => DbTypeCategory.Other,
            _ when clrType is null => DbTypeCategory.Binary,
            _ => DbTypeCategories.FromClrType(clrType)
        };

        // A CLR type arrives as database.schema.name (smoke.sys.hierarchyid); the grid shows the name, as SSMS does.
        internal static string DisplayTypeName(string typeName)
        {
            var dot = typeName.LastIndexOf('.');
            return dot < 0 ? typeName : typeName[(dot + 1)..];
        }

        private static async Task<(object?[] Row, long Bytes)> ReadRowAsync(
            SqlDataReader reader, ColumnReader[] columns, int? maxRowBytes, CancellationToken ct)
        {
            var row = new object?[columns.Length];
            long rowBytes = 0;
            for (var i = 0; i < columns.Length; i++)
            {
                if (await reader.IsDBNullAsync(i, ct))
                {
                    continue;
                }

                var column = columns[i];
                long? cutAbove = maxRowBytes.HasValue && column.CanBeLarge
                    ? Math.Max(SmallValueBytes, maxRowBytes.Value - rowBytes)
                    : null;
                var (value, bytes) = column.Kind switch
                {
                    ValueKind.Text => cutAbove is { } textLimit
                        ? await ReadTextAsync(ReadFrom(reader.GetTextReader(i), ct), column.BytesPerChar, textLimit, ct)
                        : Whole(await reader.GetFieldValueAsync<string>(i, ct), column.BytesPerChar),
                    ValueKind.Xml => cutAbove is { } xmlLimit
                        ? await ReadTextAsync(ReadChars(reader, i), column.BytesPerChar, xmlLimit, ct)
                        : Whole(await reader.GetFieldValueAsync<string>(i, ct), column.BytesPerChar),
                    // Always through GetStream: GetFieldValue<byte[]> on a CLR type (hierarchyid, geometry, geography)
                    // loads Microsoft.SqlServer.Types, which the app doesn't ship; GetStream reads the raw bytes.
                    ValueKind.Binary => await ReadBinaryAsync(ReadFrom(reader.GetStream(i), ct), cutAbove ?? long.MaxValue, ct),
                    ValueKind.Decimal => Fixed(await reader.GetFieldValueAsync<SqlDecimal>(i, ct)),
                    ValueKind.Money => Fixed(await reader.GetFieldValueAsync<SqlMoney>(i, ct)),
                    ValueKind.Date => Fixed(await reader.GetFieldValueAsync<DateOnly>(i, ct)),
                    ValueKind.Variant => Variant(reader.GetSqlValue(i)),
                    _ => Fixed(await reader.GetFieldValueAsync<object>(i, ct)),
                };
                row[i] = value;
                rowBytes += bytes;
            }
            return (row, rowBytes);
        }

        private static (object? Value, long Bytes) Whole(string text, int bytesPerChar) => (text, (long)text.Length * bytesPerChar);
        private static (object? Value, long Bytes) Fixed(object value) => (SqlServerCellValue.From(value), FixedValueBytes);
        private static (object? Value, long Bytes) Variant(object value) => SqlServerCellValue.From(value) switch
        {
            string text => (text, value is SqlString ? text.Length * 2L : FixedValueBytes),
            var other => (other, value is SqlBinary binary ? binary.Length : FixedValueBytes)
        };

        private static Func<char[], ValueTask<int>> ReadFrom(TextReader text, CancellationToken ct)
            => buffer => text.ReadAsync(buffer.AsMemory(), ct);

        private static Func<byte[], ValueTask<int>> ReadFrom(Stream stream, CancellationToken ct)
            => buffer => stream.ReadAsync(buffer.AsMemory(), ct);

        private static Func<char[], ValueTask<int>> ReadChars(SqlDataReader reader, int ordinal)
        {
            long offset = 0;
            return buffer =>
            {
                var count = (int)reader.GetChars(ordinal, offset, buffer, 0, buffer.Length);
                offset += count;
                return ValueTask.FromResult(count);
            };
        }

        internal static async Task<(object? Value, long Bytes)> ReadTextAsync(
            Func<char[], ValueTask<int>> read, int bytesPerChar, long cutAbove, CancellationToken ct)
        {
            var kept = new StringBuilder();
            var buffer = new char[ChunkSize];
            long chars = 0;
            var cut = false;
            int count;
            while ((count = await read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                chars += count;
                if (cut)
                {
                    continue;
                }
                kept.Append(buffer, 0, count);
                if (chars * bytesPerChar > cutAbove)
                {
                    cut = true;
                    kept.Length = Math.Min(kept.Length, CutCellText.PreviewChars);
                }
            }

            if (!cut)
            {
                return (kept.ToString(), chars * bytesPerChar);
            }
            if (kept.Length > 0 && char.IsHighSurrogate(kept[^1]))
            {
                kept.Length--;
            }
            var text = CutCellText.For(kept.ToString(), chars * bytesPerChar);
            return (text, text.Length);
        }

        internal static async Task<(object? Value, long Bytes)> ReadBinaryAsync(
            Func<byte[], ValueTask<int>> read, long cutAbove, CancellationToken ct)
        {
            var kept = new MemoryStream();
            var buffer = new byte[ChunkSize];
            long total = 0;
            var cut = false;
            int count;
            while ((count = await read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                total += count;
                if (cut)
                {
                    continue;
                }
                kept.Write(buffer, 0, count);
                if (total > cutAbove)
                {
                    cut = true;
                    kept = new MemoryStream();
                }
            }

            if (!cut)
            {
                return (SqlServerCellValue.From(kept.ToArray()), total);
            }
            var text = CutCellText.For(null, total);
            return (text, text.Length);
        }
    }
}
