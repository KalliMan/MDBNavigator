using MDBNavigator.Providers.Abstractions;
using System.Globalization;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.Sqlite.SqliteIdentifier;

namespace MDBNavigator.Providers.Sqlite
{
    // Makes scripts that run from the texts SQLite keeps (sqlite_schema.sql). Pure, so every rule has a unit test.
    // SQLite keeps an object's CREATE statement as it was typed, without what stood before the name (IF NOT EXISTS, a schema,
    // comments) and without the semicolon. ALTER TABLE changes the text, so it is always the object as it is now.
    internal static class SqliteDefinitionScript
    {
        private const string NotReadable =
            "-- Shown as a comment: the app can't read this text as one statement for each object. Read it before you run it with another program.\n";

        private const string ChangedByEditor =
            "-- Shown as a comment: it has a special line break inside (such as a carriage return alone), which the editor would change. Then it could do something else.\n";

        private const string MixedInQuotes =
            "-- Shown as a comment: it has both kinds of line breaks, and one inside quotes. The editor makes them all one kind, which would change what is in the quotes.\n";

        // What bytes that aren't UTF-8 arrive as. Running the script would put these characters in their place for good.
        private const string NotDecoded = "-- Shown as a comment: it has characters the app can't read.\n";

        private const char ReplacementCharacter = (char)0xFFFD;

        private const string MadeBySqlite = "-- SQLite makes this table itself, and refuses this statement.\n";

        // The app's own lock: SqliteFileConnection refuses CREATE VIRTUAL TABLE.
        private const string VirtualTable = "-- This app doesn't make virtual tables: run this with another program.\n";

        private const string ReplaceView =
            "-- SQLite can't replace a view, so this drops it and makes it again: both or neither. If the new one fails, the old one stays.\n"
            + "-- To make a view with another name, delete the DROP line, or the old view is gone.\n";

        private const string RenameTriggers =
            "-- Then also give every trigger a new name, and put the new view's name after its ON.\n";

        // SQLite's own white space.
        private static readonly char[] WhiteSpace = [' ', '\t', '\n', '\r', '\f'];

        private static readonly HashSet<string> Constants = new(StringComparer.OrdinalIgnoreCase)
        {
            "NULL", "TRUE", "FALSE", "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMESTAMP"
        };

        // texts: the table's own, then those of its indexes and triggers.
        internal static string Table(IReadOnlyList<string> texts, bool isMadeBySqlite)
        {
            if (isMadeBySqlite)
            {
                return MadeBySqlite + AsComment(texts[0] + ";");
            }
            var newLine = NewLineFor(texts);
            return Runnable(texts, texts, newLine,
                statements => (IsVirtual(texts[0]) ? VirtualTable.ReplaceLineEndings(newLine) : "") + statements + newLine);
        }

        // texts: the view's own, then those of its triggers, which are gone when the view is dropped.
        internal static string View(string name, IReadOnlyList<string> texts)
        {
            var fromFile = texts.Append(name).ToList();
            var newLine = NewLineFor(fromFile);
            var start = (ReplaceView + (texts.Count > 1 ? RenameTriggers : "") + "BEGIN;\nDROP VIEW IF EXISTS ").ReplaceLineEndings(newLine);
            // The name goes in after the line breaks of the app's own lines are set: its own stay as they are.
            return Runnable(texts, fromFile, newLine,
                statements => $"{start}{Quote(name)};{newLine}{newLine}{statements}{newLine}{newLine}COMMIT;{newLine}");
        }

        // The script that "script" builds around the texts' statements, or the texts as a comment that says why it can't be offered to
        // run. fromFile: everything from the file that stands in the script.
        private static string Runnable(IReadOnlyList<string> texts, IReadOnlyList<string> fromFile, string newLine, Func<string, string> script)
        {
            var reason = fromFile.Any(EditorChanges) ? ChangedByEditor
                : fromFile.Any(text => text.Contains(ReplacementCharacter)) ? NotDecoded
                : null;
            if (reason is null)
            {
                var statements = texts.Select(text => Statement(text, newLine)).ToList();
                // When one of them can't be read, none is offered to run: a view would lose the trigger that is left out.
                if (statements.Contains(null))
                {
                    reason = NotReadable;
                }
                else
                {
                    var finished = script(string.Join(newLine + newLine, statements));
                    if (!HasMixedBreaksInQuotes(finished))
                    {
                        return finished;
                    }
                    reason = MixedInQuotes;
                }
            }
            return reason + AllAsComment(texts);
        }

        // The editor makes all line breaks of a script the kind that most of them are. So the app writes its own lines like the file's:
        // with \r\n when every line break from the file is one, and there is one. Then the script is of one kind.
        private static string NewLineFor(IReadOnlyList<string> fromFile)
            => fromFile.Any(text => text.Contains('\n')) && !fromFile.Any(HasLineFeedAlone) ? "\r\n" : "\n";

        private static bool HasLineFeedAlone(string text) => text.Replace("\r\n", "").Contains('\n');

