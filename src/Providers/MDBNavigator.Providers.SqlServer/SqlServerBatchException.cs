using System.Data.Common;
using System.Globalization;

namespace MDBNavigator.Providers.SqlServer
{
    // An error SQL Server reported while a batch ran (from a SqlError, which tests can't create).
    internal sealed record SqlServerBatchError(int Number, byte Class, byte State, int LineNumber, string Procedure, string Message);

    // The errors of one batch, in their order, as SqlServerQueryRunner collects them. At most MaxErrors of those that
    // arrive as events are kept, and the rest only counted: a loop that raises an error each time would otherwise grow
    // the list, and the message, without end (as QueryExecution's MaxNotices does for notices). An error SqlClient
    // throws (class 17 to 19) comes last, always kept: it is what ended the batch.
    internal sealed class SqlServerBatchErrors
    {
        public const int MaxErrors = 100;

        private readonly List<SqlServerBatchError> _errors = [];
        private int _notShown;

        public bool Any => _errors.Count > 0 || _notShown > 0;

        public void Add(SqlServerBatchError error)
        {
            if (_errors.Count < MaxErrors)
            {
                _errors.Add(error);
            }
            else
            {
                _notShown++;
            }
        }

        public SqlServerBatchException ToException(IEnumerable<SqlServerBatchError>? thrown = null)
            => new([.. _errors, .. thrown ?? []], _notShown, _errors.Count);
    }

    // The errors SQL Server reported while a batch ran, in their order, thrown once the batch has ended (spec decision 16).
    // SqlClient reports most of them as events (SqlServerQueryRunner), so the batch's later result sets still arrive. A
    // DbException, so the run treats it as a mistake in the user's SQL, as it does a SqlException.
    // notShown: errors left out after the first MaxErrors; the line that says so goes at index notShownAt, before an
    // error SqlClient threw at the end.
    internal sealed class SqlServerBatchException : DbException
    {
        public SqlServerBatchException(IReadOnlyList<SqlServerBatchError> errors, int notShown = 0, int notShownAt = 0)
            : base(Text(errors, notShown, notShownAt))
        {
            Errors = errors;
            NotShown = notShown;
        }

        public IReadOnlyList<SqlServerBatchError> Errors { get; }
        public int NotShown { get; }

        private static string Text(IReadOnlyList<SqlServerBatchError> errors, int notShown, int notShownAt)
        {
            var parts = new List<string>
            {
                SqlServerErrorDescriber.Describe(errors.Take(notShownAt).Select(e => (e.Number, e.Class, e.State, e.Message)))
            };
            if (notShown > 0)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{notShown:N0} more errors were not shown."));
            }
            parts.Add(SqlServerErrorDescriber.Describe(errors.Skip(notShownAt).Select(e => (e.Number, e.Class, e.State, e.Message))));
            return string.Join("\n", parts.Where(part => part.Length > 0));
        }
    }
}
