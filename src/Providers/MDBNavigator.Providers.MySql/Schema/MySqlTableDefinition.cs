using System.Globalization;

namespace MDBNavigator.Providers.MySql
{
    // One column's line of SHOW CREATE TABLE, as far as information_schema.COLUMNS doesn't give it, or not as SQL (MySQL escapes the
    // quotes of an expression there). The SQL texts are the server's own.
    internal sealed class MySqlColumnDefinition
    {
        internal string Name { get; init; } = "";
        // With its limits: varchar(20), int unsigned, enum('a','b').
        internal string Type { get; init; } = "";
        // What follows DEFAULT: 'x', 5, NULL, CURRENT_TIMESTAMP(3), (uuid()), on MariaDB also uuid() or nextval(`db`.`seq`).
        internal string? Default { get; set; }
        // The expression with its brackets.
        internal string? Generated { get; set; }
        internal bool IsStored { get; set; }
        // What follows ON UPDATE.
        internal string? OnUpdate { get; set; }
        // With its quotes.
        internal string? Comment { get; set; }
        internal bool IsInvisible { get; set; }
        // MySQL's SRID of a spatial column. MariaDB doesn't show its own.
        internal string? Srid { get; set; }
        // MariaDB's json: longtext with this check.
        internal bool IsJson { get; set; }
        internal bool HasCheck { get; set; }
        // MariaDB: the start or end of a row in a table with history.
        internal bool IsRowPeriod { get; set; }
        // The first word that this class doesn't know: the column can't be made again for sure.
        internal string? Unknown { get; set; }
    }

    // One part of the primary key: `name`, `name`(10), `name` DESC. HasPeriod: `name` WITHOUT OVERLAPS, which is no column.
    internal sealed record MySqlKeyPart(string Name, string Text, bool HasPeriod);

    // The text of SHOW CREATE TABLE, taken apart. It must have been made with an empty sql_mode: names in backticks, backslash
    // escapes, nothing left out. Pure, so it has unit tests.
    internal sealed class MySqlTableDefinition
    {
        internal List<MySqlColumnDefinition> Columns { get; } = [];
        internal IReadOnlyList<MySqlKeyPart> PrimaryKey { get; private set; } = [];
        // The names of what a copy doesn't make.
        internal List<string> UniqueKeys { get; } = [];
        internal List<string> Indexes { get; } = [];
        internal List<string> ForeignKeys { get; } = [];
        internal List<string> Checks { get; } = [];
        internal bool IsPartitioned { get; private set; }
        internal bool HasHistory { get; private set; }
        internal bool HasPeriod { get; private set; }
        // ENCRYPTION='Y' of MySQL, ENCRYPTED=YES of MariaDB.
        internal bool IsEncrypted { get; private set; }
        // The number the next row gets, when it isn't 1.
        internal string? NextAutoIncrement { get; private set; }
        // With its quotes.
        internal string? Comment { get; private set; }

        private enum Kind { Name, String, Group, Comma, Word }

        // Text: a name without its backticks; everything else as it stands.
        private readonly record struct Token(Kind Kind, string Text, int Start, int End)
        {
            internal bool Is(string word) => Kind == Kind.Word && Text.Equals(word, StringComparison.OrdinalIgnoreCase);
        }

        internal static MySqlTableDefinition Parse(string text)
        {
            var definition = new MySqlTableDefinition();
            var tokens = Tokens(text);
            var body = tokens.FindIndex(token => token.Kind == Kind.Group);
            if (body < 0)
            {
                throw new FormatException("SHOW CREATE TABLE has no column list.");
            }
            foreach (var element in Elements(tokens[body].Text))
            {
                definition.AddElement(element, tokens[body].Text);
            }
            definition.ReadOptions(tokens.Skip(body + 1).ToList());
            return definition;
        }

        private void AddElement(List<Token> tokens, string text)
        {
            var first = tokens[0];
            if (first.Kind == Kind.Name)
            {
                Columns.Add(Column(tokens, text));
            }
            else if (first.Is("PRIMARY"))
            {
                PrimaryKey = Elements(tokens.First(token => token.Kind == Kind.Group).Text)
                    .Select(part => new MySqlKeyPart(part[0].Text, KeyPartText(part), part.Any(token => token.Is("WITHOUT")))).ToList();
            }
            else if (first.Is("PERIOD"))
            {
                HasPeriod = true;
            }
            else
            {
                var name = tokens.FirstOrDefault(token => token.Kind == Kind.Name).Text ?? "";
                var list = tokens.Any(token => token.Is("FOREIGN")) ? ForeignKeys
                    : tokens.Any(token => token.Is("CHECK")) ? Checks
                    : first.Is("UNIQUE") || first.Is("CONSTRAINT") ? UniqueKeys
                    : Indexes;
                list.Add(name);
            }
        }

