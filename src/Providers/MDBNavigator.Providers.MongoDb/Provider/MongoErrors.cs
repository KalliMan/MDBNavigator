using MDBNavigator.Providers.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using System.Net.Sockets;
using System.Security.Authentication;

namespace MDBNavigator.Providers.MongoDb
{
    // The driver's exceptions in this provider's own. Every call of the driver, and what reads its answer, goes through Run.
    // The driver's own texts never reach the user: many name the server's address, which the app doesn't tell (ConnectionGuard), and some a
    // value. Only what the server itself says does (errmsg), as from every database.
    internal static class MongoErrors
    {
        internal const int Unauthorized = 13;
        internal const int AuthenticationFailed = 18;
        internal const int NamespaceNotFound = 26;
        internal const int MaxTimeMSExpired = 50;
        internal const int CommandNotSupportedOnView = 166;

        internal const string ConnectionLost = "The connection to the server was lost.";

        internal const string TooBusy = "Too many commands are waiting for this server. Try again in a moment.";

        internal const string TooOld = "This app can't talk to this server's version. It needs MongoDB 4.4 or later.";

        internal const string NotProven = "The sign-in failed: the server's part of it was wrong. It may not be the server you expect.";

        internal const string Unreadable = "The server's answer can't be read. It holds something that this app doesn't know.";

        internal const string NoReason = "The server refused the command without saying why.";

        // Nobody reads more of an error, and a server can send megabytes.
        internal const int MaxMessageLength = 10_000;

        // What is looked at to find those: what stands before the reason, and the command in the middle, are longer than any reason.
        private const int MaxReadLength = 10 * MaxMessageLength;

        // Where in the server's own code an error came from. MongoDB puts it before the reason, some of it several lines long with the whole
        // query, and " :: caused by :: " between the two.
        private const string CausedBy = " :: caused by :: ";
        private static readonly string[] Wrappers =
        [
            "PlanExecutor error during ", "Plan executor error during ", "Executor error during ", "Failed to optimize pipeline", "error processing query: ",
            "planner returned error", "Index build failed: ", "collection scan stopped"
        ];

        private const string ExecuteCommand = " to execute command { ";

        internal static async Task<T> Run<T>(Func<Task<T>> call)
        {
            try
            {
                return await call();
            }
            catch (Exception ex) when (From(ex) is { } error)
            {
                throw error;
            }
        }

        // Null for an exception that isn't the driver's: a cancelled call, or one of this provider's own.
        // Without the inner exception: ConnectionOpener would append its text.
        internal static MongoDatabaseException? From(Exception exception) => exception switch
        {
            // The server's own words, also when they came during the sign-in.
            MongoAuthenticationException when CommandError(exception) is { } command => FromServer(command.Result),
            // The connection broke during the sign-in.
            MongoAuthenticationException { InnerException: MongoException inner } => From(inner),
            MongoAuthenticationException => new MongoDatabaseException(NotProven),
            MongoCommandException command => FromServer(command.Result),
            // The driver makes this one of a server's error, and drops the server's words.
            MongoExecutionTimeoutException => new MongoDatabaseException("Operation exceeded time limit (MaxTimeMSExpired).", MaxTimeMSExpired, "MaxTimeMSExpired"),
            MongoIncompatibleDriverException => new MongoDatabaseException(TooOld),
            MongoWaitQueueFullException => new MongoDatabaseException(TooBusy),
            // The end of the stream is here the end of the connection.
            MongoConnectionException { InnerException: { } inner } when inner is not EndOfStreamException && IsBroken(inner) => new MongoDatabaseException(Unreadable),
            TimeoutException or MongoConnectionException or MongoConnectionPoolPausedException => new MongoDatabaseException(ConnectionLost),
            // Its kind only: that is a name in the driver's code, and says more to whoever looks for the reason than nothing.
            MongoException other => new MongoDatabaseException($"The MongoDB driver reported an error that this app has no words for ({other.GetType().Name})."),
            _ when IsBroken(exception) => new MongoDatabaseException(Unreadable),
            // The client was ended meanwhile, or the network failed outside the driver's own handling.
            ObjectDisposedException or IOException or SocketException or AuthenticationException => new MongoDatabaseException(ConnectionLost),
            _ => null
        };

