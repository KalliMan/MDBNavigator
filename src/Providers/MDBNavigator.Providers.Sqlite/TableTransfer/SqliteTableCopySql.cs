using MDBNavigator.Providers.Abstractions;
using System.Globalization;
using System.Text;
using static MDBNavigator.Providers.Sqlite.SqliteIdentifier;

namespace MDBNavigator.Providers.Sqlite
{
    // Which column of a SQLite table goes into which one of another SQLite table.
    internal sealed record SqliteCopyColumn(SqliteEditColumn Source, SqliteEditColumn Target);

    // The rules of a copy from one SQLite table to another: the new table's definition, the columns, and what a value becomes. Pure, but for the look at a new table.
    internal static class SqliteTableCopySql
    {
        internal const string UseAScript = "Make the table with a script, and add the rows to it.";
        internal const string NotUnderstood = "The table's definition can't be copied to a new table. " + UseAScript;

        // ---- A new table ----

        // The source's own CREATE TABLE: types as written, defaults, checks, unique, collations, generated columns, STRICT, WITHOUT ROWID, AUTOINCREMENT.
        internal static string CreateTable(SqliteEditTable source, string name)
            => SqliteTableConstraints.Renamed(source.Definition, Quote(name)) ?? throw new InvalidScriptException(NotUnderstood);

        // Whether the new table is the old one without its foreign keys: the text was changed by hand, so SQLite is asked what it made of it.
        internal static bool IsSame(SqliteWork sourceWork, string source, SqliteWork targetWork, string target)
        {
            return Of(sourceWork, source, "SELECT name, type, \"notnull\", dflt_value, pk, hidden FROM temp.pragma_table_xinfo(?1) ORDER BY cid")
                    .SequenceEqual(Of(targetWork, target, "SELECT name, type, \"notnull\", dflt_value, pk, hidden FROM temp.pragma_table_xinfo(?1) ORDER BY cid"))
                && Indexes(sourceWork, source).SequenceEqual(Indexes(targetWork, target))
                && SqliteEditTable.Rows(targetWork, "SELECT 1 FROM temp.pragma_foreign_key_list(?1)", target).Count == 0;

            // Those that a key or UNIQUE makes.
            static IEnumerable<string> Indexes(SqliteWork work, string table) => Of(work, table,
                "SELECT i.origin, x.seqno, x.name, x.\"desc\", x.coll FROM temp.pragma_index_list(?1) i, temp.pragma_index_xinfo(i.name) x WHERE i.origin <> 'c' ORDER BY i.seq, x.seqno");

            static IEnumerable<string> Of(SqliteWork work, string table, string sql)
                => SqliteEditTable.Rows(work, sql, table).Select(row => string.Join('|', row.Select(value => value is null ? "-" : Quote(value))));
        }

        // SQLite computes a generated column itself.
        internal static List<SqliteCopyColumn> NewColumns(SqliteEditTable source, bool targetIsUtf8)
            => source.Columns.Where(column => !column.IsGenerated).Select(column => new SqliteCopyColumn(column, column with { IsUtf8 = targetIsUtf8 })).ToList();

        // ---- An existing table ----

        // Skipped: the source's columns that the target has no column for.
        internal static (List<SqliteCopyColumn> Columns, List<string> Skipped, List<string> Notes) ExistingColumns(SqliteEditTable source, SqliteEditTable target)
        {
            if (WhyNotInto(target) is { } reason)
            {
                throw new InvalidScriptException(reason);
            }
            var columns = new List<SqliteCopyColumn>();
            var skipped = new List<string>();
            var filled = new List<string>();
            foreach (var column in source.Columns)
            {
                if (Match(column.Name, source.Columns.Select(other => other.Name), target.Columns) is not { } match)
                {
                    skipped.Add(column.Name);
                }
                else if (match.IsGenerated)
                {
                    filled.Add(match.Name);
                }
                else
                {
                    columns.Add(new SqliteCopyColumn(column, match));
                }
            }
            if (columns.Count == 0)
            {
                throw new InvalidScriptException("The two tables have no column names in common, so there is nothing to copy.");
            }
            if (Missing(target, columns.Select(column => column.Target)).FirstOrDefault() is { } missing)
            {
                throw new InvalidScriptException(NeedsAValue(missing));
            }
            return (columns, skipped, filled.Count == 0 ? [] : [$"SQLite fills these columns of the target itself, so their values were not copied: {string.Join(", ", filled.Select(Quote))}."]);
        }

