using MongoDB.Bson;
using MongoDB.Driver;

namespace MDBNavigator.Providers.MongoDb
{
    // The one way this provider sends a command that reads; MongoWriter sends the others.
    internal static class MongoCommands
    {
        // For an answer that is read as a whole: that of buildInfo has 3 KB. In objects a document takes up to thirty times its bytes.
        internal const int MaxAnswerBytes = 1024 * 1024;

        internal const string TooLarge = "The server's answer is much larger than it should be, so the app didn't read it.";

        // PrimaryPreferred: the connection goes to one server, and that may be a member of a replica set that isn't its primary. It
        // refuses every read that doesn't say it may be answered there, and the driver doesn't say so by itself for a command.
        // The driver's exceptions come through as they are (MongoErrors.Run).
        internal static async Task<BsonDocument> RunAsync(IMongoDatabase database, BsonDocument command, CancellationToken ct)
        {
            using var answer = await RunRawAsync(database, null, command, ct);
            return answer.Slice.Length <= MaxAnswerBytes ? answer.Materialize(MongoColumns.Lenient) : throw new MongoDatabaseException(TooLarge);
        }

        // The answer in its bytes, for one that can be large. To be disposed.
        // Throws for a command that isn't on the list of those that read: a mistake in this provider, so no message for the user.
        internal static Task<RawBsonDocument> RunRawAsync(IMongoDatabase database, IClientSessionHandle? session, BsonDocument command, CancellationToken ct)
            => !MongoReading.Is(command) ? throw new NotSupportedException($"{command.GetElement(0).Name} isn't a command that only reads. MongoWriter sends those that write.")
                : session is null ? database.RunCommandAsync<RawBsonDocument>(command, ReadPreference.PrimaryPreferred, ct)
                : database.RunCommandAsync<RawBsonDocument>(session, command, ReadPreference.PrimaryPreferred, ct);
    }
}
