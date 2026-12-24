using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.SqlClient;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // SQL Server's errors for the user, as SSMS shows them, one error after another in the server's order:
    //   Msg 547, Level 16, State 0: The INSERT statement conflicted with the FOREIGN KEY constraint "FK_orders_customer". ...
    //   Procedure: dbo.add_order, line 12
    //   The statement has been terminated.
    // A request's errors arrive as a SqlException, a batch's as a SqlServerBatchException (SqlServerQueryRunner collects
    // them while the batch runs). Also says whether the server refused on purpose (Classify, for the public demo's count),
    // where in the script the error is (OffsetInScript, with SqlServerErrorPlace), and whether a command was cancelled.
    public class SqlServerErrorDescriber : IProviderErrorDescriber
    {
        // Errors that only ever mean "this login may not do that" or "this database can't be written to": the demo counts
        // them against a guest, as it does PostgreSQL's 42501 and 25006. Each number and its text were checked on SQL
        // Server 2022. Left out on purpose, so they stay mistakes: the errors SQL Server words as "does not exist or you do
        // not have permission" (1088, 3701, 5011, 15151, 15406, 15517). SQL Server hides on purpose which of the two it
        // is, and a typo must not count against anyone.
        internal static readonly IReadOnlySet<int> PermissionDeniedNumbers = new HashSet<int>
        {
            229,   // The SELECT/INSERT/EXECUTE/... permission was denied on the object ...
            230,   // The ... permission was denied on the column ...
            262,   // CREATE TABLE / CREATE DATABASE / BACKUP DATABASE / VIEW DATABASE STATE ... permission denied in database ...
            297,   // The user does not have permission to perform this action. (after 262 or 300)
            300,   // VIEW SERVER STATE ... permission was denied on object 'server' ...
            916,   // The server principal ... is not able to access the database ... under the current security context.
            2571,  // User ... does not have permission to run DBCC ...
            3505,  // Only the owner of database ... or someone with relevant permissions can run the CHECKPOINT statement.
            3906,  // Failed to update database ... because the database is read-only.
            4834,  // You do not have permission to use the bulk load statement. (BULK INSERT, OPENROWSET(BULK ...))
            5812,  // You do not have permission to run the RECONFIGURE statement.
            6102,  // User does not have permission to use the KILL statement.
            8189,  // You do not have permission to run '...'. (sys.traces)
            15247, // User does not have permission to perform this action. (sp_configure, CREATE LOGIN, CREATE SCHEMA)
            27219, // Caller does not have permissions to execute the stored procedure. (sp_readerrorlog)
        };

        // A limit of the server or of the run stopped the batch, not a mistake in it, as PostgreSQL's 57014, 53400 and 53300.
        internal static readonly IReadOnlySet<int> LimitReachedNumbers = new HashSet<int>
        {
            -2,    // SqlClient: the command timeout expired.
            701,   // There is insufficient system memory in resource pool ... to run this query.
            1101,  // Could not allocate a new page for database ... because the ... filegroup is full ...
            1105,  // Could not allocate space for object ... because the ... filegroup is full ...
            1204,  // ... cannot obtain a LOCK resource at this time.
            1222,  // Lock request time out period exceeded. (SET LOCK_TIMEOUT)
            1827,  // ... would exceed your licensed limit of ... MB per database. (Express edition)
            8645,  // A timeout occurred while waiting for memory resources to execute the query ...
            8649,  // The query has been canceled because the estimated cost of this query ... exceeds the configured threshold ...
            8651,  // Could not perform the operation because the requested memory grant was not available ...
            9002,  // The transaction log for database ... is full ...
        };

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

        public string Describe(Exception exception)
            => exception is SqlServerBatchException batch
                ? batch.Message
                : exception is SqlException { Errors.Count: > 0 } sql
                ? DescribeCommandErrors(sql.Errors.Cast<SqlError>().Select(SqlServerBatchError.From))
                : exception.Message;

        // The errors of a SqlException thrown by a command that didn't run through SqlServerQueryRunner (a tree request, an
        // edit, a copy, an import). Such a command doesn't set FireInfoMessageEventOnUserErrors, so SQL Server's messages
        // arrive in the exception's Errors too (probed: a duplicate-key insert throws [2627 class 14, 3621 class 0]), and
        // nothing has routed them. Apply the runner's rule (SqlServerQueryRunner.OnServerMessage): an error is kept, "The
        // statement has been terminated." goes under its error, any other message (PRINT, warnings) is dropped, since
        // there is no Messages tab here. Without this a 3621 would read "Msg 3621, Level 0, State 0: ...". When nothing is
        // left (the exception holds only messages), the errors are described as they are, so it is never described as
        // empty. There is no batch, so no place.
        internal static string DescribeCommandErrors(IEnumerable<SqlServerBatchError> all)
        {
            var errors = all.ToList();
            var routed = new SqlServerBatchErrors();
            foreach (var error in errors)
            {
                if (error.Class >= 11)
                {
                    routed.Add(error);
                }
                else if (error.Number == SqlServerBatchErrors.StatementTerminated)
                {
                    routed.TryAddFollowUp(error.Message);
                }
            }
            return routed.Any ? routed.ToException().Message : Describe(errors);
        }

        // Apart, so the unit tests can check the lines (SqlException can't be built outside SqlClient).
        internal static string Describe(IEnumerable<SqlServerBatchError> errors) => string.Join("\n", errors.Select(Lines));

        // "Msg 4060, Level 11, State 1: Cannot open database ...". An error inside a procedure or trigger, and a compile
        // error in the module the batch creates or alters (a function or view included), gets a second line naming it, as
        // SSMS's "Procedure dbo.add_order, Line 12" does; it takes the place of PostgreSQL's QUERY and CONTEXT lines (spec,
        // errors and messages). An error inside a function the batch calls gets none: SQL Server reports it at the calling
        // statement, with no name. Its follow-up comes last. Invariant culture: a number is written the same on every
        // server (-2, not a culture's own minus sign).
        private static string Lines(SqlServerBatchError error)
        {
            var text = string.Create(CultureInfo.InvariantCulture, $"Msg {error.Number}, Level {error.Class}, State {error.State}: {error.Message}");
            if (error.Procedure.Length > 0)
            {
                // Line 0: SQL Server names the module but no line in it (a missing parameter, error 201).
                text += error.LineNumber > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"\nProcedure: {error.Procedure}, line {error.LineNumber}")
                    : $"\nProcedure: {error.Procedure}";
            }
            if (error.FollowUp is not null)
            {
                text += "\n" + error.FollowUp;
            }
            return text;
        }

        public DatabaseErrorKind Classify(Exception exception) => Classify(ErrorsOf(exception).Select(e => e.Number));

        // The first error, in the server's order, whose number is listed decides: a batch can make a mistake and be refused
        // in one go (select 1/0; insert into a table the login can't write), and the refusal must still count.
        internal static DatabaseErrorKind Classify(IEnumerable<int> numbers)
        {
            foreach (var number in numbers)
            {
                if (PermissionDeniedNumbers.Contains(number))
                {
                    return DatabaseErrorKind.PermissionDenied;
                }
                if (LimitReachedNumbers.Contains(number))
                {
                    return DatabaseErrorKind.LimitReached;
                }
            }
            return DatabaseErrorKind.Other;
        }

        // SQL Server names a line of the batch, not a character: SqlServerErrorPlace turns it into the first character on
        // that line that isn't blank. Only a batch's errors have one (the runner keeps the batch with them), and only the
        // first error's counts: the editor marks one place, and its hover shows the first error's text. null when that
        // error has no line in the user's text (inside a procedure or trigger the batch calls, a timeout, a line of dynamic
        // SQL that falls inside a string), and when the batch isn't at its offset in this script, which never happens for a
        // run's own error: a wrong mark would be worse than none.
        public int? OffsetInScript(Exception exception, string script, StatementStarted statement)
        {
            if (exception is not SqlServerBatchException { Errors.Count: > 0, Batch: { } batch } batchException
                || batch.Offset < 0
                || batch.Offset + batch.Text.Length > script.Length
                || string.CompareOrdinal(script, batch.Offset, batch.Text, 0, batch.Text.Length) != 0)
            {
                return null;
            }
            return SqlServerErrorPlace.OffsetInScript(batchException.Errors[0], batch);
        }

        private static IEnumerable<SqlServerBatchError> ErrorsOf(Exception exception) => exception switch
        {
            SqlServerBatchException batch => batch.Errors,
            SqlException sql => sql.Errors.Cast<SqlError>().Select(SqlServerBatchError.From),
            _ => []
        };
    }
}