        // Why no rows can be added to the table, or null.
        internal static string? WhyNotInto(SqliteEditTable target) => target.ReadOnlyReason == SqliteEditTable.VirtualTable
            ? $"{target.Name} is a virtual table: SQLite's module for it keeps the rows, so nothing can be copied into it. A script can change it." : target.ReadOnlyReason;

        // The column of the same name, or else the only one that differs only in case, as the other copies do it.
        internal static SqliteEditColumn? Match(string name, IEnumerable<string> source, IReadOnlyList<SqliteEditColumn> target)
        {
            bool IsName(string other) => string.Equals(other, name, StringComparison.OrdinalIgnoreCase);
            if (target.FirstOrDefault(column => column.Name == name) is { } exact)
            {
                return exact;
            }
            var candidates = target.Where(column => IsName(column.Name)).ToList();
            return candidates.Count == 1 && source.Count(IsName) == 1 ? candidates[0] : null;
        }

        // The target's columns that need a value and get none. In most keys SQLite would keep a NULL.
        internal static IEnumerable<SqliteEditColumn> Missing(SqliteEditTable target, IEnumerable<SqliteEditColumn> written)
        {
            var names = written.Select(column => column.Name).ToHashSet(StringComparer.Ordinal);
            return target.Columns.Where(column => (!column.IsNullable || column.KeyPosition is not null) && !column.HasDefault && !column.IsRowNumber && !column.IsGenerated && !names.Contains(column.Name));
        }

        internal static string NeedsAValue(SqliteEditColumn column)
            => $"Column {column.Name} of the target {(column.KeyPosition is null ? "takes no NULL" : "is part of its key")} and has no default, and no column of the source goes into it.";

        // ---- A value ----

        // What is bound for a value, so that the target's column keeps it, or the end of a sentence that says why it can't. SQLite itself would take every value
        // and turn some into others. becameText: a number in a column for texts, which the result says.
        internal static (SqliteValue? Value, string? Problem) Keep(SqliteEditColumn target, SqliteValue? value, ref bool becameText)
        {
            switch (value?.Kind)
            {
                case null when target.IsRowNumber:
                    return (null, "it is NULL, and SQLite would store the next number instead");
                case SqliteValueKind.InvalidText when !target.IsUtf8:
                    return (null, "its bytes aren't UTF-8, and the target's file keeps texts in UTF-16, where they would be other characters");
                case SqliteValueKind.Integer when target.Affinity == SqliteAffinity.Text:
                case SqliteValueKind.Real when target.Affinity == SqliteAffinity.Text && double.IsFinite(value.Real):
                    becameText = true;
                    return (new(SqliteValueKind.Text, Text: value.Literal), null);
                case SqliteValueKind.Real when target.Affinity == SqliteAffinity.Text:
                    return (null, "it is an infinite number, and the target's column keeps texts");
                // 2^53 and the numbers around it: not every whole number of 64 bits is a floating-point number.
                case SqliteValueKind.Integer when target.Affinity == SqliteAffinity.Real && !IsKept(value.Integer):
                    return (null, $"the target's column of the type {target.TypeName} keeps about 16 digits of a number, and the value has more");
                // Of a text that isn't UTF-8 SQLite reads the bytes in front of the bad ones, too.
                case SqliteValueKind.Text or SqliteValueKind.InvalidText when target.Affinity is SqliteAffinity.Integer or SqliteAffinity.Real
                    && SqliteEditValue.BecomesANumber(value.Bytes is { } bytes ? Encoding.Latin1.GetString(bytes) : value.Text):
                    return (null, $"it is a text, and SQLite would make a number of it in the target's column of the type {target.TypeName}");
                default:
                    return (value, null);
            }
        }

        // The largest one is not: as a double it is one more, which has no 64-bit number.
        private static bool IsKept(long number) => (double)number < 9223372036854775808.0 && (long)(double)number == number;

        internal static string Problem(long row, SqliteCopyColumn column, string problem)
            => string.Create(CultureInfo.InvariantCulture, $"Row {row}, column {column.Source.Name}: {problem}.");
    }
}