        private static string KeyPartText(List<Token> part)
            => MySqlIdentifier.Quote(part[0].Text) + string.Concat(part.Skip(1).Select(token => token.Kind == Kind.Group ? token.Text : " " + token.Text));

        private static MySqlColumnDefinition Column(List<Token> tokens, string text)
        {
            var i = 2;
            while (i < tokens.Count && (tokens[i].Kind == Kind.Group || tokens[i].Is("UNSIGNED") || tokens[i].Is("ZEROFILL")))
            {
                i++;
            }
            var column = new MySqlColumnDefinition { Name = tokens[0].Text, Type = text[tokens[1].Start..tokens[i - 1].End] };
            while (i < tokens.Count)
            {
                var token = tokens[i++];
                Token? Next() => i < tokens.Count ? tokens[i] : null;
                switch (token.Kind == Kind.Word ? token.Text.ToUpperInvariant() : "")
                {
                    case "NULL" or "VISIBLE" or "VIRTUAL" or "AUTO_INCREMENT" or "COMPRESSED":
                        break;
                    case "CHARACTER":
                        // CHARACTER SET x
                        i += 2;
                        break;
                    case "COLLATE" or "STORAGE" or "COLUMN_FORMAT":
                        i++;
                        break;
                    // NOT NULL, and MySQL's NOT SECONDARY.
                    case "NOT":
                        i++;
                        break;
                    case "INVISIBLE":
                        column.IsInvisible = true;
                        break;
                    case "STORED":
                        column.IsStored = true;
                        break;
                    case "DEFAULT":
                        var start = tokens[i].Start;
                        var end = tokens[i++].End;
                        // The first word of the next clause ends the expression.
                        while (Next() is { } more && !(more.Kind == Kind.Word && AfterDefault.Contains(more.Text)))
                        {
                            end = more.End;
                            i++;
                        }
                        column.Default = text[start..end];
                        break;
                    case "ON":
                        // ON UPDATE CURRENT_TIMESTAMP(3)
                        i++;
                        column.OnUpdate = tokens[i++].Text;
                        if (Next() is { Kind: Kind.Group } digits)
                        {
                            column.OnUpdate += digits.Text;
                            i++;
                        }
                        break;
                    case "COMMENT":
                        column.Comment = tokens[i++].Text;
                        break;
                    case "SRID":
                        column.Srid = tokens[i++].Text;
                        break;
                    case "GENERATED":
                        // GENERATED ALWAYS AS (…), or on MariaDB … AS ROW START.
                        i += 2;
                        if (Next() is { Kind: Kind.Group } expression)
                        {
                            column.Generated = expression.Text;
                            i++;
                        }
                        else
                        {
                            column.IsRowPeriod = true;
                            i += 2;
                        }
                        break;
                    case "CHECK":
                        if (tokens[i++].Text == $"(json_valid({MySqlIdentifier.Quote(column.Name)}))")
                        {
                            column.IsJson = true;
                        }
                        else
                        {
                            column.HasCheck = true;
                        }
                        break;
                    // WITHOUT SYSTEM VERSIONING
                    case "WITHOUT" or "WITH":
                        i += 2;
                        break;
                    default:
                        column.Unknown ??= token.Text;
                        break;
                }
            }
            return column;
        }

        private static readonly HashSet<string> AfterDefault = new(StringComparer.OrdinalIgnoreCase)
        {
            "ON", "COMMENT", "INVISIBLE", "VISIBLE", "CHECK", "WITHOUT", "WITH", "STORAGE", "COLUMN_FORMAT", "SRID", "AUTO_INCREMENT", "NOT", "COLLATE"
        };

