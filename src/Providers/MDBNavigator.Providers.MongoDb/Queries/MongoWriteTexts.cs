using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.MongoDb
{
    // What may be in the database after a write that didn't end well. There is no transaction around a command here, let alone around a
    // script, so the user has to look.
    internal static class MongoWriteTexts
    {
        // After an error of MongoDB's in the middle of an updateMany, a deleteMany or a $merge. It gives the count 0 then, whatever it did.
        internal const string PartStays = "What it had changed before this error, if anything, stays changed.";

        // The server ended it, and said so. Only for MongoDB, and a command that works in parts.
        internal static string Ended(MongoWriteCommand write, StatementStarted statement)
            => $"{Which(write, statement)} had begun, and what it had changed by then stays: MongoDB has no transaction here that would take it back. {Look(write)}";

        // Nobody waits for the answer any more, or none came. isEnded: the server confirmed that it works on it no longer.
        internal static string NoAnswer(MongoWriteCommand write, StatementStarted statement, bool isFerretDb, bool isEnded)
            => isFerretDb ? $"{Which(write, statement)} was already sent. FerretDB doesn't stop a command, so it may still be carried out. {Look(write)}"
                : !isEnded ? $"{Which(write, statement)} was already sent, and the server didn't confirm that it has stopped, so it may still be going on. What it changes stays. {Look(write)}"
                : write.InParts ? $"{Which(write, statement)} was already sent. What it has changed stays, and that can be nothing, a part or everything: there is no transaction here that would take it back. {Look(write)}"
                : $"{Which(write, statement)} was already sent, so it may have been carried out. {Look(write)}";

        private static string Which(MongoWriteCommand write, StatementStarted statement)
            => statement.StatementCount == 1 ? $"The {write.Name}" : FormattableString.Invariant($"Statement {statement.StatementIndex + 1} of {statement.StatementCount} (line {statement.Line}), {write.Name},");

        private static string Look(MongoWriteCommand write) => $"Look at {MongoWords.Quoted(write.Target)} before you run it again.";
    }
}
