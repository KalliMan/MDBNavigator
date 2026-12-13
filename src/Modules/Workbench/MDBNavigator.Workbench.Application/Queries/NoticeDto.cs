namespace MDBNavigator.Workbench.Application.Queries
{
    // What the database said while a statement ran (RAISE NOTICE, a warning).
    public class NoticeDto
    {
        public required string ExecutionId { get; init; }
        public required int StatementIndex { get; init; }
        // The database's own untranslated word (NOTICE, WARNING, INFO, LOG, DEBUG), so the UI can tell a warning
        // whatever language the server speaks.
        public required string Severity { get; init; }
        public required string Message { get; init; }
        public string? Detail { get; init; }
        public string? Hint { get; init; }
    }
}
