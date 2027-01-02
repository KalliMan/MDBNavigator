using System.ComponentModel;
using System.Data.Common;
using System.Net.Sockets;
using System.Text;

namespace MDBNavigator.SharedKernel.Errors
{
    // What the log says about an exception. A database's message can name a row's value ("The duplicate key value is (...)",
    // "invalid input syntax for type integer: ..."), and so can .NET's ("The input string ... was not in a correct format"). Such
    // values belong to the user and never go into the log. So:
    // - A database error: its kind and its number or SQLSTATE.
    // - A network error: its kind and its code (SocketError, or the system's), so a refused port, an unknown host and a
    //   timeout can be told apart. Codes only, never the message, which may name a host or a value.
    // - An exception of the app's own: its message, unless it has an inner exception, whose text it may repeat.
    // - Anything else: its kind.
    // The user still gets the full message. Pass the text to the logger, never the exception itself.
    public static class LoggedError
    {
        // SqlClient puts the number of its first error here; a DbException has no property for it.
        private const string SqlServerNumber = "HelpLink.EvtID";

        // And MySqlConnector here. Before the SQLSTATE: that is 42000 or HY000 for hundreds of errors, and missing when there was no
        // answer from a server at all (1042, no connection).
        private const string MySqlNumber = "Server Error Code";

        // And the SQLite provider here, for an error with a user's file (SqliteFileException). The app's own database throws the driver's
        // SqliteException, which has none.
        private const string SqliteNumber = "SQLite Error Code";

        // And the MongoDB provider here (MongoDatabaseException).
        private const string MongoNumber = "MongoDB Error Code";

        // And the Oracle provider here: for a failed connect (OracleDatabaseException) and on the driver's own exception that it
        // passes on, which has no SQLSTATE.
        private const string OracleNumber = "Oracle Error Code";

        // "InvalidScriptException < SqlException 2627"; an AggregateException with several inner ones names them all:
        // "AggregateException < (SocketException ConnectionRefused, TimeoutException)".
        public static string Summary(Exception exception)
        {
            var type = exception.GetType();
            var text = exception switch
            {
                // Before Win32Exception, which it derives from.
                SocketException socket => $"{type.Name} {socket.SocketErrorCode}",
                Win32Exception win32 => $"{type.Name} {win32.NativeErrorCode}",
                DbException database => $"{type.Name} {Number(database)}".TrimEnd(),
                { InnerException: null } when type.Assembly.GetName().Name?.StartsWith("MDBNavigator.", StringComparison.Ordinal) == true
                    => $"{type.Name}: {exception.Message}",
                _ => type.Name
            };
            return exception is AggregateException { InnerExceptions.Count: > 1 } aggregate ? $"{text} < ({string.Join(", ", aggregate.InnerExceptions.Select(Summary))})"
                : exception.InnerException is { } inner ? $"{text} < {Summary(inner)}"
                : text;
        }

        private static object? Number(DbException exception)
            => exception.Data[MySqlNumber] is int number and not 0 ? number : exception.SqlState ?? exception.Data[SqlServerNumber] ?? exception.Data[SqliteNumber]
                ?? exception.Data[MongoNumber] ?? exception.Data[OracleNumber];

        // With where it happened, for an error nobody expected.
        public static string Details(Exception exception)
        {
            var text = new StringBuilder(Summary(exception));
            AppendStackTraces(text, exception);
            return text.ToString();
        }

        private static void AppendStackTraces(StringBuilder text, Exception exception)
        {
            text.Append('\n').Append(exception.GetType().FullName).Append('\n').Append(exception.StackTrace);
            if (exception is AggregateException { InnerExceptions.Count: > 1 } aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    AppendStackTraces(text, inner);
                }
            }
            else if (exception.InnerException is { } single)
            {
                AppendStackTraces(text, single);
            }
        }
    }
}
