namespace MDBNavigator.Providers.Abstractions.TableData
{
    // One change of an apply failed; nothing was written. ChangeIndex: 0-based, in the list as it was sent.
    // Without InnerException: the row was not found as loaded (Message says so); with it: the database refused the statement.
    public class TableChangeFailedException : Exception
    {
        public TableChangeFailedException(int changeIndex, string message, Exception? innerException = null)
            : base(message, innerException)
        {
            ChangeIndex = changeIndex;
        }

        public int ChangeIndex { get; }
    }
}
