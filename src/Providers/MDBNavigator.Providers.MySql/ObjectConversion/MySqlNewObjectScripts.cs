using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using System.Text;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // rules: the target session's. existingKind: what has the name now (null: nothing, or a procedure and a function).
    internal sealed partial class MySqlNewObjectScripts : INewObjectScripts
    {
        private static readonly CreateHeaderSyntax Syntax = new("`\"", HashComments: true, NestedComments: false, ConditionalComments: true);

        // The server's white space (see MySqlScriptSplitter).
        private static readonly char[] Blanks = [' ', '\t', '\n', '\v', '\f', '\r'];
        private static readonly char[] BlanksAndSemicolons = [.. Blanks, ';'];

        private readonly ObjectKind _kind;
        private readonly MySqlScriptRules _rules;
        private readonly MySqlObjectKind? _existingKind;

        public MySqlNewObjectScripts(ObjectKind kind, string qualifiedName, MySqlScriptRules rules, MySqlObjectKind? existingKind)
        {
            _kind = kind;
            QualifiedName = qualifiedName;
            _rules = rules;
            _existingKind = existingKind;
        }

        // Without a database in front, as in the app's other scripts.
        public string QualifiedName { get; }

        // Only the server's parser knows for sure where a routine ends: a BEGIN…END body has semicolons of its own. So this is a
        // first look at the text, and the server's check before Create is the guard against a second statement.
        public NewObject Read(string text)
        {
            if (Statement(text) is not { } statement
                || CreateHeader.Read(statement, Syntax) is not { } header || !NewObject.IsAllowed(_kind, header.Kind))
            {
                throw NewObject.NotOneCreate(_kind);
            }
            return new NewObject(header.Kind, header.Named(statement, QualifiedName));
        }

        // The one statement the text stands for, or null.
        private string? Statement(string text)
        {
            IReadOnlyList<MySqlStatement> parts;
            try
            {
                // Between DELIMITER lines there must be one statement, which is then looked at without them.
                if (DelimiterLine().IsMatch(text))
                {
                    if (MySqlScriptSplitter.Split(text, _rules) is not [var delimited])
                    {
                        return null;
                    }
                    text = delimited.Text;
                }
                parts = MySqlScriptSplitter.Split(text, _rules);
            }
            catch (InvalidScriptException)
            {
                return null;
            }

            // HasSemicolon: one inside an executable comment, which the server would take for the end of the statement.
            if (parts is [{ HasSemicolon: false } only])
            {
                return only.Text;
            }
            // Several parts can only be one routine with a compound body, whose first part then has the word that opens it.
            if (_kind == ObjectKind.View || parts.Count == 0 || !CompoundWord().IsMatch(parts[0].Text))
            {
                return null;
            }
            return text.Trim(Blanks).TrimEnd(BlanksAndSemicolons);
        }

        public string ForEditor(NewObject created, bool replace, IReadOnlyList<string> comments)
        {
            var script = new StringBuilder();
            foreach (var comment in comments)
            {
                script.Append("-- ").Append(InComment(comment)).Append('\n');
            }

            var statement = created.Statement;
            var isRoutine = created.Kind != ObjectKind.View;
            if (replace && _existingKind is { } existing)
            {
                var canReplace = created.Kind == ObjectKind.View
                    ? existing == MySqlObjectKind.View
                    : _rules.IsMariaDb && existing == (created.Kind == ObjectKind.Procedure ? MySqlObjectKind.Procedure : MySqlObjectKind.Function);
                if (canReplace)
                {
                    statement = "CREATE OR REPLACE" + statement[(CreateHeader.Read(statement, Syntax)!.VerbStart + "CREATE".Length)..];
                }
                else
                {
                    script.Append("DROP ").Append(existing.ToString().ToUpperInvariant()).Append(' ').Append(QualifiedName).Append(";\n");
                }
            }

            if (!isRoutine)
            {
                return script.Append(Terminated(statement)).ToString();
            }
            var delimiter = MySqlDefinitionScript.DelimiterFor(statement);
            return script.Append("DELIMITER ").Append(delimiter).Append('\n').Append(statement).Append('\n').Append(delimiter)
                .Append("\nDELIMITER ;\n").ToString();
        }

        // The semicolon on a line of its own when the statement ends with a comment.
        private string Terminated(string statement)
            => MySqlScriptSplitter.Split(statement + ";\nx", _rules) is [var first, _] && first.Text == statement ? statement + ";" : statement + "\n;";

        [GeneratedRegex(@"^[ \t\f\v]*DELIMITER(\s|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
        private static partial Regex DelimiterLine();

        [GeneratedRegex(@"\b(BEGIN|IF|CASE|LOOP|WHILE|REPEAT|FOR)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex CompoundWord();
    }
}
