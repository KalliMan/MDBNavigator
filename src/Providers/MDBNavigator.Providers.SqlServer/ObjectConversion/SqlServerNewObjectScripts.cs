using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.ObjectConversion;
using System.Text;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // existingType: sys.objects.type of the object under the name, or null.
    internal sealed class SqlServerNewObjectScripts : INewObjectScripts
    {
        private const string Create = "CREATE";

        private readonly ObjectKind _kind;
        private readonly string? _existingType;

        public SqlServerNewObjectScripts(ObjectKind kind, string qualifiedName, string? existingType)
        {
            _kind = kind;
            QualifiedName = qualifiedName;
            _existingType = existingType;
        }

        public string QualifiedName { get; }

        public NewObject Read(string text)
        {
            IReadOnlyList<SqlServerBatch> batches;
            try
            {
                batches = SqlServerScriptSplitter.Split(text);
            }
            catch (InvalidScriptException)
            {
                throw NewObject.NotOneCreate(_kind);
            }
            if (batches.Count != 1 || SqlServerModuleHeader.Read(batches[0].Text) is not { Kind: { } made } header
                || !NewObject.IsAllowed(_kind, made))
            {
                throw NewObject.NotOneCreate(_kind);
            }
            var batch = batches[0].Text;
            // ALTER alone ends the header's verb too.
            if (!batch[..header.VerbEnd].EndsWith(Create, StringComparison.OrdinalIgnoreCase))
            {
                throw NewObject.NotOneCreate(_kind);
            }
            var statement = batch[..(header.VerbEnd - Create.Length)] + Create + " " + made.ToString().ToUpperInvariant() + " " + QualifiedName
                + batch[header.NameEnd..];
            return new NewObject(made, statement.TrimEnd().TrimEnd(';').TrimEnd());
        }

        public string ForEditor(NewObject created, bool replace, IReadOnlyList<string> comments)
        {
            var script = new StringBuilder();
            if (comments.Count > 0)
            {
                // In a batch of their own, or they would become part of the module's text.
                foreach (var comment in comments)
                {
                    script.Append("-- ").Append(InComment(comment)).Append('\n');
                }
                script.Append("GO\n");
            }

            var statement = SqlServerScriptSplitter.BracketGoLines(created.Statement);
            if (!replace || _existingType is null)
            {
                return script.Append(statement).Append("\nGO\n").ToString();
            }
            if (CanAlter(created))
            {
                var verbEnd = SqlServerModuleHeader.Read(statement)!.VerbEnd;
                return script.Append(statement.Insert(verbEnd, " OR ALTER")).Append("\nGO\n").ToString();
            }
            return script.Append("BEGIN TRANSACTION;\nGO\nDROP ").Append(DropWord(_existingType)).Append(' ').Append(QualifiedName).Append(";\nGO\n")
                .Append(statement).Append("\nGO\nCOMMIT;\nGO\n").ToString();
        }

        // In the transaction of ForEditor's script: a CREATE that fails leaves the old object, because the runner rolls back what a script
        // leaves open.
        public CreateSteps ForCreate(NewObject created, bool replace)
            => new([ForEditor(created, replace, [])], Note: replace && _existingType is not null && !CanAlter(created) ? CreateSteps.PermissionsGone : null);

        // CREATE OR ALTER keeps the exact type: an inline table function can't become a multi-statement one, or back (Msg 2010).
        private bool CanAlter(NewObject created) => _existingType is not null && _existingType == TypeOf(created);

        private static string DropWord(string type) => type switch
        {
            "P" or "PC" => "PROCEDURE",
            "V" => "VIEW",
            _ => "FUNCTION"
        };

        // The sys.objects.type that the new object will have; null when a function's can't be told.
        private static string? TypeOf(NewObject created) => created.Kind switch
        {
            ObjectKind.Procedure => "P",
            ObjectKind.View => "V",
            _ => FunctionType(created.Statement)
        };

        // The type of a function: IF when the word after RETURNS is TABLE, TF when a variable and TABLE follow it, FN for another type.
        // Null when that can't be told. Comments, strings, quoted names and everything in parentheses (the parameters) are passed over.
        internal static string? FunctionType(string statement)
        {
            if (SqlServerModuleHeader.Read(statement) is not { } header)
            {
                return null;
            }
            var i = header.NameEnd;
            var depth = 0;
            var afterReturns = false;
            var afterVariable = false;
            while (true)
            {
                SqlServerModuleHeader.SkipTrivia(statement, ref i);
                if (i >= statement.Length)
                {
                    return null;
                }
                var c = statement[i];
                if (char.IsLetter(c) || c is '_' or '@' or '#')
                {
                    var start = i;
                    while (i < statement.Length && (char.IsLetterOrDigit(statement[i]) || statement[i] is '_' or '@' or '#' or '$'))
                    {
                        i++;
                    }
                    var word = statement[start..i].ToUpperInvariant();
                    if (afterVariable)
                    {
                        return word == "TABLE" ? "TF" : null;
                    }
                    if (afterReturns)
                    {
                        if (word[0] == '@')
                        {
                            afterVariable = true;
                            continue;
                        }
                        return word == "TABLE" ? "IF" : "FN";
                    }
                    afterReturns = depth == 0 && word == "RETURNS";
                    continue;
                }
                if (afterReturns || afterVariable)
                {
                    // A quoted type name, such as [int], is a scalar type.
                    return afterReturns && !afterVariable && c is '[' or '"' ? "FN" : null;
                }
                if (c is '\'' or '"' or '[')
                {
                    var close = c == '[' ? ']' : c;
                    for (i++; i < statement.Length; i++)
                    {
                        if (statement[i] != close)
                        {
                            continue;
                        }
                        if (i + 1 < statement.Length && statement[i + 1] == close)
                        {
                            i++;
                            continue;
                        }
                        break;
                    }
                    i++;
                    continue;
                }
                depth = c == '(' ? depth + 1 : c == ')' ? Math.Max(0, depth - 1) : depth;
                i++;
            }
        }
    }
}
