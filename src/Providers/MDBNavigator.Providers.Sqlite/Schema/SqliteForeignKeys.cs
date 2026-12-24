using System.Text;
using Dapper;
using Microsoft.Data.Sqlite;

namespace MDBNavigator.Providers.Sqlite
{
    // Which tables may be asked for their foreign keys. SQLite compiles the whole answer first, with the names again for each column of each
    // key, and nothing can stop that: 20,000 keys at one column with a name of a million characters, a file of 1.2 MB, took 19 GB.
    internal static class SqliteForeignKeys
    {
        // Of a table's names in the answer together. 20,000 keys with names of 60 characters have less than 4 MB.
        internal const long MaxBytes = 100_000_000;

        // A shorter text can't reach MaxBytes.
        private const int ShortText = 5_000;

        // Reckoned high: a row for every comma and every REFERENCES, and in each one the longest name three times (column, table, column).
        internal static bool AreTooMany(string sql)
        {
            if (sql.Length <= ShortText || !sql.Contains("REFERENCES", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            var rows = 0L;
            var longest = 0L;
            // The table's own name, before the bracket, isn't in the answer.
            foreach (var token in SqliteTableConstraints.Tokens(sql).SkipWhile(token => !token.Is("(")))
            {
                rows += token.Is(",") || token.Is("REFERENCES") ? 1 : 0;
                longest = Math.Max(longest, Encoding.UTF8.GetByteCount(token.Text));
            }
            return rows * longest * 3 > MaxBytes;
        }

        // The numbers (rowid in sqlite_schema) of the file's tables with too many.
        internal static List<long> TablesWithTooMany(SqliteConnection connection)
            => connection.Query<(long Id, string Sql)>($@"
SELECT rowid, CAST(sql AS TEXT)
FROM sqlite_schema
WHERE type = 'table' AND {SqliteVirtualTable.IsOrdinarySql} AND length(sql) > {ShortText} AND sql LIKE '%REFERENCES%';", buffered: false)
                .Where(table => AreTooMany(table.Sql)).Select(table => table.Id).ToList();
    }
}
