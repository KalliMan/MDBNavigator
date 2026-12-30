using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using static MDBNavigator.Providers.MySql.MySqlIdentifier;

namespace MDBNavigator.Providers.MySql
{
    // rules: the target session's. existingKind: what has the name now (null: nothing, or a procedure and a function).
    // oldDefinition: the script that makes an existing routine again; null when there is none.
    internal sealed partial class MySqlNewObjectScripts : INewObjectScripts
    {
        private static readonly CreateHeaderSyntax Syntax = new("`\"", HashComments: true, NestedComments: false, ConditionalComments: true);

        // The server's white space (see MySqlScriptSplitter).
        private static readonly char[] Blanks = [' ', '\t', '\n', '\v', '\f', '\r'];
        private static readonly char[] BlanksAndSemicolons = [.. Blanks, ';'];

        private readonly ObjectKind _kind;
        private readonly MySqlScriptRules _rules;
        private readonly MySqlObjectKind? _existingKind;
        private readonly string? _oldDefinition;

        public MySqlNewObjectScripts(ObjectKind kind, string qualifiedName, MySqlScriptRules rules, MySqlObjectKind? existingKind, string? oldDefinition = null)
        {
            _kind = kind;
            QualifiedName = qualifiedName;
            _rules = rules;
            _existingKind = existingKind;
            _oldDefinition = oldDefinition;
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
                if (CanReplace(created, existing))
                {
                    statement = "CREATE OR REPLACE" + statement[(CreateHeader.Read(statement, Syntax)!.VerbStart + "CREATE".Length)..];
                }
                else
                {
                    script.Append(Drop(existing, QualifiedName)).Append('\n');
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

        // Every CREATE and DROP commits by itself here, so no transaction can bring the old object back.
        public CreateSteps ForCreate(NewObject created, bool replace)
        {
            if (!replace || _existingKind is not { } existing || created.Kind == ObjectKind.View)
            {
                return new CreateSteps([ForEditor(created, replace, [])]);
            }

            var create = ForEditor(created, false, []);
            var drop = Drop(existing, QualifiedName);
            // A procedure and a function can have the same name, so the new one comes first.
            if (existing != KindOf(created))
            {
                return new CreateSteps([create, drop], Note: CreateSteps.PermissionsGone);
            }

            // Made under another name first: that finds a mistake while the old routine is still there. On MariaDB too: its CREATE OR
            // REPLACE drops the old routine before it makes the new one, so a failure would leave neither (seen on 11.8).
            var checkName = Quote($"mdbnav_check_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}");
            var check = created with { Statement = CreateHeader.Read(created.Statement, Syntax)!.Named(created.Statement, checkName) };
            IReadOnlyList<string> trial = [ForEditor(check, false, []), Drop(existing, checkName)];
            return CanReplace(created, existing)
                ? new CreateSteps([.. trial, ForEditor(created, true, [])], OldGoneAfter: 2, OldDefinition: _oldDefinition)
                : new CreateSteps([.. trial, drop, create], OldGoneAfter: 2, OldDefinition: _oldDefinition, Note: CreateSteps.PermissionsGone);
        }

        // With CREATE OR REPLACE, which keeps the permissions. MySQL has it for views only.
        private bool CanReplace(NewObject created, MySqlObjectKind existing)
            => existing == KindOf(created) && (created.Kind == ObjectKind.View || _rules.IsMariaDb);

        private static MySqlObjectKind KindOf(NewObject created) => created.Kind switch
        {
            ObjectKind.Procedure => MySqlObjectKind.Procedure,
            ObjectKind.Function => MySqlObjectKind.Function,
            _ => MySqlObjectKind.View
        };

        private static string Drop(MySqlObjectKind kind, string name) => $"DROP {kind.ToString().ToUpperInvariant()} {name};";

        // The semicolon on a line of its own when the statement ends with a comment.
        private string Terminated(string statement)
            => MySqlScriptSplitter.Split(statement + ";\nx", _rules) is [var first, _] && first.Text == statement ? statement + ";" : statement + "\n;";

        [GeneratedRegex(@"^[ \t\f\v]*DELIMITER(\s|$)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant)]
        private static partial Regex DelimiterLine();

        [GeneratedRegex(@"\b(BEGIN|IF|CASE|LOOP|WHILE|REPEAT|FOR)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex CompoundWord();
    }
}
