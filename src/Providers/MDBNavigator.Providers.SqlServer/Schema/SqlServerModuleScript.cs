using System.Text;
using static MDBNavigator.Providers.SqlServer.SqlServerIdentifier;

namespace MDBNavigator.Providers.SqlServer
{
    // A procedure, function or view as SqlServerScriptGenerator reads it from the catalog.
    internal sealed class SqlServerModuleInfo
    {
        public int Id { get; init; }
        public string Schema { get; init; } = "";
        public string Name { get; init; } = "";
        // The text as stored. null when it is encrypted, when the login may not see it, and for a CLR module.
        public string? Definition { get; init; }
        public bool IsEncrypted { get; init; }
        public bool UsesQuotedIdentifier { get; init; } = true;
        public bool UsesAnsiNulls { get; init; } = true;
        public bool HasNumberedProcedures { get; init; }
        public bool IsSigned { get; init; }
        // For a CLR module: assembly, and class and method in it.
        public string? AssemblyName { get; init; }
        public string? AssemblyMember { get; init; }
    }

    // Writes the script of a procedure, function or view from its stored text. Pure, so every rule has a unit test.
    internal static class SqlServerModuleScript
    {
        // The stored text with two changes in its first words (Runnable), then GO: the module's statement takes in
        // everything up to the end of its batch, so whatever the user adds below needs the GO. The text itself must be one
        // batch: a line of it with only GO is bracketed (BracketGoLines), or what follows it would run on its own.
        // SQL Server compiles a module with the session's QUOTED_IDENTIFIER and ANSI_NULLS and keeps them with it. The app's
        // session, SSMS's and the script have both ON; for a module made with one OFF ("text" is a string in it, = NULL is
        // true for NULL) the script switches it off before and back on after.
        // indexes: an indexed view's, after it. ALTER VIEW drops them, so without them running the script would too.
        // notMadeAgain: what the view loses with them all the same (SqlServerScriptGenerator's ViewLeftOutSql).
        internal static string Definition(SqlServerModuleInfo module, IReadOnlyCollection<string> indexes, IEnumerable<SqlServerLeftOutInfo> notMadeAgain)
        {
            if (WhyNotShown(module) is { } why)
            {
                return InComment("-- " + why);
            }
            // Not null: WhyNotShown.
            var definition = module.Definition!;

            var offOptions = new List<string>();
            if (!module.UsesQuotedIdentifier) offOptions.Add("QUOTED_IDENTIFIER");
            if (!module.UsesAnsiNulls) offOptions.Add("ANSI_NULLS");

            var comments = new List<string>();
            if (module.HasNumberedProcedures)
            {
                comments.Add($"Not in this script: the other procedures of this name ({Quote(module.Name)};2 and so on).");
            }
            if (module.IsSigned)
            {
                comments.Add("Running this drops the module's signature.");
            }
            // SQL Server resolves SELF to whoever runs the ALTER, so the same text run by someone else changes whose rights the
            // module's code uses. The catalog keeps only the resolved user, so the stored text says it (ExecutesAsSelf).
            if (SqlServerModuleHeader.ExecutesAsSelf(definition))
            {
                comments.Add("Running this makes the module run as you (EXECUTE AS SELF).");
            }
            if (indexes.Count > 0)
            {
                var lost = SqlServerTableScript.Names(notMadeAgain);
                comments.Add("Running this drops the view's indexes and makes them again." + (lost.Length > 0 ? $" Not made again: {lost}." : "")
                    + " If the script is stopped or fails in between, the indexes stay gone until the part that makes them is run.");
            }

            var script = new StringBuilder();
            if (comments.Count > 0)
            {
                // In a batch of their own, or they would become part of the stored text.
                script.AppendJoin('\n', comments.Select(comment => "-- " + InComment(comment))).Append("\nGO\n");
            }
            AppendOptions(script, offOptions, "OFF");
            script.Append(SqlServerScriptSplitter.BracketGoLines(Runnable(definition, module.Schema, module.Name))).Append("\nGO\n");
            if (indexes.Count > 0)
            {
                script.AppendJoin('\n', indexes).Append("\nGO\n");
            }
            AppendOptions(script, offOptions, "ON");
            return script.ToString();
        }

        // Why there is no T-SQL to show, in a sentence for the user; null when there is. Also for Convert to….
        internal static string? WhyNotShown(SqlServerModuleInfo module)
        {
            var name = Qualified(module.Schema, module.Name);
            if (module.AssemblyName is not null)
            {
                return $"{name} is a CLR module: its code is {module.AssemblyMember} in the assembly {Quote(module.AssemblyName)}, not T-SQL.";
            }
            if (module.IsEncrypted)
            {
                return $"The definition of {name} is encrypted.";
            }
            return module.Definition is null ? $"The definition of {name} is not shown: this login needs the VIEW DEFINITION permission for it." : null;
        }

        private static void AppendOptions(StringBuilder script, List<string> options, string value)
        {
            if (options.Count > 0)
            {
                script.AppendJoin('\n', options.Select(option => $"SET {option} {value};")).Append("\nGO\n");
            }
        }

        // SQL Server stores the text with CREATE whether it was made by CREATE, ALTER or CREATE OR ALTER, so as stored it
        // fails in the database it comes from ("There is already an object named..."). CREATE OR ALTER makes it the
        // counterpart of PostgreSQL's CREATE OR REPLACE: edit and run.
        // sp_rename and ALTER SCHEMA ... TRANSFER don't touch the text either, so it may hold an old name, and running it
        // would make a second object under that name; and a name without a schema goes to the login's default schema. The
        // name is replaced unless it is the object's schema and name already.
        // A text whose start can't be read stays as it is. The header reader skips what SQL Server accepts before and
        // between the words, except a NUL (the readers may use '\0' as an end marker): a NUL before or inside the header is
        // not read, and such a definition is shown as stored.
        internal static string Runnable(string definition, string schema, string name)
        {
            var text = definition.TrimEnd();
            if (SqlServerModuleHeader.Read(text) is not { } header)
            {
                return text;
            }
            if (header.Schema != schema || header.Name != name)
            {
                text = text[..header.NameStart] + Qualified(schema, name) + text[header.NameEnd..];
            }
            if (!header.IsPlainCreate)
            {
                return text;
            }
            // Where CREATE OR ALTER stood, SQL Server stores CREATE and three spaces. Two of them go, so that a module doesn't
            // collect spaces with every edit. Not always: when a line break or a comment follows CREATE directly, there are no
            // spaces to take, and a module can still gain two spaces in a run.
            var rest = text[header.VerbEnd..];
            return text[..header.VerbEnd]
                + (char.IsLower(text[header.VerbEnd - 1]) ? " or alter" : " OR ALTER")
                + (rest.StartsWith("   ", StringComparison.Ordinal) ? rest[2..] : rest);
        }
    }
}
