using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.API.Tests
{
    // With MySQL and with MariaDB, one after the other: both servers are up in MySqlPairFixture.
    public abstract class SqliteMySqlCopyTests : SqliteAcrossTypesTests
    {
        private readonly string _database = $"cross_{Guid.NewGuid():N}";

        private protected SqliteMySqlCopyTests(MySqlCopyServer server) => Server = server;

        private protected MySqlCopyServer Server { get; }

        protected override string Product => Server.IsMariaDb ? "MariaDB" : "MySQL";
        protected override (string Whole, string Text, string Text20) Names => ("bigint", "longtext", "varchar(20)");
        protected override string[] TypesOfAFile => ["tinyint(1)", "double", "decimal(10,2)", "longblob", "date", "datetime(6)"];
        protected override string Numbered => "bigint auto_increment primary key";

        protected override (object Connect, string Database, string Schema) End => (new
        {
            serverType = "MySQL", serverName = Server.Host, port = Server.Port, userName = MySqlServerFixture.RootUser, password = MySqlServerFixture.RootPassword, databaseName = _database
        }, _database, _database);

        // bigint unsigned goes beyond SQLite's whole numbers: a unit test's.
        protected override IReadOnlyList<SqliteTypeCase> Types { get; } =
        [
            new("yes", "tinyint(1)", "integer", "bigint", "1", "-128", "127"),
            new("i4u", "int unsigned", "integer", "bigint", "7", "0", "4294967295"),
            new("i8", "bigint", "integer", "bigint", "0", "-9223372036854775808", "9223372036854775807"),
            new("i8u", "bigint unsigned", "decimal(20,0)", "decimal(20,0)", "7", "0", "9223372036854775807"),
            new("d10", "decimal(10,2)", "decimal(10,2)", "decimal(10,2)", "0.1", "-99999999.99", "99999999.99"),
            new("f4", "float", "real", "double", "0.1", "-3.4028234e38", "3.4028234e38"),
            new("f8", "double", "real", "double", "0.1e0 + 0.2e0", "-1.7976931348623157e308", "1.7976931348623157e308"),
            new("da", "date", "text", "longtext", "'2024-02-29'", "'0001-01-01'", "'9999-12-31'"),
            new("dt", "datetime(6)", "text", "longtext", "'2026-12-23 13:45:07.120'", "'0001-01-01'", "'9999-12-31 23:59:59.999999'"),
            new("ts", "timestamp(3) NULL", "text", "longtext", "'2026-12-23 13:45:07.125'", "'1970-01-02 00:00:01'", "'2038-01-18 03:14:07.999'"),
            new("v5", "varchar(5)", "varchar(5)", "varchar(5)", "'a  '", "''", "'漢漢漢漢漢'"),
            new("te", "text", "text", "longtext", "'tab\\there\\nline 😀'", "''", "REPEAT('ü', 5000)"),
            new("bl", "blob", "blob", "longblob", "X'00FF0A'", "''", "REPEAT(X'AB', 9000)"),
            new("en", "enum('small','é')", "varchar(5)", "varchar(5)", "'small'", "'small'", "'é'")
        ];

        protected override Task MakeAsync() => Server.ExecAsync("", $"CREATE DATABASE {_database} CHARACTER SET utf8mb4");

        protected override Task DropAsync() => Server.ExecAsync("", $"DROP DATABASE {_database}");

        // A lock that somebody still holds is an error, not a wait.
        protected override Task ExecAsync(string sql) => Server.ExecAsync(_database, $"SET SESSION lock_wait_timeout = 5; {sql}");

        protected override Task<IDatabaseClient> ClientAsync() => Server.ConnectAsync(new MySqlCopyServer.Place(Server, _database, ""));
    }

    [Collection(MySqlPairCollection.Name)]
    public sealed class SqliteMySqlCopyTestsOnMySql(MySqlPairFixture fixture) : SqliteMySqlCopyTests(fixture.MySql);

    [Collection(MySqlPairCollection.Name)]
    public sealed class SqliteMySqlCopyTestsOnMariaDb(MySqlPairFixture fixture) : SqliteMySqlCopyTests(fixture.MariaDb);
}
