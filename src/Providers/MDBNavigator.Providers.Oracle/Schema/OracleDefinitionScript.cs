using MDBNavigator.Providers.Abstractions;
using System.Text;
using static MDBNavigator.Providers.Oracle.OracleIdentifier;

namespace MDBNavigator.Providers.Oracle
{
    // Puts statements together to a script that the app's own editor runs as they are. Pure, so every rule has a unit test.
    internal static class OracleDefinitionScript
    {
        internal const string ReadOtherwise = "This app would not run this as it is: a line with only a slash, here a division, ends a statement in a script. So all of it is a comment.";

        // statements: each as the server must get it, without what ends it in a script. comments: lines for the top.
        // The script is read by the app's own splitter before anyone gets it. When that doesn't find exactly these statements, a run would
        // send something else, so the whole script becomes a comment.
        internal static string Build(IReadOnlyList<string> statements, params IReadOnlyList<string> comments)
        {
            var texts = statements.Select(statement => statement.Trim()).ToList();
            var head = string.Concat(comments.Select(comment => $"-- {InComment(comment)}\n"));
            var script = head + string.Concat(texts.Select(text => text + End(text)));
            return texts.Count == 0 || IsReadAs(script, head, texts) ? script : AsComment(ReadOtherwise, script);
        }

        // For a script of one line: without a line break at its end, as the other server types have it.
        internal static string One(string statement) => Build([statement]).TrimEnd('\n');

        // SQL ends at a semicolon, PL/SQL at a line with only a slash. So do a view with a function in its WITH and a text with a comment at its
        // end, which would swallow the semicolon: that's why the splitter is asked, and not the first word.
        private static string End(string text) => Read($"{text};\nSELECT 1 FROM DUAL") is { Count: 2 } ? ";\n" : "\n/\n";

        // The comments at the top belong to the first statement.
        private static bool IsReadAs(string script, string head, List<string> texts)
            => Read(script) is { } read && read.Count == texts.Count
                && read.Select(statement => statement.Text).SequenceEqual(texts.Select((text, i) => i == 0 ? head + text : text), StringComparer.Ordinal);

        // Null when the splitter refuses the text, or has something to say about it.
        private static IReadOnlyList<OracleStatement>? Read(string script)
        {
            try
            {
                return OracleScriptSplitter.Split(script) is { Notes.Count: 0 } read ? read.Statements : null;
            }
            catch (InvalidScriptException)
            {
                return null;
            }
        }

        private static string AsComment(string reason, string script)
            => $"-- {reason}\n" + string.Concat(script.TrimEnd().ReplaceLineEndings("\n").Split('\n').Select(line => $"-- {InComment(line)}\n"));

        // Oracle's own text puts the schema before every name. The script is for the schema of its tab, so the open one's is taken out; another
        // schema's stays, which EMIT_SCHEMA = false of DBMS_METADATA would take out too. When a column or the like has the schema's name, a name
        // and a dot can mean that one, and everything stays as it is, which runs in this schema all the same.
        internal static IReadOnlyList<string> WithoutSchema(IReadOnlyList<string> statements, string schema)
        {
            var read = statements.Select(statement => (Text: statement, Tokens: OracleUnit.Tokens(statement).ToList())).ToList();
            return read.Any(statement => statement.Tokens.Where((_, i) => IsSchema(statement.Tokens, i, schema) == false).Any())
                ? statements
                : read.Select(statement => WithoutSchema(statement.Text, statement.Tokens, schema)).ToList();
        }

        private static string WithoutSchema(string text, List<OracleUnit.Token> tokens, string schema)
        {
            var result = new StringBuilder();
            var from = 0;
            for (var i = 0; i < tokens.Count; i++)
            {
                if (IsSchema(tokens, i, schema) == true)
                {
                    result.Append(text, from, tokens[i].Index - from);
                    from = tokens[i + 2].Index;
                }
            }
            return result.Append(text, from, text.Length - from).ToString();
        }

        // A trigger's text has the schemas as they were typed, before its own name and its view's. With them the script would replace the trigger
        // over there, and the view here would have none. The body stays as it is.
        // source: from the word TRIGGER on. Names of other schemas stay.
        internal static string TriggerWithoutSchema(string source, string schema)
        {
            var header = new List<OracleUnit.Token>();
            foreach (var token in OracleUnit.Tokens(source))
            {
                // Not at the trigger's own name, which can be such a word.
                if (header.Count > 1 && !header[^1].Is(".")
                    && (token.Is("WHEN") || token.Is("DECLARE") || token.Is("BEGIN") || token.Is("CALL") || token.Is("TRIGGER")))
                {
                    break;
                }
                header.Add(token);
            }
            var result = new StringBuilder();
            var from = 0;
            for (var i = 1; i + 2 < header.Count; i++)
            {
                if (header[i].Text == schema && header[i + 1].Is(".") && !header[i - 1].Is("."))
                {
                    result.Append(source, from, header[i].Index - from);
                    from = header[i + 2].Index;
                }
            }
            return result.Append(source, from, source.Length - from).ToString();
        }

        // follows: which trigger must be there before which (FOLLOWS). Otherwise in the order they come in.
        internal static IReadOnlyList<string> InOrder(IReadOnlyList<string> names, IReadOnlyCollection<(string Name, string After)> follows)
        {
            var (left, ordered) = (names.ToList(), new List<string>());
            while (left.Count > 0)
            {
                // Oracle allows no circle; the first one is only there so that this ends in any case.
                var next = left.Find(name => !follows.Any(pair => pair.Name == name && pair.After != name && left.Contains(pair.After))) ?? left[0];
                left.Remove(next);
                ordered.Add(next);
            }
            return ordered;
        }

        // "SCHEMA"."NAME": true at the first. False: the schema's name, but for something else. Null: nothing of it, or the name after a dot.
        // Without quotes it counts when no dot follows: somebody's alias, as in "from t pa", which "PA"."ID" further on would mean.
        private static bool? IsSchema(List<OracleUnit.Token> tokens, int i, string schema)
        {
            if (tokens[i].Text != schema || (i > 0 && tokens[i - 1].Is(".")))
            {
                return null;
            }
            if (!tokens[i].IsQuoted)
            {
                return i + 1 < tokens.Count && tokens[i + 1].Is(".") ? null : false;
            }
            return i + 2 < tokens.Count && tokens[i + 1].Is(".") && tokens[i + 2].IsQuoted;
        }
    }
}
