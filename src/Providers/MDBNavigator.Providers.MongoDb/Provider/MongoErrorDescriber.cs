using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.MongoDb
{
    // The messages of both exceptions are for the user as they are. Which errors of the server are refusals, for the public demo's count,
    // comes with the step that runs commands.
    public sealed class MongoErrorDescriber : IProviderErrorDescriber
    {
        public bool Recognises(Exception exception) => exception is MongoDatabaseException or MongoScriptException;

        public string Describe(Exception exception) => exception.Message;

        public DatabaseErrorKind Classify(Exception exception) => exception switch
        {
            MongoScriptException { IsRefusal: true } => DatabaseErrorKind.PermissionDenied,
            MongoDatabaseException { Code: MongoErrors.Unauthorized or MongoErrors.AuthenticationFailed } => DatabaseErrorKind.PermissionDenied,
            MongoDatabaseException { Code: MongoErrors.MaxTimeMSExpired } => DatabaseErrorKind.LimitReached,
            _ => DatabaseErrorKind.Other
        };

        // MongoDB names no place. The reader of commands does, and it counts from the script's beginning already.
        public int? OffsetInScript(Exception exception, string script, StatementStarted statement)
            => exception is MongoScriptException { Offset: { } offset } && offset <= script.Length ? offset : null;

        public bool IsCancellation(Exception exception) => exception is OperationCanceledException;
    }
}
