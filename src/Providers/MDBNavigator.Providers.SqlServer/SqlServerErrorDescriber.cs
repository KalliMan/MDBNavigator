using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.SqlClient;

namespace MDBNavigator.Providers.SqlServer
{
    // SQL Server's errors for the user. For now the message, in SSMS's words, and the cancel. The classification for the
    // demo, the place in the script and the procedure line come in 2.8d. A request's errors arrive as a SqlException, a
    // batch's as a SqlServerBatchException (SqlServerQueryRunner collects them while the batch runs).
    public class SqlServerErrorDescriber : IProviderErrorDescriber
    {
        public bool Recognises(Exception exception) => exception is SqlException or SqlServerBatchException;

        // An OperationCanceledException, or SqlClient's own error for a cancelled command ("Operation cancelled by user.",
        // which an aborted tree request can raise: Dapper cancels the command with the request's token). SqlClient adds it
        // as number 0, class 11, state 0; its text is translated, so only the numbers are compared. A wrong match costs
        // nothing: the middleware asks only for a request the client has already given up on.
        public bool IsCancellation(Exception exception)
            => exception is OperationCanceledException
                || (exception is SqlException sql && IsCancellation(sql.Errors.Cast<SqlError>().Select(e => (e.Number, e.Class, e.State))));

        internal static bool IsCancellation(IEnumerable<(int Number, byte Class, byte State)> errors)
            => errors.Any(e => e is (0, 11, 0));

        // One line per error the server sent, as SSMS shows them: "Msg 4060, Level 11, State 1: Cannot open database ...".
        public string Describe(Exception exception)
            => exception is SqlServerBatchException batch
                ? batch.Message
                : exception is SqlException { Errors.Count: > 0 } sql
                ? Describe(sql.Errors.Cast<SqlError>().Select(e => (e.Number, e.Class, e.State, e.Message)))
                : exception.Message;

        // Apart, so the unit tests can check the lines (SqlException can't be built outside SqlClient).
        internal static string Describe(IEnumerable<(int Number, byte Class, byte State, string Message)> errors)
            => string.Join("\n", errors.Select(e => $"Msg {e.Number}, Level {e.Class}, State {e.State}: {e.Message}"));

        public DatabaseErrorKind Classify(Exception exception) => DatabaseErrorKind.Other;

        public int? OffsetInScript(Exception exception, string script, StatementStarted statement) => null;
    }
}
