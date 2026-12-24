using Dapper;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite
{
    // Who may be asked for a table's columns, and where. For an ordinary table SQLite looks into its own list. For a virtual one it starts the
    // table's module, and a module can read other tables for the answer: when one of those is a view, SQLite compiles it, with every view it
    // reads, and nothing can stop that. A file of 16 KB took 48 seconds. So only a SqliteWork asks a virtual table, with its place, its
    // memory limit and a time after which nobody waits for it any more (SqliteWorkReads). The rules here are an extra in front of that: they
    // leave out what would only hold a place for long.
    internal static class SqliteVirtualTable
    {
        // A longer text is left alone too.
        internal const int MaxText = 100_000;

        internal const string Refusal = "The columns of this table can't be read safely: it is a virtual table that takes them from a view or another virtual table, of a kind this app doesn't know, "
            + "or in a file whose list of tables wasn't written by SQLite alone. SQLite could need too much memory and time to work them out.";

        internal const string NameRefusal = "The columns of this table can't be read safely: its name isn't valid text, or the file has another table or view that this app can't tell from it.";

        private static readonly string[] FullText3 = ["content", "docsize", "segdir", "segments", "stat"];
        private static readonly string[] FullText5 = ["config", "content", "data", "docsize", "idx"];
        private static readonly string[] Geometry = ["node", "parent", "rowid"];

        // The modules of this build, and what each calls the tables that it keeps a virtual table's data in: its name, "_" and one of these. The last two
        // show another table's index: their columns are always the same, and they read nothing before a query does.
        private static readonly Dictionary<string, string[]> InnerTableEndings = new(StringComparer.OrdinalIgnoreCase)
        {
            ["fts3"] = FullText3, ["fts4"] = FullText3, ["fts5"] = FullText5, ["rtree"] = Geometry, ["rtree_i32"] = Geometry, ["geopoly"] = Geometry, ["fts4aux"] = [], ["fts5vocab"] = []
        };

        private static readonly string[] AllEndings = [.. InnerTableEndings.Values.SelectMany(endings => endings).Distinct()];

        // SQLite begins every ordinary table's text like this itself, whatever was typed, also after ALTER TABLE. What a changed file has
        // instead can be a virtual table in another spelling (two blanks, a comment), so everything else counts as one.
        internal static bool IsOrdinary(string? sql) => sql?.StartsWith("CREATE TABLE ", StringComparison.OrdinalIgnoreCase) == true;

        // The same in SQL.
        internal const string IsOrdinarySql = "coalesce(sql, '') LIKE 'CREATE TABLE %'";

        // The names of the tables that these virtual tables may keep their data in.
        internal static HashSet<string> InnerTables(IEnumerable<string> virtualTables)
            => virtualTables.SelectMany(table => AllEndings.Select(ending => $"{table}_{ending}")).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Bytes that aren't valid UTF-8 are read as the replacement character, so two names can be one here.
        internal static bool IsReadable(string name) => !name.Contains((char)0xFFFD);

        // What a file's list of tables is worth. Only a program that writes into sqlite_schema makes one that isn't Clean.
        internal enum Catalog
        {
            Clean,
            // It has a kind of object that the app would overlook and SQLite doesn't ("VIEW"): only ordinary tables may be asked.
            OddKinds,
            // It has names that the app can't tell apart: one with a zero character, at which SQLite stops reading, or one that is there twice (SQLite
            // skips a second one with IF NOT EXISTS). Nothing in the file may be asked: what looks like a table can be anything.
            OddNames
        }

        // Runs a query without parameters: on a connection of its own, or on the one of a SqliteWork (SqliteEditTable.Rows).
        private delegate List<string?[]> Ask(string sql);

        private static Ask By(SqliteConnection connection) => sql =>
        {
            using var reader = connection.ExecuteReader(sql);
            var rows = new List<string?[]>();
            while (reader.Read())
            {
                rows.Add(Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetString(i)).ToArray());
            }
            return rows;
        };

        internal static Catalog Look(SqliteConnection connection) => Look(By(connection));

        private static Catalog Look(Ask ask) => ask(LookQuery)[0][0] switch
        {
            "0" => Catalog.Clean,
            "1" => Catalog.OddKinds,
            _ => Catalog.OddNames
        };

        private const string LookQuery = @"
SELECT CASE
    WHEN EXISTS (SELECT 1 FROM sqlite_schema WHERE typeof(name) <> 'text' OR instr(name, char(0)) > 0)
        OR EXISTS (SELECT 1 FROM sqlite_schema WHERE coalesce(type, '') NOT IN ('index', 'trigger') GROUP BY name COLLATE NOCASE HAVING count(*) > 1) THEN 2
    WHEN EXISTS (SELECT 1 FROM sqlite_schema WHERE coalesce(type, '') NOT IN ('table', 'index', 'view', 'trigger')) THEN 1
    ELSE 0 END;";

        // The keys (SqliteViewSizes.Key) of the file's ordinary tables and views, and of its views and virtual tables; SQLite's own among them. A
        // table that a module reads when it starts is in both when it has a computed column.
        internal sealed record Names(IReadOnlySet<string> NotVirtual, IReadOnlySet<string> Others);

        internal static Names ReadNames(SqliteConnection connection) => ReadNames(By(connection));

        private static Names ReadNames(Ask ask)
        {
            var names = ask($"SELECT name, type = 'view', type = 'table' AND {IsOrdinarySql} FROM sqlite_schema WHERE type IN ('table', 'view');")
                .Select(row => (Name: row[0]!, IsView: row[1] == "1", IsOrdinary: row[2] == "1")).ToList();
            return new Names(names.Where(row => row.IsView || row.IsOrdinary).Select(row => SqliteViewSizes.Key(row.Name)).ToHashSet(StringComparer.Ordinal),
                names.Where(row => !row.IsOrdinary).Select(row => SqliteViewSizes.Key(row.Name)).Concat(Computed(ask)).ToHashSet(StringComparer.Ordinal));
        }

        // SQLite and its modules never make such a table with a computed column. In a changed file starting the module would run whatever functions
        // the column names, and nothing ends them: the place would be held for as long as the file wants.
        private static IEnumerable<string> Computed(Ask ask) => ask(ReadAtStartQuery).Select(row => (Name: row[0]!, Sql: row[1]))
            .Where(table => table.Sql is null || SqliteTableConstraints.Tokens(table.Sql).Any(token => token.Is("AS"))).Select(table => SqliteViewSizes.Key(table.Name));

        private static readonly string ReadAtStartQuery = $@"
SELECT name, CASE WHEN length(sql) <= {MaxText} THEN CAST(sql AS TEXT) END
FROM sqlite_schema
WHERE type = 'table' AND {IsOrdinarySql} AND (name LIKE '%\_config' ESCAPE '\' OR name LIKE '%\_node' ESCAPE '\' OR name LIKE '%\_parent' ESCAPE '\' OR name LIKE '%\_rowid' ESCAPE '\'
    OR name = 'sqlite_stat1' COLLATE NOCASE);";

        // For the columns of one table, found in this file: whether a SqliteWork has to ask. Throws when nobody may.
        internal static bool NeedsWork(SqliteConnection connection, string name, string? sql) => IsVirtual(By(connection), name, sql);

        // The same on a work that is going to ask: true for a virtual table, which is asked with WhileOff.
        internal static bool IsVirtual(SqliteWork work, string name, string? sql) => IsVirtual(query => SqliteEditTable.Rows(work, query, null), name, sql);

        private static bool IsVirtual(Ask ask, string name, string? sql)
        {
            var catalog = Look(ask);
            if (!IsReadable(name) || catalog == Catalog.OddNames)
            {
                throw new SqliteFileException(NameRefusal, raw.SQLITE_ERROR);
            }
            if (IsOrdinary(sql))
            {
                return false;
            }
            if (catalog != Catalog.Clean || !IsWorthAsking(name, sql ?? "", ReadNames(ask)))
            {
                throw new SqliteFileException(Refusal, raw.SQLITE_ERROR);
            }
            return true;
        }

        // Whether a SqliteWork should ask this virtual table. In a file whose list is Clean.
        internal static bool IsWorthAsking(string name, string sql, Names names)
        {
            if (sql.Length > MaxText || !IsReadable(name) || !IsReadable(sql) || Read(name, sql) is not var (module, arguments)
                || !InnerTableEndings.TryGetValue(module, out var endings)
                || endings.Any(ending => names.Others.Contains(SqliteViewSizes.Key($"{name}_{ending}"))))
            {
                return false;
            }
            // R-tree reads the statistics for its inner table.
            if (endings == Geometry)
            {
                return !names.Others.Contains("SQLITE_STAT1");
            }
            // Only these take their columns from what content= names, if they have none of their own. FTS5 needs its columns in the text. A view there
            // is an error then (SwitchOff), but a virtual table would be started too.
            return endings != FullText3 || arguments.Select(Content).All(content => content is null or "" || names.NotVirtual.Contains(SqliteViewSizes.Key(content)));
        }

        // SQLITE_DBCONFIG_ENABLE_VIEW; the library has no name for it.
        private const int EnableView = 1015;

        // For the connection of a SqliteWork, before it asks a virtual table. A module prepares statements that change its inner tables when it
        // starts, and SQLite compiles all that hangs on those: other tables' foreign keys, their triggers, and the views that these read. None of it
        // is needed for the columns. Never while a user's statement or a change runs on the connection: it would leave out the keys and triggers (WhileOff).
        internal static void SwitchOff(sqlite3 database)
        {
            Switch(database, raw.SQLITE_DBCONFIG_ENABLE_FKEY, on: false);
            Switch(database, raw.SQLITE_DBCONFIG_ENABLE_TRIGGER, on: false);
            Switch(database, EnableView, on: false);
        }

        // Asks a virtual table on a work that goes on to do something else on its connection. After an error nothing is switched on again: whoever
        // gets one here ends the work, which closes the connection.
        internal static T WhileOff<T>(SqliteWork work, Func<T> ask)
        {
            SwitchOff(work.Database);
            T result;
            try
            {
                result = ask();
            }
            catch (SqliteFileException ex) when (IsAboutViews(ex))
            {
                throw new SqliteFileException(Refusal, raw.SQLITE_ERROR);
            }
            catch (SqliteFileException ex) when (ex.SqliteErrorCode == raw.SQLITE_NOMEM)
            {
                throw new SqliteFileException(SqliteWorkReads.TooLarge, raw.SQLITE_NOMEM);
            }
            // As SqliteFileConnection opens every file.
            Switch(work.Database, raw.SQLITE_DBCONFIG_ENABLE_FKEY, on: true);
            Switch(work.Database, raw.SQLITE_DBCONFIG_ENABLE_TRIGGER, on: true);
            SwitchOnViews(work.Database);
            return result;
        }

        // What SQLite says when it would have to look into a view while they are switched off.
        internal static bool IsAboutViews(SqliteFileException error) => error.Message.StartsWith("access to view ", StringComparison.Ordinal);

        // For asking views afterwards. Those that were started stay started, and asking a view needs neither keys nor triggers.
        internal static void SwitchOnViews(sqlite3 database) => Switch(database, EnableView, on: true);

        private static void Switch(sqlite3 database, int option, bool on)
        {
            SqliteException.ThrowExceptionForRC(raw.sqlite3_db_config(database, option, on ? 1 : 0, out var isOn), database);
            if (isOn != (on ? 1 : 0))
            {
                throw new InvalidOperationException($"SQLite didn't take the setting {option}.");
            }
        }

        // The value of content=, read as the module reads it: the option is what stands before the first =, and the quotes come off the value.
        private static string? Content(string argument)
        {
            var equals = argument.IndexOf('=');
            if (equals < 0 || !argument[..equals].Trim().Equals("content", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            var value = argument[(equals + 1)..];
            var quote = value.Length == 0 ? ' ' : value[0] == '[' ? ']' : value[0];
            if (quote is not ('"' or '`' or '\'' or ']'))
            {
                return value;
            }
            var end = 1;
            // A doubled quote is part of the name.
            while ((end = value.IndexOf(quote, end)) > 0 && end + 1 < value.Length && value[end + 1] == quote)
            {
                end += 2;
            }
            return (end < 0 ? value[1..] : value[1..end]).Replace(new string(quote, 2), quote.ToString());
        }

        // The module and its arguments, each as it is written; null when the text isn't what SQLite writes. In one pass.
        internal static (string Module, List<string> Arguments)? Read(string name, string sql)
        {
            var tokens = SqliteTableConstraints.Tokens(sql);
            // SQLite ends the text at a zero character, and takes a byte order mark for a blank.
            if (sql.Contains((char)0) || sql.Contains((char)0xFEFF) || tokens.Count < 6 || !tokens[0].Is("CREATE") || !tokens[1].Is("VIRTUAL") || !tokens[2].Is("TABLE")
                || SqliteViewSizes.Key(tokens[3].Name) != SqliteViewSizes.Key(name) || !tokens[4].Is("USING"))
            {
                return null;
            }

            var arguments = new List<string>();
            var depth = 0;
            var start = -1;
            for (var i = 6; i < tokens.Count && (i == 6 || depth > 0); i++)
            {
                depth += tokens[i].Is("(") ? 1 : tokens[i].Is(")") ? -1 : 0;
                if (depth == 0 || (depth == 1 && (i == 6 || tokens[i].Is(","))))
                {
                    if (start >= 0)
                    {
                        arguments.Add(sql[tokens[start].Start..tokens[i - 1].End]);
                    }
                    start = -1;
                }
                else if (start < 0)
                {
                    start = i;
                }
            }
            return (tokens[5].Name, arguments);
        }

        // Whether SQLite keeps this table for a virtual one, by its name, as SQLite tells it. Asking SQLite means preparing a DROP, which compiles more than that:
        // a view that a changed file has in place of its statistics, too.
        internal static bool IsInnerTable(SqliteConnection connection, string name)
        {
            var end = name.LastIndexOf('_');
            return end > 0 && connection.Query<(string Name, string Sql)>(
                    $"SELECT name, CAST(sql AS TEXT) FROM sqlite_schema WHERE type = 'table' AND NOT {IsOrdinarySql} AND sql IS NOT NULL AND name = @Table COLLATE NOCASE;", new { Table = name[..end] })
                .Any(table => ModuleOf(table.Name, table.Sql) is { } module && InnerTableEndings.TryGetValue(module, out var endings)
                    && endings.Contains(name[(end + 1)..], StringComparer.OrdinalIgnoreCase));
        }

        // Only the beginning of the text is looked at, however long it is.
        internal static string? ModuleOf(string name, string sql)
            => Read(name, sql.Length > MaxText + name.Length ? sql[..(MaxText + name.Length)] : sql)?.Module;
    }
}
