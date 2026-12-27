using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.MongoDb
{
    // One statement of a script. Offset, Length: its text in the script, without the ; and the comments around it. Line: 1-based, of its
    // first character.
    internal sealed record MongoStatement(MongoCommand Command, int Offset, int Length, int Line);

    // Why a script can't run. Statement: the one that is wrong, for the runner to announce before it throws Error; without that the run's
    // end would name no place.
    internal sealed record MongoScriptFailure(StatementStarted Statement, MongoScriptException Error);

    // A user's text, read as a whole before anything of it is sent. So a mistake in the last statement is found before the first one has
    // written something, and MongoDB has no transaction here that would take it back.
    // Failure: when there is one, Statements is empty. Both are empty for a text of blanks and comments.
    internal sealed record MongoScript(IReadOnlyList<MongoStatement> Statements, MongoScriptFailure? Failure = null)
    {
        internal static readonly string TooLong = FormattableString.Invariant(
            $"This text is longer than {MongoScriptLimits.MaxScriptLength:N0} characters, the most that is read at once. Run it in parts.");
        internal static readonly string TooMany = FormattableString.Invariant(
            $"These are more than {MongoScriptLimits.MaxStatements:N0} commands, the most that is run at once. Run them in parts.");

        // Never throws. Time and memory grow with the length of the text and nothing else, for the text can come from a guest of a public
        // server.
        internal static MongoScript Read(string text)
        {
            if (text.Length > MongoScriptLimits.MaxScriptLength)
            {
                return Failed(0, 1, new MongoStatementPlace(0, 0, 1), new MongoScriptException(TooLong, null));
            }
            var places = MongoScriptSplitter.Split(text);
            if (places.Count > MongoScriptLimits.MaxStatements)
            {
                return Failed(0, 1, places[0], new MongoScriptException(TooMany, null));
            }
            var statements = new List<MongoStatement>(places.Count);
            foreach (var place in places)
            {
                try
                {
                    statements.Add(new MongoStatement(MongoCommandReader.Read(text, place), place.Start, place.End - place.Start, place.Line));
                }
                catch (MongoScriptException error)
                {
                    return Failed(statements.Count, places.Count, place, error);
                }
            }
            return new MongoScript(statements);
        }

        private static MongoScript Failed(int index, int count, MongoStatementPlace place, MongoScriptException error)
            => new([], new MongoScriptFailure(new StatementStarted { StatementIndex = index, StatementCount = count, Line = place.Line, Offset = place.Start }, error));
    }
}
