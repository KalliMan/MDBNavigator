using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.MongoDb
{
    // MongoDatabaseException's message is for the user as it is. Which errors are refusals, for the public demo's count, comes with
    // the step that runs commands.
    public sealed class MongoErrorDescriber : IProviderErrorDescriber
    {
        public bool Recognises(Exception exception) => exception is MongoDatabaseException;

        public string Describe(Exception exception) => exception.Message;

        public DatabaseErrorKind Classify(Exception exception) => (exception as MongoDatabaseException)?.Code switch
        {
            MongoErrors.Unauthorized or MongoErrors.AuthenticationFailed => DatabaseErrorKind.PermissionDenied,
            MongoErrors.MaxTimeMSExpired => DatabaseErrorKind.LimitReached,
            _ => DatabaseErrorKind.Other
        };

        // MongoDB names no place.
        public int? OffsetInScript(Exception exception, string script, StatementStarted statement) => null;

        public bool IsCancellation(Exception exception) => exception is OperationCanceledException;
    }
}
