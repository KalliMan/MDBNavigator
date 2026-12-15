namespace MDBNavigator.Providers.Abstractions.TableData
{
    // One change of an apply failed; nothing was written. ChangeIndex: 0-based, in the list as it was sent; null when the
    // commit itself failed (a deferred constraint or constraint trigger is checked for the whole transaction, so no single
    // change can be named). Without InnerException: the row was not found as loaded (Message says so); with it: the
    // database refused the statement or the commit.
    // MayBeSaved: "nothing was written" can't be promised. The changes, or some of them, may have been saved all the same
    // (the connection was lost during the commit, or, on SQL Server, a trigger committed).
    public class TableChangeFailedException : Exception
    {
        public TableChangeFailedException(int? changeIndex, string message, Exception? innerException = null, bool mayBeSaved = false)
            : base(message, innerException)
        {
            ChangeIndex = changeIndex;
            MayBeSaved = mayBeSaved;
        }

        public int? ChangeIndex { get; }
        public bool MayBeSaved { get; }
    }
}
