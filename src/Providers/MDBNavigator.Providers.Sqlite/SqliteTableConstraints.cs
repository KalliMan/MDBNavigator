using MDBNavigator.Providers.Abstractions.Schema;

namespace MDBNavigator.Providers.Sqlite
{
    // A table's constraints, from its CREATE TABLE text: SQLite keeps their names and the CHECK conditions nowhere else. SQLite has
    // accepted the text, so this only has to find them. CONSTRAINT, PRIMARY, UNIQUE, CHECK, FOREIGN and REFERENCES can't be a name
    // without quotes in SQLite, so outside quotes and inner brackets they are always the keyword.
    internal static class SqliteTableConstraints
    {
        private static readonly string[] Order = ["PRIMARY KEY", "UNIQUE", "FOREIGN KEY", "CHECK"];

        // The longest text shown for a constraint without a name.
        private const int MaxTextLength = 100;

        // STRICT stands behind the bracket with the columns. PRAGMA table_list says it too, but looks into every view of the file for that.
        internal static bool IsStrict(string createTable)
        {
            var tokens = Tokens(createTable);
            var open = tokens.FindIndex(token => token.Is("("));
            return open >= 0 && tokens.Skip(Closing(tokens, open) + 1).Any(token => token.Is("STRICT"));
        }

        // Whether a constraint says what to do with a row that breaks it (ON CONFLICT REPLACE, say).
        internal static bool HasConflictRule(string createTable)
        {
            var tokens = Tokens(createTable);
            return tokens.Zip(tokens.Skip(1)).Any(pair => pair.First.Is("ON") && pair.Second.Is("CONFLICT"));
        }

