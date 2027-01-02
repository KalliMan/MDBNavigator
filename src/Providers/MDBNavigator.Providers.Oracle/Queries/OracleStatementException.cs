using System.Data.Common;

namespace MDBNavigator.Providers.Oracle
{
    // An error the server reported for a statement of a script, with its place and a hint, which need the statement: the driver's exception
    // can't carry them. No inner exception: everything it has is here, and the log would name the same error twice.
    internal sealed class OracleStatementException : DbException
    {
        // place: from the statement's Offset in the script; null when the error has none. arrayIndex: ArrayIndex.
        public OracleStatementException(string message, int number, int? place = null, string? hint = null, int? arrayIndex = null) : base(message)
        {
            ArrayIndex = arrayIndex;
            Number = number;
            Place = place;
            Hint = hint;
            // For the log, which takes a number and never a message (LoggedError).
            Data[OracleDatabaseException.NumberKey] = number;
        }

        public int Number { get; }
        public int? Place { get; }
        public string? Hint { get; }
        // Which row of an array of rows the server refused, from 0; the first one, when there are several.
        public int? ArrayIndex { get; }
    }
}
