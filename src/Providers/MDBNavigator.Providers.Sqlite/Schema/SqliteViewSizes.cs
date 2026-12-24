namespace MDBNavigator.Providers.Sqlite
{
    // Which views SQLite may be asked for their columns, for autocomplete. To answer, it puts the text of every view that a view reads in
    // its place, again at each place, writes out every *, and looks each name up in every table; nothing can stop it meanwhile. With ten
    // views that each read the one before twice, and 2,000 columns, it needed 15 seconds and 1.1 GB. So the work is estimated here first,
    // from the texts alone. Only a first filter: SqliteViewColumns does the asking where the memory is limited and nobody waits for long.
    internal static class SqliteViewSizes
    {
        // With the views it reads put in, a view may have this many SELECTs.
        internal const int MaxSelects = 200;

        // And this many characters: a view that reads 300 others, one after the other, each with 1,800 characters, took 39 seconds.
        internal const int MaxCharacters = 500_000;

        // The columns that all * of a view stand for. 10,000 of them over 2,000 columns, 40 KB of text, took 3.4 GB.
        internal const int MaxStarColumns = 20_000;

        // Each word of a view times the columns it may have to be looked for in.
        internal const int MaxLookups = 50_000_000;

        private const long TooMuch = 1_000_000_000;

        // SQLite's own tables that a view may read, and how many columns they have. Their keys are given with the file's tables only when
        // nothing else in the file has a name like theirs (SqliteCompletion).
        internal static readonly IReadOnlyDictionary<string, int> OwnTables = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["SQLITE_SCHEMA"] = 5, ["SQLITE_MASTER"] = 5, ["SQLITE_SEQUENCE"] = 2, ["SQLITE_STAT1"] = 3
        };

        private readonly record struct Size(long Selects, long Characters)
        {
            public bool IsSmall => Selects <= MaxSelects && Characters <= MaxCharacters;
        }

        // Reads: the keys of the tables and views it reads, and in how many places. Times: how often its common table expressions are put in.
        internal sealed record View(string Name, long Selects, long Characters, long Stars, long Words, long OwnColumns, long Times,
            IReadOnlyList<(string Key, long Places)> Reads)
        {
            // columnsOf: how many columns a table or view has.
            public bool IsSmall(Func<string, int> columnsOf)
            {
                var columns = Reads.Aggregate(OwnColumns, (sum, read) => Math.Min(TooMuch, sum + read.Places * columnsOf(read.Key))) * Times;
                return Math.Min(TooMuch, columns) * Stars <= MaxStarColumns && Math.Min(TooMuch, columns) * Words <= MaxLookups;
            }
        }

        // The small ones, each after the views that it reads: SQLite keeps a view's columns, so no answer needs more than the view's own
        // size. Left out as well: a view that reads itself, which SQLite refuses. tables: the keys of the file's tables.
        internal static IReadOnlyList<View> Readable(IReadOnlyList<(string Name, string Sql)> views, IEnumerable<string> tables, CancellationToken ct = default)
        {
            var names = views.Select(view => Key(view.Name)).Concat(tables).ToHashSet(StringComparer.Ordinal);
            var all = new Dictionary<string, View>(StringComparer.Ordinal);
            foreach (var (name, sql) in views)
            {
                ct.ThrowIfCancellationRequested();
                all.TryAdd(Key(name), Look(name, sql, names));
            }

            var sizes = new Dictionary<string, Size>(StringComparer.Ordinal);
            var started = new HashSet<string>(StringComparer.Ordinal);
            var readable = new List<View>();
            // Not a method that calls itself: a file can have a chain of any length, and the end of the stack ends the app.
            var waiting = new Stack<string>();
            foreach (var first in all.Keys)
            {
                ct.ThrowIfCancellationRequested();
                waiting.Push(first);
                while (waiting.TryPeek(out var key))
                {
                    if (!sizes.ContainsKey(key) && started.Add(key))
                    {
                        foreach (var (read, _) in all[key].Reads.Where(read => all.ContainsKey(read.Key) && !started.Contains(read.Key)))
                        {
                            waiting.Push(read);
                        }
                        continue;
                    }
                    waiting.Pop();
                    if (!sizes.ContainsKey(key))
                    {
                        var size = Add(all[key], all, sizes);
                        sizes.Add(key, size);
                        if (size.IsSmall)
                        {
                            readable.Add(all[key]);
                        }
                    }
                }
            }
            return readable;
        }

        private static Size Add(View view, Dictionary<string, View> all, Dictionary<string, Size> sizes)
        {
            var (selects, characters) = (view.Selects, view.Characters);
            foreach (var (key, places) in view.Reads.Where(read => all.ContainsKey(read.Key)))
            {
                // One without a size is still being worked out: the view reads itself, perhaps through others.
                var read = sizes.GetValueOrDefault(key, new Size(TooMuch, TooMuch));
                selects = Math.Min(TooMuch, selects + places * read.Selects);
                characters = Math.Min(TooMuch, characters + places * read.Characters);
            }
            return new Size(Math.Min(TooMuch, selects * view.Times), Math.Min(TooMuch, characters * view.Times));
        }

        // What a view's own text has, and how often it reads which table or view. Every place that has the name counts, unless it can't be a
        // table's: rather too large than too small.
        private static View Look(string name, string sql, HashSet<string> names)
        {
            var tooLarge = new View(name, TooMuch, TooMuch, 0, 0, 0, 1, []);
            // A name that isn't valid UTF-8 comes with the replacement character, and which one it is can't be told here. SQLite takes a byte
            // order mark for a blank, the tokens here for a letter.
            if (sql.Length > MaxCharacters || sql.Contains((char)0xFFFD) || sql.Contains((char)0xFEFF))
            {
                return tooLarge;
            }

            var tokens = SqliteTableConstraints.Tokens(sql);
            var keys = tokens.Select(token => Key(token.Name)).ToList();
            // How often each name stands where a table can.
            var places = Tables(tokens).GroupBy(i => keys[i], StringComparer.Ordinal).ToDictionary(name => name.Key, name => (long)name.Count(), StringComparer.Ordinal);
            // The names of the file that aren't in the list. A crafted file can have views among them.
            if (places.Keys.Any(key => IsOwn(key) && !names.Contains(key)))
            {
                return tooLarge;
            }

            // A common table expression is put in at each place too, and each one that is read twice doubles what is in it.
            var times = 1L;
            foreach (var expression in Expressions(tokens, keys))
            {
                times = Math.Min(TooMuch, times * Math.Max(1, places.GetValueOrDefault(expression)));
            }
            // As many columns of its own as it has commas: SELECT 1, 2, 3 in brackets is a table too.
            return new View(name, tokens.Count(token => token.Is("SELECT") || token.Is("VALUES")), sql.Length, tokens.Count(token => token.Is("*")), tokens.Count,
                tokens.Count(token => token.Is(",")) + 1, times, places.Where(place => names.Contains(place.Key)).Select(place => (place.Key, place.Value)).ToList());
        }

        private static bool IsOwn(string key) => key.StartsWith("SQLITE_", StringComparison.Ordinal);

        // The names in front of AS (…), also with their columns in between, and with [NOT] MATERIALIZED.
        private static HashSet<string> Expressions(List<SqliteTableConstraints.Token> tokens, List<string> keys)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            // Where each open bracket is, and the last one that was closed: in one pass, because a text can be nothing but brackets.
            var open = new Stack<int>();
            var closed = -1;
            for (var i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Is("("))
                {
                    open.Push(i);
                }
                else if (tokens[i].Is(")") && open.Count > 0)
                {
                    closed = open.Pop();
                }
                else if (i > 0 && i + 1 < tokens.Count && tokens[i].Is("AS")
                    && (tokens[i + 1].Is("(") || tokens[i + 1].Is("NOT") || tokens[i + 1].Is("MATERIALIZED")))
                {
                    var name = tokens[i - 1].Is(")") ? closed - 1 : i - 1;
                    if (name >= 0)
                    {
                        found.Add(keys[name]);
                    }
                }
            }
            return found;
        }

        // Where the names of tables stand: after FROM, JOIN and IN, after a comma between tables, and in brackets around tables. The words that
        // end a list of tables here can't be a name without quotes in SQLite. WINDOW can (FROM t window, v), so it doesn't.
        private static IEnumerable<int> Tables(List<SqliteTableConstraints.Token> tokens)
        {
            // For each open bracket, whether a comma in it brings the next table.
            var inFrom = new Stack<bool>([false]);
            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                var isTable = false;
                if (token.Is("("))
                {
                    // FROM (t JOIN u), FROM ((t)). In front of a query too: its SELECT then ends the list.
                    isTable = i > 0 && (IsFrom(i - 1) || tokens[i - 1].Is("JOIN") || (inFrom.Peek() && (tokens[i - 1].Is(",") || tokens[i - 1].Is("("))));
                    inFrom.Push(isTable);
                }
                else if (token.Is(")"))
                {
                    if (inFrom.Count > 1)
                    {
                        inFrom.Pop();
                    }
                }
                else if (EndsTables.Contains(token.Text))
                {
                    inFrom.Pop();
                    inFrom.Push(false);
                }
                else if (IsFrom(i))
                {
                    inFrom.Pop();
                    inFrom.Push(true);
                    isTable = true;
                }
                else
                {
                    isTable = token.Is("JOIN") || token.Is("IN") || (token.Is(",") && inFrom.Peek());
                }

                // main.film
                var name = i + 2 < tokens.Count && tokens[i + 2].Is(".") ? i + 3 : i + 1;
                if (isTable && name < tokens.Count)
                {
                    yield return name;
                }
            }

            // Not of IS [NOT] DISTINCT FROM, which compares two values.
            bool IsFrom(int i) => tokens[i].Is("FROM") && !(i > 1 && tokens[i - 1].Is("DISTINCT") && (tokens[i - 2].Is("IS") || tokens[i - 2].Is("NOT")));
        }

        private static readonly HashSet<string> EndsTables = new(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "WHERE", "GROUP", "HAVING", "ORDER", "LIMIT", "UNION", "EXCEPT", "INTERSECT", "VALUES"
        };

        // As SQLite compares names: A to Z only, so É and é are two.
        internal static string Key(string name) => string.Create(name.Length, name, (key, from) =>
        {
            for (var i = 0; i < key.Length; i++)
            {
                key[i] = char.IsAsciiLetterLower(from[i]) ? (char)(from[i] - 32) : from[i];
            }
        });
    }
}