        private void ReadOptions(List<Token> tokens)
        {
            for (var i = 0; i < tokens.Count; i++)
            {
                // Word, "=", value: "=" ends a word (Tokens), so AUTO_INCREMENT=77 is one word, "=" and one more.
                if (tokens[i].Is("AUTO_INCREMENT") && i + 2 < tokens.Count && tokens[i + 2].Text.All(char.IsAsciiDigit))
                {
                    NextAutoIncrement = tokens[i + 2].Text;
                }
                else if (tokens[i].Is("COMMENT") && i + 2 < tokens.Count && tokens[i + 2].Kind == Kind.String && Comment is null && !IsPartitioned)
                {
                    Comment = tokens[i + 2].Text;
                }
                // MariaDB has it in backticks.
                else if (tokens[i].Text.Equals("ENCRYPTED", StringComparison.OrdinalIgnoreCase) && i + 2 < tokens.Count && tokens[i + 2].Is("YES")
                    || tokens[i].Is("ENCRYPTION") && i + 2 < tokens.Count && tokens[i + 2].Text.Equals("'Y'", StringComparison.OrdinalIgnoreCase))
                {
                    IsEncrypted = true;
                }
                else if (tokens[i].Is("PARTITION"))
                {
                    IsPartitioned = true;
                }
                else if (tokens[i].Is("VERSIONING"))
                {
                    HasHistory = true;
                }
            }
        }

        // What stands between the commas of a (…).
        private static List<List<Token>> Elements(string group)
        {
            var elements = new List<List<Token>> { new() };
            foreach (var token in Tokens(group, 1, group.Length - 1))
            {
                if (token.Kind == Kind.Comma)
                {
                    elements.Add([]);
                }
                else
                {
                    elements[^1].Add(token);
                }
            }
            return elements.Where(element => element.Count > 0).ToList();
        }

        private static List<Token> Tokens(string text) => Tokens(text, 0, text.Length);

        // Executable comments (/*!80023 INVISIBLE */, /*M!100301 COMPRESSED*/) are read as if they were none.
        private static List<Token> Tokens(string text, int from, int to)
        {
            var tokens = new List<Token>();
            var i = from;
            while (i < to)
            {
                var c = text[i];
                var start = i;
                if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (c == '/' && i + 1 < to && text[i + 1] == '*')
                {
                    i = text.IndexOf('!', i) + 1;
                    while (i < to && char.IsAsciiDigit(text[i]))
                    {
                        i++;
                    }
                }
                else if (c == '*' && i + 1 < to && text[i + 1] == '/')
                {
                    i += 2;
                }
                else if (c == ',')
                {
                    tokens.Add(new Token(Kind.Comma, ",", start, ++i));
                }
                else if (c == '=')
                {
                    tokens.Add(new Token(Kind.Word, "=", start, ++i));
                }
                else if (c is '`' or '\'')
                {
                    i = SkipQuoted(text, i);
                    tokens.Add(c == '`' ? new Token(Kind.Name, text[(start + 1)..(i - 1)].Replace("``", "`"), start, i)
                        : new Token(Kind.String, text[start..i], start, i));
                }
                else if (c == '(')
                {
                    i = SkipGroup(text, i);
                    tokens.Add(new Token(Kind.Group, text[start..i], start, i));
                }
                else
                {
                    while (i < to && !char.IsWhiteSpace(text[i]) && text[i] is not (',' or '=' or '`' or '\'' or '(' or ')') && !(text[i] == '*' && i + 1 < to && text[i + 1] == '/'))
                    {
                        i++;
                    }
                    // Nothing that a server writes: go on rather than stay here for ever.
                    i = Math.Max(i, start + 1);
                    tokens.Add(new Token(Kind.Word, text[start..i], start, i));
                }
            }
            return tokens;
        }

        // The place after the closing quote.
        private static int SkipQuoted(string text, int at)
        {
            var quote = text[at];
            for (var i = at + 1; i < text.Length; i++)
            {
                if (text[i] == '\\' && quote != '`')
                {
                    i++;
                }
                else if (text[i] == quote)
                {
                    if (i + 1 < text.Length && text[i + 1] == quote)
                    {
                        i++;
                    }
                    else
                    {
                        return i + 1;
                    }
                }
            }
            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"SHOW CREATE TABLE has an open quote at {at}."));
        }

        // The place after the closing bracket.
        private static int SkipGroup(string text, int at)
        {
            var depth = 0;
            for (var i = at; i < text.Length; i++)
            {
                switch (text[i])
                {
                    case '(':
                        depth++;
                        break;
                    case ')' when --depth == 0:
                        return i + 1;
                    case '\'' or '`' or '"':
                        i = SkipQuoted(text, i) - 1;
                        break;
                }
            }
            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"SHOW CREATE TABLE has an open bracket at {at}."));
        }
    }
}
