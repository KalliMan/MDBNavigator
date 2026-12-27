using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // A value between the brackets of a call, and its place in the script.
    // Members: where each key of a document, or each item of an array, is, one per element of Value; empty for every other value.
    internal sealed record MongoArgument(BsonValue Value, int Offset, IReadOnlyList<int> Members);
}
