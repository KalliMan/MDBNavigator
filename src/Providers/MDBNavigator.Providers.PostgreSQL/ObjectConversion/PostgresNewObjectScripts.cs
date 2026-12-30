using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using System.Text;

namespace MDBNavigator.Providers.PostgreSQL
{
    // What ReadTarget found, so it needs no connection. drop: the DROP statement of the object to replace (without a semicolon), or null.
    internal sealed class PostgresNewObjectScripts : INewObjectScripts
    {
        private static readonly CreateHeaderSyntax Syntax = new("\"", HashComments: false, NestedComments: true, ConditionalComments: false);

        private readonly ObjectKind _kind;
        private readonly string? _drop;

        public PostgresNewObjectScripts(ObjectKind kind, string qualifiedName, string? drop)
        {
            _kind = kind;
            QualifiedName = qualifiedName;
            _drop = drop;
        }

        // Always quoted: a quoted name keeps its case.
        public string QualifiedName { get; }

        internal static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

        public NewObject Read(string text)
        {
            var statements = PostgresScriptSplitter.Split(text);
            if (statements.Count != 1 || CreateHeader.Read(statements[0].Text, Syntax) is not { } header || !NewObject.IsAllowed(_kind, header.Kind))
            {
                throw NewObject.NotOneCreate(_kind);
            }
            return new NewObject(header.Kind, header.Named(statements[0].Text, QualifiedName));
        }

        public string ForEditor(NewObject created, bool replace, IReadOnlyList<string> comments)
        {
            var script = new StringBuilder();
            foreach (var comment in comments)
            {
                script.Append("-- ").Append(comment).Append('\n');
            }
            var statement = Terminated(created.Statement);
            return replace && _drop is not null
                // DDL is transactional here: a failed CREATE leaves the old object.
                ? script.Append("BEGIN;\n").Append(_drop).Append(";\n").Append(statement).Append("\nCOMMIT;").ToString()
                : script.Append(statement).ToString();
        }

        public CreateSteps ForCreate(NewObject created, bool replace)
            => new([ForEditor(created, replace, [])], Note: replace && _drop is not null ? CreateSteps.PermissionsGone : null);

        // The semicolon on a line of its own when the statement ends with a -- comment.
        private static string Terminated(string statement)
            => PostgresScriptSplitter.Split(statement + ";\nx") is [var first, _] && first.Text == statement ? statement + ";" : statement + "\n;";
    }
}
