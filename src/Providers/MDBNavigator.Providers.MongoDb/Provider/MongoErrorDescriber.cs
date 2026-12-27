using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.MongoDb
{
    // The messages of both exceptions are for the user as they are. What more is known goes under them, as PostgreSQL's errors have it.
    public sealed class MongoErrorDescriber : IProviderErrorDescriber
    {
        public bool Recognises(Exception exception) => exception is MongoDatabaseException or MongoScriptException;

        public string Describe(Exception exception)
        {
            var message = exception.Message;
            if (exception is MongoDatabaseException { Detail: { } detail })
            {
                message += $"\nDETAIL: {detail}";
            }
            if (exception is MongoDatabaseException { Hint: { } hint })
            {
                message += $"\nHINT: {hint}";
            }
            return message;
        }

        // What the public demo counts against a guest is what the database or the app kept from them, and a limit that ended their run. Not a
        // failed sign-in (18), which no guest can cause: the app signs in for them. A command's own maxTimeMS has no code (MongoTimeLimit),
        // so it isn't a limit reached.
        public DatabaseErrorKind Classify(Exception exception) => exception switch
        {
            MongoScriptException { IsRefusal: true } => DatabaseErrorKind.PermissionDenied,
            MongoDatabaseException { Code: MongoErrors.Unauthorized } => DatabaseErrorKind.PermissionDenied,
            MongoDatabaseException { Code: MongoErrors.MaxTimeMSExpired } => DatabaseErrorKind.LimitReached,
            _ => DatabaseErrorKind.Other
        };

        // MongoDB names no place. The reader of commands does, and it counts from the script's beginning already.
        public int? OffsetInScript(Exception exception, string script, StatementStarted statement)
            => exception is MongoScriptException { Offset: { } offset } && offset <= script.Length ? offset : null;

        public bool IsCancellation(Exception exception) => exception is OperationCanceledException;
    }
}
