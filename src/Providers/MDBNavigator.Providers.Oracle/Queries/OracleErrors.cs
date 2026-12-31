using Oracle.ManagedDataAccess.Client;
using System.Data;
using System.Data.Common;

namespace MDBNavigator.Providers.Oracle
{
    // What a failed statement of a script says, until the error describer of 2.21c.
    internal static class OracleErrors
    {
        internal const int Cancelled = 1013;
        private const int MissingValue = 1008;

        private const string Lost = "The connection to the server was lost while the statement was running.";
        private const string Placeholder = "A name after a colon, such as :id, stands for a value, and this app doesn't ask for one. Write the value itself.";

        internal static bool IsLost(Exception exception, OracleConnection connection)
            => connection.State != ConnectionState.Open || OracleConnectErrors.IsLostConnection(OracleConnectErrors.NumberOf(exception));

        // Always a DbException, which the run takes for an expected failure, unless it is no error of the database at all.
        internal static Exception Of(Exception exception, OracleConnection connection)
        {
            // A statement that somebody else ended (ALTER SYSTEM CANCEL SQL): the driver makes the error a cancellation, which nobody here asked for.
            var error = exception is OperationCanceledException { InnerException: OracleException inner } ? inner : exception;
            var number = OracleConnectErrors.NumberOf(error);
            if (IsLost(error, connection))
            {
                return new OracleDatabaseException(error is DbException ? $"{Lost}\n{error.Message}" : Lost, number);
            }
            if (number == MissingValue)
            {
                return new OracleDatabaseException($"{error.Message}\n{Placeholder}", number);
            }
            if (number > 0)
            {
                // For the log, which takes a number and never a message; the driver's exception has no SQLSTATE.
                error.Data[OracleDatabaseException.NumberKey] = number;
            }
            return error;
        }
    }
}