        // With both kinds, the editor changes some. In a string or a quoted name that changes what it says: a view's literal, or the
        // table a trigger works on. Anywhere else a line break is white space, or ends a comment, whichever kind it is.
        private static bool HasMixedBreaksInQuotes(string script)
        {
            if (!script.Contains("\r\n") || !HasLineFeedAlone(script))
            {
                return false;
            }
            for (var i = 0; i < script.Length; i++)
            {
                var c = script[i];
                var next = i + 1 < script.Length ? script[i + 1] : '\0';
                var (isQuote, end) = c switch
                {
                    '-' when next == '-' => (false, "\n"),
                    '/' when next == '*' => (false, "*/"),
                    '\'' or '"' or '`' => (true, c.ToString()),
                    '[' => (true, "]"),
                    _ => (false, "")
                };
                if (end.Length == 0)
                {
                    continue;
                }
                var from = i + (isQuote ? 1 : 2);
                var found = from >= script.Length ? -1 : script.IndexOf(end, from, StringComparison.Ordinal);
                var last = found < 0 ? script.Length - 1 : found + end.Length - 1;
                if (isQuote && script.AsSpan(i, last - i + 1).Contains('\n'))
                {
                    return true;
                }
                i = last;
            }
            return false;
        }

        // One statement that the app wrote around names and defaults from the file. Its own line breaks are \n, so any \r is in one of those,
        // and the editor would change it.
        internal static string Checked(string statement)
            => statement.Contains('\r') || EditorChanges(statement) ? ChangedByEditor + AsComment(statement)
                : statement.Contains(ReplacementCharacter) ? NotDecoded + AsComment(statement)
                : IsOneStatement(statement) ? statement
                : NotReadable + AsComment(statement);

        // Tried in the editor: a lone \r becomes a line break, where a -- comment ends, and Unicode's two line separators are deleted when
        // the user follows the editor's advice. SQLite takes none of the three for the end of a line. Every other character stays as it is,
        // and the editor makes it visible.
        private static bool EditorChanges(string text)
            => text.Replace("\r\n", "\n").Any(c => c == '\r' || char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

        // SQLite writes these words itself, however they were typed.
        // The white space between them is SQLite's, which a file made by hand can have differently.
        internal static bool IsVirtual(string text) => Regex.IsMatch(text, @"^CREATE[ \t\n\r\f]+VIRTUAL[ \t\n\r\f]+TABLE[ \t\n\r\f]");

        // The text with its semicolon. After a -- comment that must stand on a line of its own, and a /* comment that was never closed,
        // which SQLite takes, has to be closed first. Null when the app's splitter wouldn't find exactly this one statement.
        internal static string? Statement(string text, string newLine = "\n")
        {
            text = text.Trim(WhiteSpace);
            string[] ends = text.Contains("/*") ? [";", newLine + ";", " */;"] : [";", newLine + ";"];
            return ends.Select(end => text + end).FirstOrDefault(IsOneStatement);
        }

        // Whether the last semicolon of the script ends its only statement: what follows must be the second one.
        private static bool IsOneStatement(string script)
        {
            try
            {
                return SqliteScriptSplitter.Split(script + "x") is [var first, { Text: "x" }] && first.Text == script[..^1].Trim(WhiteSpace);
            }
            catch (InvalidScriptException)
            {
                return false;
            }
        }

        // What stands for a column's default in an INSERT, where SQLite has no DEFAULT. text: dflt_value of PRAGMA table_xinfo, as it
        // was typed, without the brackets around an expression.
        // As a default, a name is a text (DEFAULT abc, DEFAULT "abc"); in an INSERT it would be a column.
        internal static string Default(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "NULL";
            }
            if (NameIn(text) is { } name)
            {
                return "'" + name.Replace("'", "''") + "'";
            }
            // An expression may end with a -- comment, which would take the comma after it along.
            return IsOneStatement(text + ";") ? text : text + "\n";
        }

        private static string? NameIn(string text)
        {
            var quote = text[0];
            if (quote is '"' or '`' or '[' && text.Length > 1)
            {
                var inner = text[1..^1];
                if (quote == '[')
                {
                    return text[^1] == ']' && !inner.Contains(']') ? inner : null;
                }
                // A quote inside is doubled. Any other one means that this is more than a name: "a" || "b".
                var doubled = new string(quote, 2);
                return text[^1] == quote && !inner.Replace(doubled, "").Contains(quote) ? inner.Replace(doubled, text[..1]) : null;
            }
            return !char.IsAsciiDigit(quote) && text.All(SqliteScriptSplitter.IsWordCharacter) && !Constants.Contains(text) ? text : null;
        }

        private static string AllAsComment(IReadOnlyList<string> texts) => AsComment(string.Join(";\n\n", texts) + ";");

        internal static string AsComment(string text)
            => string.Join('\n', text.Replace("\r\n", "\n").Split('\n', '\r').Select(line => "-- " + InComment(line))) + "\n";
    }
}
