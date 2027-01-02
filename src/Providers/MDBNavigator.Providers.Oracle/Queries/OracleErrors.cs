using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.Oracle
{
    // What a failed statement of a script says, and where it is.
    internal static partial class OracleErrors
    {
        internal const int Cancelled = 1013;
        private const int MissingValue = 1008;

        internal const string Lost = "The connection to the server was lost while the statement was running.";
        internal const string PlaceholderHint = "A name after a colon, such as :id, stands for a value, and this app doesn't ask for one. Write the value itself.";
        internal const string SlashHint = "PL/SQL ends only at a line with nothing but a slash. If this statement isn't meant to be part of the block, put a line with / before it.";

        // PL/SQL's "Encountered the symbol ...".
        private const string UnexpectedSymbol = "PLS-00103";

        // What begins another statement, but doesn't go on with a block. Or a slash that doesn't stand alone on its line.
        [GeneratedRegex(@"\G(?:/|(?:SELECT|INSERT|UPDATE|DELETE|MERGE|WITH|CREATE|ALTER|DROP|GRANT|REVOKE|TRUNCATE|COMMENT|CALL|EXEC|EXECUTE|BEGIN|DECLARE)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex NextStatement();

        internal static bool IsLost(Exception exception, OracleConnection connection)
            => connection.State != ConnectionState.Open || OracleConnectErrors.IsLostConnection(OracleConnectErrors.NumberOf(exception));

        // Always a DbException, which the run takes for an expected failure, unless it is no error of the database at all.
        // statement: null for a commit of the app's own. charset: the server's. isReading: the error came while the results were read.
        internal static Exception Of(Exception exception, OracleConnection connection, OracleStatement? statement, string charset, bool isReading = false)
        {
            // A statement that somebody else ended (ALTER SYSTEM CANCEL SQL): the driver makes the error a cancellation, which nobody here asked for.
            var error = exception is OperationCanceledException { InnerException: OracleException inner } ? inner : exception;
            var number = OracleConnectErrors.NumberOf(error);
            if (IsLost(error, connection))
            {
                return new OracleDatabaseException(error is DbException ? $"{Lost}\n{error.Message}" : Lost, number);
            }
            if (error is not OracleException failed)
            {
                return error;
            }
            // Only says that there are more errors, one for each row that was refused. The server adds them in the rows' order.
            if (number == OracleGuardedTransaction.ArrayErrors && failed.Errors.Cast<OracleError>().Where(row => row.ArrayBindIndex >= 0).MinBy(row => row.ArrayBindIndex) is { } first)
            {
                return new OracleStatementException(first.Message.TrimEnd(), first.Number, arrayIndex: first.ArrayBindIndex);
            }
            var bytes = failed.Errors.Count > 0 ? failed.Errors[0].ParseErrorOffset : 0;
            var index = statement is null ? null : OracleErrorPlace.InText(statement, number, bytes, failed.Message, charset, isReading);
            var hint = number == MissingValue ? PlaceholderHint
                : index is { } at && NeedsSlash(failed.Message, statement!.Text, at) ? SlashHint
                : null;
            return new OracleStatementException(failed.Message.TrimEnd(), number, index is { } place ? OracleErrorPlace.FromOffset(statement!, place) : null, hint);
        }

        // Whether the next statement was taken for a part of the PL/SQL before it, because the / between them is missing.
        internal static bool NeedsSlash(string message, string text, int index)
            => message.Contains(UnexpectedSymbol, StringComparison.Ordinal) && NextStatement().IsMatch(text, index) && EndsUnit(text[..index]);

        // Whether the last words are END; or END name;. END IF; and the like end no unit. Read as tokens, so that one in a comment or in a
        // text doesn't count, and in one pass: an expression took a minute for some texts with many comments.
        private static bool EndsUnit(string text)
        {
            OracleUnit.Token first = default, second = default, last = default;
            foreach (var token in OracleUnit.Tokens(text))
            {
                (first, second, last) = (second, last, token);
            }
            return last.Is(";")
                && (second.Is("END")
                    || first.Is("END") && (second.IsQuoted || OracleUnit.IsWordPart(second.Text[0]) && second.Text is not ("IF" or "LOOP" or "CASE")));
        }
    }
}
