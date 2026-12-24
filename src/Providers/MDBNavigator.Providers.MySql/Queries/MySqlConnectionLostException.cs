using MySqlConnector;
using System.Data.Common;
using System.Net.Sockets;

namespace MDBNavigator.Providers.MySql
{
    // The connection broke while a statement was running or its rows were being read (the server was stopped or restarted, a
    // proxy closed it, the session was killed from outside). The driver reports that as an IOException or a SocketException,
    // which the run would take for a fault of the app and log as an error. A DbException is an expected failure of the run: its
    // message goes to the user, and the original stays as the inner exception for the log.
    internal sealed class MySqlConnectionLostException : DbException
    {
        internal const string Text = "The connection to the server was lost while the statement was running.";

        public MySqlConnectionLostException(Exception? inner)
            : base(Text, inner)
        {
        }

        // The driver's words when it wraps the failure of the run's wait for a result, without a number. (With number 1042 the
        // connection was never there.) Other wrappers of an IOException have a text that helps the user, such as "Error submitting
        // 17MB packet; ensure 'max_allowed_packet' is greater than 17MB.", and keep it.
        private const string FailedToRead = "Failed to read the result set.";

        internal static bool IsLost(Exception exception) => exception is IOException or SocketException
            || exception is MySqlException { ErrorCode: MySqlErrorCode.None, Message: FailedToRead, InnerException: IOException or SocketException };
    }
}
