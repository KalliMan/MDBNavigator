using MongoDB.Bson;
using MongoDB.Driver;

namespace MDBNavigator.Providers.MongoDb
{
    // The one way this provider sends a command.
    internal static class MongoCommands
    {
        // PrimaryPreferred: the connection goes to one server, and that may be a member of a replica set that isn't its primary. It
        // refuses every read that doesn't say it may be answered there, and the driver doesn't say so by itself for a command.
        // The driver's exceptions come through as they are (MongoErrors.Run).
        internal static Task<BsonDocument> RunAsync(IMongoDatabase database, BsonDocument command, CancellationToken ct)
            => database.RunCommandAsync<BsonDocument>(command, ReadPreference.PrimaryPreferred, ct);

        // The answer in its bytes, for the result of a user's command. To be disposed.
        internal static Task<RawBsonDocument> RunRawAsync(IMongoDatabase database, IClientSessionHandle? session, BsonDocument command, CancellationToken ct)
            => session is null ? database.RunCommandAsync<RawBsonDocument>(command, ReadPreference.PrimaryPreferred, ct)
                : database.RunCommandAsync<RawBsonDocument>(session, command, ReadPreference.PrimaryPreferred, ct);
    }
}
