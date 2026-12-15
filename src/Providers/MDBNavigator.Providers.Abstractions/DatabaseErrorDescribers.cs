using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.Abstractions
{
    // The IDatabaseErrorDescriber the app resolves (registered once by the API, after the providers): it asks each
    // provider's describer in turn, and the first that recognises the exception answers. An exception no provider
    // recognises (not a database error: NotConnectedException, InvalidScriptException, ...) gets its own message, kind
    // Other and no place, and is a cancellation only as an OperationCanceledException.
    public sealed class DatabaseErrorDescribers : IDatabaseErrorDescriber
    {
        private readonly IProviderErrorDescriber[] _describers;

        public DatabaseErrorDescribers(IEnumerable<IProviderErrorDescriber> describers)
        {
            _describers = describers.ToArray();
        }

        public string Describe(Exception exception) => For(exception)?.Describe(exception) ?? exception.Message;

        public DatabaseErrorKind Classify(Exception exception) => For(exception)?.Classify(exception) ?? DatabaseErrorKind.Other;

        public int? OffsetInScript(Exception exception, string script, StatementStarted statement)
            => For(exception)?.OffsetInScript(exception, script, statement);

        public bool IsCancellation(Exception exception)
            => exception is OperationCanceledException || (For(exception)?.IsCancellation(exception) ?? false);

        private IProviderErrorDescriber? For(Exception exception) => Array.Find(_describers, d => d.Recognises(exception));
    }
}