        // A constraint without a name gets what it is about instead: its columns in brackets, for a foreign key also the other table,
        // for a CHECK its condition.
        internal static IReadOnlyList<TableConstraint> Read(string createTable)
            => Find(createTable)
                .Select(constraint => new TableConstraint { ConstraintName = constraint.Name ?? Shortened(constraint.Description), ConstraintType = constraint.Type })
                .OrderBy(constraint => Array.IndexOf(Order, constraint.ConstraintType))
                .ThenBy(constraint => constraint.ConstraintName, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(constraint => (constraint.ConstraintType, constraint.ConstraintName))
                .ToList();

        // The names of all foreign keys in the order they are declared, null for one without a name.
        internal static IReadOnlyList<string?> ForeignKeyNames(string createTable)
            => Find(createTable).Where(constraint => constraint.Type == "FOREIGN KEY").Select(constraint => constraint.Name).ToList();

        // Every constraint, in the order of the text.
        private static List<Found> Find(string createTable)
        {
            var tokens = Tokens(createTable);
            var found = new List<Found>();
            // CREATE VIRTUAL TABLE has its module's own arguments in the brackets, and CREATE TABLE ... AS no constraints.
            if (tokens.Count < 2 || !tokens[1].Is("TABLE"))
            {
                return found;
            }

            var i = tokens.FindIndex(token => token.Is("(")) + 1;
            while (i > 0 && i < tokens.Count && !tokens[i].Is(")"))
            {
                i = ReadElement(createTable, tokens, i, found) + 1;
            }
            return found;
        }

        // One column or one table constraint; returns the place of the comma or bracket after it.
        private static int ReadElement(string text, List<Token> tokens, int start, List<Found> found)
        {
            // A column's own constraints are about that column. Shortened here already: one column can have thousands of them.
            var column = Shortened($"({tokens[start].Name})");
            string? name = null;
            var i = start;
            for (; i < tokens.Count && !tokens[i].Is(",") && !tokens[i].Is(")"); i++)
            {
                var token = tokens[i];
                if (token.Is("("))
                {
                    i = Closing(tokens, i);
                }
                else if (token.Is("CONSTRAINT") && i + 1 < tokens.Count)
                {
                    name = tokens[++i].Name;
                }
                else if (token.Is("PRIMARY") || token.Is("UNIQUE"))
                {
                    // Of a table: the columns follow. Of a column: something else does.
                    var next = token.Is("PRIMARY") ? i + 2 : i + 1;
                    var columns = next < tokens.Count && tokens[next].Is("(") ? Between(text, tokens, next) : column;
                    Add(token.Is("PRIMARY") ? "PRIMARY KEY" : "UNIQUE", columns);
                }
                else if (token.Is("CHECK") && i + 1 < tokens.Count && tokens[i + 1].Is("("))
                {
                    Add("CHECK", Between(text, tokens, i + 1));
                }
                else if (token.Is("FOREIGN") && i + 2 < tokens.Count && tokens[i + 2].Is("("))
                {
                    column = Between(text, tokens, i + 2);
                    i = Closing(tokens, i + 2);
                }
                else if (token.Is("REFERENCES") && i + 1 < tokens.Count)
                {
                    Add("FOREIGN KEY", $"{column} → {tokens[++i].Name}");
                }
                // The name before these is theirs, and they aren't listed.
                else if (token.Is("NOT") || token.Is("NULL") || token.Is("DEFAULT") || token.Is("COLLATE") || token.Is("GENERATED") || token.Is("AS"))
                {
                    name = null;
                }
            }
            return i;

            void Add(string type, string description)
            {
                found.Add(new Found(type, name, description));
                name = null;
            }
        }

        private readonly record struct Found(string Type, string? Name, string Description);

        // The place of the bracket that closes the one at open.
        private static int Closing(List<Token> tokens, int open)
        {
            var depth = 0;
            for (var i = open; i < tokens.Count; i++)
            {
                depth += tokens[i].Is("(") ? 1 : tokens[i].Is(")") ? -1 : 0;
                if (depth == 0)
                {
                    return i;
                }
            }
            return tokens.Count - 1;
        }

        // As written, with its brackets, on one line.
        private static string Between(string text, List<Token> tokens, int open)
            => string.Join(' ', text[tokens[open].Start..tokens[Closing(tokens, open)].End].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        private static string Shortened(string text) => text.Length <= MaxTextLength ? text : text[..(MaxTextLength - 1)] + "…";

        // Text: the token as written, quotes included, so a quoted "check" isn't the keyword.
        internal readonly record struct Token(string Text, int Start, int End)
        {
            public bool Is(string word) => string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);

            public string Name => Text[0] switch
            {
                '"' or '`' or '\'' when Text.Length > 1 => Text[1..^1].Replace(new string(Text[0], 2), Text[..1]),
                '[' when Text.Length > 1 => Text[1..^1],
                _ => Text
            };
        }

        // Words, quoted names and texts, and single signs; no spaces and no comments.
        internal static List<Token> Tokens(string text)
        {
            var tokens = new List<Token>();
            for (var i = 0; i < text.Length;)
            {
                var start = i;
                var c = text[i];
                if (text.AsSpan(i).StartsWith("--"))
                {
                    i = After(text, "\n", i);
                    continue;
                }
                if (text.AsSpan(i).StartsWith("/*"))
                {
                    i = After(text, "*/", i + 2);
                    continue;
                }
                if (c is '"' or '`' or '\'')
                {
                    // A doubled quote is part of the name.
                    for (i = After(text, c.ToString(), i + 1); i < text.Length && text[i] == c; i = After(text, c.ToString(), i + 1))
                    {
                    }
                }
                else if (c == '[')
                {
                    i = After(text, "]", i + 1);
                }
                else if (IsWord(c))
                {
                    while (i < text.Length && IsWord(text[i]))
                    {
                        i++;
                    }
                }
                else
                {
                    i++;
                    if (c is ' ' or '\t' or '\r' or '\n' or '\f')
                    {
                        continue;
                    }
                }
                tokens.Add(new Token(text[start..i], start, i));
            }
            return tokens;
        }

        // SQLite takes every character beyond ASCII as part of a name.
        private static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c > 127;

        private static int After(string text, string end, int from)
        {
            var place = from < text.Length ? text.IndexOf(end, from, StringComparison.Ordinal) : -1;
            return place < 0 ? text.Length : place + end.Length;
        }
    }
}
