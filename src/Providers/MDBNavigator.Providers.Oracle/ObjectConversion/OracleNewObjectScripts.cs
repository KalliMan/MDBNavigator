using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;

namespace MDBNavigator.Providers.Oracle
{
    // What has the name now. Kind: VIEW, PROCEDURE, FUNCTION. IsNonEditionable: the word must stay as it is (ORA-38824). Definition: the script that makes it again; null when there is none, and for a view, which is never
    // dropped. HasComments: a view's, which go when it is replaced.
    internal sealed record OracleOldObject(string Kind, bool IsNonEditionable, string? Definition, bool HasComments = false);

    internal sealed class OracleNewObjectScripts : INewObjectScripts
    {
        private readonly ObjectKind _kind;
        private readonly string _schema;
        private readonly string _name;
        private readonly OracleOldObject? _old;

        // old: only one that can be replaced.
        internal OracleNewObjectScripts(ObjectKind kind, string schema, string name, OracleOldObject? old)
        {
            _kind = kind;
            _schema = schema;
            _name = name;
            _old = old;
            QualifiedName = OracleIdentifier.Write(name);
        }

        // Without a schema in front, as in the app's other scripts.
        public string QualifiedName { get; }

        // A procedure's text goes to the server as a whole: whatever stands behind its END is a mistake in it and never a second statement.
        public NewObject Read(string text)
        {
            if (Statement(text) is not { } statement || OracleObjectHeader.Read(statement) is not { } header || !NewObject.IsAllowed(_kind, header.Kind))
            {
                throw NewObject.NotOneCreate(_kind);
            }
            // Oracle runs a SQL macro while it reads the statement: one that a view declares runs when the view is created, or only checked, and can drop a
            // table (tried). A routine can't declare one inside its SQL.
            if (header.Kind == ObjectKind.View && OracleUnit.Tokens(statement).Any(token => token.Is("SQL_MACRO")))
            {
                throw new InvalidScriptException("In the AI's answer the view declares a SQL macro, whose code Oracle runs while it creates the view. So the app doesn't create it. You can open it as a script.");
            }
            // The prompt says what name it has to have, so this is rare.
            if (header.Name != _name && header.KeepsItsName(statement, _schema))
            {
                throw new InvalidScriptException($"In the AI's answer the {KindOf(header.Kind).ToLowerInvariant()} is named {OracleIdentifier.Write(header.Name)}, and this name also stands where the app can't tell whether it means the {KindOf(header.Kind).ToLowerInvariant()} itself. So the app can't give it another name. You can open it as a script.");
            }
            // The word is in the text already, so that CheckStatement compiles what is run later: such a routine can't use an editionable one.
            var named = header.Named(statement, _name, _old is { IsNonEditionable: true } old && old.Kind == KindOf(header.Kind) ? "NONEDITIONABLE " : "");
            // PL/SQL needs it, also where no other statement follows.
            var created = new NewObject(header.Kind, header.Kind == ObjectKind.View || OracleUnit.Tokens(named).Last().Is(";") ? named : named + "\n;");
            // A quote or a comment that isn't closed: the splitter takes it for one statement, but nothing can end it in a script.
            return CanRun(created.Statement) ? created : throw NewObject.NotOneCreate(_kind);
        }

        private static string KindOf(ObjectKind kind) => kind.ToString().ToUpperInvariant();

        private static bool CanRun(string statement) => OracleScriptSplitter.Split(OracleDefinitionScript.Build([statement])).Statements.Count == 1;

        private static string? Statement(string text)
        {
            try
            {
                return OracleScriptSplitter.Split(text) is { Notes.Count: 0, Statements: [var only] } ? only.Text : null;
            }
            catch (InvalidScriptException)
            {
                return null;
            }
        }

        public string ForEditor(NewObject created, bool replace, IReadOnlyList<string> comments)
            => OracleDefinitionScript.Build(!replace || _old is null ? [created.Statement] : IsSameKind(created) ? [Replacing(created)] : [Drop, created.Statement], comments);

        // Every CREATE and DROP is saved by itself here, so no transaction can bring the old object back.
        // CREATE OR REPLACE keeps the old view when the new one has a mistake, and the permissions. Of a routine it would keep neither the old one nor say that
        // there are mistakes: that is why CheckStatement has compiled it under another name before (OracleObjectConverter).
        public CreateSteps ForCreate(NewObject created, bool replace)
            => !replace || _old is null ? new CreateSteps([Script(created.Statement)])
                : IsSameKind(created) ? new CreateSteps([Script(Replacing(created))], Note: _old.HasComments ? "Comments on the old view are gone." : null)
                // A procedure and a function can't have the same name.
                : new CreateSteps([Script(Drop), Script(created.Statement)], OldGoneAfter: 1, OldDefinition: _old.Definition, Note: CreateSteps.PermissionsGone);

        private bool IsSameKind(NewObject created) => _old!.Kind == KindOf(created.Kind);

        private string Replacing(NewObject created)
            => OracleObjectHeader.Read(created.Statement)!.Named(created.Statement, _name, _old!.IsNonEditionable ? "OR REPLACE NONEDITIONABLE " : "OR REPLACE ");

        private string Drop => $"DROP {_old!.Kind} {QualifiedName}";

        // A script that the app's splitter reads otherwise is a comment (OracleDefinitionScript). Run, it would do nothing and be reported as done.
        private string Script(string statement) => CanRun(statement) ? OracleDefinitionScript.Build([statement]) : throw NewObject.NotOneCreate(_kind);
    }
}
