namespace MDBNavigator.Workbench.Application.Queries
{
    public class StatementFinishedDto
    {
        public required string ExecutionId { get; init; }
        public required int StatementIndex { get; init; }
        // The same Line and Offset the statement's StatementStarted had; Offset counts UTF-16 code units from the start
        // of the text that was run.
        public required int Line { get; init; }
        public required int Offset { get; init; }
        // Rows the statement returned.
        public required long RowCount { get; init; }
        // Result sets the statement sent: 0 for DDL or an update without RETURNING, so "0 rows" is told from "Done".
        public required int ResultSetCount { get; init; }
        // -1 when the statement changes no rows (a select).
        public required int RecordsAffected { get; init; }
        public required long ElapsedMs { get; init; }
    }
}
