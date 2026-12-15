using Dapper;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableData;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MDBNavigator.Providers.SqlServer
{
    // Reads a table's rows and writes changes back as the connection's own user, as PostgresTableEditor does. Values have
    // the text form of the query results (SqlServerCellValue) and travel as text; SqlServerEditValue says which text a
    // column takes, SqlServerTableEdits makes the statements. Names come from the catalog and are quoted; values go in as
    // parameters (Apply) and never into SQL text.
    internal sealed class SqlServerTableEditor : ITableEditor
    {
        // A filter, or a change that waits for a lock, can't hold a connection for ever. For a load, and for an apply as a
        // whole. Less than the 60 seconds after which the browser gives up (apiAgent.ts): otherwise the user would not learn
        // what became of the changes.
        private const int TimeoutSeconds = 45;

        private readonly SqlConnection _connection;

        public SqlServerTableEditor(SqlConnection connection)
        {
            _connection = connection;
        }

        // The table by its exact names, as a parameter each: no name is put into the text.
        private const string TheTable = "(SELECT o.object_id FROM sys.tables o JOIN sys.schemas s ON s.schema_id = o.schema_id WHERE s.name = @schema AND o.name = @table)";

        // One row per column; a table without columns of its own still gives one (Name is null). A graph table's own columns
        // ($node_id and the hidden ones) are left out, as in the tree's scripts. t: the column's type; b: the built-in type
        // under an alias type (and under sysname), which a CLR type doesn't have. A built-in type counts by its own name:
        // SQL Server 2025 says varbinary is under vector. A disabled primary key keeps no duplicates out, so it doesn't count.
        // Masked for this login: UNMASK can be granted and denied on the column, table, schema and database from SQL Server
        // 2022 on, and the check of the column takes them all into account; before (NULL) only on the database. A computed
        // column isn't marked as masked itself, but shows no real value either when it is made from a masked one; from which
        // ones the catalog doesn't say for sure, so every masked column of the table counts.
        // The triggers: what the review script says about them.
        private const string ColumnsSql = @"
SELECT c.name AS Name, COALESCE(t.name, b.name) AS TypeName, ISNULL(t.is_user_defined, 0) AS IsUserDefinedType,
       CASE WHEN t.is_user_defined = 0 AND t.name <> N'sysname' THEN t.name ELSE b.name END AS BaseTypeName,
       ISNULL(c.max_length, 0) AS MaxLength, ISNULL(c.precision, 0) AS Precision, ISNULL(c.scale, 0) AS Scale,
       c.collation_name AS Collation, ISNULL(c.is_ansi_padded, 1) AS IsAnsiPadded, ISNULL(c.is_nullable, 0) AS IsNullable, ISNULL(c.is_identity, 0) AS IsIdentity,
       CAST(CASE WHEN c.is_computed = 1 OR c.generated_always_type <> 0 OR c.is_column_set = 1 THEN 1 ELSE 0 END AS bit) AS IsComputed,
       CAST(CASE WHEN c.encryption_type IS NULL THEN 0 ELSE 1 END AS bit) AS IsEncrypted,
       CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.columns m
                              WHERE m.object_id = c.object_id AND m.is_masked = 1 AND (m.column_id = c.column_id OR c.is_computed = 1)
                                    AND COALESCE(HAS_PERMS_BY_NAME(QUOTENAME(s.name) + N'.' + QUOTENAME(o.name), N'OBJECT', N'UNMASK', m.name, N'COLUMN'),
                                                 HAS_PERMS_BY_NAME(DB_NAME(), N'DATABASE', N'UNMASK'), 0) = 0) THEN 1 ELSE 0 END AS bit) AS IsMasked,
       CAST(CASE WHEN c.default_object_id <> 0 THEN 1 ELSE 0 END AS bit) AS HasDefault,
       CAST(k.key_ordinal AS int) AS KeyPosition, o.is_memory_optimized AS IsMemoryOptimized,
       (SELECT COUNT(*) FROM sys.triggers r WHERE r.parent_id = o.object_id AND r.is_disabled = 0) AS Triggers,
       (SELECT COUNT(*) FROM sys.triggers r WHERE r.parent_id = o.object_id AND r.is_disabled = 0 AND r.is_instead_of_trigger = 1) AS InsteadOfTriggers
