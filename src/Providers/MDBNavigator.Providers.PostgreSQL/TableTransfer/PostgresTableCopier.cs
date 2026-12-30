using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using Npgsql;
using System.Data;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // Copies a table from another PostgreSQL database into this client's database. The rows go server to server as
    // COPY text, through this process, in chunks: they are never parsed or held in memory. Text rather than binary,
    // because binary arrays and composites carry type oids, which differ between databases, and because in append mode
    // the target's own input functions can convert compatible types (int into bigint, varchar into text).
    // Everything on the target runs in one transaction, and the source is read in one read-only REPEATABLE READ
    // transaction (a consistent snapshot), so a copy that fails or is stopped leaves nothing behind.
    // Table and column names come from the catalogs or are quoted; types and default expressions come from the source's
    // catalog only and go into SQL text as it wrote them, never from the request (see PostgresTableCopySql).
    internal sealed class PostgresTableCopier : ITableCopier
    {
        // PostgreSQL's identifier limit, in bytes. It cuts a longer name silently, which would copy into another table
        // than the one asked for.
        private const int MaxNameBytes = 63;

        // Characters read from the source and written to the target at a time.
        private const int ChunkChars = 64 * 1024;

        // Npgsql's "no timeout" for the COPY reader and writer: Timeout is in milliseconds and follows the Stream
        // convention, where -1 (System.Threading.Timeout.Infinite) means no limit.
        private const int NoTimeout = Timeout.Infinite;

        // The severity of an error that ends the transaction, but not the connection.
        private const string PostgresErrorSeverity = "ERROR";

        private const string ColumnsSql = @"
select a.attname as name,
       pg_catalog.format_type(a.atttypid, a.atttypmod) as datatype,
       a.attnotnull as notnull,
       a.attidentity::text as identity,
       a.attgenerated::text as generated,
       pg_catalog.pg_get_expr(d.adbin, d.adrelid) as expression,
       (a.attidentity = '' and pg_catalog.pg_get_serial_sequence(
            pg_catalog.quote_ident(n.nspname) || '.' || pg_catalog.quote_ident(c.relname), a.attname) is not null) as isserial,
       (select k.n::int from pg_catalog.pg_index i, unnest(i.indkey) with ordinality as k(attnum, n)
         where i.indrelid = c.oid and i.indisprimary and k.attnum = a.attnum) as keyposition
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
left join pg_catalog.pg_attrdef d on d.adrelid = c.oid and d.adnum = a.attnum
where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p')
order by a.attnum;";

        private const string TableSql = @"
select c.relkind::text as kind, c.reltuples::float8 as tuples
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p');";

        // Any kind of relation: a view or a sequence of that name blocks the name too.
        private const string ExistsSql = @"
select exists (select 1 from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
               where n.nspname = @schema and c.relname = @table);";

        // The sequence of an identity column is moved past the copied values, so a later insert doesn't collide. Only when
        // there are rows, and only for a sequence that counts up. @table is parsed like SQL by pg_get_serial_sequence;
        // @column is taken literally.
        private const string SetSequenceSql = @"
select pg_catalog.setval(s.seq, m.maxval)
from (select pg_catalog.pg_get_serial_sequence(@table, @column)::regclass as seq) s
join pg_catalog.pg_sequence ps on ps.seqrelid = s.seq
cross join (select max({0}) as maxval from {1}) m
where m.maxval is not null and ps.seqincrement > 0;";

        private readonly NpgsqlConnection _connection;

        public PostgresTableCopier(NpgsqlConnection connection)
        {
            _connection = connection;
        }

        public async Task<TableCopyResult> CopyFrom(IDatabaseClient source, TableCopySpec spec,
            Func<TableCopyStarted, Task> onStarted, Func<long, Task> onProgress, CancellationToken ct = default)
        {
            if (source is not PostgresClient postgresSource)
            {
                throw new InvalidScriptException("Copying between different database types is not supported yet.");
            }

            if (Encoding.UTF8.GetByteCount(spec.TargetTable) > MaxNameBytes)
            {
                throw new InvalidScriptException("The table name is longer than PostgreSQL's limit of 63 bytes.");
            }

            var src = postgresSource.Connection;

            // The source: one read-only snapshot for the catalog reads and the rows. The transaction rolls back when it is
            // disposed on any error; set local ends with it, so it never reaches another request.
            await using var sourceTx = await src.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            await ExecuteAsync(src, sourceTx, "set transaction read only; " + PostgresTableCopySql.SessionSettingsSql, ct);

            var table = (await src.QueryAsync<TableRow>(Command(TableSql, new { schema = spec.SourceSchema, table = spec.SourceTable }, sourceTx, ct)))
                .FirstOrDefault();
            if (table is null)
            {
                throw new DatabaseObjectNotFoundException($"Table {spec.SourceSchema}.{spec.SourceTable} was not found.");
            }
            // A partitioned table's own reltuples means nothing.
            long? estimatedRows = table.Kind == "r" && table.Tuples > 0 ? (long)table.Tuples : null;

            var sourceColumns = await ReadColumnsAsync(src, spec.SourceSchema, spec.SourceTable, sourceTx, ct);

            // The target: everything below, the rows included, is one transaction.
            await using var targetTx = await _connection.BeginTransactionAsync(ct);
            await ExecuteAsync(_connection, targetTx, PostgresTableCopySql.SessionSettingsSql, ct);

            List<CopyColumn> copyColumns;
            List<string> skipped;
            // The target's columns by name, for the identity columns after an append.
            Dictionary<string, CopyColumn>? targetColumns = null;

            if (spec.Mode == TableCopyMode.Create)
            {
                var exists = await _connection.ExecuteScalarAsync<bool>(
                    Command(ExistsSql, new { schema = spec.TargetSchema, table = spec.TargetTable }, targetTx, ct));
                if (exists)
                {
                    throw new InvalidScriptException(
                        $"A table named {spec.TargetSchema}.{spec.TargetTable} already exists in {_connection.Database}. Choose another name, or add the rows to it.");
                }

                // A generated column is made, but not written: the target works its value out.
                copyColumns = sourceColumns.Where(c => c.Generated.Length == 0).ToList();
                skipped = [];
                await ExecuteAsync(_connection, targetTx, PostgresTableCopySql.CreateTable(spec.TargetSchema, spec.TargetTable, sourceColumns), ct);
            }
            else
            {
                if (string.Equals(spec.SourceSchema, spec.TargetSchema, StringComparison.Ordinal) && string.Equals(spec.SourceTable, spec.TargetTable, StringComparison.Ordinal)
                    && await IsSameDatabaseAsync(src, sourceTx, targetTx, ct))
                {
                    throw new InvalidScriptException("A table can't be copied into itself.");
                }

                var target = await ReadColumnsAsync(_connection, spec.TargetSchema, spec.TargetTable, targetTx, ct);
                if (target.Count == 0)
                {
                    throw new DatabaseObjectNotFoundException($"Table {spec.TargetSchema}.{spec.TargetTable} was not found in {_connection.Database}.");
                }

                // Matched by name, exactly. The target's generated columns are never written. A source column that is
                // generated has values, so it is copied.
                targetColumns = target.ToDictionary(c => c.Name, StringComparer.Ordinal);
                copyColumns = sourceColumns.Where(c => targetColumns.TryGetValue(c.Name, out var t) && t.Generated.Length == 0).ToList();
                skipped = sourceColumns.Except(copyColumns).Select(c => c.Name).ToList();
                if (copyColumns.Count == 0)
                {
                    throw new InvalidScriptException("The two tables have no column names in common, so there is nothing to copy.");
                }
            }

            await onStarted(new TableCopyStarted { EstimatedRows = estimatedRows, SkippedColumns = skipped });

            var names = copyColumns.Select(c => c.Name).ToList();
            var rows = await CopyRowsAsync(src, spec, names, onProgress, ct);

            // The primary key after the rows: one index build instead of an index update for every row.
            if (spec.Mode == TableCopyMode.Create && PostgresTableCopySql.AddPrimaryKey(spec.TargetSchema, spec.TargetTable, sourceColumns) is { } addKey)
            {
                await ExecuteAsync(_connection, targetTx, addKey, ct);
            }

            foreach (var column in copyColumns)
            {
                var isIdentity = targetColumns is null
                    ? column.Identity.Length > 0 || column.IsSerial
                    : targetColumns[column.Name].Identity.Length > 0;
                if (isIdentity)
                {
                    await MoveSequenceAsync(spec.TargetSchema, spec.TargetTable, column.Name, targetTx, ct);
                }
            }

            // The last moment to stop.
            ct.ThrowIfCancellationRequested();
            await CommitAsync(_connection, targetTx, spec, rows);
            // Read only: nothing to save. Not cancellable, so a stop that arrives now can't turn a finished copy into an error.
            await sourceTx.CommitAsync(CancellationToken.None);

            return new TableCopyResult { RowsCopied = rows, SkippedColumns = skipped };
        }

        // Whether both connections lead to one database, which their settings can't tell: two hosts or names can be one server. The target
        // takes a lock with two numbers that nobody else uses, and the source looks for it.
        private async Task<bool> IsSameDatabaseAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx, NpgsqlTransaction targetTx, CancellationToken ct)
        {
            var numbers = new { a = Random.Shared.Next(1, int.MaxValue), b = Random.Shared.Next(1, int.MaxValue) };
            // Released with the transaction.
            await _connection.ExecuteScalarAsync<bool>(Command("select pg_catalog.pg_try_advisory_xact_lock(@a, @b);", numbers, targetTx, ct));
            return await source.ExecuteScalarAsync<bool>(Command(@"
select exists (select 1 from pg_catalog.pg_locks
               where locktype = 'advisory' and classid = @a and objid = @b and objsubid = 2
                 and database = (select oid from pg_catalog.pg_database where datname = current_database()));", numbers, sourceTx, ct));
        }

        // Saves the copy; also that from another database type (PostgresTransferWriter). A commit that was sent can't be taken back,
        // so it runs without a token.
        internal static async Task CommitAsync(NpgsqlConnection target, NpgsqlTransaction transaction, TableCopySpec spec, long rows)
        {
            try
            {
                // Not transaction.CommitAsync: its command has Npgsql's 30 seconds, and a commit that runs deferred constraint
                // triggers can take longer. Cut off, it would be reported as a lost connection although the server goes on.
                // Npgsql sees the transaction end by itself, so disposing it afterwards has nothing left to undo.
                await using var commit = new NpgsqlCommand("commit", target, transaction) { CommandTimeout = 0 };
                await commit.ExecuteNonQueryAsync(CancellationToken.None);
            }
            // With severity ERROR (a deferred constraint) the server has rolled everything back. Otherwise the connection was
            // lost, or the server ended it (FATAL, PANIC): the commit may have been done before that.
            catch (Exception ex) when (ex is not PostgresException { InvariantSeverity: PostgresErrorSeverity })
            {
                throw new ChangesKeptException($"The connection to the target server broke while the copy was being saved, so it isn't known whether it was. Look at {spec.TargetSchema}.{spec.TargetTable} in {target.Database}: "
                    + (spec.Mode == TableCopyMode.Create ? "if the table is there, it is complete." : $"either all {rows} rows were added, or none."), ex);
            }
        }

        // Pipes COPY (select ...) TO STDOUT on the source into COPY ... FROM STDIN on the target and counts the rows.
        private async Task<long> CopyRowsAsync(NpgsqlConnection src, TableCopySpec spec, IReadOnlyList<string> columns,
            Func<long, Task> onProgress, CancellationToken ct)
        {
            NpgsqlCopyTextReader? reader = null;
            NpgsqlCopyTextWriter? writer = null;
            try
            {
                reader = await src.BeginTextExportAsync(PostgresTableCopySql.CopyOut(spec.SourceSchema, spec.SourceTable, columns), ct);
                writer = await _connection.BeginTextImportAsync(PostgresTableCopySql.CopyIn(spec.TargetSchema, spec.TargetTable, columns), ct);
                // A big copy takes as long as it takes; the user has Stop.
                reader.Timeout = NoTimeout;
                writer.Timeout = NoTimeout;

                var buffer = new char[ChunkChars];
                long rows = 0;
                int read;
                while ((read = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    await writer.WriteAsync(buffer.AsMemory(0, read), ct);
                    // COPY text ends every row with \n and escapes line breaks inside values, so counting \n counts rows
                    // without parsing them.
                    rows += buffer.AsSpan(0, read).Count('\n');
                    await onProgress(rows);
                }

                // Disposing the writer completes the import: that is the success path only.
                var done = writer;
                writer = null;
                await done.DisposeAsync();
                reader.Dispose();
                return rows;
            }
            catch
            {
                // Never dispose a writer after an error: that completes the import. Cancel both (the reader too, so
                // that disposing it doesn't read the rest of a big table first). A cancel of a copy that is already
                // broken may throw; the transaction rolls back either way.
                if (writer is not null)
                {
                    try { await writer.CancelAsync(); } catch { }
                }
                if (reader is not null)
                {
                    try { await reader.CancelAsync(); } catch { }
                }
                throw;
            }
        }

        // Moves the identity column's sequence to the column's highest value.
        private async Task MoveSequenceAsync(string schema, string table, string column, IDbTransaction transaction, CancellationToken ct)
        {
            var sql = string.Format(SetSequenceSql, PostgresTableCopySql.QuoteIdentifier(column), PostgresTableCopySql.QualifiedName(schema, table));
            await _connection.ExecuteAsync(Command(sql, new { table = PostgresTableCopySql.QualifiedName(schema, table), column }, transaction, ct));
        }

        private static async Task<List<CopyColumn>> ReadColumnsAsync(NpgsqlConnection connection, string schema, string table,
            IDbTransaction transaction, CancellationToken ct)
        {
            var rows = await connection.QueryAsync<ColumnRow>(Command(ColumnsSql, new { schema, table }, transaction, ct));
            return rows.Select(r =>
            {
                // "char" columns are empty or \0 for "none".
                var identity = (r.Identity ?? "").Trim('\0');
                var generated = (r.Generated ?? "").Trim('\0');
                var isGenerated = generated is "s" or "v";
                return new CopyColumn(r.Name, r.DataType, r.NotNull, identity, generated,
                    isGenerated ? null : r.Expression, r.IsSerial, isGenerated ? r.Expression : null, r.KeyPosition);
            }).ToList();
        }

        private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken ct)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 0 };
            await command.ExecuteNonQueryAsync(ct);
        }

        // No statement timeout (CommandTimeout 0): a big table's primary key or sequence step takes as long as it takes.
        private static CommandDefinition Command(string sql, object? parameters, IDbTransaction transaction, CancellationToken ct)
            => new(sql, parameters, transaction, commandTimeout: 0, cancellationToken: ct);

        private sealed class TableRow
        {
            public string Kind { get; set; } = string.Empty;
            public double Tuples { get; set; }
        }

        private sealed class ColumnRow
        {
            public string Name { get; set; } = string.Empty;
            public string DataType { get; set; } = string.Empty;
            public bool NotNull { get; set; }
            public string? Identity { get; set; }
            public string? Generated { get; set; }
            public string? Expression { get; set; }
            public bool IsSerial { get; set; }
            public int? KeyPosition { get; set; }
        }
    }
}
