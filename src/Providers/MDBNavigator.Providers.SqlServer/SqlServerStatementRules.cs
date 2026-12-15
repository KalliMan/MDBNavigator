namespace MDBNavigator.Providers.SqlServer
{
    public static class SqlServerStatementRules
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
    }
}
