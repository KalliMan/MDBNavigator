using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Oracle.ManagedDataAccess.Client;

namespace MDBNavigator.Providers.Oracle
{
    // "ORA-00942: table or view does not exist", in Oracle's own words, with a hint where the app knows more, and where in the script the error
    // is (OracleErrorPlace). The words of a failed connect are complete
    // (OracleDatabaseException).
    public sealed class OracleErrorDescriber : IProviderErrorDescriber
    {
        public bool Recognises(Exception exception) => exception is OracleException or OracleStatementException or OracleDatabaseException;

        // The driver's error for a request that was given up; the server can wrap it (ORA-00604, tried).
        public bool IsCancellation(Exception exception) => exception switch
        {
            OperationCanceledException => true,
            OracleException error => error.Number == OracleErrors.Cancelled || error.Message.Contains("ORA-01013", StringComparison.Ordinal),
            OracleStatementException error => error.Number == OracleErrors.Cancelled,
            _ => false
        };

        public string Describe(Exception exception) => exception switch
        {
            OracleStatementException { Hint: { } hint } error => $"{error.Message}\nHINT: {hint}",
            OracleException error => error.Message.TrimEnd(),
            _ => exception.Message
        };

        // Only the public demo counts what a server refused on purpose, and it has no Oracle.
        public DatabaseErrorKind Classify(Exception exception) => DatabaseErrorKind.Other;

        // Never beyond the script: what the app adds to an EXEC can be one character longer than the line.
        public int? OffsetInScript(Exception exception, string script, StatementStarted statement)
            => exception is OracleStatementException { Place: { } place } && statement.Offset <= script.Length
                ? Math.Min(statement.Offset + place, script.Length)
                : null;
    }
}
