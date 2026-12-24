using MDBNavigator.Providers.Abstractions;
using SQLitePCL;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    // One column of the table being edited.
    internal sealed record SqliteEditColumn(string Name, string DeclaredType, SqliteAffinity Affinity)
    {
        internal string Quoted => SqliteIdentifier.Quote(Name);
        // Also in the tab, where nothing would look like a mistake.
        // In messages, too, which can reach the log: a type can have a million characters.
        internal string TypeName => DeclaredType.Length == 0 ? "no type" : DeclaredType.Length <= MaxTypeName ? DeclaredType
            : string.Concat(DeclaredType.AsSpan(0, char.IsHighSurrogate(DeclaredType[MaxTypeName - 1]) ? MaxTypeName - 1 : MaxTypeName), "…");
        private const int MaxTypeName = 100;
        // 1-based position in the primary key; null when not part of it.
        internal int? KeyPosition { get; init; }
        // The key is the row's number (INTEGER PRIMARY KEY), which SQLite gives a new row itself.
        internal bool IsRowNumber { get; init; }
        internal bool IsNullable { get; init; } = true;
        internal bool HasDefault { get; init; }
        internal bool IsGenerated { get; init; }
        // Compares texts byte by byte, as SQLite does unless the column says otherwise (COLLATE NOCASE).
        internal bool IsBinary { get; init; } = true;
        // The file keeps its texts in UTF-8.
        internal bool IsUtf8 { get; init; } = true;
    }

    // The table being edited.
    internal sealed class SqliteEditTable
    {
        internal SqliteEditTable(string name, IReadOnlyList<SqliteEditColumn> columns, bool hasConflictRule = false, string? readOnlyReason = null)
        {
            Name = name;
            Columns = columns;
            HasConflictRule = hasConflictRule;
            ReadOnlyReason = readOnlyReason;
            ByName = columns.ToDictionary(column => column.Name, StringComparer.Ordinal);
            KeyColumns = columns.Where(column => column.KeyPosition is not null).OrderBy(column => column.KeyPosition).ToList();
        }

        internal string Name { get; }
        internal string Quoted => SqliteIdentifier.Quote(Name);
        internal IReadOnlyList<SqliteEditColumn> Columns { get; }
        internal IReadOnlyDictionary<string, SqliteEditColumn> ByName { get; }
        // In key order.
        internal IReadOnlyList<SqliteEditColumn> KeyColumns { get; }
        // A constraint of the table says what to do instead of an error (ON CONFLICT REPLACE).
        internal bool HasConflictRule { get; }
        // Why the rows can't be changed although the table may have a primary key; null when they can, or when only the key is missing.
        internal string? ReadOnlyReason { get; }
        // Its CREATE TABLE, as the file keeps it.
        internal string Definition { get; init; } = "";
        internal bool IsStrict { get; init; }
        internal bool IsEditable => KeyColumns.Count > 0 && ReadOnlyReason is null;

        internal const string VirtualTable = "This is a virtual table: SQLite's module for it keeps the rows, so they can't be changed here. A script can change them.";
        internal const string InnerTable = "SQLite keeps the data of a virtual table in this table, so it can't be changed by hand.";

        // hidden 1: a virtual table's own helper columns; 2 and 3: generated columns. The key without an index of its own is the row's number.
        private const string ColumnsSql = @"
SELECT name, type, ""notnull"", dflt_value IS NOT NULL, pk, hidden,
       NOT EXISTS (SELECT 1 FROM temp.pragma_index_list(?1) WHERE origin = 'pk')
FROM temp.pragma_table_xinfo(?1)
WHERE hidden <> 1
ORDER BY cid";

        // Of the file that the work has open. The name is compared exactly, as everywhere: it comes from the tree.
        internal static SqliteEditTable Read(SqliteWork work, string schema, string table)
        {
            SqliteIdentifier.QuoteInput(schema, nameof(schema));
            SqliteIdentifier.QuoteInput(table, nameof(table));
            var found = schema == SqliteSchemaReader.MainSchema ? Rows(work, "SELECT sql FROM sqlite_schema WHERE type = 'table' AND name = ?1", table) : [];
            if (found.Count == 0)
            {
                throw new DatabaseObjectNotFoundException($"Table {schema}.{table} was not found.");
            }
            var createTable = found[0][0] ?? "";
            // Before SQLite is asked anything about the table: a virtual one's module starts then, which in a changed file can take any time. Some
            // aren't asked at all. The other settings are back on for whatever the work does next.
            var isVirtual = SqliteVirtualTable.IsVirtual(work, table, createTable);
            var isUtf8 = IsUtf8(work);
            var isStrict = SqliteTableConstraints.IsStrict(createTable);
            List<SqliteEditColumn> ReadColumns() => Rows(work, ColumnsSql, table).Select(row =>
            {
                var position = int.Parse(row[4]!);
                var type = row[1] ?? "";
                return new SqliteEditColumn(row[0]!, type, SqliteEditValue.AffinityOf(type, isStrict))
                {
                    KeyPosition = position > 0 ? position : null,
                    IsRowNumber = position > 0 && row[6] == "1",
                    IsNullable = row[2] == "0",
                    HasDefault = row[3] == "1",
                    IsGenerated = row[5] is "2" or "3",
                    IsBinary = IsBinary(work, table, row[0]!),
                    IsUtf8 = isUtf8,
                };
            }).ToList();
            var columns = isVirtual ? SqliteVirtualTable.WhileOff(work, ReadColumns) : ReadColumns();
            return new SqliteEditTable(table, columns, SqliteTableConstraints.HasConflictRule(createTable),
                SqliteDefinitionScript.IsVirtual(createTable) ? VirtualTable : IsInner(work, table) ? InnerTable : null)
            {
                Definition = createTable, IsStrict = isStrict
            };
        }

        // How the file keeps its texts.
        internal static bool IsUtf8(SqliteWork work) => Rows(work, "PRAGMA encoding", null)[0][0] == "UTF-8";

        private static bool IsBinary(SqliteWork work, string table, string column)
        {
            work.Must(raw.sqlite3_table_column_metadata(work.Database, SqliteSchemaReader.MainSchema, table, column, out _, out var collation, out _, out _, out _));
            return string.Equals(collation, "BINARY", StringComparison.OrdinalIgnoreCase);
        }

        // Asked of SQLite, which refuses to prepare a change to such a table (SQLITE_DBCONFIG_DEFENSIVE). Nothing runs.
        // Without triggers and foreign keys: with them, preparing also compiles every trigger, key and view that hangs on the table. That can
        // take gigabytes, and an error in one of them would keep the rows from being shown.
        private static bool IsInner(SqliteWork work, string table)
        {
            int[] settings = [raw.SQLITE_DBCONFIG_ENABLE_FKEY, raw.SQLITE_DBCONFIG_ENABLE_TRIGGER];
            var before = settings.Select(setting =>
            {
                // -1 only asks.
                work.Must(raw.sqlite3_db_config(work.Database, setting, -1, out var value));
                return value;
            }).ToArray();
            try
            {
                foreach (var setting in settings)
                {
                    work.Must(raw.sqlite3_db_config(work.Database, setting, 0, out _));
                }
                using var prepared = work.Prepare(Encoding.UTF8.GetBytes($"DELETE FROM {SqliteIdentifier.Quote(table)} WHERE 0"), 0, out _);
                return false;
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_ERROR)
            {
                // Any other error is about something else, an index on an unknown function perhaps. The rows can be read all the same.
                return ex.Message.EndsWith("may not be modified", StringComparison.Ordinal);
            }
            finally
            {
                for (var i = 0; i < settings.Length; i++)
                {
                    raw.sqlite3_db_config(work.Database, settings[i], before[i], out _);
                }
            }
        }

        // Rows of the catalog, as texts.
        internal static List<string?[]> Rows(SqliteWork work, string sql, string? parameter)
        {
            using var prepared = work.Prepare(Encoding.UTF8.GetBytes(sql), 0, out _);
            if (parameter is not null)
            {
                work.Must(raw.sqlite3_bind_text(prepared, 1, parameter));
            }
            var rows = new List<string?[]>();
            int result;
            while ((result = raw.sqlite3_step(prepared)) == raw.SQLITE_ROW)
            {
                rows.Add(Enumerable.Range(0, raw.sqlite3_column_count(prepared)).Select(i => raw.sqlite3_column_text(prepared, i).utf8_to_string()).ToArray());
            }
            work.Must(result);
            return rows;
        }
    }
}
