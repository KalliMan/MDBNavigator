using System.Text.RegularExpressions;

namespace MDBNavigator.Providers.SqlServer
{
    public static partial class SqlServerStatementRules
    {
        // A cancel ends the whole batch on the server: what the batch hasn't done yet is never done, and its later result
        // sets never come. So a batch is cancelled at the row limit only when that loses nothing but the rest of this
        // one result: no transaction is open, the batch is one SELECT (with its WITH and its UNIONs), and it holds no
        // word of a statement that changes something. When in doubt the answer is no, and the caller reads the
        // remaining rows away instead: slower, never wrong.
        public static bool CanCancelAtRowLimit(SqlServerBatch batch, bool inTransaction)
            => !inTransaction
                && batch.LeadingWord is "SELECT" or "WITH"
                && batch.TopLevelSelects == 1
                && !batch.HasNonReadingWord;

        // SQL Server refuses to drop or rename a database that anyone is using, and browsing it in the tree leaves the app's own
        // idle connections in the pools. So the pools are emptied before such a batch. A match in a string or a comment only
        // costs a few new connections.
        public static bool NeedsEmptyPools(SqlServerBatch batch)
            => batch.HasNonReadingWord && DropOrAlterDatabase().IsMatch(batch.Text);

        [GeneratedRegex(@"\b(DROP|ALTER)\s+DATABASE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex DropOrAlterDatabase();
    }
}
