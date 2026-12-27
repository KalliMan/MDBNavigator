using MDBNavigator.Providers.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MDBNavigator.Providers.MongoDb
{
    // The one way this provider sends a command that changes something: MongoCommands takes only those that read. A connection that may only
    // read has no writer, so whatever is built later and wants to write has to say what it does without one.
    // For FerretDB this is all there is between a guest of the public demo and the data: it has no users who may only read.
    internal sealed class MongoWriter
    {
        // Someone has pressed Stop and waits.
        private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(3);

        private readonly IMongoDatabase _database;

        private MongoWriter(IMongoDatabase database) => _database = database;

        // Null for a connection that may only read.
        internal static MongoWriter? For(ConnectionSettings settings, IMongoDatabase database) => settings.IsReadOnly ? null : new(database);

        internal string DatabaseName => _database.DatabaseNamespace.DatabaseName;

        // For one write: what EndAsync ends. To be disposed.
        internal Task<IClientSessionHandle> StartSessionAsync(CancellationToken ct) => _database.Client.StartSessionAsync(new ClientSessionOptions { CausalConsistency = false }, ct);

        // The driver never sends such a command a second time by itself. inAdmin: the few commands that MongoDB takes only in "admin".
        // The answer in its bytes, to be disposed. The driver's exceptions come through as they are (MongoErrors.Run).
        internal Task<RawBsonDocument> RunAsync(IClientSessionHandle session, BsonDocument command, bool inAdmin, CancellationToken ct)
            => (inAdmin ? Admin : _database).RunCommandAsync<RawBsonDocument>(session, command, ReadPreference.Primary, ct);

        // Ends what the server still does in this session. MongoDB notices by itself that the client of a find has gone, but not that of a
        // write: an updateMany goes on to its last document (tried on 8.0). Every user may end their own sessions. False when the server
        // didn't confirm it. FerretDB answers that all is well and does nothing, so it isn't asked.
        internal async Task<bool> EndAsync(IClientSessionHandle session)
        {
            try
            {
                using var timeout = new CancellationTokenSource(EndTimeout);
                var command = new BsonDocument("killSessions", new BsonArray { session.ServerSession.Id });
                (await Admin.RunCommandAsync<RawBsonDocument>(command, ReadPreference.Primary, timeout.Token)).Dispose();
                return true;
            }
            catch (Exception ex) when (ex is OperationCanceledException || MongoErrors.From(ex) is not null)
            {
                // The user learns that the work may go on.
                return false;
            }
        }

        private IMongoDatabase Admin => _database.Client.GetDatabase(MongoClusters.DefaultSignInDatabase);
    }
}
