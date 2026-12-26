using System.Data.Common;

namespace MDBNavigator.Providers.MongoDb
{
    // Every error of a MongoDB or FerretDB server, and of the connection to it. The driver's own exceptions don't derive from
    // DbException, which the API's error handling and the log go by; so nothing of the driver's leaves this provider (MongoErrors).
    // The message is for the user, complete.
    internal sealed class MongoDatabaseException : DbException
    {
        // code: the server's number, 0 when there was no answer from a server.
        public MongoDatabaseException(string message, int code = 0, string? codeName = null, Exception? inner = null) : base(message, inner)
        {
            Code = code;
            CodeName = codeName;
            if (code != 0)
            {
                // The log names only this number (LoggedError): the message can quote a value.
                Data["MongoDB Error Code"] = code;
            }
        }

        public int Code { get; }
        public string? CodeName { get; }
    }
}
