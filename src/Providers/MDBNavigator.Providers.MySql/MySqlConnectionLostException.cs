using System.Data.Common;

namespace MDBNavigator.Providers.MySql
{
    // The connection broke while a statement was running or its rows were being read (the server was stopped or restarted, a
    // proxy closed it, the session was killed from outside). The driver reports that as an IOException or a SocketException,
    // which the run would take for a fault of the app and log as an error. A DbException is an expected failure of the run: its
    // message goes to the user, and the original stays as the inner exception for the log.
    internal sealed class MySqlConnectionLostException : DbException
    {
        public MySqlConnectionLostException(Exception inner)
            : base("The connection to the server was lost while the statement was running.", inner)
        {
        }
    }
}
