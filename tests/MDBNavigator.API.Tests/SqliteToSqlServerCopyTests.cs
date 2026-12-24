using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using System.Net;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests
{
    [Collection(SqlServerCollection.Name)]
    public sealed class SqliteToSqlServerCopyTests : SqliteAcrossTypesTests
    {
        private readonly SqlServerAppFixture _fixture;
        private readonly string _database = $"cross_{Guid.NewGuid():N}";

        public SqliteToSqlServerCopyTests(SqlServerAppFixture fixture) => _fixture = fixture;

        protected override string Product => "Microsoft SQL Server";
        protected override (string Whole, string Text, string Text20) Names => ("bigint", "nvarchar(max)", "nvarchar(20)");
        protected override string[] TypesOfAFile => ["bit", "float", "decimal(10,2)", "varbinary(max)", "date", "datetime2(7)"];
        // nvarchar can hold half of a character, a file can't.
        protected override string TextStopsIf => "a text has half of a character (a surrogate without its pair), or if ";
        protected override string Numbered => "bigint identity primary key";
        protected override (object Connect, string Database, string Schema) End => (_fixture.ConnectBody(databaseName: _database), _database, "dbo");

        protected override IReadOnlyList<SqliteTypeCase> Types { get; } =
        [
            new("bi", "bit", "boolean", "bit", "1", "0", "1"),
            new("t1", "tinyint", "integer", "bigint", "7", "0", "255"),
            new("i8", "bigint", "integer", "bigint", "0", "-9223372036854775808", "9223372036854775807"),
            new("de", "decimal(38,10)", "decimal(38,10)", "decimal(38,10)", "1.5", "-12345.0123456789", "99999.9999999999"),
            new("re", "real", "real", "float", "0.1", "-3.4028235E38", "3.4028235E38"),
            new("fl", "float", "real", "float", "0.1E0 + 0.2E0", "-1.7976931348623157E308", "1.7976931348623157E308"),
            new("da", "date", "text", "nvarchar(max)", "'2024-02-29'", "'0001-01-01'", "'9999-12-31'"),
            new("t7", "time(7)", "text", "nvarchar(max)", "'13:45:07.5'", "'00:00'", "'23:59:59.9999999'"),
            new("d7", "datetime2(7)", "text", "nvarchar(max)", "'2026-12-23T13:45:07.12'", "'0001-01-01'", "'9999-12-31T23:59:59.9999999'"),
            new("o3", "datetimeoffset(3)", "text", "nvarchar(max)", "'2026-12-23T13:45:07.125+05:30'", "'0001-01-01T00:00:00+00:00'", "'9999-12-31T23:59:59.999+00:00'"),
            new("n5", "nvarchar(5)", "varchar(5)", "nvarchar(5)", "N'a  '", "N''", "N'漢漢漢漢漢'"),
            new("nm", "nvarchar(max)", "text", "nvarchar(max)", "N'tab' + NCHAR(9) + N' \\ '' \" 😀'", "N''", "REPLICATE(CAST(N'ü' AS nvarchar(max)), 5000)"),
            new("vb", "varbinary(max)", "blob", "varbinary(max)", "0x00FF0A275C", "0x", "CAST(REPLICATE(CAST('x' AS varchar(max)), 9000) AS varbinary(max))"),
            new("ui", "uniqueidentifier", "text", "nvarchar(max)", "'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "'00000000-0000-0000-0000-000000000000'", "'ffffffff-ffff-ffff-ffff-ffffffffffff'")
        ];

        protected override async Task MakeAsync()
        {
            // SqlServerClient sets SqlClient up for this process, which has to happen before its first SqlConnection.
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            await ExecAsync($"CREATE DATABASE {_database}", "master");
        }

        protected override Task DropAsync() => ExecAsync($"ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database};", "master");

        // A lock that somebody still holds is an error, not a wait.
        protected override Task ExecAsync(string sql) => ExecAsync($"SET LOCK_TIMEOUT 5000; {sql}", _database);

        private async Task ExecAsync(string sql, string database)
        {
            await using var connection = new SqlConnection(new SqlConnectionStringBuilder
            {
                DataSource = $"tcp:{_fixture.Host},{_fixture.Port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword,
                InitialCatalog = database, TrustServerCertificate = true, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 300 };
            await command.ExecuteNonQueryAsync();
        }

        protected override Task<IDatabaseClient> ClientAsync() => new SqlServerProvider().ConnectAsync(new ConnectionSettings
        {
            ServerType = ServerType.MSSQLServer, ServerName = "127.0.0.1", Port = _fixture.Port, UserName = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword, DatabaseName = _database
        }, [IPAddress.Loopback], _database);
    }
}
