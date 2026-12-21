using MySqlConnector;
using System.Data.Common;

namespace MDBNavigator.Providers.MySql
{
    // An error the server reported for a statement of a script, with the statement, which the describer needs for the error's
    // place and for the hint about DELIMITER. The runner makes it from the driver's exception, which can't carry the statement.
    // Only for what the server itself said: the driver's own errors (a command timeout, a lost connection) stay as they are. One
    // exception: a statement over the server's max_allowed_packet, which the runner refuses before sending it (MySqlQueryRunner.TooLarge).
    // No inner exception: everything it has is here, and the log would name the same error twice.
    internal sealed class MySqlStatementException : DbException
    {
        public MySqlStatementException(int number, string sqlState, string message, MySqlStatement statement) : base(message)
        {
            Number = number;
            SqlState = sqlState;
            Statement = statement;
            // Where a MySqlException has its number too; the log names only that (LoggedError).
            Data["Server Error Code"] = number;
        }

        public int Number { get; }
        public override string SqlState { get; }
        public MySqlStatement Statement { get; }

        // The statement was a plan's, in the read-only transaction of MySqlExplain: a refusal there (1792) gets a hint.
        public bool InReadOnlyPlan { get; init; }

        // The server's own error in an exception of the driver, or null when the driver made it up. The driver puts a message of
        // its own over a syntax error when the statement has a DELIMITER line in it.
        internal static MySqlException? ServerErrorOf(MySqlException exception) => exception switch
        {
            { SqlState: not null } => exception,
            { ErrorCode: MySqlErrorCode.DelimiterNotSupported, InnerException: MySqlException { SqlState: not null } inner } => inner,
            _ => null
        };
    }
}
