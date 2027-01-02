using MDBNavigator.Providers.Abstractions;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;
using System.Net;

namespace MDBNavigator.Providers.Oracle
{
    // Opens connections for one account at one server. A client keeps it, because later steps open a second connection of the same kind.
    internal sealed class OracleConnections
    {
        // Every session starts the same, whatever this machine or the server is set to (spec, decision 12). The schema is set every
        // time, also for the user's own: a connection from the pool still has the one its last user set. One round trip.
        internal const string SessionSettings = "alter session set nls_language='AMERICAN' nls_territory='AMERICA' "
            + "nls_date_format='YYYY-MM-DD HH24:MI:SS' nls_timestamp_format='YYYY-MM-DD HH24:MI:SS.FF9' "
            + "nls_timestamp_tz_format='YYYY-MM-DD HH24:MI:SS.FF9 TZH:TZM' nls_numeric_characters='.,' nls_sort='BINARY' nls_comp='BINARY' "
            // The territory doesn't reset it, and under another one TO_CHAR and TO_DATE mean other years: 2026 would arrive as 2569.
            + "nls_calendar='GREGORIAN' time_zone='+00:00'";
        private const string StartSession = "begin execute immediate :settings; "
            + "execute immediate 'alter session set current_schema=' || nvl(:schema_name, '\"' || user || '\"'); "
            + ":opened := sys_context('USERENV', 'CURRENT_SCHEMA'); "
            + ":session_number := sys_context('USERENV', 'SID'); :audit_number := sys_context('USERENV', 'SESSIONID'); "
            + ":server := sys_context('USERENV', 'DB_UNIQUE_NAME') || ' ' || sys_context('USERENV', 'SERVER_HOST') || ' ' "
            + "|| sys_context('USERENV', 'INSTANCE') || ' ' || sys_context('USERENV', 'CON_ID'); "
            + ":language := sys_context('USERENV', 'LANGUAGE'); "
            // For a script's DBMS_OUTPUT (OracleOutput). Here, because it costs no round trip; without a limit, or a script that prints much would
            // fail. As a text and with a handler: a server can have taken the package away from its users.
            + "begin execute immediate 'begin sys.dbms_output.enable(null); end;'; exception when others then null; end; end;";

        private const string QuoteRefused = "Oracle allows no double quote (\") inside a user name or a password. "
            + "Around the whole user name, quotes keep its capital and small letters.";

        private readonly ConnectionSettings _settings;
        private readonly IReadOnlyList<IPAddress> _addresses;

        static OracleConnections()
        {
            // The driver would add a web address to every error's text.
            OracleConfiguration.SuppressErrorURL = true;
        }

        internal OracleConnections(ConnectionSettings settings, IReadOnlyList<IPAddress> addresses)
        {
            _settings = settings;
            _addresses = addresses;
        }

        internal sealed record Opened(OracleConnection Connection, string Schema, OracleSession Session);

