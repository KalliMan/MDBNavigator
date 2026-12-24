using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableImport;
using System.Globalization;
using System.Text;
using static MDBNavigator.Providers.Sqlite.SqliteIdentifier;

namespace MDBNavigator.Providers.Sqlite
{
    // The SQL text of Import CSV, and which columns it writes. Pure. The script and the import share how a value is read
    // (SqliteImportColumn), so both store the same.
    internal static class SqliteTableImportSql
    {
        // The most rows in one INSERT of the script. More would make one huge statement; fewer, a long script.
        private const int RowsPerInsert = 100;

        // ---- The columns, in the order of the file's values ----

        internal static List<SqliteImportColumn> NewColumns(TableImportSpec spec)
        {
            // SQLite ignores the case of A to Z in names, and only of those.
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in spec.Columns.Select(column => column.Name))
            {
                if (!seen.TryAdd(Folded(name), name))
                {
                    throw new InvalidScriptException($"The columns {seen[Folded(name)]} and {name} have the same name for SQLite, which ignores upper and lower case.");
                }
            }
            return spec.Columns.Select(column => new SqliteImportColumn(column.Name, column.Type ?? throw new InvalidOperationException($"Column {column.Name} has no type."))).ToList();
        }

        // For the copy too.
        internal static string Folded(string name) => string.Concat(name.Select(c => char.IsAsciiLetterUpper(c) ? (char)(c | 0x20) : c));

        internal static List<SqliteImportColumn> ExistingColumns(TableImportSpec spec, SqliteEditTable table)
        {
            if (table.ReadOnlyReason is not null)
            {
                throw new InvalidScriptException(table.ReadOnlyReason == SqliteEditTable.VirtualTable
                    ? $"{table.Name} is a virtual table: SQLite's module for it keeps the rows, so a file can't be imported into it. A script can change it."
                    : table.ReadOnlyReason);
            }
            var columns = spec.Columns.Select(wanted => table.ByName.TryGetValue(wanted.Name, out var column)
                ? column.IsGenerated ? throw new InvalidScriptException($"Column {column.Name} is generated, so its values can't be imported.") : new SqliteImportColumn(column)
                : throw new InvalidScriptException($"Table {table.Name} has no column named {wanted.Name}.")).ToList();
            var written = columns.Select(column => column.Edit.Name).ToHashSet(StringComparer.Ordinal);
            return table.KeyColumns.FirstOrDefault(column => !column.IsRowNumber && !column.HasDefault && !column.IsGenerated && !written.Contains(column.Name)) is { } missing
                ? throw new InvalidScriptException($"Column {missing.Name} needs a value from the file: it is part of the primary key, and SQLite would save the rows with NULL in it.")
                : columns;
        }

        // ---- Statements ----

        // All columns take NULL, no key and no defaults: the file only says what the values look like.
        internal static string CreateTable(string table, IReadOnlyList<SqliteImportColumn> columns)
            => $"CREATE TABLE {Quote(table)} (\n    {string.Join(",\n    ", columns.Select(column => $"{column.Edit.Quoted} {column.NewType}"))}\n)";

        // ---- The script ----

        // What Import does, with the first rows as literals. rows: read by the columns. maxMemoryBytes: Sqlite:MaxMemoryBytes.
        internal static string Script(string table, IReadOnlyList<SqliteImportColumn> columns, IReadOnlyList<SqliteValue?[]> rows, bool moreRows, bool isNew, bool orAbort, long maxMemoryBytes)
        {
            var count = rows.Count.ToString("N0", CultureInfo.InvariantCulture);
            var script = new StringBuilder($"-- Import into {InComment(Quote(table))}: ");
            script.Append(moreRows ? $"the first {count} rows of the file. Import sends every row.\n" : $"{count} rows.\n");
            script.Append("-- For the sqlite3 program: type .bail on first, or it goes on after an error and saves the other rows")
                .Append(isNew ? ".\n" : ", and PRAGMA foreign_keys = ON; or it doesn't check them.\n");
            script.Append(SqliteTableEdits.Begin).Append(";\n");
            if (isNew)
            {
                script.Append('\n').Append(CreateTable(table, columns)).Append(";\n");
            }
            var insert = SqliteTableFill.InsertInto(table, columns.Select(column => column.Edit.Name), orAbort);
            foreach (var lines in Inserts(rows, maxMemoryBytes / 2))
            {
                script.Append('\n').Append(insert).Append(" VALUES\n").AppendJoin(",\n", lines).Append(";\n");
            }
            return script.Append("\nCOMMIT;").ToString();
        }

        // The rows' lines, by INSERT. This server lets a value or a row be the shorter, the more values the statement has to put together
        // (SqliteValueLimit), and each line break in a text is such a value. So an INSERT ends early when its longest row wouldn't fit any more.
        private static IEnumerable<List<string>> Inserts(IReadOnlyList<SqliteValue?[]> rows, long budget)
        {
            var lines = new List<string>();
            long cost = 0, longest = 0;
            foreach (var row in rows)
            {
                var (line, lineCost, bytes) = Line(row, asJson: false);
                if (lineCost * bytes > budget)
                {
                    // Too much even alone. As JSON a text costs little, but is harder to read.
                    (line, lineCost, bytes) = Line(row, asJson: true);
                }
                if (lines.Count == RowsPerInsert || (lines.Count > 0 && (cost + lineCost) * Math.Max(longest, bytes) > budget))
                {
                    yield return lines;
                    (lines, cost, longest) = ([], 0, 0);
                }
                lines.Add(line);
                cost += lineCost;
                longest = Math.Max(longest, bytes);
            }
            if (lines.Count > 0)
            {
                yield return lines;
            }
        }

        // One row in parentheses, what it costs, and how many bytes it has at most, in a file of any encoding.
        private static (string Line, long Cost, long Bytes) Line(SqliteValue?[] row, bool asJson)
        {
            // The row itself is put together, and then inserted.
            long cost = 2, bytes = 0;
            var literals = row.Select(value =>
            {
                var valueCost = 0;
                var literal = value is not { Kind: SqliteValueKind.Text } ? value?.Literal ?? "NULL" : SqliteSqlLiteral.Text(value.Text, asJson, out valueCost);
                cost += valueCost;
                // Up to 3 for a character. The literal itself is a value too.
                bytes += Math.Max(literal.Length, 3L * (value?.Text.Length ?? 0)) + 9;
                return literal;
            }).ToList();
            return ($"    ({string.Join(", ", literals)})", cost, bytes);
        }
    }
}