FROM sys.tables o
JOIN sys.schemas s ON s.schema_id = o.schema_id
LEFT JOIN sys.columns c ON c.object_id = o.object_id AND c.graph_type IS NULL
LEFT JOIN sys.types t ON t.user_type_id = c.user_type_id
LEFT JOIN sys.types b ON b.user_type_id = c.system_type_id
LEFT JOIN sys.indexes i ON i.object_id = o.object_id AND i.is_primary_key = 1 AND i.is_disabled = 0
LEFT JOIN sys.index_columns k ON k.object_id = i.object_id AND k.index_id = i.index_id AND k.column_id = c.column_id AND k.key_ordinal > 0
WHERE o.object_id = " + TheTable + @"
ORDER BY c.column_id;";

        private async Task<SqlServerEditTable> ReadTableAsync(string schema, string table, CancellationToken ct)
        {
            var rows = (await _connection.QueryAsync<SqlServerEditColumnRow>(SqlServerCommands.Command(ColumnsSql, new { schema, table }, ct))).ToList();
            return rows.Count == 0
                ? throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.")
                : new SqlServerEditTable(schema, table, rows);
        }

        // ---- Rows ----

        public async Task<TableRows> GetRows(string schema, string table, string? filter, int maxRows, int maxValueChars, CancellationToken ct = default)
        {
            var info = await ReadTableAsync(schema, table, ct);

            filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
            if (filter is not null && SqlServerFilter.Problem(filter) is { } problem)
            {
                throw new InvalidScriptException(problem);
            }

            var rows = new List<TableRow>();
            var hasMore = false;
            var readOnlyReason = info.ReadOnlyReason;
            if (info.Columns.Count > 0)
            {
                // SQL Server has no read-only transaction. This one is never committed, so what a filter changes here by way
                // of a function is undone.
                await using var transaction = (SqlTransaction)await _connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                await using (var command = NewCommand(SelectSql(info, filter, maxRows, maxValueChars), transaction))
                await using (var reader = await command.ExecuteReaderAsync(ct))
                {
                    while (await reader.ReadAsync(ct))
                    {
                        if (rows.Count == maxRows)
                        {
                            hasMore = true;
                            break;
                        }
                        rows.Add(ReadRow(reader, info, maxValueChars));
                        if (info.IsEditable && (reader.GetInt32(info.Columns.Count) == 1 || info.HasUnclearKey(rows[^1].Values)))
                        {
                            readOnlyReason = UnclearKey;
                        }
                    }
                }
                await transaction.RollbackAsync(ct);
            }

            return new TableRows
            {
                Columns = info.Columns.Select(c => c.Column).ToList(),
                HasPrimaryKey = info.IsEditable && readOnlyReason is null,
                ReadOnlyReason = readOnlyReason,
                Rows = rows,
                HasMore = hasMore
            };
        }

        private const string UnclearKey = "One of these rows has a key that reads like another one: with a character that can't be shown, or that its "
            + "column's character set has twice. So the rows can't be changed here. A filter that leaves that row out makes the others editable.";

        // maxRows + 1 and one character (or byte) more only tell "more than" from "exactly": they are read, then dropped.
        // Both numbers come from the application, never from the client.
        private static string SelectSql(SqlServerEditTable info, string? filter, int maxRows, int maxValueChars)
        {
            var select = new StringBuilder();
            select.Append(CultureInfo.InvariantCulture, $"SELECT TOP ({maxRows + 1}) {string.Join(", ", info.Columns.Select(c => Selected(c, maxValueChars)))}, {SqlServerTableEdits.IsKeyUnclear(info)}")
                .Append("\nFROM ").Append(info.QualifiedName).Append(info.Hint);
            if (filter is not null)
            {
                // On its own lines, so a -- comment at the end of the filter can't hide the closing parenthesis.
                select.Append("\nWHERE (\n").Append(filter).Append("\n)");
            }
            if (info.IsEditable)
            {
                select.Append("\nORDER BY ").Append(string.Join(", ", info.KeyColumns.Select(c => c.Quoted)));
            }
            return select.Append(';').ToString();
        }

        // Long values are cut by the server. BIN2 makes LEFT count UTF-16 units, as .NET does, whatever the column's collation.
        private static string Selected(SqlServerEditColumn column, int maxValueChars) => column.Kind switch
        {
            SqlServerEditKind.UnicodeText or SqlServerEditKind.AnsiText or SqlServerEditKind.Xml or SqlServerEditKind.Other
                => string.Create(CultureInfo.InvariantCulture, $"LEFT({SqlServerEditValue.AsText(column)} COLLATE Latin1_General_BIN2, {maxValueChars + 1})"),
            // Two hex digits a byte, after 0x.
            SqlServerEditKind.Bytes or SqlServerEditKind.HierarchyId or SqlServerEditKind.ClrBytes
                => string.Create(CultureInfo.InvariantCulture, $"SUBSTRING(CONVERT(varbinary(max), {column.Quoted}), 1, {maxValueChars / 2})"),
            _ => column.Quoted
        };

        private static TableRow ReadRow(SqlDataReader reader, SqlServerEditTable info, int maxValueChars)
        {
            var values = new string?[info.Columns.Count];
            List<int>? cut = null;
            for (var i = 0; i < values.Length; i++)
            {
                if (reader.IsDBNull(i))
                {
                    continue;
                }
                var text = Text(info.Columns[i].Kind switch
                {
                    // As SqlServerQueryRunner reads them: date would come as a DateTime, a long decimal would overflow.
                    SqlServerEditKind.Date => reader.GetFieldValue<DateOnly>(i),
                    SqlServerEditKind.Decimal => reader.GetSqlDecimal(i),
                    SqlServerEditKind.Money => reader.GetSqlMoney(i),
                    SqlServerEditKind.Variant => reader.GetSqlValue(i),
                    _ => reader.GetValue(i)
                });
                if (text.Length > maxValueChars)
                {
                    // Not between the two halves of a character outside the BMP.
                    text = text[..(char.IsHighSurrogate(text[maxValueChars - 1]) ? maxValueChars - 1 : maxValueChars)];
                    (cut ??= []).Add(i);
                }
                values[i] = text;
            }
            return new TableRow { Values = values, Cut = cut };
        }

        // The text the result grid shows for the value.
        internal static string Text(object value) => SqlServerCellValue.From(value) switch
        {
            bool b => b ? "true" : "false",
            var v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
        };

        // ---- Script ----

        public async Task<string> BuildScript(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var info = await ReadTableAsync(schema, table, ct);
            await ValidateAsync(info, changes, ct);

            return SqlServerTableEdits.Script(info, changes);
        }

        private async Task ValidateAsync(SqlServerEditTable info, IReadOnlyList<TableChange> changes, CancellationToken ct)
            => await CheckCodePagesAsync(SqlServerTableEdits.Validate(info, changes), ct);

        // SQL Server stores a character the column's code page doesn't have as another one or as '?', without a word. So it
        // is asked what it would store, for a number of values at a time (a command takes at most 2,100 parameters).
        private async Task CheckCodePagesAsync(IReadOnlyList<SqlServerCodePageValue> values, CancellationToken ct)
        {
            foreach (var chunk in values.Chunk(500))
            {
                await using var command = NewCommand("", null);
                command.CommandText = string.Join("\nUNION ALL\n", chunk.Select((value, i) =>
                {
                    var name = string.Create(CultureInfo.InvariantCulture, $"@p{i}");
                    command.Parameters.Add(new SqlParameter(name, SqlDbType.NVarChar, -1) { Value = value.Value });
                    var stored = $"CONVERT(varchar(max), {SqlServerEditValue.Collated(value.Column, name)})";
                    return $"SELECT {name[2..]}, CAST(DATALENGTH({stored}) AS int), CASE WHEN CONVERT(nvarchar(max), {stored}) COLLATE Latin1_General_BIN2 = {name} THEN 1 ELSE 0 END";
                }));
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var value = chunk[reader.GetInt32(0)];
                    if (SqlServerEditValue.CodePageProblem(value.Column, reader.GetInt32(1), reader.GetInt32(2) == 1) is { } problem)
                    {
                        throw SqlServerTableEdits.NotAsTyped(value.ChangeIndex, value.Column, problem);
                    }
                }
            }
        }

        // ---- Apply ----

        public async Task<int> Apply(string schema, string table, IReadOnlyList<TableChange> changes, CancellationToken ct = default)
        {
            var clock = Stopwatch.StartNew();
            var info = await ReadTableAsync(schema, table, ct);
            await ValidateAsync(info, changes, ct);

            var transaction = new SqlServerGuardedTransaction(_connection);
            int? changeIndex = null;
            try
            {
                await transaction.BeginAsync(ct);
                var affected = 0;
                foreach (var statement in SqlServerTableEdits.Statements(info, changes, literals: false))
                {
                    changeIndex = statement.ChangeIndex;
                    affected += await RunAsync(transaction, statement, TimeoutSeconds - (int)clock.Elapsed.TotalSeconds, ct);
                }
                changeIndex = null;
                await transaction.CommitAsync();
                return affected;
            }
            // Whatever it is: the transaction must not stay open, and the user must learn what became of the changes.
            catch (Exception ex)
            {
                var mayBeSaved = await transaction.UndoAsync();
                ct.ThrowIfCancellationRequested();
                throw Failure(changeIndex, ex, mayBeSaved);
            }
        }

        private static async Task<int> RunAsync(SqlServerGuardedTransaction transaction, SqlServerEditStatement statement, int secondsLeft, CancellationToken ct)
        {
            if (secondsLeft <= 0)
            {
                throw new TimeoutException();
            }
            var (rows, intact) = await transaction.RunAsync(statement.Sql, statement.Parameters, secondsLeft, ct);
            if (!intact)
            {
                throw new NotDoneException(TriggerRolledBack);
            }
            // Every statement is about one row. None: the row was changed or deleted since it was loaded, or the table didn't
            // take the new one.
            return rows == 1 ? rows
                : throw new NotDoneException(statement.Kind == TableChangeKind.Insert ? SqlServerTableEdits.RowNotTaken : RowChanged);
        }

        private const string RowChanged = SqlServerTableEdits.RowChanged + ". Nothing was saved; reload and try again.";
        // The UI adds no "Nothing was saved." to a text that says it.
        private const string TriggerRolledBack = "A trigger rolled the changes back, so nothing was saved, except what the trigger itself did after that.";
        // When something was committed before (a trigger of an earlier change), "nothing was saved" would be false.
        private const string TriggerRolledBackSome = "A trigger rolled this change back.";

        // The server did as it was told, and yet the change isn't made as asked. The message is for the user.
        private sealed class NotDoneException(string message) : Exception(message);

        private static TableChangeFailedException Failure(int? changeIndex, Exception ex, bool mayBeSaved)
        {
            switch (ex)
            {
                // With mayBeSaved the text must not say "nothing was saved" (the UI adds nothing then).
                case NotDoneException:
                    return new TableChangeFailedException(changeIndex,
                        !mayBeSaved ? ex.Message
                        : ex.Message == RowChanged ? SqlServerTableEdits.RowChanged
                        : ex.Message == TriggerRolledBack ? TriggerRolledBackSome
                        : ex.Message, null, mayBeSaved);
                // The commit is the one command without a change of its own that can wait long.
                case SqlException { Number: -2 } when changeIndex is null:
                    return new TableChangeFailedException(null, "SQL Server didn't confirm in time that it saved the changes.", null, mayBeSaved);
                case TimeoutException or SqlException { Number: -2 }:
                    return new TableChangeFailedException(changeIndex, string.Create(CultureInfo.InvariantCulture,
                        $"The changes took longer than {TimeoutSeconds} seconds and were stopped; another session may have locked the row."), null, mayBeSaved);
                // The trigger's own error, if it raised one, is in front of SQL Server's.
                case SqlException sql when !mayBeSaved && sql.Errors.Cast<SqlError>().Any(error => error.Number == SqlServerGuardedTransaction.EndedInTrigger):
                    return new TableChangeFailedException(changeIndex, new SqlServerErrorDescriber().Describe(sql) + "\n" + TriggerRolledBack);
                default:
                    return new TableChangeFailedException(changeIndex, ex.Message, ex, mayBeSaved);
            }
        }

        private SqlCommand NewCommand(string sql, SqlTransaction? transaction)
            => new(sql, _connection, transaction) { CommandTimeout = TimeoutSeconds };
    }
}
