using Oracle.ManagedDataAccess.Client;
using System.Globalization;

namespace MDBNavigator.Providers.Oracle
{
    // ALTER SYSTEM CANCEL SQL for a statement of ours that the driver's Cancel doesn't end (spec, "Running scripts"). It needs the right ALTER
    // SYSTEM and a look into V$SESSION, which administrators have. For everybody else it ends without a word.
    internal static class OracleSessionCancel
    {
        private static readonly TimeSpan Again = TimeSpan.FromSeconds(1);

        // Repeats it until ct says that the statement is over. Throws when it isn't allowed or no second connection is to be had.
        internal static async Task RunAsync(OracleConnections connections, OracleSession session, CancellationToken ct)
        {
            var other = await connections.OpenAsync(null, pooled: true, ct);
            await using var connection = other.Connection;
            // Several addresses, or one with several servers behind it, can lead a second connection elsewhere, where another session can
            // have the same numbers.
            if (other.Session.Server != session.Server)
            {
                return;
            }
            while (!ct.IsCancellationRequested)
            {
                // AUDSID is different for each sign-in, and the session knows its own without any right. SERIAL# it doesn't.
                await using var find = connection.CreateCommand();
                find.BindByName = true;
                find.CommandTimeout = OracleCommands.TimeoutSeconds;
                find.CommandText = "select serial# from sys.v_$session where sid = :session_number and audsid = :audit_number";
                find.Parameters.Add("session_number", OracleDbType.Int64, session.Sid, System.Data.ParameterDirection.Input);
                find.Parameters.Add("audit_number", OracleDbType.Int64, session.AuditId, System.Data.ParameterDirection.Input);
                if (await find.ExecuteScalarAsync(ct) is not { } serial)
                {
                    return;
                }
                ct.ThrowIfCancellationRequested();
                await using var cancel = connection.CreateCommand();
                cancel.CommandTimeout = OracleCommands.TimeoutSeconds;
                // Two numbers of the server's own: the statement takes no parameters.
                cancel.CommandText = string.Create(CultureInfo.InvariantCulture, $"alter system cancel sql '{session.Sid}, {Convert.ToInt64(serial, CultureInfo.InvariantCulture)}'");
                await cancel.ExecuteNonQueryAsync(ct);
                await Task.Delay(Again, ct);
            }
        }
    }
}
