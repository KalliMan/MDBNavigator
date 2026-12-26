namespace MDBNavigator.Workbench.Application.Queries
{
    public class DatabaseCommandBatchResultDto
    {
        // "{executionId}_{resultSetIndex}": identifies the result set the batch belongs to.
        public required string Id { get; init; }
        public required string ExecutionId { get; init; }
        public int Index { get; init; }
        public int ResultSetIndex { get; init; }
        // The statement the result set belongs to (StatementStarted's statementIndex). The UI finds a statement's result
        // sets by it; ResultSetIndex counts the run's result sets.
        public int StatementIndex { get; init; }
        public bool IsFirstBatch { get; init; }
        public bool IsLastBatch { get; init; }
        // With the first batch, and again, whole, with a later one that brings new or changed columns (MongoDB: QueryBatch.Columns).
        public IEnumerable<DatabaseCommandResultFieldDto>? Fields { get; init; }
        // Row values, already JSON-friendly: the provider converts every cell (PostgreSQL: JsonCellValue.From, MS SQL
        // Server: SqlServerCellValue.From, MySQL and MariaDB: MySqlCellValue.From, SQLite: SqliteCellValue.Read, MongoDB: MongoCellValue.Read);
        // the UI's CellValue type describes the possible shapes.
        public required IReadOnlyList<object?[]> Rows { get; init; }
        // Last batch only: the result set stopped at the row limit.
        public bool Truncated { get; init; }
        // Last batch only: the server is still reading the statement's remaining rows away.
        public bool SkippingRest { get; init; }
    }
}
