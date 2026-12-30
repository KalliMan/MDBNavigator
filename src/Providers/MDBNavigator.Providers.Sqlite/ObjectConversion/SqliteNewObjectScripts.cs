using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using System.Text;

namespace MDBNavigator.Providers.Sqlite
{
    internal sealed class SqliteNewObjectScripts : INewObjectScripts
    {
        private static readonly CreateHeaderSyntax Syntax = new("\"`[", HashComments: false, NestedComments: false, ConditionalComments: false);

        private readonly ObjectKind _kind;
        private readonly bool _hasOldView;

        public SqliteNewObjectScripts(ObjectKind kind, string qualifiedName, bool hasOldView)
        {
            _kind = kind;
            QualifiedName = qualifiedName;
            _hasOldView = hasOldView;
        }

        // Without a schema in front, as in SQLite's own texts.
        public string QualifiedName { get; }

        public NewObject Read(string text)
        {
            IReadOnlyList<SqliteStatement> statements;
            try
            {
                statements = SqliteScriptSplitter.Split(text);
            }
            catch (InvalidScriptException)
            {
                statements = [];
            }
            if (_kind != ObjectKind.View || statements.Count != 1 || CreateHeader.Read(statements[0].Text, Syntax) is not { Kind: ObjectKind.View } header)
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
                script.Append("-- ").Append(SqliteIdentifier.InComment(comment)).Append('\n');
            }
            var statement = SqliteDefinitionScript.Statement(created.Statement) ?? created.Statement + "\n;";
            return replace && _hasOldView
                // SQLite can't replace a view: both or neither.
                ? script.Append("BEGIN;\nDROP VIEW ").Append(QualifiedName).Append(";\n").Append(statement).Append("\nCOMMIT;").ToString()
                : script.Append(statement).ToString();
        }

        // SQLite has no permissions that could be lost.
        public CreateSteps ForCreate(NewObject created, bool replace) => new([ForEditor(created, replace, [])]);
    }
}
