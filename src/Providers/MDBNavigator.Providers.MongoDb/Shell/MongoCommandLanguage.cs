using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.MongoDb
{
    // What the commands here can be, for the assistant. The rules are made from the reader's own tables, so a new method is in them by itself.
    internal sealed class MongoCommandLanguage : ICommandLanguage
    {
        internal const string NoCommand = "There is no command in it.";

        // Tried on MongoDB 8.0 and FerretDB 2.7.
        internal const string LastWeek = "{ $expr: { $gte: [\"$created\", { $dateSubtract: { startDate: \"$$NOW\", unit: \"day\", amount: 7 } }] } }";

        // Said after a run. This text wasn't tried.
        private static readonly string[] WhatBecameOfIt = [" Nothing was run.", " So the command wasn't sent.", ", so the command wasn't sent"];

        private readonly bool _isReadOnly;
        private readonly bool _isFerretDb;

        internal MongoCommandLanguage(bool isReadOnly, bool isFerretDb)
        {
            _isReadOnly = isReadOnly;
            _isFerretDb = isFerretDb;
        }

        public string Rules { get => field ??= string.Join('\n', All()); private set; }

        private IEnumerable<string> All()
        {
            yield return "The app reads the commands itself, and takes less than mongosh does:";
            yield return "- A script is one or more commands. Each begins with db, and with a new line or after a semicolon. Nothing else of JavaScript is there: no variables, "
                + "no functions or arrow functions, no loops, no print, no calculations such as 24 * 60, no texts joined with + and none in backticks, no spread.";
            yield return "- A collection is db.films, db.getCollection(\"my-films\") or db[\"my-films\"]. The database has only these methods: " + string.Join(", ", MongoCommandReader.DatabaseUsages) + ".";
            yield return "- A collection has only these methods: " + string.Join(", ", MongoCommandReader.CollectionUsages) + ".";
            yield return "- After find(…) there can be, in any order: " + string.Join(", ", MongoCommandReader.FindUsages) + ". After aggregate(…): "
                + string.Join(", ", MongoCommandReader.AggregateUsages) + ". count, explain and toArray are the last ones, and nothing can follow the other methods.";
            yield return "- The options are: " + string.Join("; ", MongoOptions.ByMethodNames.Select(method => $"{method.Key}: {string.Join(", ", method.Value)}")) + ".";
            yield return "- A value is a number, a text in quotes, true, false, null, a document, a list, a regular expression such as /^a/i, or one of these with fixed values in it: "
                + string.Join(", ", MongoConstructors.Usages) + ".";
            yield return "- A field name with a dot, a blank or a hyphen needs quotes: { \"address.city\": 1 }.";
            yield return "- A time that depends on now is calculated by the server: " + LastWeek + ".";
            yield return "- The app refuses $where, $function, $accumulator, mapReduce and $changeStream.";
            if (_isFerretDb)
            {
                yield return "- FerretDB has no views and no collations, and lacks some stages and operators of MongoDB. Prefer the common ones.";
            }
            if (_isReadOnly)
            {
                yield return "- This connection may only read: every command that changes something is refused, and so are $out and $merge. When the request needs one, say so.";
            }
        }

        // The same looks as before a run (MongoQueryRunner).
        public string? ProblemOf(string script)
        {
            var read = MongoScript.Read(script);
            if ((read.Failure ?? MongoQueryRunner.Refusal(read.Statements, mayWrite: !_isReadOnly, _isFerretDb)) is not { } failure)
            {
                return read.Statements.Count == 0 ? NoCommand : null;
            }
            var message = WhatBecameOfIt.Aggregate(failure.Error.Message, (text, end) => text.Replace(end, "", StringComparison.Ordinal));
            return script.AsSpan().Trim().Contains('\n') ? $"Line {LineOf(script, failure.Error.Offset ?? failure.Statement.Offset)}: {message}" : message;
        }

        private static int LineOf(string script, int offset) => script.AsSpan(0, Math.Min(offset, script.Length)).Count('\n') + 1;
    }
}
