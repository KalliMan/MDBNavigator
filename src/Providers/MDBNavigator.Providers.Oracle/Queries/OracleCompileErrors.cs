using Oracle.ManagedDataAccess.Client;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle
{
    // Something for the Messages tab.
    internal sealed record OracleMessage(string Severity, string Text, string? Hint = null);

    // The mistakes of a procedure, function, package, trigger, type or view that Oracle has created all the same: it reports success and one
    // warning without a word about them, and keeps them in ALL_ERRORS.
    internal static partial class OracleCompileErrors
    {
        internal const string Error = "ERROR";
        internal const string Warning = "WARNING";
        private const int MaxShown = 100;

        // "Success with compilation error", and "with PL/SQL compilation warning", which only a session with PLSQL_WARNINGS gets.
        internal static bool IsNotice(int number) => number is 24344 or 24439;

        // For the user's own objects, and for others' that they may see.
        private const string Query = "select line, position, text, attribute from sys.all_errors "
            + "where owner = nvl(:owner_name, sys_context('USERENV', 'CURRENT_SCHEMA')) and name = :unit_name and type in (:type_1, :type_2) order by type, sequence";

        // "PL/SQL: Statement ignored" and the like only repeat what a line with a number says.
        [GeneratedRegex(@"\b(?:ORA|PLS|PLW)-[0-9]{5}\b")]
        private static partial Regex HasNumber();

        internal sealed record Mistake(int Line, int Column, string Text, bool IsWarning);

        // Empty when there is nothing to be found: the caller then shows the server's own warning.
        internal static IReadOnlyList<OracleMessage> Read(OracleConnection connection, OracleStatement statement, string script, string charset)
        {
            if (OracleUnit.Read(statement.Text) is not { } unit)
            {
                return [];
            }
            using var command = new OracleCommand(Query, connection) { BindByName = true, AddToStatementCache = false, CommandTimeout = OracleCommands.TimeoutSeconds };
            command.Parameters.Add("owner_name", OracleDbType.Varchar2, (object?)unit.Owner ?? DBNull.Value, System.Data.ParameterDirection.Input);
            command.Parameters.Add("unit_name", OracleDbType.Varchar2, unit.Name, System.Data.ParameterDirection.Input);
            command.Parameters.Add("type_1", OracleDbType.Varchar2, unit.Types[0], System.Data.ParameterDirection.Input);
            command.Parameters.Add("type_2", OracleDbType.Varchar2, unit.Types[^1], System.Data.ParameterDirection.Input);
            using var reader = command.ExecuteReader();
            var mistakes = new List<Mistake>();
            while (reader.Read())
            {
                mistakes.Add(new Mistake(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2).TrimEnd(), reader.GetString(3) == Warning));
            }
            return Describe(unit, mistakes, statement, script, charset);
        }

        internal static IReadOnlyList<OracleMessage> Describe(OracleUnit unit, IReadOnlyList<Mistake> all, OracleStatement statement, string script, string charset)
        {
            var mistakes = all.Where(mistake => HasNumber().IsMatch(mistake.Text)).ToList();
            if (mistakes.Count == 0)
            {
                mistakes = [.. all];
            }
            if (mistakes.Count == 0)
            {
                return [];
            }
            var errors = mistakes.Count(mistake => !mistake.IsWarning);
            var count = errors > 0 ? Count(errors, "error") : Count(mistakes.Count, "warning");
            var name = unit.Owner is null ? unit.Name : $"{unit.Owner}.{unit.Name}";
            var done = unit.IsCreate ? "created" : "compiled";
            var messages = new List<OracleMessage> { new(Warning, $"The {unit.Kind} {name} was {done} with {count}.") };
            // When there are too many, the errors are the ones that stay, in Oracle's order: Convert to… refuses a routine by them.
            var shown = mistakes.Index().OrderBy(mistake => mistake.Item.IsWarning).Take(MaxShown).OrderBy(mistake => mistake.Index).Select(mistake => mistake.Item);
            foreach (var mistake in shown)
            {
                // Line 0: no place, as for every mistake of a view.
                var lineStart = unit.SourceStart >= 0 && mistake.Line > 0 ? OracleErrorPlace.LineStart(statement.Text, unit.SourceStart, mistake.Line) : null;
                var index = lineStart is { } start && mistake.Column > 0 ? OracleErrorPlace.IndexAt(statement.Text, start, mistake.Column - 1, charset) : null;
                var place = "";
                if ((index ?? lineStart) is { } at)
                {
                    var (line, column) = OracleErrorPlace.LineAndColumn(script, statement.Offset + at);
                    // A column that isn't certain is left out.
                    place = index is null
                        ? string.Create(CultureInfo.InvariantCulture, $"Line {line}: ")
                        : string.Create(CultureInfo.InvariantCulture, $"Line {line}, column {column}: ");
                }
                else if (mistake.Line > 0)
                {
                    // ALTER ... COMPILE, whose text isn't in the script.
                    place = string.Create(CultureInfo.InvariantCulture, $"Line {mistake.Line} of its text: ");
                }
                messages.Add(new OracleMessage(mistake.IsWarning ? Warning : Error, place + mistake.Text,
                    index is { } mark && OracleErrors.NeedsSlash(mistake.Text, statement.Text, mark) ? OracleErrors.SlashHint : null));
            }
            if (mistakes.Count > MaxShown)
            {
                messages.Add(new OracleMessage(Warning, $"{Count(mistakes.Count - MaxShown, "more message")} not shown."));
            }
            return messages;
        }

        private static string Count(int count, string what) => string.Create(CultureInfo.InvariantCulture, $"{count:N0} {what}{(count == 1 ? "" : "s")}");
    }
}
