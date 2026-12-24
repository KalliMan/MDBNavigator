using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MySqlConnector;
using System.Globalization;

namespace MDBNavigator.Providers.MySql
{
    // "Error 1146 (42S02): Table 'sakila.x' doesn't exist", as the mysql client writes it. Also says whether the server refused
    // on purpose (Classify, for the public demo's count) and where in the script a syntax error is (MySqlErrorPlace).
    // An error the driver made up itself has no SQLSTATE and is shown with the driver's words alone.
    public sealed class MySqlErrorDescriber : IProviderErrorDescriber
    {
        internal const string DelimiterHint = "\nHINT: The statement was cut at its first semicolon. Put a line DELIMITER $$ before it, "
            + "$$ after its end, and a line DELIMITER ; after that.";

        // A plan's statement in a read-only transaction that the server refused (MySqlExplain).
        internal const string ReadOnlyPlanHint = "\nHINT: Explain and Explain Analyze read a query's plan in a read-only transaction, so that nothing in it "
            + "can change data, and something in this statement would: a function it calls (also through a view), a sequence's NEXTVAL, "
            + "FOR UPDATE on MariaDB, or an UPDATE or DELETE after WITH. Leave that part out to see the plan; Explain shows the plan of a "
            + "statement that changes data.";

        // ER_PARSE_ERROR.
        internal const int SyntaxError = 1064;

        // ER_CANT_EXECUTE_IN_READ_ONLY_TRANSACTION.
        internal const int ReadOnlyTransaction = 1792;

        // Not 1370 (execute command denied ... for routine), 3530 (a role is not granted) and MariaDB's 1959 (invalid role): the
        // server says the same for a name that doesn't exist, so a mistyped function would count.
        internal static readonly IReadOnlySet<int> PermissionDeniedNumbers = new HashSet<int>
        {
            1044,  // Access denied for user ... to database ...
            1045,  // Access denied for user ... (LOAD DATA INFILE without the FILE privilege; a failed sign-in too)
            1095,  // You are not owner of thread ...
            1142,  // SELECT/INSERT/... command denied to user ... for table ...
            1143,  // SELECT/... command denied to user ... for column ...
            1227,  // Access denied; you need (at least one of) the ... privilege(s) for this operation
            1290,  // The server is running with the --read-only/--secure-file-priv option so it cannot execute this statement
            1345,  // EXPLAIN/SHOW can not be issued; lacking privileges for underlying table
            1419,  // MySQL: You do not have the SUPER privilege and binary logging is enabled
            1792,  // Cannot execute statement in a READ ONLY transaction
            1836,  // MySQL: Running in read-only mode
            3554,  // MySQL: Access to data dictionary table ... is rejected
        };

        internal static readonly IReadOnlySet<int> LimitReachedNumbers = new HashSet<int>
        {
            -1,    // The driver's command timeout
            // MariaDB's limits for temporary disk space. It has each twice, from its file functions (41, 42) and from its
            // storage engines (201, 202): the same query can end with either.
            41,    // Local temporary space limit reached
            42,    // Global temporary space limit reached
            201,   // Local temporary space limit reached
            202,   // Global temporary space limit reached
            1040,  // Too many connections
            1104,  // The SELECT would examine more than MAX_JOIN_SIZE rows
            1114,  // The table ... is full
            1203,  // User ... already has more than 'max_user_connections' active connections
            1205,  // Lock wait timeout exceeded
            1226,  // User ... has exceeded the ... resource
            1461,  // Can't create more than max_prepared_stmt_count statements
            1969,  // MariaDB: max_statement_time exceeded
            3024,  // MySQL: maximum statement execution time exceeded
        };

        public bool Recognises(Exception exception) => exception is MySqlException or MySqlStatementException or MySqlConnectionLostException;

        public bool IsCancellation(Exception exception)
            => exception is OperationCanceledException or MySqlException { ErrorCode: MySqlErrorCode.QueryInterrupted };

        public string Describe(Exception exception) => exception switch
        {
            MySqlStatementException error => Describe(error.Number, error.SqlState, error.Message)
                + (NeedsDelimiter(error.Number, error.Message, error.Statement) ? DelimiterHint : "")
                + (error is { Number: ReadOnlyTransaction, InReadOnlyPlan: true } ? ReadOnlyPlanHint : ""),
            MySqlException error when MySqlConnectionLostException.IsLost(error) => MySqlConnectionLostException.Text,
            MySqlException { SqlState: { } sqlState } error => Describe(error.Number, sqlState, error.Message),
            _ => exception.Message
        };

        internal static string Describe(int number, string sqlState, string message)
            => string.Create(CultureInfo.InvariantCulture, $"Error {number} ({sqlState}): {message}");

        internal static bool NeedsDelimiter(int number, string message, MySqlStatement statement)
            => number == SyntaxError
                && statement.EndedBySemicolon
                && MySqlErrorPlace.Near(message) is ""
                && MySqlStatementRules.CreatesRoutine(statement)
                // A body of one statement needs no DELIMITER; its mistake is another one.
                && (statement.Names.Contains("BEGIN") || statement.Names.Contains("PACKAGE"));

        public DatabaseErrorKind Classify(Exception exception) => exception switch
        {
            MySqlStatementException error => Classify(error.Number),
            MySqlException error => Classify(error.Number),
            _ => DatabaseErrorKind.Other
        };

        internal static DatabaseErrorKind Classify(int number)
            => PermissionDeniedNumbers.Contains(number) ? DatabaseErrorKind.PermissionDenied
                : LimitReachedNumbers.Contains(number) ? DatabaseErrorKind.LimitReached
                : DatabaseErrorKind.Other;

        public int? OffsetInScript(Exception exception, string script, StatementStarted statement)
        {
            if (exception is not MySqlStatementException { Number: SyntaxError, Statement: { } failed } error
                || string.CompareOrdinal(script, failed.Offset, failed.Text, 0, failed.Text.Length) != 0)
            {
                return null;
            }
            return MySqlErrorPlace.IndexIn(failed, error.Message) is { } index ? failed.Offset + index : null;
        }
    }
}
