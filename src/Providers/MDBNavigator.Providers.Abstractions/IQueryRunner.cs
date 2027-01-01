using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.Abstractions
{
    public interface IQueryRunner
    {
        // How long the run may still take (QueryExecution:MaxRunSeconds), told once, before StreamQuery. The caller ends the run through ct
        // when that is over, so a provider whose server stops what nobody waits for any more ignores this. Only MongoDB's hands it on with
        // every command: FerretDB finishes a command whatever its client does, and stops only at a time that it was given with it.
        void LimitRun(TimeSpan timeLeft) { }

        // Ends when the server has ended everything of this runner's that nobody waits for any more. Read after the stream is over. Completed
        // already wherever a Stop reaches the server. It doesn't on FerretDB, which finishes a command whatever its client does, nor on Oracle
        // for a statement that waits for a locked row or sleeps. There the provider lets the stopped statement end in the background, and
        // this says when it is over. Never fails.
        Task ServerWork => Task.CompletedTask;

        // Runs the script statement by statement on this provider's connection. Each statement commits on its own
        // unless the script opens a transaction. The first failing statement ends the stream with its exception.
        // commandTimeoutSeconds: per statement; null keeps the provider default, 0 means no timeout.
        // maxRowsPerResultSet: a longer result set stops there (its last batch says Truncated); the script goes on.
        // maxRowBytes: bytes of values read per row; a value that would go past it arrives cut, as a string (CutCellText).
        // stats is filled while the stream is consumed (row count, records affected, truncated).
        // A StatementFinished follows each statement that ran to its end (a failed one has none).
        // Result sets are numbered per run (QueryBatch.ResultSetIndex), from 0, without gaps.
        // The columns come with a result set's first batch. MongoDB's may come again, longer or changed (QueryBatch.Columns).
        // onNotice: called for what the server says while a statement runs, on the thread that reads the connection, so it
        // must not block, await or throw. Not called after the enumeration has ended.
        // Throws ChangesKeptException when a stopped statement may still be running in the server (MySQL, Oracle) or when the server didn't
        // confirm a commit (Oracle): the caller must show its message whatever else ended the run.
        IAsyncEnumerable<QueryStreamItem> StreamQuery(
            string script,
            int batchSize,
            int? commandTimeoutSeconds = null,
            int? maxRowsPerResultSet = null,
            int? maxRowBytes = null,
            QueryStreamStats? stats = null,
            Action<QueryNotice>? onNotice = null,
            CancellationToken ct = default);

        // The plan of one statement (SQL Server: of one batch), in the provider's own format. Yields one StatementStarted
        // (statement 0 of 1) and one QueryBatch: first and last, StatementIndex 0 and ResultSetIndex 0, one column
        // "QUERY PLAN", one row whose value is the plan as a string. The column's DataTypeName names the format, and the UI
        // picks its reader by it: "json" (category Json) is PostgreSQL's EXPLAIN, "xml" (category Text) SQL Server's showplan,
        // "mysql-json" and "mariadb-json" (category Json) the EXPLAIN FORMAT=JSON of MySQL (version 2) and MariaDB, "sqlite-json"
        // (category Json) the steps of SQLite's EXPLAIN QUERY PLAN as a list of { id, parent, detail }, "oracle-json" (category Json) the
        // steps of Oracle's plan table (docs/api.md, "Oracle").
        // Without analyze nothing runs. analyze: the statement really runs, inside a transaction that is rolled back afterwards
        // (MySQL, MariaDB and Oracle: only a query, in a read-only transaction). SQLite has no such thing and refuses it.
        // Throws InvalidScriptException before anything runs when the script is not exactly one statement that can be explained,
        // and when the plan is larger than maxRowBytes. Throws ChangesKeptException, at the end, when changes of an analyze stayed
        // or may have: the caller must show its message whatever else ended the run.
        IAsyncEnumerable<QueryStreamItem> StreamPlan(
            string script,
            bool analyze,
            int? commandTimeoutSeconds = null,
            int? maxRowBytes = null,
            CancellationToken ct = default);
    }
}
