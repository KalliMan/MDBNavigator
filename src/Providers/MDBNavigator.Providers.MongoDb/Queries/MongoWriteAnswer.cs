using MongoDB.Bson;

namespace MDBNavigator.Providers.MongoDb
{
    // What a write did, from the server's answer. Row: null when there is nothing to show (no document was found).
    // RecordsAffected: documents, -1 for a command that isn't about documents, or doesn't say how many.
    internal sealed record MongoWriteAnswer(RawBsonDocument? Row, int RecordsAffected = -1)
    {
        internal const string NotConfirmed = "The change was made on this server, but the others of its replica set didn't confirm it. It is lost if this server fails before they have it.";

        // For a command that found nothing to do.
        internal string? Notice { get; init; }

        // Row is the server's whole answer (MongoColumns.Read).
        internal bool IsServerAnswer { get; init; }

        // An answer can call itself a success ("ok": 1) and hold errors. The server's words; Rest: what is known about the rest of the work.
        internal MongoDatabaseException? Error { get; init; }
        internal string? Rest { get; init; }

        // row: made of the number of inserted documents.
        internal static MongoWriteAnswer OfInsert(RawBsonDocument answer, int documents, bool isOrdered, Func<int, RawBsonDocument> row)
        {
            var inserted = CountOf(answer, "n");
            return FirstError(answer) is var (error, index, errors)
                ? new(null, inserted) { Error = error, Rest = documents == 1 ? null : RestOfInsert(documents, isOrdered, inserted, index, errors) } : new(row(inserted), inserted);
        }

        private static string RestOfInsert(int documents, bool isOrdered, int inserted, int index, int errors)
        {
            var place = FormattableString.Invariant($"This is about document {(long)index + 1:N0} of the {documents:N0} in the list.");
            if (!isOrdered)
            {
                return errors == 1 ? FormattableString.Invariant($"{place} The other {inserted:N0} were inserted and stay.")
                    : FormattableString.Invariant($"{place} {errors - 1:N0} more had errors too. {inserted:N0} were inserted and stay.");
            }
            var rest = inserted == 0 ? "Nothing was inserted." : FormattableString.Invariant($"{(inserted == 1 ? "The one before it was inserted and stays." : $"The {inserted:N0} before it were inserted and stay.")}");
            return index + 1 < documents ? $"{place} {rest} Those after it were not tried." : $"{place} {rest}";
        }

        // matchedCount without the document that an upsert made, as mongosh and the drivers count.
        internal static MongoWriteAnswer OfUpdate(RawBsonDocument answer)
        {
            var upserted = answer.GetValue("upserted", BsonNull.Value) is BsonArray { Count: > 0 } list ? list[0]["_id"] : null;
            var modified = LongCountOf(answer, "nModified");
            var row = new BsonDocument { { "matchedCount", Number(LongCountOf(answer, "n") - (upserted is null ? 0 : 1)) }, { "modifiedCount", Number(modified) } };
            if (upserted is not null)
            {
                row.Add("upsertedId", upserted);
            }
            return Counted(answer, row, modified + (upserted is null ? 0 : 1));
        }

        internal static MongoWriteAnswer OfDelete(RawBsonDocument answer)
        {
            var deleted = LongCountOf(answer, "n");
            return Counted(answer, new BsonDocument("deletedCount", Number(deleted)), deleted);
        }

        // The document itself. None: nothing was found, or an upsert made one and the user wants what was there before.
        internal static MongoWriteAnswer OfFindAndModify(RawBsonDocument answer)
        {
            if (answer.GetValue("value", BsonNull.Value) is BsonDocument document)
            {
                // A copy: the answer's bytes are given back before the row is read.
                return new(Raw(document), 1);
            }
            return answer.GetValue("lastErrorObject", BsonNull.Value) is BsonDocument last && last.TryGetValue("upserted", out var upserted)
                ? new(Raw(new BsonDocument("upsertedId", upserted)), 1) : new(null, 0);
        }

        // The whole answer, copied as above.
        internal static MongoWriteAnswer OfExplain(RawBsonDocument answer) => new(Raw(answer)) { IsServerAnswer = true };

        internal static RawBsonDocument Raw(BsonDocument document) => new(document.ToBson());

        private static MongoWriteAnswer Counted(RawBsonDocument answer, BsonDocument row, long documents)
            => FirstError(answer) is var (error, _, _) ? new(null, Fitting(documents)) { Error = error } : new(Raw(row), Fitting(documents));

        // The first of "writeErrors", the place of its document, and how many there are. One by one: a hundred thousand documents can each
        // have failed.
        private static (MongoDatabaseException Error, int Index, int Count)? FirstError(RawBsonDocument answer)
        {
            if (answer.GetValue("writeErrors", BsonNull.Value) is not RawBsonArray errors)
            {
                return null;
            }
            (MongoDatabaseException Error, int Index, int Count)? first = null;
            foreach (var error in MongoCursor.DocumentsOf(errors.Slice))
            {
                first = first is { } known ? known with { Count = known.Count + 1 } : (MongoErrors.FromServer(error), CountOf(error, "index"), 1);
            }
            return first;
        }

        private static int CountOf(RawBsonDocument answer, string name) => Fitting(LongCountOf(answer, name));

        private static long LongCountOf(RawBsonDocument answer, string name) => Math.Max(answer.GetValue(name, 0).ToInt64(), 0);

        // The type of the column: "int" as before, and "long" only for a count that needs it.
        private static BsonValue Number(long count) => count <= int.MaxValue ? (int)count : count;

        // RecordsAffected is an int for every type of server, as ADO.NET has it. The row has the whole number.
        private static int Fitting(long count) => (int)Math.Min(count, int.MaxValue);
    }
}