        // schema: null for the user's own.
        internal async Task<Opened> OpenAsync(string? schema, bool pooled, CancellationToken ct)
        {
            var quoted = string.IsNullOrEmpty(schema) ? null : OracleIdentifier.Quote(schema);
            for (var attempt = 1; ; attempt++)
            {
                OracleConnection? connection = null;
                try
                {
                    connection = await ConnectionAsync(pooled, again: attempt > 1, ct);
                    await OpenAsync(connection, ct);
                    if (_settings.EffectiveEncryption.Mode == EncryptionMode.Require && !connection.IsNNEEncrypted)
                    {
                        throw new OracleDatabaseException(OracleConnectErrors.Describe(OracleConnectErrors.EncryptionRefused, _settings)!, OracleConnectErrors.EncryptionRefused);
                    }
                    try
                    {
                        var (schemaOpened, session) = await StartSessionAsync(connection, quoted, ct);
                        return new(connection, schemaOpened, session);
                    }
                    catch (OperationCanceledException)
                    {
                        // The catch below lets a cancellation pass, so the open connection would never go back to the pool.
                        await connection.DisposeAsync();
                        throw;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var number = OracleConnectErrors.NumberOf(ex);
                    // Once more with a new connection, for one from the pool that was lost, and with a new look at the certificate, whose
                    // owner may have changed.
                    var again = attempt == 1 && ex is OracleException && (OracleConnectErrors.IsLostConnection(number) || number == OracleConnectErrors.OtherOwner);
                    if (connection is not null)
                    {
                        if (again)
                        {
                            OracleConnection.ClearPool(connection);
                        }
                        await connection.DisposeAsync();
                    }
                    if (again)
                    {
                        continue;
                    }
                    if (number == OracleConnectErrors.NoSchema)
                    {
                        throw new OracleDatabaseException($"There is no schema \"{schema}\".", number);
                    }
                    if (ex is OracleException failure
                        && (OracleConnectErrors.Describe(number, _settings) ?? (failure.Number == OracleConnectErrors.NotConnected ? OracleConnectErrors.NoOracle(_settings) : null)) is { } message)
                    {
                        throw new OracleDatabaseException(message, number);
                    }
                    // For the log, which takes a number and never a message; the driver's exception has no SQLSTATE.
                    if (number > 0)
                    {
                        ex.Data[OracleDatabaseException.NumberKey] = number;
                    }
                    throw;
                }
            }
        }

        private async Task<OracleConnection> ConnectionAsync(bool pooled, bool again, CancellationToken ct)
        {
            // "/" asks for a sign-in with the account this app runs as.
            // An empty name too: reconnect has no validator, and the driver doesn't refuse one by itself.
            if (string.IsNullOrWhiteSpace(_settings.UserName) || _settings.UserName.TrimStart().StartsWith('/'))
            {
                throw new ArgumentException("Sign in with a user name and a password.");
            }
            if (!CanBeWritten(_settings.UserName, _settings.Password))
            {
                throw new ArgumentException(QuoteRefused);
            }
            var useTls = _settings.EffectiveEncryption.ChecksCertificate;
            var port = _settings.Port > 0 ? _settings.Port : OracleConnectDescriptor.DefaultPort;
            var certificate = useTls ? await OracleCertificateCheck.CheckAsync(_settings.ServerName, _addresses, port, again, ct) : null;
            var native = _settings.EffectiveEncryption.Mode switch
            {
                EncryptionMode.Require => "required",
                EncryptionMode.Prefer => "requested",
                _ => "rejected"
            };
            var connection = new OracleConnection(ConnectionString(pooled, certificate?.Address, useTls))
            {
                SqlNetEncryptionClient = native,
                SqlNetCryptoChecksumClient = native,
                // Never Windows' or Kerberos' sign-in, which a false server could ask for.
                SqlNetAuthenticationServices = "(NONE)",
                // A statement that was given up is waited for in the background until the server answers (OracleQueryRunner). With this the wait
                // also ends when the server is gone without a word.
                KeepAlive = true,
                KeepAliveTime = 60,
                KeepAliveInterval = 10,
            };
            if (certificate is not null)
            {
                connection.SSLServerDNMatch = true;
                connection.SSLServerCertDN = certificate.Owner;
            }
            return connection;
        }

        // The driver misreads a value with both kinds of quote in a connection string, and can then take the rest of it for further
        // attributes (tried). Oracle allows no double quote inside a user name or a password (ORA-25716), so none is let through,
        // except one pair around the whole user name.
        private static bool CanBeWritten(string userName, string password)
        {
            var quoted = userName.Length > 2 && userName[0] == '"' && userName[^1] == '"';
            var name = quoted ? userName[1..^1] : userName;
            return !password.Contains('"') && !name.Contains('"') && !(quoted && name.Contains('\''));
        }

        internal string ConnectionString(bool pooled, IPAddress? address, bool useTls) => new OracleConnectionStringBuilder
        {
            DataSource = OracleConnectDescriptor.For(address is null ? _addresses : [address], _settings.Port, _settings.DatabaseName, useTls),
            UserID = _settings.UserName,
            Password = _settings.Password,
            PersistSecurityInfo = false,
            ConnectionTimeout = 15,
            Pooling = pooled,
            // Each of these opens connections or does work that nobody asked for.
            Enlist = "false",
            HAEvents = false,
            LoadBalancing = false,
            SelfTuning = false,
            MinPoolSize = 0,
            IncrPoolSize = 1,
        }.ConnectionString;

        // The driver doesn't look at the token while it connects (tried: 10 seconds for a silent address), so the wait ends by itself, and
        // the connection is closed when the driver is done with it.
        private static async Task OpenAsync(OracleConnection connection, CancellationToken ct)
        {
            var opening = Task.Run(() => connection.OpenAsync(CancellationToken.None), CancellationToken.None);
            try
            {
                await opening.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                _ = opening.ContinueWith(done => { _ = done.Exception; connection.Dispose(); }, TaskScheduler.Default);
                throw;
            }
        }

        private static async Task<(string Schema, OracleSession Session)> StartSessionAsync(OracleConnection connection, string? quotedSchema, CancellationToken ct)
        {
            // What a DBA sees in V$SESSION; it goes with the next statement.
            connection.ModuleName = "MDBNavigator";
            await using var command = connection.CreateCommand();
            command.BindByName = true;
            command.CommandTimeout = OracleCommands.TimeoutSeconds;
            command.CommandText = StartSession;
            command.Parameters.Add("settings", OracleDbType.Varchar2, SessionSettings, System.Data.ParameterDirection.Input);
            command.Parameters.Add("schema_name", OracleDbType.Varchar2, (object?)quotedSchema ?? DBNull.Value, System.Data.ParameterDirection.Input);
            var opened = command.Parameters.Add("opened", OracleDbType.Varchar2, 512, null, System.Data.ParameterDirection.Output);
            var sid = command.Parameters.Add("session_number", OracleDbType.Int64, System.Data.ParameterDirection.Output);
            var auditId = command.Parameters.Add("audit_number", OracleDbType.Int64, System.Data.ParameterDirection.Output);
            var server = command.Parameters.Add("server", OracleDbType.Varchar2, 512, null, System.Data.ParameterDirection.Output);
            // AMERICAN_AMERICA.AL32UTF8: the character set is the server's, also for a client with another one.
            var language = command.Parameters.Add("language", OracleDbType.Varchar2, 512, null, System.Data.ParameterDirection.Output);
            await command.ExecuteNonQueryAsync(ct);
            return (opened.Value.ToString()!, new OracleSession(((OracleDecimal)sid.Value).ToInt64(), ((OracleDecimal)auditId.Value).ToInt64(), server.Value.ToString()!,
                language.Value.ToString()!.Split('.')[^1]));
        }
    }
}
