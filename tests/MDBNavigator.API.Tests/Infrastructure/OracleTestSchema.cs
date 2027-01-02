using MDBNavigator.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;
using System.Globalization;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // A new user with an empty schema, for the tests of copies and imports, dropped at the end because the schema tests list every schema. What is in it is always
    // read by another connection than the app's, and by what the server stored.
    internal sealed class OracleTestSchema : IAsyncDisposable
    {
        public const string Password = "Copy-table-1";
        private const string Rights = "CREATE SESSION, ALTER SESSION, CREATE TABLE, CREATE VIEW, CREATE MATERIALIZED VIEW, CREATE PROCEDURE, CREATE SEQUENCE, CREATE TRIGGER, CREATE TYPE, CREATE SYNONYM";

        private readonly OracleServerFixture _fixture;

        private OracleTestSchema(OracleServerFixture fixture, string? user)
        {
            _fixture = fixture;
            User = user ?? $"COPY_{Guid.NewGuid():N}"[..16].ToUpperInvariant();
        }

        public string User { get; }

        // user: a fixed name, for the tests whose AI prompt names it; otherwise a new one.
        public static async Task<OracleTestSchema> CreateAsync(OracleServerFixture fixture, string rights = Rights, string? user = null)
        {
            var schema = new OracleTestSchema(fixture, user);
            await schema.AsSystemAsync($"CREATE USER {schema.User} IDENTIFIED BY \"{Password}\" QUOTA UNLIMITED ON users", $"GRANT {rights} TO {schema.User}");
            return schema;
        }

        // With its sessions: the app's pool keeps some.
        public async ValueTask DisposeAsync() => await AsSystemAsync($"""
            BEGIN
              FOR attempt IN 1 .. 100 LOOP
                FOR s IN (SELECT sid, serial# AS serial_number FROM v$session WHERE username = '{User}') LOOP
                  BEGIN
                    EXECUTE IMMEDIATE 'ALTER SYSTEM KILL SESSION ''' || s.sid || ',' || s.serial_number || ''' IMMEDIATE';
                  EXCEPTION WHEN OTHERS THEN NULL;
                  END;
                END LOOP;
                BEGIN
                  EXECUTE IMMEDIATE 'DROP USER {User} CASCADE';
                  RETURN;
                EXCEPTION WHEN OTHERS THEN
                  IF attempt = 100 THEN RAISE; END IF;
                  DBMS_SESSION.SLEEP(0.1);
                END;
              END LOOP;
            END;
            """);

        // The provider's client without the app. port: a proxy's on this machine. schema: null for its own.
        public Task<OracleClient> ClientAsync(int? port = null, string? schema = null) => _fixture.OpenAsync(User, Password, port, schema);

        public async Task<OracleConnection> OpenAsync(bool asSystem = false)
        {
            var connection = new OracleConnection(new OracleConnectionStringBuilder
            {
                DataSource = $"{_fixture.Host}:{_fixture.Port}/{_fixture.Service}", UserID = asSystem ? OracleServerFixture.SystemUser : User,
                Password = asSystem ? OracleServerFixture.Password : Password, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        public async Task ExecAsync(params string[] statements)
        {
            await using var connection = await OpenAsync();
            await ExecAsync(connection, statements);
        }

        public async Task AsSystemAsync(params string[] statements)
        {
            await using var connection = await OpenAsync(asSystem: true);
            await ExecAsync(connection, statements);
        }

        public static async Task ExecAsync(OracleConnection connection, params string[] statements)
        {
            foreach (var statement in statements)
            {
                await using var command = new OracleCommand(statement.Replace("\r\n", "\n"), connection);
                await command.ExecuteNonQueryAsync();
            }
        }

        // A script of the app, run statement by statement as the app's own Run does, in a session with other settings than the app's.
        public async Task RunScriptAsync(string script)
        {
            await using var connection = await OpenAsync();
            await ExecAsync(connection, "ALTER SESSION SET NLS_TERRITORY = 'GERMANY'", "ALTER SESSION SET NLS_DATE_FORMAT = 'DD.MM.YY'", "ALTER SESSION SET TIME_ZONE = '-03:00'");
            await ExecAsync(connection, [.. OracleScriptSplitter.Split(script.Replace("\n", "\r\n")).Statements.Select(statement => statement.Text)]);
        }

        // Each row as its columns with | between them.
        public async Task<List<string>> LinesAsync(string sql)
        {
            await using var connection = await OpenAsync();
            return await LinesAsync(connection, sql);
        }

        public async Task<string> LineAsync(string sql) => string.Join(',', await LinesAsync(sql));

        private static async Task<List<string>> LinesAsync(OracleConnection connection, string sql)
        {
            await using var command = new OracleCommand(sql, connection) { InitialLOBFetchSize = -1, InitialLONGFetchSize = -1 };
            await using var reader = await command.ExecuteReaderAsync();
            var lines = new List<string>();
            while (await reader.ReadAsync())
            {
                lines.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
            }
            return lines;
        }

        // A table's columns as its CREATE TABLE has them, without what depends on a name that Oracle made.
        public Task<List<string>> ColumnsAsync(string table) => LinesAsync($"""
            SELECT c.column_name, c.data_type, c.data_length, c.char_length, c.char_used, c.data_precision, c.data_scale, c.nullable, c.virtual_column, c.hidden_column,
                   c.default_on_null, c.identity_column, c.character_set_name
            FROM user_tab_cols c WHERE c.table_name = '{table}' AND c.user_generated = 'YES' ORDER BY c.column_id NULLS LAST, c.internal_column_id
            """);

        // All rows, a line each, by what is stored: the bytes of a value (DUMP), the code units of a long text, the bytes of a long binary value, and JSON with its
        // types. Without the type's number, which differs between VARCHAR2 and CHAR.
        public async Task<string> DumpAsync(string table)
        {
            await using var connection = await OpenAsync();
            var columns = (await LinesAsync(connection, $"SELECT data_type, column_name FROM user_tab_cols WHERE table_name = '{table.Replace("'", "''")}' AND user_generated = 'YES' ORDER BY column_name"))
                .Select(line => line.Split('|', 2)).ToList();
            var select = columns.Select(column => $"\"{column[1]}\"" is var name && column[0] is "CLOB" or "NCLOB" or "BLOB" or "LONG" or "LONG RAW" ? name
                // 23 has no DUMP of it. Nothing writes one here, so whether it is there is enough.
                : column[0].EndsWith("XMLTYPE", StringComparison.Ordinal) ? $"CASE WHEN {name} IS NOT NULL THEN 'xml' END"
                : column[0] == "JSON" ? $"JSON_SERIALIZE({name} RETURNING CLOB EXTENDED)"
                : column[0] == "BOOLEAN" ? $"CASE WHEN {name} THEN 'true' WHEN NOT {name} THEN 'false' END" : $"REGEXP_REPLACE(DUMP({name}, 1016), '^Typ=[0-9]+ ')");
            await using var command = new OracleCommand($"SELECT {string.Join(", ", select)} FROM \"{table}\"", connection) { InitialLOBFetchSize = -1, InitialLONGFetchSize = -1 };
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join(" | ", columns.Select((column, i) => $"{column[1]}={(reader.IsDBNull(i) ? "NULL"
                    : column[0] is "BLOB" or "LONG RAW" ? Convert.ToHexString((byte[])reader.GetValue(i))
                    : string.Concat(reader.GetString(i).Select(c => c is >= ' ' and <= '~' ? c.ToString() : $"<{(int)c:X4}>")))}")));
            }
            rows.Sort(StringComparer.Ordinal);
            return string.Join('\n', rows);
        }

        // Every object with the time it was made, and the rows of every table. except: that table, and what Oracle names itself.
        public async Task<string> StateAsync(string? except = null)
        {
            var objects = await LinesAsync($"""
                SELECT object_type, object_name, TO_CHAR(created, 'YYYY-MM-DD HH24:MI:SS'), status FROM user_objects
                {(except is null ? "" : $"WHERE object_name <> '{except.Replace("'", "''")}' AND generated = 'N' AND object_name NOT LIKE 'ISEQ$$%'")}
                UNION ALL SELECT 'DROPPED', object_name, droptime, type FROM user_recyclebin ORDER BY 1, 2
                """);
            var state = string.Join('\n', objects);
            foreach (var table in objects.Where(line => line.StartsWith("TABLE|", StringComparison.Ordinal)).Select(line => line.Split('|')[1]))
            {
                state += $"\n== {table}\n{await DumpAsync(table)}";
            }
            return state;
        }
    }
}
