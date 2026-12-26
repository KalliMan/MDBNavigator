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
        private readonly IMongoDatabase _database;

        private MongoWriter(IMongoDatabase database) => _database = database;

        // Null for a connection that may only read.
        internal static MongoWriter? For(ConnectionSettings settings, IMongoDatabase database) => settings.IsReadOnly ? null : new(database);

        internal string DatabaseName => _database.DatabaseNamespace.DatabaseName;

        // The driver never sends such a command a second time by itself. inAdmin: the few commands that MongoDB takes only in "admin".
        // The answer in its bytes, to be disposed. The driver's exceptions come through as they are (MongoErrors.Run).
        internal Task<RawBsonDocument> RunAsync(BsonDocument command, bool inAdmin, CancellationToken ct)
            => (inAdmin ? _database.Client.GetDatabase(MongoClusters.DefaultSignInDatabase) : _database).RunCommandAsync<RawBsonDocument>(command, ReadPreference.Primary, ct);
    }
}
