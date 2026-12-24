using Microsoft.Data.SqlClient;
using System.Data.Common;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // An error SQL Server reported while a batch ran. Built from a SqlError (From); tests, which can't create a SqlError,
    // build the record. Procedure: the procedure or trigger SQL Server names for it, or the module the batch creates or alters, as SqlClient gives it, or ""
    // (see SqlServerErrorPlace). FollowUp: what SQL Server sent right after it to say what became of the statement ("The
    // statement has been terminated."), shown under it as SSMS does; null when it sent nothing.
    internal sealed record SqlServerBatchError(int Number, byte Class, byte State, int LineNumber, string Procedure, string Message, string? FollowUp = null)
    {
        public static SqlServerBatchError From(SqlError error)
            => new(error.Number, error.Class, error.State, error.LineNumber, error.Procedure, error.Message);
    }

    // The errors of one batch, in their order, as SqlServerQueryRunner collects them (a new collection for each batch).
    // At most MaxErrors of those that arrive as events are kept, and the rest only counted: a loop that raises an error
    // each time would otherwise grow the list, and the message, without end (as QueryExecution's MaxNotices does for
    // notices). An error SqlClient throws (class 17 to 19) comes last, always kept: it is what ended the batch.
    // batch: the batch they belong to, so the describer can find the error's place; null where no place is needed.
    internal sealed class SqlServerBatchErrors
    {
        public const int MaxErrors = 100;

        // SQL Server's "The statement has been terminated." (class 0), which it sends right after an error that ended its
        // statement (checked: after 2627 a duplicate key, 2628 a value too long, 8134 inside a table-valued function).
        public const int StatementTerminated = 3621;

        private readonly List<SqlServerBatchError> _errors = [];
        private int _notShown;
        // Whether the last error that arrived was kept (null: none arrived yet). A follow-up goes with its error: under it
        // when it was kept, left out with it when it wasn't.
        private bool? _lastKept;

        public SqlServerBatchErrors(SqlServerBatch? batch = null)
        {
            Batch = batch;
        }

        public SqlServerBatch? Batch { get; }

        public bool Any => _errors.Count > 0 || _notShown > 0;

        public void Add(SqlServerBatchError error)
        {
            if (_errors.Count < MaxErrors)
            {
                _errors.Add(error);
                _lastKept = true;
            }
            else
            {
                _notShown++;
                _lastKept = false;
            }
        }

        // Puts text under the error that arrived last. False when no error has arrived yet: the caller then shows the
        // text another way (as a notice), so nothing SQL Server said is lost.
        public bool TryAddFollowUp(string text)
        {
            if (_lastKept is null)
            {
                return false;
            }
            if (_lastKept == true)
            {
                var last = _errors[^1];
                _errors[^1] = last with { FollowUp = last.FollowUp is null ? text : last.FollowUp + "\n" + text };
            }
            return true;
        }

        public SqlServerBatchException ToException(IEnumerable<SqlServerBatchError>? thrown = null)
            => new([.. _errors, .. thrown ?? []], _notShown, _errors.Count, Batch);
    }

    // The errors SQL Server reported while a batch ran, in their order, thrown once the batch has ended (spec decision 16).
    // SqlClient reports most of them as events (SqlServerQueryRunner), so the batch's later result sets still arrive. A
    // DbException, so the run treats it as a mistake in the user's SQL, as it does a SqlException.
    // notShown: errors left out after the first MaxErrors; the line that says so goes at index notShownAt, before an
    // error SqlClient threw at the end. batch: the batch that raised them (SqlServerErrorDescriber.OffsetInScript).
    internal sealed class SqlServerBatchException : DbException
    {
        public SqlServerBatchException(IReadOnlyList<SqlServerBatchError> errors, int notShown = 0, int notShownAt = 0, SqlServerBatch? batch = null)
            : base(Text(errors, notShown, notShownAt))
        {
            Errors = errors;
            NotShown = notShown;
            Batch = batch;
            if (errors.Count > 0)
            {
                // Where a SqlException has its number too; the log names only that (LoggedError).
                Data["HelpLink.EvtID"] = errors[0].Number.ToString(CultureInfo.InvariantCulture);
            }
        }

        public IReadOnlyList<SqlServerBatchError> Errors { get; }
        public int NotShown { get; }
        public SqlServerBatch? Batch { get; }

        private static string Text(IReadOnlyList<SqlServerBatchError> errors, int notShown, int notShownAt)
        {
            var parts = new List<string> { SqlServerErrorDescriber.Describe(errors.Take(notShownAt)) };
            if (notShown > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{notShown:N0} more errors were not shown."));
            }
            parts.Add(SqlServerErrorDescriber.Describe(errors.Skip(notShownAt)));
            return string.Join("\n", parts.Where(part => part.Length > 0));
        }
    }
}
