namespace MDBNavigator.Providers.Oracle
{
    // What a statement can do to the data, as far as its first words tell. It decides what is said about a statement that wouldn't
    // stop, and whether one that ended together with Stop is saved already.
    internal enum OracleStatementKind
    {
        // SELECT, WITH, a query in brackets, and LOCK TABLE: nothing in it could be lost.
        Query,
        // INSERT, UPDATE, DELETE, MERGE, EXPLAIN PLAN: saved by a COMMIT, never by itself.
        Change,
        // COMMIT, ROLLBACK, SAVEPOINT, SET TRANSACTION. One of these makes the whole script one transaction (spec, decision 4).
        Transaction,
        // A PL/SQL block, CALL and EXEC: can commit by itself.
        Block,
        // Everything else: CREATE, ALTER, DROP, GRANT, TRUNCATE, ... Most of these commit what is open, and then themselves.
        Other
    }

    // One statement of a script.
    // Text: what is sent. script.Substring(Offset, Text.Length) == Text, except for EXEC, where the app puts a block around it.
    // Line: 1-based line, in the script, of its first character that is neither white space nor comment.
    // Offset: 0-based index in the script of Text's first character; for EXEC of the first character after the word.
    // PrefixLength: how many characters of Text come before that one ("BEGIN "); 0 but for EXEC.
    internal sealed record OracleStatement(string Text, int Line, int Offset, OracleStatementKind Kind, bool IsCommit = false, int PrefixLength = 0);

    // Something to tell the user before the statement with this index runs, or after the last one when there is none with it.
    internal sealed record OracleScriptNote(int Before, string Severity, string Message);

    internal sealed record OracleScript(IReadOnlyList<OracleStatement> Statements, IReadOnlyList<OracleScriptNote> Notes)
    {
        // Decided once, before anything runs (spec, "Running scripts").
        public bool HasOwnTransaction { get; } = Statements.Any(statement => statement.Kind == OracleStatementKind.Transaction);
    }
}
