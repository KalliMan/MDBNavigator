namespace MDBNavigator.Providers.Abstractions.Queries
{
    // What the server said while a statement ran (RAISE NOTICE, a warning), not a result and not an error.
    // Severity is the database's own untranslated word (PostgreSQL: NOTICE, WARNING, INFO, LOG, DEBUG), so a client can
    // tell a warning whatever language the server speaks.
    public sealed record QueryNotice(int StatementIndex, string Severity, string Message, string? Detail, string? Hint)
    {
        // What became of the script's changes. Shown in every outcome, also after a limit of the run, when no other notice is.
        public bool IsOutcome { get; init; }
    }
}
