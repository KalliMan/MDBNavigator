using System.Data.Common;

namespace MDBNavigator.Providers.Oracle
{
    // A connect that failed, or a definition that didn't come in time, in words for the user. It has no inner exception: ConnectionOpener would append its text. The log takes
    // Oracle's number (LoggedError), never the message, which names the service or the host.
    public sealed class OracleDatabaseException : DbException
    {
        public const string NumberKey = "Oracle Error Code";

        // 0: there is no number of Oracle's, and the log then names none.
        public OracleDatabaseException(string message, int number) : base(message)
        {
            if (number > 0)
            {
                Data[NumberKey] = number;
            }
        }
    }
}
