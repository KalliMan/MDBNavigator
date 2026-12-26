using MDBNavigator.Providers.Abstractions;
using MongoDB.Driver;

namespace MDBNavigator.Providers.MongoDb
{
    // The driver's exceptions in this provider's own. Every call of the driver goes through Run.
    internal static class MongoErrors
    {
        internal const int Unauthorized = 13;
        internal const int AuthenticationFailed = 18;
        internal const int NamespaceNotFound = 26;
        internal const int MaxTimeMSExpired = 50;
        internal const int CommandNotSupportedOnView = 166;

        internal const string ConnectionLost = "The connection to the server was lost.";

        internal const string TooBusy = "Too many commands are waiting for this server. Try again in a moment.";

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
        internal static MongoDatabaseException? From(Exception exception) => exception switch
        {
            // Without the inner exception: ConnectionOpener would append its text, which says the same in the driver's words.
            MongoAuthenticationException when CommandError(exception) is { } command => From(command),
            MongoCommandException command => new MongoDatabaseException(Describe(command.ErrorMessage, command.CodeName), command.Code, command.CodeName),
            MongoExecutionTimeoutException timeout => new MongoDatabaseException(Describe(timeout.Message, "MaxTimeMSExpired"), MaxTimeMSExpired, "MaxTimeMSExpired"),
            // The driver's own messages have the server's address, one of them the driver's whole state.
            TimeoutException or MongoConnectionException or MongoConnectionPoolPausedException => new MongoDatabaseException(ConnectionLost),
            MongoWaitQueueFullException => new MongoDatabaseException(TooBusy),
            MongoException other => new MongoDatabaseException(other.Message),
            _ => null
        };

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
            var command = message.IndexOf(ExecuteCommand, StringComparison.Ordinal);
            if (command >= 0)
            {
                var name = message.AsSpan(command + ExecuteCommand.Length);
                var end = name.IndexOf(':');
                message = string.Concat(message.AsSpan(0, command), " to execute command ", end < 0 ? name : name[..end]);
            }
            return string.IsNullOrEmpty(codeName) ? message : $"{message.TrimEnd('.')} ({codeName}).";
        }
    }
}
