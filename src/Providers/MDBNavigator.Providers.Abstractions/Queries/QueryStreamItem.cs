namespace MDBNavigator.Providers.Abstractions.Queries
{
    // What IQueryRunner.StreamQuery yields, in order: a StatementStarted before each statement, then the batches of
    // the statement's result sets, if any, then its StatementFinished when it ran to its end.
    public abstract class QueryStreamItem
    {
    }

    public sealed class StatementStarted : QueryStreamItem
    {
        // Position in the script, from 0. The batches of the statement's result sets carry it as QueryBatch.StatementIndex.
        public required int StatementIndex { get; init; }
        public required int StatementCount { get; init; }
        // 1-based line of the statement in the script.
        public required int Line { get; init; }
        // Where the statement's text starts in the script: a 0-based index, in UTF-16 code units (what a .NET string counts in).
        public required int Offset { get; init; }
        // How many characters the provider put in front of the statement's text before sending it (EXPLAIN ...); 0 for a
        // plain run. The database counts them in an error's position, so IDatabaseErrorDescriber takes them off again.
        // The provider only puts ASCII there, so characters and UTF-16 units are the same number.
        public int PrefixLength { get; init; }
    }

    // After a statement ran to its end. A statement that fails has none, and neither does a plan run.
    public sealed class StatementFinished : QueryStreamItem
    {
        public required int StatementIndex { get; init; }
        // As in the statement's StatementStarted.
        public required int Line { get; init; }
        public required int Offset { get; init; }
        // Rows this statement returned, all its result sets together.
        public required long RowCount { get; init; }
        // How many result sets the statement sent: 0 for DDL or an update without RETURNING, otherwise one per result
        // (a select, also one with no rows; a T-SQL batch can send several). PostgreSQL: 1 or 0. Tells "0 rows" from
        // "nothing to show".
        public required int ResultSetCount { get; init; }
        // -1 when the statement changes no rows (a select), as ADO.NET reports it.
        public required int RecordsAffected { get; init; }
        // From just before the statement was sent to after its result was read to the end.
        public required long ElapsedMs { get; init; }
        // The run was stopped before this could be sent, but the statement was over by then, and what it changed is saved (SQLite).
        public bool IsAfterStop { get; set; }
    }
}
