using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Abstractions.TableData;
using Npgsql;
using NpgsqlTypes;
using System.Data.Common;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // Reads a table's rows and writes changes back as the connection's own user. Every value travels as text: rows are
    // read as col::text and written as text cast to the column's type, so the database does all conversions and nothing
    // passes through a number or date of the browser. Names (schema, table, columns) are looked up in the catalog first
    // and always quoted; values go in as parameters (Apply) and never into SQL text.
    internal sealed class PostgresTableEditor : ITableEditor
    {
        // A filter or a long-running statement can't hold a connection (and a lock) for ever.
        private const string StatementTimeoutSql = "set local statement_timeout = '60s';";

        // The severity of an error that ends the statement or the transaction, but not the connection.
        private const string PostgresErrorSeverity = "ERROR";

        private readonly NpgsqlConnection _connection;

        public PostgresTableEditor(NpgsqlConnection connection)
        {
            _connection = connection;
        }

        // casttype is format_type without the modifier, except for char(n) and bit(n) and their arrays: format_type gives
        // "character" and "bit" for them, which a cast reads as character(1) and bit(1) and so cuts the value silently.
        // bpchar and "bit" (quoted: the bare word means bit(1)) have no length, so the column's own length applies.
        // Columns aliased without underscores so Dapper maps them by name. The "char" columns (identity, generated, type
        // category) are cast to text: Dapper does not map "char" to string by itself. Domains count as their base type.
        private const string ColumnsSql = @"
select a.attname as name,
       pg_catalog.format_type(a.atttypid, a.atttypmod) as datatypename,
       case a.atttypid when 1042 then 'bpchar' when 1014 then 'bpchar[]' when 1560 then '""bit""' when 1561 then '""bit""[]'
            else pg_catalog.format_type(a.atttypid, null) end as casttype,
       bt.typname as basetypename, bt.typcategory::text as basetypecategory,
       not a.attnotnull as isnullable,
       a.attidentity::text as identity, a.attgenerated::text as generated, a.atthasdef as hasdef,
       (select k.n::int from pg_catalog.pg_index i, unnest(i.indkey) with ordinality as k(attnum, n)
         where i.indrelid = c.oid and i.indisprimary and k.attnum = a.attnum) as keyposition
from pg_catalog.pg_class c
join pg_catalog.pg_namespace n on n.oid = c.relnamespace
join pg_catalog.pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
join pg_catalog.pg_type t on t.oid = a.atttypid
join pg_catalog.pg_type bt on bt.oid = case when t.typtype = 'd' then t.typbasetype else t.oid end
where n.nspname = @schema and c.relname = @table and c.relkind in ('r', 'p')
order by a.attnum;";

        public async Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default)
        {
            var info = await ReadTableAsync(schema, table, ct);

            filter = filter?.Trim();
            if (string.IsNullOrEmpty(filter))
            {
                filter = null;
            }
            else if (PostgresScriptSplitter.Split(filter).Count > 1)
            {
                throw new InvalidScriptException("The filter must be one condition, without a semicolon.");
            }

            // maxRows + 1 and maxValueChars + 1 only tell "more than" from "exactly": the extra row and character are
            // read, then dropped. Both numbers come from the application, never from the client.
            var select = new StringBuilder("select ");
            select.Append(string.Join(", ", info.Columns.Select(c =>
                $"left({QuoteIdentifier(c.Column.Name)}::text, {(maxValueChars + 1).ToString(CultureInfo.InvariantCulture)})")));
            select.Append("\nfrom ").Append(QualifiedName(info.Schema, info.Table));
            if (filter is not null)
            {
                // On its own lines, so a -- comment at the end of the filter can't hide the closing parenthesis.
                select.Append("\nwhere (\n").Append(filter).Append("\n)");
            }
            if (info.KeyColumns.Count > 0)
            {
                select.Append("\norder by ").Append(string.Join(", ", info.KeyColumns.Select(c => QuoteIdentifier(c.Column.Name))));
            }
            select.Append("\nlimit ").Append((maxRows + 1).ToString(CultureInfo.InvariantCulture));

            var rows = new List<TableRow>();
            var hasMore = false;

            // Read-only and time-limited, set inside the transaction (set local) so it can't reach another request that
            // uses the connection afterwards. A bad filter is PostgreSQL's own error: the transaction is rolled back
            // when it is disposed, and the error goes on to the caller.
            await using var transaction = await _connection.BeginTransactionAsync(ct);
            await using (var setup = new NpgsqlCommand("set transaction read only;" + StatementTimeoutSql, _connection, transaction))
            {
                await setup.ExecuteNonQueryAsync(ct);
            }

            await using (var command = new NpgsqlCommand(select.ToString(), _connection, transaction))
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                // Positional reads: the columns of this query are the table's columns, in order.
                while (await reader.ReadAsync(ct))
                {
                    if (rows.Count == maxRows)
                    {
                        hasMore = true;
                        break;
                    }

                    var values = new string?[info.Columns.Count];
                    List<int>? cut = null;
                    for (var i = 0; i < values.Length; i++)
                    {
                        if (await reader.IsDBNullAsync(i, ct))
                        {
                            continue;
                        }

                        var text = reader.GetFieldValue<string>(i);
                        if (CutToChars(text, maxValueChars) is { } shorter)
                        {
                            text = shorter;
                            (cut ??= []).Add(i);
                        }
                        values[i] = text;
                    }
                    rows.Add(new TableRow { Values = values, Cut = cut });
                }
            }

            await transaction.CommitAsync(ct);

            return new TableRows
            {
                Columns = info.Columns.Select(c => c.Column).ToList(),
                HasPrimaryKey = info.KeyColumns.Count > 0,
                Rows = rows,
                HasMore = hasMore
            };
        }

        // The text cut to maxChars characters, or null when it is not longer. PostgreSQL's left() counts characters (code
        // points), .NET counts UTF-16 units, so a value is measured in code points before it is cut.
        private static string? CutToChars(string text, int maxChars)
        {
            if (text.Length <= maxChars)
            {
                return null;
            }

            var chars = 0;
            var index = 0;
            while (index < text.Length)
            {
                if (chars == maxChars)
                {
                    return text[..index];
                }

                index += char.IsHighSurrogate(text[index]) && index + 1 < text.Length ? 2 : 1;
                chars++;
            }

            return null;
        }

        public async Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var info = await ReadTableAsync(schema, table, ct);
            Validate(info, changes);

            var script = new StringBuilder();
            script.Append("-- ").Append(changes.Count.ToString(CultureInfo.InvariantCulture)).Append(" change(s) to ")
                .Append(QualifiedName(info.Schema, info.Table)).Append(". Apply runs them in one transaction.\n");
            script.Append("begin;\n");

            // A blank line between the groups (deletes, updates, inserts).
            foreach (var group in Plan(info, changes, literals: true).GroupBy(s => s.Kind).OrderBy(g => GroupOrder(g.Key)))
            {
                script.Append('\n');
                foreach (var statement in group)
                {
                    script.Append(statement.Sql).Append('\n');
                }
            }

            script.Append("\ncommit;");
            return script.ToString();
        }

        public async Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var info = await ReadTableAsync(schema, table, ct);
            Validate(info, changes);
            var statements = Plan(info, changes, literals: false);

            await using var transaction = await _connection.BeginTransactionAsync(ct);
            try
            {
                await using (var setup = new NpgsqlCommand(StatementTimeoutSql, _connection, transaction))
                {
                    await setup.ExecuteNonQueryAsync(ct);
                }

                var affected = 0;
                foreach (var statement in statements)
                {
                    int count;
                    try
                    {
                        await using var command = new NpgsqlCommand(statement.Sql, _connection, transaction);
                        foreach (var parameter in statement.Parameters)
                        {
                            command.Parameters.Add(parameter);
                        }
                        count = await command.ExecuteNonQueryAsync(ct);
                    }
                    catch (DbException ex)
                    {
                        await RollbackAsync(transaction);
                        throw new TableChangeFailedException(statement.ChangeIndex, ex.Message, ex);
                    }

                    // An update or delete finds its row by the key (and, for an update, the old values): not exactly
                    // one row means the row was changed or deleted since it was loaded.
                    if (statement.Kind != TableChangeKind.Insert && count != 1)
                    {
                        await RollbackAsync(transaction);
                        throw new TableChangeFailedException(statement.ChangeIndex,
                            "The row was changed or deleted since it was loaded. Nothing was saved; reload and try again.");
                    }

                    affected += count;
                }

                // The last moment to stop. A commit that was sent can't be taken back, so it runs without the token.
                ct.ThrowIfCancellationRequested();
                try
                {
                    await transaction.CommitAsync(CancellationToken.None);
                }
                catch (PostgresException ex) when (ex.InvariantSeverity == PostgresErrorSeverity)
                {
                    // A DEFERRABLE INITIALLY DEFERRED constraint (or a deferred constraint trigger) is only checked here,
                    // for all statements at once. PostgreSQL has already rolled the transaction back; which change broke
                    // it can't be told, so no index.
                    throw new TableChangeFailedException(null, ex.Message, ex);
                }
                catch (DbException)
                {
                    // The connection was lost, the server ended it (FATAL, PANIC) or it didn't answer in time: the commit
                    // may have been done before that. The driver's own text ("Exception while reading from stream") says
                    // less than this one, so it isn't passed on.
                    throw new TableChangeFailedException(null, "The connection to PostgreSQL was lost, or it took too long, before it confirmed that the changes were saved.", mayBeSaved: true);
                }
                return affected;
            }
            catch (OperationCanceledException)
            {
                // The request was aborted: nothing is committed.
                await RollbackAsync(transaction);
                throw;
            }
        }

        // Before the commit nothing can have been saved: a trigger can't commit, and without its connection PostgreSQL
        // rolls back by itself. So a rollback that fails on a lost connection must not hide what went wrong.
        private static async Task RollbackAsync(NpgsqlTransaction transaction)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException)
            {
            }
        }

        // ---- Validation ----

        private static void Validate(TableInfo info, IReadOnlyList<TableChange> changes)
        {
            if (info.KeyColumns.Count == 0)
            {
                throw new InvalidScriptException("The table has no primary key, so its rows can't be changed here.");
            }

            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                var prefix = $"Change {i + 1}: ";

                if (change.Kind == TableChangeKind.Insert)
                {
                    if (change.Key is not null)
                    {
                        throw new InvalidScriptException(prefix + "a key is only for updates and deletes.");
                    }
                }
                else
                {
                    if (change.Key is null)
                    {
                        throw new InvalidScriptException(prefix + "an update or delete needs the row's key.");
                    }
                    if (change.Key.Count != info.KeyColumns.Count)
                    {
                        throw new InvalidScriptException(prefix + $"the key has {change.Key.Count} values, the table's key has {info.KeyColumns.Count}.");
                    }
                    // A primary key value is never NULL, so a missing one is a mistake in the request.
                    if (change.Key.Any(v => v is null))
                    {
                        throw new InvalidScriptException(prefix + "a key value can't be missing.");
                    }
                }

                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cell in change.Cells)
                {
                    if (!info.ByName.TryGetValue(cell.Column, out var column))
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" does not exist.");
                    }
                    if (column.Column.ReadOnly is { } reason)
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" can't be changed ({ReasonInWords(reason)}).");
                    }
                    if (!seen.Add(cell.Column))
                    {
                        throw new InvalidScriptException(prefix + $"the column \"{cell.Column}\" appears twice.");
                    }
                }

                if (change.Kind == TableChangeKind.Update && change.Cells.Count == 0)
                {
                    throw new InvalidScriptException(prefix + "an update must change at least one column.");
                }
                if (change.Kind == TableChangeKind.Delete && change.Cells.Count > 0)
                {
                    throw new InvalidScriptException(prefix + "a delete has no column values.");
                }
            }
        }

        private static string ReasonInWords(ColumnReadOnlyReason reason) => reason switch
        {
            ColumnReadOnlyReason.Generated => "it is generated",
            ColumnReadOnlyReason.Identity => "it is an identity column",
            _ => "it is binary data"
        };

        // ---- Statements ----

        private sealed record PlannedStatement(int ChangeIndex, TableChangeKind Kind, string Sql, IReadOnlyList<NpgsqlParameter> Parameters);

        // Deletes, then updates, then inserts, each in the order the changes were given, so that deleting a row and adding
        // one with the same key works. literals: the review script (values as literals, no casts: an untyped literal takes
        // the column's type); otherwise the statements Apply runs (values as parameters, cast to the column's type).
        private static IReadOnlyList<PlannedStatement> Plan(TableInfo info, IReadOnlyList<TableChange> changes, bool literals)
        {
            var statements = new List<PlannedStatement>();
            var tableName = QualifiedName(info.Schema, info.Table);

            foreach (var kind in new[] { TableChangeKind.Delete, TableChangeKind.Update, TableChangeKind.Insert })
            {
                for (var i = 0; i < changes.Count; i++)
                {
                    var change = changes[i];
                    if (change.Kind != kind)
                    {
                        continue;
                    }

                    var values = new SqlValues(literals);
                    string sql;
                    switch (kind)
                    {
                        case TableChangeKind.Delete:
                            sql = $"delete from {tableName} where {KeyCondition(info, change, values)};";
                            break;
                        case TableChangeKind.Update:
                            var set = string.Join(", ", change.Cells.Select(c => $"{QuoteIdentifier(c.Column)} = {values.Typed(c.Value, info.ByName[c.Column].CastType)}"));
                            // The key first (the row), then each changed cell's old value, compared as text, so a cell
                            // someone else changed since the load is not overwritten.
                            var key = KeyCondition(info, change, values);
                            var old = string.Join(" and ", change.Cells.Select(c => $"{QuoteIdentifier(c.Column)}::text is not distinct from {values.Text(c.Original)}"));
                            sql = $"update {tableName} set {set}\nwhere {key}\n  and {old};";
                            break;
                        default:
                            sql = change.Cells.Count == 0
                                ? $"insert into {tableName} default values;"
                                : $"insert into {tableName} ({string.Join(", ", change.Cells.Select(c => QuoteIdentifier(c.Column)))}) "
                                  + $"values ({string.Join(", ", change.Cells.Select(c => values.Typed(c.Value, info.ByName[c.Column].CastType)))});";
                            break;
                    }

                    statements.Add(new PlannedStatement(i, kind, sql, values.Parameters));
                }
            }

            return statements;
        }

        private static int GroupOrder(TableChangeKind kind) => kind switch
        {
            TableChangeKind.Delete => 0,
            TableChangeKind.Update => 1,
            _ => 2
        };

        // "k1" = <key value 1> and "k2" = <key value 2>, in key order.
        private static string KeyCondition(TableInfo info, TableChange change, SqlValues values)
            => string.Join(" and ", info.KeyColumns.Select((c, n) => $"{QuoteIdentifier(c.Column.Name)} = {values.Typed(change.Key![n], c.CastType)}"));

        // Writes the values of one statement: as literals (the script) or as numbered parameters ($1, $2, ...: positional,
        // because a column may be called anything, which a named parameter could not carry).
        private sealed class SqlValues
        {
            private readonly bool _literals;
            private readonly List<NpgsqlParameter> _parameters = [];

            public SqlValues(bool literals)
            {
                _literals = literals;
            }

            public IReadOnlyList<NpgsqlParameter> Parameters => _parameters;

            // A value for a column. castType is the catalog's own type name, never from the request. A NULL needs no type.
            public string Typed(string? value, string castType)
            {
                if (_literals)
                {
                    return PostgresSqlLiteral.For(value);
                }

                return value is null ? "null" : $"cast({Add(value)} as {castType})";
            }

            // A value compared with a column's text form.
            public string Text(string? value) => _literals ? PostgresSqlLiteral.For(value) : Add(value);

            private string Add(string? value)
            {
                _parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)value ?? DBNull.Value });
                return "$" + _parameters.Count.ToString(CultureInfo.InvariantCulture);
            }
        }

        // ---- Catalog ----

        private sealed class ColumnInfo
        {
            public required EditableColumn Column { get; init; }
            // format_type without the modifier: a cast to it keeps the whole value, and the assignment applies the
            // modifier (an error for too-long text instead of a silent cut). Only from the catalog.
            public required string CastType { get; init; }
        }

        private sealed class TableInfo
        {
            public required string Schema { get; init; }
            public required string Table { get; init; }
            public required IReadOnlyList<ColumnInfo> Columns { get; init; }
            public required IReadOnlyDictionary<string, ColumnInfo> ByName { get; init; }
            // In key order.
            public required IReadOnlyList<ColumnInfo> KeyColumns { get; init; }
        }

        private async Task<TableInfo> ReadTableAsync(string schema, string table, CancellationToken ct)
        {
            var rows = (await _connection.QueryAsync<ColumnRow>(PostgresCommands.Command(ColumnsSql, new { schema, table }, ct))).ToList();
            if (rows.Count == 0)
            {
                throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.");
            }

            var columns = rows.Select(r =>
            {
                // "char" columns are empty or \0 for "none".
                var identity = (r.Identity ?? "").Trim('\0');
                var generated = (r.Generated ?? "").Trim('\0');
                var isGenerated = generated is "s" or "v";
                ColumnReadOnlyReason? readOnly = isGenerated ? ColumnReadOnlyReason.Generated
                    : identity == "a" ? ColumnReadOnlyReason.Identity
                    : r.BaseTypeName == "bytea" ? ColumnReadOnlyReason.Binary
                    : null;

                return new ColumnInfo
                {
                    CastType = r.CastType,
                    Column = new EditableColumn
                    {
                        Name = r.Name,
                        DataTypeName = r.DataTypeName,
                        Category = CategoryOf(r.BaseTypeName, r.BaseTypeCategory),
                        IsNullable = r.IsNullable,
                        KeyPosition = r.KeyPosition,
                        HasDefault = r.HasDef || identity is "a" or "d" || isGenerated,
                        ReadOnly = readOnly
                    }
                };
            }).ToList();

            return new TableInfo
            {
                Schema = schema,
                Table = table,
                Columns = columns,
                ByName = columns.ToDictionary(c => c.Column.Name, StringComparer.Ordinal),
                KeyColumns = columns.Where(c => c.Column.KeyPosition is not null).OrderBy(c => c.Column.KeyPosition).ToList()
            };
        }

        private static DbTypeCategory CategoryOf(string baseTypeName, string baseTypeCategory) => baseTypeName switch
        {
            "json" or "jsonb" => DbTypeCategory.Json,
            "bytea" => DbTypeCategory.Binary,
            _ => baseTypeCategory switch
            {
                "N" => DbTypeCategory.Number,
                "S" => DbTypeCategory.Text,
                "B" => DbTypeCategory.Boolean,
                "D" => DbTypeCategory.DateTime,
                _ => DbTypeCategory.Other
            }
        };

        private sealed class ColumnRow
        {
            public string Name { get; set; } = string.Empty;
            public string DataTypeName { get; set; } = string.Empty;
            public string CastType { get; set; } = string.Empty;
            public string BaseTypeName { get; set; } = string.Empty;
            public string BaseTypeCategory { get; set; } = string.Empty;
            public bool IsNullable { get; set; }
            public string? Identity { get; set; }
            public string? Generated { get; set; }
            public bool HasDef { get; set; }
            public int? KeyPosition { get; set; }
        }

        // PostgreSQL identifier quoting: wrap in double quotes and double any embedded quote. Same as the script
        // generator's (private there too).
        private static string QuoteIdentifier(string identifier)
        {
            if (string.IsNullOrWhiteSpace(identifier) || identifier.Contains('\0'))
            {
                throw new ArgumentException("Invalid identifier value.", nameof(identifier));
            }
            return "\"" + identifier.Replace("\"", "\"\"") + "\"";
        }

        private static string QualifiedName(string schema, string name)
            => $"{QuoteIdentifier(schema)}.{QuoteIdentifier(name)}";
    }
}