        // What the driver, and our reading of an answer, throw for bytes and documents that aren't what they should be.
        internal static bool IsBroken(Exception exception) => exception is FormatException or BsonException or EndOfStreamException or ArgumentException or InvalidCastException
            or KeyNotFoundException or IndexOutOfRangeException or OverflowException or InvalidOperationException and not ObjectDisposedException;

        // Something other than the command itself ended it in the server: the time limit, an administrator, the server's end or its new role in
        // a replica set. MongoDB's numbers.
        internal static bool IsInterruption(int code) => code is MaxTimeMSExpired or 91 or 189 or 262 or 11600 or 11601 or 11602;

        // answer: also one of the errors inside an answer (MongoWriteAnswer).
        // Not the exception's own properties: they throw for an answer whose parts have other types than they should.
        internal static MongoDatabaseException FromServer(BsonDocument answer)
        {
            var codeName = answer.GetValue("codeName", BsonNull.Value) is BsonString { Value: { Length: > 0 and <= 100 } name } ? name : null;
            var number = answer.GetValue("code", BsonNull.Value) is BsonInt32 code ? code.Value : -1;
            return answer.GetValue("errmsg", BsonNull.Value) is not BsonString { Value: { Length: > 0 } text } ? new MongoDatabaseException(NoReason, number, codeName)
                : new MongoDatabaseException(Describe(text, codeName), number, codeName) { Detail = MongoValidationText.Read(answer), Hint = MongoErrorHints.For(number, text) };
        }

        internal static MongoCommandException? CommandError(Exception exception) => InnerOf<MongoCommandException>(exception);

        internal static T? InnerOf<T>(Exception? exception) where T : Exception
        {
            for (var current = exception; current is not null; current = current.InnerException)
            {
                if (current is T found)
                {
                    return found;
                }
            }
            return null;
        }

        // "not authorized on smoke to execute command find (Unauthorized)". MongoDB writes the whole command there, with the driver's
        // session numbers; its first word is its name.
        internal static string Describe(string message, string? codeName)
        {
            // First, so that nothing here works through megabytes. The mark stays at the end, unless the next cut puts its own there.
            message = MongoText.Shorten(message, MaxReadLength);
            var command = message.IndexOf(ExecuteCommand, StringComparison.Ordinal);
            if (command >= 0)
            {
                var name = message.AsSpan(command + ExecuteCommand.Length);
                var end = name.IndexOf(':');
                message = string.Concat(message.AsSpan(0, command), " to execute command ", end < 0 ? name : name[..end]);
            }
            message = MongoText.Shorten(Reason(message), MaxMessageLength);
            return string.IsNullOrEmpty(codeName) ? message : $"{message.TrimEnd('.')} ({codeName}).";
        }

        // "PlanExecutor error during aggregation :: caused by :: Invalid $project :: caused by :: Unknown expression $divid": what comes after the
        // wrappers, as "Invalid $project: Unknown expression $divid". By the place in the text: a copy of the rest for each wrapper took minutes
        // for a text of nothing else, and no Stop ends that.
        internal static string Reason(string message)
        {
            var rest = message.AsSpan();
            while (IsWrapped(rest) && rest.IndexOf(CausedBy, StringComparison.Ordinal) is > 0 and var at && at + CausedBy.Length < rest.Length)
            {
                rest = rest[(at + CausedBy.Length)..].TrimStart();
            }
            message = rest.ToString();
            return message.EndsWith(CausedBy, StringComparison.Ordinal) ? message : message.Replace(CausedBy, ": ", StringComparison.Ordinal);
        }

        private static bool IsWrapped(ReadOnlySpan<char> message)
        {
            foreach (var wrapper in Wrappers)
            {
                if (message.StartsWith(wrapper, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
