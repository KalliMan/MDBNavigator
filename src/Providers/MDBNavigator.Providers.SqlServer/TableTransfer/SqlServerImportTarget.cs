using MDBNavigator.Providers.Abstractions.TableData;
using System.Globalization;
using System.Text;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // Where the rows of a file, or of a table of another database type (SqlServerTransferSql), go, and the SQL text for it:
    // the temporary tables, the new table, the INSERT, the script. Pure. The script and the import share how a value is
    // written (SqlServerImportColumn), so both store the same.
    internal sealed class SqlServerImportTarget
    {
        // SQL Server's limit for one table.
        internal const int MaxColumns = 1024;

        // A row of a temporary table must fit 8,060 bytes too, and a long value leaves about 26 bytes of itself there. So a
        // wide file goes into several tables, with the same row numbers.
        private const int ColumnsPerTable = 250;

        // Rows in one INSERT of the script. More would make one huge statement, and SQL Server takes at most 1,000.
        private const int RowsPerInsert = 100;

        private readonly SqlServerEditTable? _existing;
        private readonly bool _hasDatabaseTriggers;

        // columns: in the order of the file's values. existing: null when the import makes the table, and then
        // hasDatabaseTriggers: the database has triggers of its own, for changes like a new table.
        internal SqlServerImportTarget(string schema, string table, IReadOnlyList<SqlServerImportColumn> columns, SqlServerEditTable? existing, bool hasDatabaseTriggers = false)
        {
            Schema = schema;
            Table = table;
            Columns = columns;
            _existing = existing;
            _hasDatabaseTriggers = hasDatabaseTriggers;
        }

        internal string Schema { get; }
        internal string Table { get; }
        // For a message.
        internal string Name => $"{Schema}.{Table}";
        internal IReadOnlyList<SqlServerImportColumn> Columns { get; }
        internal bool IsNew => _existing is null;
        // Any that can run during the import, and end its transaction.
        internal bool HasTriggers => _existing?.HasTriggers ?? _hasDatabaseTriggers;

        // What the user does, for a message: "import" or "copy", as a noun and as a verb.
        internal string Action { get; init; } = "import";
        // A copy's new table: its CREATE TABLE, in place of the import's own (below), and what adds its primary key after the
        // rows. The second is null without a key; an import never has one.
        internal string? NewTable { get; init; }
        internal string? AddPrimaryKey { get; init; }

        private string QualifiedName => Qualified(Schema, Table);

        // ---- The temporary tables ----

        internal int StagingTables => (Columns.Count + ColumnsPerTable - 1) / ColumnsPerTable;

        internal static string StagingTable(int table) => string.Create(CultureInfo.InvariantCulture, $"#mdbnavigator_import_{table}");

        // Which of the columns one temporary table has.
        internal (int First, int Count) StagedColumns(int table)
            => (table * ColumnsPerTable, Math.Min(ColumnsPerTable, Columns.Count - table * ColumnsPerTable));

        internal string CreateStaging() => string.Join("\n", Enumerable.Range(0, StagingTables).Select(table =>
        {
            var (first, count) = StagedColumns(table);
            var columns = Enumerable.Range(first, count).Select(i => $", {Staged(i)} {Columns[i].StagedType} NULL");
            return $"CREATE TABLE {StagingTable(table)} (row int NOT NULL PRIMARY KEY{string.Concat(columns)});";
        }));

        private static string Staged(int column) => string.Create(CultureInfo.InvariantCulture, $"c{column}");

        // Finds the first value that can't be stored as it is, where only the server knows: characters above ASCII in a char,
        // varchar or text column (SqlServerEditValue.CodePageProblem), and xml. Gives its row, its column and the value's
        // beginning, and for a text the bytes it would have and whether it would stay the same. null when none of the columns needs it.
        internal string? FindProblem(IEnumerable<int> columns)
        {
            var checks = columns.Select(i =>
            {
                var (target, value, table) = (Columns[i].Target, Staged(i), StagingTable(i / ColumnsPerTable));
                if (target.Kind == SqlServerEditKind.Xml)
                {
                    return $"SELECT row, {value[1..]} AS col, LEFT({value}, 1000) AS value, NULL AS bytes, NULL AS same FROM {table} WHERE {value} IS NOT NULL AND TRY_CONVERT(xml, {value}, 1) IS NULL";
                }
                var stored = $"CONVERT(varchar(max), {SqlServerEditValue.Collated(target, value)})";
                var isSame = $"CONVERT(nvarchar(max), {stored}) COLLATE Latin1_General_BIN2 = {value}";
                var isTooLong = target.MaxBytes < 0 || target.BaseType == "text" ? "" : string.Create(CultureInfo.InvariantCulture, $" OR DATALENGTH({stored}) > {target.MaxBytes}");
                return $"SELECT row, {value[1..]} AS col, LEFT({value}, 1000) AS value, CAST(DATALENGTH({stored}) AS int) AS bytes, CASE WHEN {isSame} THEN 1 ELSE 0 END AS same FROM {table} WHERE {value} IS NOT NULL AND (NOT {isSame}{isTooLong})";
            }).ToList();
            return checks.Count == 0 ? null : $"SELECT TOP (1) row, col, value, bytes, same FROM (\n{string.Join("\nUNION ALL\n", checks)}\n) AS problems ORDER BY row, col;";
        }

        // ---- The table and its rows ----

        // An import's: all columns take NULL, no key and no defaults: the file only says what the values look like.
        internal string CreateTable()
            => NewTable ?? $"CREATE TABLE {QualifiedName} (\n    {string.Join(",\n    ", Columns.Select(column => $"{column.Target.Quoted} {column.Target.Type} NULL"))}\n);";

        // In the file's order, so that an identity column that isn't in the file numbers the rows in that order.
        internal string InsertStaged()
        {
            var first = StagingTable(0);
            var others = string.Concat(Enumerable.Range(1, StagingTables - 1).Select(table => $"\nJOIN {StagingTable(table)} ON {StagingTable(table)}.row = {first}.row"));
            // TABLOCK: a new table is the import's own, and SQL Server then writes less to the log.
            return $"{IdentityInsert("ON")}{InsertInto(IsNew ? " WITH (TABLOCK)" : _existing!.Hint)}\nSELECT {string.Join(", ", Columns.Select((column, i) => column.Stored(Staged(i))))}\nFROM {first}{others}\nORDER BY {first}.row;";
        }

        private string InsertInto(string? hint) => $"INSERT INTO {QualifiedName}{hint} ({string.Join(", ", Columns.Select(column => column.Target.Quoted))})";

        // SQL Server takes a file's numbers for an identity column only with this, and then moves the next number past them by
        // itself. For one table of a session at a time.
        private string IdentityInsert(string state)
            => Columns.Any(column => column.Target.Column.ReadOnly == ColumnReadOnlyReason.Identity) ? $"SET IDENTITY_INSERT {QualifiedName} {state};\n" : "";

        internal static string NotTaken(string rows) => $"The table did not take {rows}: one of its indexes leaves out duplicates (IGNORE_DUP_KEY)";

        // The values were read for the columns as the catalog had them before the file came. Whether they still are.
        internal bool IsStill(SqlServerEditTable now) => Shape(now) == Shape(_existing!);

        private static string Shape(SqlServerEditTable table) => string.Join("\n", table.Columns
            .Select(column => $"{column.Name}|{column.Type}|{column.Collation}|{column.KeepsTrailingBlanks}|{column.HasXmlSchema}|{column.Column.ReadOnly}").Append($"{table.HasInsteadOfTriggers}"));

        // ---- The script ----

        // What Import does, with the first rows as literals. rows: the texts that SqlServerImportColumn.Read gave for them.
        internal string Script(IReadOnlyList<string?[]> rows, bool moreRows)
        {
            var count = rows.Count.ToString("N0", CultureInfo.InvariantCulture);
            var script = new StringBuilder($"-- Import into {InComment(QualifiedName)}: ");
            script.Append(moreRows ? $"the first {count} rows of the file. Import sends every row.\n" : $"{count} rows.\n");
            if (IsNew && moreRows && Columns.Any(column => column.Target.Kind == SqlServerEditKind.Decimal))
            {
                script.Append("-- Import gives a decimal column more decimal places than here if a later row needs them.\n");
            }
            if (HasTriggers)
            {
                script.Append("-- If a trigger ends the transaction (COMMIT, ROLLBACK), this script can save a part of the rows, or none, without an error. Import guards against that.\n");
            }
            script.Append("SET XACT_ABORT ON;\nBEGIN TRY\nBEGIN TRANSACTION;\n");
            if (IsNew)
            {
                script.Append('\n').Append(CreateTable()).Append('\n');
            }
            if (rows.Count > 0)
            {
                script.Append('\n').Append(IdentityInsert("ON"));
                foreach (var chunk in rows.Chunk(RowsPerInsert))
                {
                    script.Append(InsertInto(_existing?.Hint)).Append(" VALUES\n").AppendJoin(",\n", chunk.Select(row =>
                        "    (" + string.Join(", ", row.Select((text, i) => text is null ? "NULL" : Columns[i].Stored(SqlServerSqlLiteral.For(text)))) + ")"));
                    script.Append(CultureInfo.InvariantCulture, $";\nIF @@ROWCOUNT <> {chunk.Length} THROW 50000, N'{NotTaken("every row")}.', 1;\n");
                }
                script.Append(IdentityInsert("OFF"));
            }
            script.Append("\nCOMMIT TRANSACTION;\nEND TRY\nBEGIN CATCH\nIF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;\nTHROW;\nEND CATCH;");
            return script.ToString();
        }
    }
}
