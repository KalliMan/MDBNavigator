using Microsoft.Data.SqlClient;
using System.Data;

namespace MDBNavigator.Providers.SqlServer
{
    // What a statement did. Rows: its own count, without what triggers touched. Intact: the transaction is still the one
    // that was begun; false when a trigger rolled it back and began another, which SQL Server doesn't report.
    internal sealed record SqlServerStatementResult(int Rows, bool Intact);

    // One transaction for changes to a user's tables, which can have triggers. A trigger can end the transaction it runs in,
    // and no option of SQL Server prevents it. So, as for Explain Analyze (SqlServerQueryRunner.BeginAnalyze) and a table copy
    // (SqlServerTableCopier, whose bulk insert is no statement to wrap):
    // - Each statement runs inside many BEGINs. A COMMIT only takes one off the count, so a trigger's COMMIT saves nothing
    //   by itself.
    // - The marker: a row written inside the transaction, into a temporary table made before it. (A table made inside it
    //   would lock tempdb's catalog for everyone.) Still there after our rollback: something was committed.
    //   Each statement raises the marker by one, and afterwards looks for exactly that value. Once a trigger has committed
    //   everything, the row is permanent, and "is there a row" would miss a later trigger's rollback: the value the
    //   statement wrote is gone then, whatever else is left.
    // Not a SqlTransaction: it only reports that it "has completed" when a trigger did this, and it leaves the transaction
    // the trigger began open on the pooled connection.
    internal sealed class SqlServerGuardedTransaction
    {
        // For the commit and for the rollback, each. With the time SqlClient takes to give up, they must fit between the
        // editor's own limit and the browser's (SqlServerTableEditor.TimeoutSeconds). An import has no limit (0).
        private const int EndTimeoutSeconds = 5;

        // "The transaction ended in the trigger. The batch has been aborted."
        internal const int EndedInTrigger = 3609;

        // XACT_ABORT: any error of the server ends the whole transaction. The isolation level, because the pool doesn't
        // reset it.
        private const string BeginSql = @"SET XACT_ABORT ON;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
CREATE TABLE #mdbnavigator_changes (x int);
BEGIN TRANSACTION;
INSERT #mdbnavigator_changes VALUES (1);";

        // Triggers nest up to 32 deep.
        // @mark: the statements only have @rows, @intact and @p0, @p1, ...
        private const string BeforeStatement = "WHILE @@TRANCOUNT < 33 BEGIN TRANSACTION;\nDECLARE @mark int; UPDATE #mdbnavigator_changes SET @mark = x = x + 1;\n";
        private const string AfterStatement = @"
SET @rows = @@ROWCOUNT;
WHILE @@TRANCOUNT > 1 COMMIT TRANSACTION;
SET @intact = CASE WHEN EXISTS (SELECT 1 FROM #mdbnavigator_changes WHERE x = @mark) THEN 1 ELSE 0 END;";

        // Both answer, and only the answer counts as done.
        private const string CommitSql = "WHILE @@TRANCOUNT > 0 COMMIT TRANSACTION; SELECT 1;";
        private const string UndoSql = "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION; SELECT CASE WHEN EXISTS (SELECT 1 FROM #mdbnavigator_changes) THEN 1 ELSE 0 END;";

        private readonly SqlConnection _connection;
        private readonly int _endTimeoutSeconds;

        internal SqlServerGuardedTransaction(SqlConnection connection, int endTimeoutSeconds = EndTimeoutSeconds)
        {
            _connection = connection;
            _endTimeoutSeconds = endTimeoutSeconds;
        }

        internal async Task BeginAsync(CancellationToken ct)
        {
            await using var command = new SqlCommand(BeginSql, _connection);
            await command.ExecuteNonQueryAsync(ct);
        }

        // Runs one statement. What triggers select or print is read away.
        internal async Task<SqlServerStatementResult> RunAsync(string sql, IEnumerable<SqlParameter> parameters, int timeoutSeconds, CancellationToken ct)
        {
            await using var command = new SqlCommand(BeforeStatement + sql + AfterStatement, _connection) { CommandTimeout = timeoutSeconds };
            command.Parameters.AddRange(parameters.ToArray());
            var rows = command.Parameters.Add(new SqlParameter("@rows", SqlDbType.Int) { Direction = ParameterDirection.Output });
            var intact = command.Parameters.Add(new SqlParameter("@intact", SqlDbType.Bit) { Direction = ParameterDirection.Output });
            await command.ExecuteNonQueryAsync(ct);
            return new SqlServerStatementResult(rows.Value is int count ? count : 0, intact.Value is true);
        }

        // Without a token: a commit that was sent can't be taken back. After an exception: UndoAsync.
        internal async Task CommitAsync()
        {
            if (await AskAsync(CommitSql) is not 1)
            {
                throw new InvalidOperationException("SQL Server did not confirm the commit.");
            }
        }

        // True once UndoAsync has found the marker: something was committed, which only a trigger (or something else that
        // ended the transaction) can have done. Known for certain, unlike the other reason for UndoAsync's true.
        internal bool WasCommitted { get; private set; }

        // Rolls back, in every case but a confirmed commit. Returns whether something may have been saved all the same: the
        // marker says that something was committed (and then WasCommitted), or the server doesn't answer, when nobody can
        // tell. Then the connection is closed instead of pooled, and the server ends whatever is still open.
        internal async Task<bool> UndoAsync()
        {
            try
            {
                if (await AskAsync(UndoSql) is int marked)
                {
                    WasCommitted = marked == 1;
                    return WasCommitted;
                }
            }
            catch (Exception)
            {
                // No answer. SqlClient throws more than SqlException on a broken connection.
            }
            SqlConnection.ClearPool(_connection);
            return true;
        }

        private async Task<object?> AskAsync(string sql)
        {
            await using var command = new SqlCommand(sql, _connection) { CommandTimeout = _endTimeoutSeconds };
            return await command.ExecuteScalarAsync(CancellationToken.None);
        }
    }
}
