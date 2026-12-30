using MDBNavigator.Providers.Abstractions;
using System.Text;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    internal enum MySqlObjectKind
    {
        Table,
        View,
        Procedure,
        Function
    }

    // What SHOW CREATE said about one object.
    // Text: null when the server doesn't show it to this user.
    // SqlMode: the mode a procedure or function was made with; the server keeps it and writes the text by its rules. Null for
    // a table or view, which has none.
    // IsServersOwn: a view of information_schema that the server itself has no text for.
    // Triggers: the names of a table's triggers, which its script doesn't make. Null for anything but a table, and when the user has
    // no TRIGGER privilege: the server then lists none.
    internal sealed record MySqlDefinition(MySqlObjectKind Kind, string Name, string? Text, string? SqlMode = null, bool IsServersOwn = false,
        IReadOnlyList<string>? Triggers = null);

    // The session the scripts are made in. One that runs them later starts the same.
    // CurrentUser: CURRENT_USER(), user@host without quotes.
    internal sealed record MySqlSession(string CurrentUser, string SqlMode, bool IsMariaDb);

    // Writes the script of a table, view, procedure or function from the server's own text. Pure, so every rule has a unit test.
    internal static partial class MySqlDefinitionScript
    {
        private const string NoBackslashEscapes = "NO_BACKSLASH_ESCAPES";

        // More than one definition: a procedure and a function may have the same name, and the tree's request doesn't say which
        // one it is about.
        internal static string Build(IReadOnlyList<MySqlDefinition> definitions, MySqlSession session)
            => (definitions.Count > 1 ? BothKinds(definitions[0].Name) : "") + string.Join("\n", definitions.Select(definition => Build(definition, session)));

        internal static string BothKinds(string name) => InComment($"-- {Quote(name)} is a procedure and a function: both are here.") + "\n";

        private static string Build(MySqlDefinition definition, MySqlSession session)
        {
            if (definition.Text is not { } text)
            {
                return NotShown(definition, session.IsMariaDb) + "\n";
            }

            // The server's text has no blanks at its ends except those of a body.
            text = Runnable(text.Trim(' ', '\t', '\n', '\v', '\f', '\r'), definition.Kind, session.IsMariaDb);
            var mode = definition.SqlMode ?? TableMode(text, session.SqlMode);

            var comments = new StringBuilder();
            var isRoutine = definition.Kind is MySqlObjectKind.Procedure or MySqlObjectKind.Function;
            if (isRoutine && !session.IsMariaDb)
            {
                comments.Append(DropFirst(definition));
            }
            if (definition.Triggers is { Count: > 0 } triggers)
            {
                comments.Append(TriggersLeftOut(triggers));
            }
            if (definition.Kind != MySqlObjectKind.Table && HasAnotherDefiner(text, session.CurrentUser))
            {
                comments.Append("-- Its DEFINER is another user, so only an administrator may run this. Without the DEFINER clause you become the owner.\n");
            }

            // A routine always says the mode it was made in, as mysqldump does: the script may be run on another server, whose
            // sessions have another mode, and the routine would behave differently there (a value too long for a column is cut or
            // refused, || is a concatenation or an OR). A mode word that server doesn't know gives an error at the SET line.
            // A table or view says its mode only when that differs from the session's. With a quote after a backslash the text is only
            // right in its own mode, so it says it too, and the delimiter keeps the text in one piece until the server reads it.
            var hasEscapedQuote = EscapedQuote().IsMatch(text);
            var setsMode = isRoutine || hasEscapedQuote || mode != session.SqlMode;
            var script = new StringBuilder();
            if (setsMode)
            {
                script.Append("SET @old_sql_mode = @@sql_mode, sql_mode = '").Append(ModeText(mode)).Append("';\n");
            }
            // The delimiter stands on a line of its own: the text may end with a -- comment.
            if (isRoutine || hasEscapedQuote)
            {
                var delimiter = DelimiterFor(text);
                script.Append($"DELIMITER {delimiter}\n{text}\n{delimiter}\nDELIMITER ;\n");
            }
            else
            {
                script.Append(text).Append(";\n");
            }
            if (setsMode)
            {
                script.Append("SET sql_mode = @old_sql_mode;\n");
            }

            // Where the two modes differ and there is such a quote, the whole script would run rightly, but a part of it without the
            // SET line wouldn't: under DELIMITER the server gets the semicolons too, and a string could become a statement.
            return (!hasEscapedQuote || HasSameRules(mode, session)) && IsReadAsOne(script.ToString(), text, setsMode, session)
                ? comments.Append(script).ToString()
                : comments
                    .Append("-- Shown as a comment: the app can't run this text safely, because its quotes follow another sql_mode than this server's sessions have.\n")
                    .Append("-- Read it before you run it with another client.\n")
                    .Append(AsComment(script.ToString())).Append('\n').ToString();
        }

        // As SQL Server's script says it ("The table has more than this script makes"). The names come from the server, so the
        // whole line goes through InComment: a name with a line break can't leave the comment.
        private static string TriggersLeftOut(IReadOnlyList<string> triggers)
            => InComment($"-- The table has more than this script makes: triggers {string.Join(", ", triggers.Select(Quote))}.") + "\n";

        // The text of a table or view is always written with backslash escapes, whatever the session's mode (seen on both servers).
        private static string TableMode(string text, string sessionMode)
            => text.Contains('\\') ? string.Join(',', sessionMode.Split(',').Where(name => name != NoBackslashEscapes)) : sessionMode;

        // As stored, the text fails where it comes from ("already exists"). A view can be replaced on both servers, a procedure
        // or function only on MariaDB. Both keep the privileges given on it. A table can't be replaced without losing its rows.
        private static string Runnable(string text, MySqlObjectKind kind, bool isMariaDb)
            => (kind == MySqlObjectKind.View || (isMariaDb && kind != MySqlObjectKind.Table)) && text.StartsWith("CREATE ", StringComparison.Ordinal)
                ? "CREATE OR REPLACE" + text["CREATE".Length..]
                : text;

        // MySQL only. The statement is there to be uncommented, so it must have the exact name: with one that can't stand in a
        // comment, there is none.
        private static string DropFirst(MySqlDefinition definition)
        {
            var name = Quote(definition.Name);
            var first = "-- MySQL can't replace it: in the same database, drop it first. That also removes the privileges given on it,\n"
                + "-- and if the CREATE then fails, it is gone.\n";
            return InComment(name) == name ? first + $"-- DROP {Word(definition.Kind).ToUpperInvariant()} IF EXISTS {name};\n" : first;
        }

        private static string NotShown(MySqlDefinition definition, bool isMariaDb) => InComment("-- " + WhyNotShown(definition, isMariaDb));

        // Why the server shows no text, in a sentence for the user. Also for Convert to….
        internal static string WhyNotShown(MySqlDefinition definition, bool isMariaDb)
            => $"The definition of the {Word(definition.Kind)} {Quote(definition.Name)} is not shown: " + definition.Kind switch
            {
                _ when definition.IsServersOwn => "it is one of the server's own and has none.",
                MySqlObjectKind.Table => "this user needs a privilege on the whole table, for example SELECT.",
                MySqlObjectKind.View => "this user needs the SHOW VIEW and SELECT privileges on it.",
                _ => $"this user isn't its owner (DEFINER) and needs the {(isMariaDb ? "SHOW CREATE ROUTINE" : "SHOW_ROUTINE")} privilege."
            };

        private static string Word(MySqlObjectKind kind) => kind switch
        {
            MySqlObjectKind.Table => "table",
            MySqlObjectKind.View => "view",
            MySqlObjectKind.Procedure => "procedure",
            _ => "function"
        };

        // The first " DEFINER=" is the clause: nothing that could hold another stands before it. A routine made with ANSI_QUOTES
        // has its names in "".
        private static bool HasAnotherDefiner(string text, string currentUser)
        {
            const string clause = " DEFINER=";
            var at = text.IndexOf(clause, StringComparison.Ordinal);
            var split = currentUser.LastIndexOf('@');
            if (at < 0 || split < 0)
            {
                return false;
            }
            var own = $"{Quote(currentUser[..split])}@{Quote(currentUser[(split + 1)..])} ";
            var rest = text.AsSpan(at + clause.Length);
            return !rest.StartsWith(own, StringComparison.Ordinal) && !rest.StartsWith(own.Replace('`', '"'), StringComparison.Ordinal);
        }

        // One that isn't in the text at all, not even in a string or a comment.
        internal static string DelimiterFor(string text)
        {
            var delimiter = "$$";
            for (var n = 1; text.Contains(delimiter, StringComparison.Ordinal); n++)
            {
                delimiter = $"${n}$";
            }
            return delimiter;
        }

        // A list of words. Whatever else a server sends, it can't end the string.
        internal static string ModeText(string mode) => string.Concat(mode.Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or ','));

        // A quote after an odd number of backslashes: the only place where the modes disagree about the end of a string.
        [GeneratedRegex(@"(?<!\\)(\\\\)*\\['""]", RegexOptions.CultureInvariant)]
        private static partial Regex EscapedQuote();

        private static bool HasSameRules(string mode, MySqlSession session)
            => MySqlScriptRules.From(mode, session.IsMariaDb) == MySqlScriptRules.From(session.SqlMode, session.IsMariaDb);

        // Whether the app's own splitter finds the server's text as one whole statement. It reads the whole script by the mode the
        // session starts with; the SET line doesn't change that. With NO_BACKSLASH_ESCAPES on one side only, a string can end
        // elsewhere, and what follows it would run as SQL of its own.
        // A lone '\r' is read as a line break here, because the editor turns it into one before the script is run.
        private static bool IsReadAsOne(string script, string text, bool setsMode, MySqlSession session)
        {
            try
            {
                var statements = MySqlScriptSplitter.Split(WithLineBreaks(script), MySqlScriptRules.From(session.SqlMode, session.IsMariaDb));
                return statements.Count == (setsMode ? 3 : 1) && statements[setsMode ? 1 : 0].Text == WithLineBreaks(text);
            }
            catch (InvalidScriptException)
            {
                return false;
            }
        }

        private static string WithLineBreaks(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

        private static string AsComment(string text)
            => string.Join('\n', WithLineBreaks(text).TrimEnd('\n').Split('\n').Select(line => "-- " + InComment(line)));
    }
}
