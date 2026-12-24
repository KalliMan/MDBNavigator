using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using Npgsql;
using System.Data;
using System.Data.Common;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // Writes the rows of a file into a table: COPY ... FROM STDIN in text format, fed as the rows arrive, so a file is
    // never held in memory. Text rather than binary, because the database's own input functions then convert every value
    // (a column typed integer reads "42", a date column reads "2024-01-31"), as they would for a script.
    // Create (CREATE TABLE) or Append, the rows, and the identity sequences are one transaction, so a bad row, a refused
    // value, a stopped upload or a lost connection leaves nothing behind, not even a new table.
    // Names go into SQL only quoted (see PostgresTableImportSql); a column type only from the fixed ImportColumnType list;
    // a value only as COPY data, or as a literal in a script.
    internal sealed class PostgresTableImporter : ITableImporter
    {
        // PostgreSQL's identifier limit, in bytes. It cuts a longer name silently, which would write into another table
        // or column than the one asked for.
        private const int MaxNameBytes = 63;

        // Characters held back before they are written to the server.
        private const int ChunkChars = 64 * 1024;

        // Npgsql's "no timeout" for the COPY writer: Timeout is in milliseconds and follows the Stream convention, where
        // -1 (System.Threading.Timeout.Infinite) means no limit.
        private const int NoTimeout = Timeout.Infinite;

        // Any kind of relation: a view or a sequence of that name blocks the name too.
        private const string ExistsSql = @"
select exists (select 1 from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
               where n.nspname = @schema and c.relname = @table);";

        private const string SchemaExistsSql = "select exists (select 1 from pg_catalog.pg_namespace where nspname = @schema);";

        private const string ColumnsSql = @"
select a.attname as name,
       a.attidentity::text as identity,
       a.attgenerated::text as generated
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p')
order by a.attnum;";

        private readonly NpgsqlConnection _connection;

        public PostgresTableImporter(NpgsqlConnection connection)
        {
            _connection = connection;
        }

        public async Task<string> BuildScript(TableImportSpec spec, IReadOnlyList<string?[]> rows, bool moreRows, CancellationToken ct = default)
        {
            CheckNames(spec);
            var target = await CheckTargetAsync(spec, null, ct);
            return PostgresTableImportSql.Script(spec, target.OverridingSystemValue, target.IdentityColumns, rows, moreRows);
        }

        public async Task<long> Import(TableImportSpec spec, IAsyncEnumerable<string?[]> rows, CancellationToken ct = default)
        {
            CheckNames(spec);

            // Disposing the transaction without a commit rolls it back, on any error.
            await using var transaction = await _connection.BeginTransactionAsync(ct);
            var target = await CheckTargetAsync(spec, transaction, ct);

            if (spec.Mode == TableImportMode.Create)
            {
                await ExecuteAsync(PostgresTableImportSql.CreateTable(spec.Schema, spec.Table, spec.Columns), transaction, ct);
            }

            NpgsqlCopyTextWriter? writer = null;
            try
            {
                writer = await _connection.BeginTextImportAsync(PostgresTableImportSql.CopyIn(spec.Schema, spec.Table, spec.Columns), ct);
                // A big import takes as long as it takes; the user has Stop while the file is sent.
                writer.Timeout = NoTimeout;

                var text = new StringBuilder();
                long count = 0;
                await foreach (var row in rows.WithCancellation(ct))
                {
                    PostgresTableImportSql.AppendCopyLine(text, row);
                    count++;
                    if (text.Length >= ChunkChars)
                    {
                        await WriteAsync(writer, text, ct);
                    }
                }
                await WriteAsync(writer, text, ct);

                // Disposing the writer completes the import: that is the success path only.
                var done = writer;
                writer = null;
                await done.DisposeAsync();

                // The identity sequences move past the written values, so a later insert doesn't collide. COPY gives
                // the column's values as they are and never asks the sequence.
                if (spec.Mode == TableImportMode.Append && count > 0)
                {
                    foreach (var column in target.IdentityColumns)
                    {
                        await ExecuteAsync(PostgresTableImportSql.MoveSequence(spec.Schema, spec.Table, column), transaction, ct);
                    }
                }

                // The last moment to stop. A commit that was sent can't be taken back, so it runs without the token.
                ct.ThrowIfCancellationRequested();
                try
                {
                    await transaction.CommitAsync(CancellationToken.None);
                }
                catch (DbException ex) when (ex is not PostgresException { InvariantSeverity: "ERROR" })
                {
                    // The connection was lost, the server ended it (FATAL, PANIC) or it didn't answer in time: the commit may
                    // have been done before that. After an ERROR PostgreSQL has rolled back, and it is reported below.
                    throw new ChangesKeptException("The connection to PostgreSQL was lost, or it took too long, while the rows were being saved, so it isn't known whether they are there. "
                        + $"Look at {spec.Schema}.{spec.Table} before you import again: "
                        + (spec.Mode == TableImportMode.Create ? "if the table is there, it is complete." : count == 1 ? "either the row was added, or it wasn't." : $"either all {count} rows were added, or none."), ex);
                }
                return count;
            }
            catch (Exception ex)
            {
                // Never dispose a writer after an error: that completes the import. Cancel it instead. A cancel of a copy
                // that is already broken may throw; the transaction rolls back either way.
                if (writer is not null)
                {
                    try { await writer.CancelAsync(); } catch { }
                }

                // The database's own refusal (a value a column can't take, a deferred constraint, the commit) is told
                // apart from a problem with the file or the request, which passes through as it is.
                // When COPY named the row, its CONTEXT line ("COPY t, line 3, column a: ...") is left out of the message:
                // the caller names the file line, which is what the user can find, and the column.
                if (ex is PostgresException pg)
                {
                    var place = PlaceFrom(pg.Where, spec.Table, spec.Columns.Select(c => c.Name));
                    throw new TableImportFailedException(place?.Row, place?.Column,
                        PostgresErrorDescriber.Describe(pg, withContext: place is null), pg);
                }
                if (ex is DbException db)
                {
                    throw new TableImportFailedException(null, null, db.Message, db);
                }
                throw;
            }
        }

        private static async Task WriteAsync(NpgsqlCopyTextWriter writer, StringBuilder text, CancellationToken ct)
        {
            foreach (var chunk in text.GetChunks())
            {
                await writer.WriteAsync(chunk, ct);
            }
            text.Clear();
        }

        internal sealed record CopyPlace(long Row, string? Column);

        // COPY names the data row it was reading, and the column when the error is in one value:
        //   "COPY t, line 3, column a: "abc""   "COPY t, line 3, column a: null input"   "COPY t, line 3, column a"
        //   "COPY t, line 3: "the whole line""  "COPY t, line 3"
        // The table and column names are as the catalog has them (unquoted, without the schema). A column name may hold
        // ", " or ": ", so it is matched against the columns written, the longest first. Null when the text is anything
        // else: translated (lc_messages isn't English), or with a function's context in front (a trigger's error); the
        // full CONTEXT is then kept in the message.
        internal static CopyPlace? PlaceFrom(string? where, string table, IEnumerable<string> columns)
        {
            var prefix = $"COPY {table}, line ";
            if (where is null || !where.StartsWith(prefix, StringComparison.Ordinal))
            {
                return null;
            }

            var end = prefix.Length;
            while (end < where.Length && where[end] is >= '0' and <= '9')
            {
                end++;
            }
            if (end == prefix.Length || !long.TryParse(where.AsSpan(prefix.Length, end - prefix.Length), out var row))
            {
                return null;
            }

            var rest = where[end..];
            var column = columns
                .OrderByDescending(name => name.Length)
                .FirstOrDefault(name => rest == $", column {name}" || rest.StartsWith($", column {name}: ", StringComparison.Ordinal));
            return new CopyPlace(row, column);
        }

        private static void CheckNames(TableImportSpec spec)
        {
            if (spec.Table.Length > MaxNameBytes)
            {
                throw new InvalidScriptException($"The table name can be at most {MaxNameBytes} characters.");
            }
            foreach (var name in spec.Columns.Select(c => c.Name).Prepend(spec.Table))
            {
                if (Encoding.UTF8.GetByteCount(name) > MaxNameBytes)
                {
                    throw new InvalidScriptException($"The name \"{name}\" is longer than PostgreSQL's limit of 63 bytes.");
                }
            }
        }

        private sealed record Target(IReadOnlyList<string> IdentityColumns, bool OverridingSystemValue);

        // Whether the target is as the mode needs it. Create: the schema is there and nothing of that name is. Append: the
        // table is there with every column asked for, none of them generated. Returns the mapped identity columns.
        private async Task<Target> CheckTargetAsync(TableImportSpec spec, IDbTransaction? transaction, CancellationToken ct)
        {
            if (spec.Mode == TableImportMode.Create)
            {
                var schemaExists = await _connection.ExecuteScalarAsync<bool>(Command(SchemaExistsSql, new { schema = spec.Schema }, transaction, ct));
                if (!schemaExists)
                {
                    throw new InvalidScriptException($"Schema {spec.Schema} does not exist in {_connection.Database}.");
                }

                var exists = await _connection.ExecuteScalarAsync<bool>(Command(ExistsSql, new { schema = spec.Schema, table = spec.Table }, transaction, ct));
                if (exists)
                {
                    throw new InvalidScriptException(
                        $"A table named {spec.Schema}.{spec.Table} already exists in {_connection.Database}. Choose another name, or add the rows to it.");
                }
                return new Target([], false);
            }

            var columns = (await _connection.QueryAsync<ColumnRow>(Command(ColumnsSql, new { schema = spec.Schema, table = spec.Table }, transaction, ct)))
                .ToDictionary(c => c.Name, StringComparer.Ordinal);
            if (columns.Count == 0)
            {
                throw new DatabaseObjectNotFoundException($"Table {spec.Schema}.{spec.Table} was not found in {_connection.Database}.");
            }

            var identityColumns = new List<string>();
            var overriding = false;
            foreach (var wanted in spec.Columns)
            {
                if (!columns.TryGetValue(wanted.Name, out var column))
                {
                    throw new InvalidScriptException($"Table {spec.Schema}.{spec.Table} has no column named {wanted.Name}.");
                }

                // "char" columns are empty or \0 for "none".
                if ((column.Generated ?? "").Trim('\0').Length > 0)
                {
                    throw new InvalidScriptException($"Column {wanted.Name} is generated, so its values can't be imported.");
                }

                var identity = (column.Identity ?? "").Trim('\0');
                if (identity is "a" or "d")
                {
                    identityColumns.Add(wanted.Name);
                }
                // COPY writes given values even into a GENERATED ALWAYS column; an INSERT needs to be told to.
                overriding |= identity == "a";
            }
            return new Target(identityColumns, overriding);
        }

        private async Task ExecuteAsync(string sql, NpgsqlTransaction transaction, CancellationToken ct)
        {
            await using var command = new NpgsqlCommand(sql, _connection, transaction) { CommandTimeout = 0 };
            await command.ExecuteNonQueryAsync(ct);
        }

        // No statement timeout (CommandTimeout 0): the table's own checks take as long as they take.
        private static CommandDefinition Command(string sql, object? parameters, IDbTransaction? transaction, CancellationToken ct)
            => new(sql, parameters, transaction, commandTimeout: 0, cancellationToken: ct);

        private sealed class ColumnRow
        {
            public string Name { get; set; } = string.Empty;
            public string? Identity { get; set; }
            public string? Generated { get; set; }
        }
    }
}
