using System.Data.Common;

namespace MDBNavigator.Providers.MongoDb
{
    // Every error of a MongoDB or FerretDB server, and of the connection to it. The driver's own exceptions don't derive from
    // DbException, which the API's error handling and the log go by; so nothing of the driver's leaves this provider (MongoErrors).
    // The message is for the user, and says what is wrong; Detail and Hint are what the describer shows under it (MongoErrorDescriber).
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

        // More about the reason, one or several lines. It can hold a document's values.
        public string? Detail { get; init; }

        // What to do about it (MongoErrorHints).
        public string? Hint { get; init; }

        // The same error with more to say about it.
        internal MongoDatabaseException With(string rest)
            => new($"{(Message.EndsWith('.') ? Message : Message + ".")} {rest}", Code, CodeName) { Detail = Detail, Hint = Hint };

        // The same error with another hint, for one that needs to know the command.
        internal MongoDatabaseException WithHint(string hint) => new(Message, Code, CodeName) { Detail = Detail, Hint = hint };
    }
}
