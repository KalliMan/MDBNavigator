using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlClient.Diagnostics;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests
{
    // SQL Server's reading half of a copy to another database type, directly against the fixture's SQL Server: no endpoint uses it by
    // itself. Each test makes its own database, which allows snapshots, and drops it. The rows are read by a login that may only read,
    // with French as its language, where 01/02 is the first of February and 1,5 is one and a half.
    [Collection(SqlServerCollection.Name)]
    public sealed class SqlServerTransferReaderTests : IAsyncLifetime
    {
        private const string Password = "Read-a-table-1";
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

        // Less than the 3 seconds after which the source no longer waits for a server that doesn't end the SELECT.
        private static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(2.5);

        private readonly SqlServerAppFixture _fixture;
        private readonly string _database = $"reader_{Guid.NewGuid():N}";
        private readonly string _login;

        public SqlServerTransferReaderTests(SqlServerAppFixture fixture)
        {
            _fixture = fixture;
            _login = $"{_database}_fr";
        }

        public async Task InitializeAsync()
        {
            // SqlServerClient sets SqlClient up for this process, which has to happen before its first SqlConnection.
            RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            await ExecAsync($"CREATE DATABASE {_database} COLLATE Polish_CI_AS;\nGO\nALTER DATABASE {_database} SET RECOVERY SIMPLE;\nGO\nALTER DATABASE {_database} SET ALLOW_SNAPSHOT_ISOLATION ON;\nGO\n"
                + $"CREATE LOGIN {_login} WITH PASSWORD = '{Password}', DEFAULT_LANGUAGE = French;", "master");
            await ExecAsync($"CREATE USER {_login} FOR LOGIN {_login}; GRANT SELECT TO {_login};");
        }

        public async Task DisposeAsync()
        {
            SqlConnection.ClearAllPools();
            await ExecAsync($"ALTER DATABASE {_database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_database}; DROP LOGIN {_login};", "master");
        }

        // ---- Helpers ----

        private async Task<SqlConnection> AdminAsync(string? database = null)
        {
            var connection = new SqlConnection(new SqlConnectionStringBuilder
            {
                DataSource = $"tcp:{_fixture.Host},{_fixture.Port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword,
                InitialCatalog = database ?? _database, TrustServerCertificate = true, ApplicationName = "MDBNavigator tests"
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        // As the administrator.
        private async Task ExecAsync(string sql, string? database = null)
        {
            await using var connection = await AdminAsync(database);
            foreach (var batch in sql.Replace("\r\n", "\n").Split("\nGO\n"))
            {
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 300 };
                await command.ExecuteNonQueryAsync();
            }
        }

        private Task<IDatabaseClient> ConnectAsync(int? port = null, string? database = null)
            => new SqlServerProvider().ConnectAsync(new ConnectionSettings
            {
                ServerType = ServerType.MSSQLServer, ServerName = "127.0.0.1", Port = port ?? _fixture.Port, UserName = _login, Password = Password, DatabaseName = database ?? _database
            }, [IPAddress.Loopback], database ?? _database);

        private static async Task<List<string?[]>> RowsAsync(ITableTransferSource source, IReadOnlyList<SharedColumn>? columns = null, CancellationToken ct = default)
        {
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(columns ?? source.Table.Columns, ct))
            {
                rows.Add(row);
            }
            return rows;
        }

        private async Task<SharedTable> DescribeAsync(string table)
        {
            await using var client = await ConnectAsync();
            return await client.TransferReader.Describe("dbo", table);
        }

        // For a login that may only read, asking the catalog about a new table can begin the snapshot too, by chance (tried). For an owner
        // only the reader's own statement does, which is what the tests of the snapshot are about.
        private Task MakeOwnerAsync() => ExecAsync($"ALTER ROLE db_owner ADD MEMBER {_login}");

        private static async Task<string> SessionAsync(IDatabaseClient client)
        {
            await using var command = new SqlCommand("SELECT CONCAT(@@TRANCOUNT, '|', transaction_isolation_level, '|', language, '|', lock_timeout) FROM sys.dm_exec_sessions WHERE session_id = @@SPID", ((SqlServerClient)client).Connection);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        // The client can still be used, without a transaction, at READ COMMITTED (2). The pool resets everything but that level.
        private static async Task AssertAsBeforeAsync(IDatabaseClient client) => Assert.Equal("0|2|Français|-1", await SessionAsync(client));

        // ---- Values ----

        private const string Utf8 = "COLLATE Latin1_General_100_CI_AS_SC_UTF8";

        // Type, its shared type, then values: ordinary ones, the smallest, the largest, and what is easily mistaken. A row of NULLs
        // comes on top.
        private static readonly (string Type, string Shared, (string Sql, string Expected)[] Values)[] Types =
        [
            ("bit", "Boolean", [("1", "true"), ("0", "false")]),
            ("tinyint", "Int16", [("0", "0"), ("255", "255")]),
            ("smallint", "Int16", [("-32768", "-32768"), ("32767", "32767")]),
            ("int", "Int32", [("-2147483648", "-2147483648"), ("2147483647", "2147483647")]),
            ("bigint", "Int64", [("-9223372036854775808", "-9223372036854775808"), ("9223372036854775807", "9223372036854775807")]),
            ("decimal(10,2)", "Decimal(10,2)", [("3.10", "3.1"), ("-99999999.99", "-99999999.99"), ("-0.00", "0"), ("5", "5")]),
            // More digits than a .NET decimal has.
            ("numeric(38,0)", "Decimal(38,0)", [("99999999999999999999999999999999999999", "99999999999999999999999999999999999999"), ("-99999999999999999999999999999999999999", "-99999999999999999999999999999999999999")]),
            ("decimal(38,38)", "Decimal(38,38)", [("0.00000000000000000000000000000000000001", "0.00000000000000000000000000000000000001"), ("-0.99999999999999999999999999999999999999", "-0.99999999999999999999999999999999999999")]),
            ("money", "Decimal(19,4)", [("1.5", "1.5"), ("-922337203685477.5808", "-922337203685477.5808"), ("922337203685477.5807", "922337203685477.5807")]),
            ("smallmoney", "Decimal(10,4)", [("0.0001", "0.0001"), ("-214748.3648", "-214748.3648"), ("214748.3647", "214748.3647")]),
            ("real", "Float32", [("0.1", "0.1"), ("3.4028235e38", "3.4028235E+38"), ("1e-45", "1E-45"), ("'-0'", "-0"), ("16777216", "16777216")]),
            ("float(24)", "Float32", [("0.1", "0.1")]),
            ("float(25)", "Float64", [("0.1", "0.1")]),
            ("float", "Float64", [("0.1", "0.1"), ("1e15", "1000000000000000"), ("1e20", "1E+20"), ("1.7976931348623157e308", "1.7976931348623157E+308"), ("1e-300 * 1e-20", "1E-320"), ("1e-300 * 5e-24", "5E-324"), ("'-0'", "-0"), ("0.1e0 + 0.2e0", "0.30000000000000004")]),
            ("char(4)", "Text(4)", [("'ab'", "ab"), ("' a'", " a"), ("''", ""), ("N'łóść'", "łóść")]),
            ("varchar(5)", "Text(5)", [("'a  '", "a  "), ("''", ""), ("N'łóść'", "łóść")]),
            ($"varchar(8) {Utf8}", "Text(8)", [("N'😀ü '", "😀ü "), ("N'łóść'", "łóść")]),
            // Two bytes for a character; the last two values are one character with two codes.
            ("varchar(8) COLLATE Japanese_CI_AS", "Text(8)", [("N'日本ｱa'", "日本ｱa"), ("N'・?'", "・?"), ("CONVERT(varbinary(8), 0xFA5B) ", "∵"), ("CONVERT(varbinary(8), 0x81E6)", "∵")]),
            ("varchar(max)", "Text", [("REPLICATE(CONVERT(varchar(max), N'ł'), 100000)", new string('ł', 100000)), ("''", ""), ("'NULL'", "NULL")]),
            ("text", "Text", [("N'łóść '", "łóść "), ("''", "")]),
            ("nchar(4)", "Text(4)", [("N'😀'", "😀"), ("N' a'", " a"), ("N''", "")]),
            ("nvarchar(5)", "Text(5)", [("N'😀a  '", "😀a  "), ("N'日本'", "日本"), ("N'łóść'", "łóść")]),
            ("nvarchar(max)", "Text", [("REPLICATE(CONVERT(nvarchar(max), N'ü😀'), 50000)", string.Concat(Enumerable.Repeat("ü😀", 50000))), ("N''", ""), ("CONCAT(N'tab', NCHAR(9), NCHAR(13), NCHAR(10), N'\\N', NCHAR(65535))", "tab\t\r\n\\N" + (char)0xFFFF)]),
            ("ntext", "Text", [("N'😀 '", "😀 "), ("N''", "")]),
            ("binary(4)", "Binary(4)", [("0x01", "01000000"), ("0xFFFFFFFF", "FFFFFFFF")]),
            ("varbinary(4)", "Binary(4)", [("0x", ""), ("0x00FF0A00", "00FF0A00")]),
            ("varbinary(max)", "Binary", [("0x", ""), ("CONVERT(varbinary(max), REPLICATE(CONVERT(varchar(max), 'a'), 100000))", string.Concat(Enumerable.Repeat("61", 100000)))]),
            ("image", "Binary", [("0x00FF", "00FF"), ("0x", "")]),
            ("date", "Date", [("'20261223'", "2026-12-23"), ("'00010101'", "0001-01-01"), ("'99991231'", "9999-12-31")]),
            ("time", "Time(7)", [("'13:45:07.5'", "13:45:07.5"), ("'00:00'", "00:00:00"), ("'23:59:59.9999999'", "23:59:59.9999999")]),
            ("time(0)", "Time(0)", [("'13:45:07'", "13:45:07")]),
            ("datetime2", "DateTime(7)", [("'2026-12-23T13:45:07.1234567'", "2026-12-23 13:45:07.1234567"), ("'0001-01-01T00:00:00'", "0001-01-01 00:00:00"), ("'9999-12-31T23:59:59.9999999'", "9999-12-31 23:59:59.9999999")]),
            ("datetime2(0)", "DateTime(0)", [("'2026-12-23T13:45:07'", "2026-12-23 13:45:07")]),
            // In steps of 1/300 of a second.
            ("datetime", "DateTime(3)", [("'2026-12-23T13:45:07.003'", "2026-12-23 13:45:07.003"), ("'2026-12-23T13:45:07.007'", "2026-12-23 13:45:07.007"), ("'1753-01-01T00:00:00'", "1753-01-01 00:00:00"), ("'9999-12-31T23:59:59.997'", "9999-12-31 23:59:59.997")]),
            ("smalldatetime", "DateTime(0)", [("'1900-01-01T00:00:00'", "1900-01-01 00:00:00"), ("'2079-06-06T23:59:00'", "2079-06-06 23:59:00")]),
            // The first and the last moment that SQL Server stores, at the furthest offsets.
            ("datetimeoffset", "Instant(7)", [("'2026-12-23T13:45:07.1234567+05:30'", "2026-12-23 13:45:07.1234567+05:30"), ("'0001-01-01T14:00:00+14:00'", "0001-01-01 14:00:00+14:00"), ("'9999-12-31T09:59:59.9999999-14:00'", "9999-12-31 09:59:59.9999999-14:00")]),
            ("datetimeoffset(3)", "Instant(3)", [("'2026-12-23T13:45:07.125Z'", "2026-12-23 13:45:07.125+00:00")]),
            ("uniqueidentifier", "Uuid", [("'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "6f9619ff-8b86-d011-b42d-00c04fc964ff")]),
            // As text, in SQL Server's own words for them.
            ("xml", "Text", [("N'<?xml version=\"1.0\"?><a> <b>&lt;😀</b> </a>'", "<a><b>&lt;😀</b></a>"), ("CONVERT(xml, N'<a> <b/> </a>', 1)", "<a> <b/> </a>"), ("''", "")]),
            ("hierarchyid", "Text(4000)", [("'/1/2.5/-3/'", "/1/2.5/-3/"), ("'/'", "/")]),
            ("geometry", "Text", [("'POINT (1.1 2 3 4)'", "POINT (1.1 2 3 4)"), ("geometry::STGeomFromText('LINESTRING (0 0, 1 1)', 4326)", "LINESTRING (0 0, 1 1)")]),
            ("geography", "Text", [("'POINT (-122.34900001 47.65100002)'", "POINT (-122.34900001 47.65100002)")]),
            ("sql_variant", "Text",
            [
                ("CONVERT(int, 7)", "7"), ("CONVERT(bit, 1)", "1"), ("CONVERT(decimal(10,4), 1.5)", "1.5000"), ("CONVERT(money, 1.23456)", "1.2346"), ("CONVERT(float, 0.1)", "0.1"), ("CONVERT(float, 1e-300 * 1e-20)", "1E-320"), ("CONVERT(real, 0.1)", "0.1"),
                ("CONVERT(varchar(8000), REPLICATE('x', 8000))", new string('x', 8000)), ("CONVERT(char(4), 'ab')", "ab  "), ("CONVERT(nvarchar(4000), N'日本😀')", "日本😀"), ($"CONVERT(varchar(10), N'😀' {Utf8})", "😀"),
                ("CONVERT(date, '20260201')", "2026-02-01"), ("CONVERT(time(3), '13:45:07.5')", "13:45:07.500"), ("CONVERT(datetime, '2026-02-01T13:45:07.003')", "2026-02-01 13:45:07.003"), ("CONVERT(smalldatetime, '2026-02-01T13:45:00')", "2026-02-01 13:45:00.000"),
                ("CONVERT(datetime2, '2026-02-01T13:45:07.1234567')", "2026-02-01 13:45:07.1234567"), ("CONVERT(datetimeoffset, '2026-02-01T13:45:07.1234567+05:30')", "2026-02-01 13:45:07.1234567 +05:30"),
                ("CONVERT(uniqueidentifier, '6F9619FF-8B86-D011-B42D-00C04FC964FF')", "6F9619FF-8B86-D011-B42D-00C04FC964FF"), ("CONVERT(varbinary(10), 0x00FF)", "0x00FF"), ("''", ""),
                // The longest of each type that can have more than 4,000 characters as text, or as many: there SQL Server cuts.
                ("CONVERT(varbinary(8000), REPLICATE(CONVERT(varchar(max), 'a'), 8000))", "0x" + string.Concat(Enumerable.Repeat("61", 8000))), ("CONVERT(binary(2500), 0x01)", "0x01" + new string('0', 4998)),
                ("CONVERT(nvarchar(4000), REPLICATE(N'😀', 2000))", string.Concat(Enumerable.Repeat("😀", 2000))), ("CONVERT(nchar(4000), N'ł')", "ł" + new string(' ', 3999)), ("CONVERT(char(8000), 'ab')", "ab" + new string(' ', 7998)),
                ($"CONVERT(varchar(8000), REPLICATE(CONVERT(varchar(max), N'😀' {Utf8}), 2000)) {Utf8}", string.Concat(Enumerable.Repeat("😀", 2000)))
            ])
        ];

        [Fact]
        public async Task Every_type_arrives_in_its_shared_form()
        {
            var rowCount = Types.Max(type => type.Values.Length);
            await ExecAsync($"CREATE TABLE dbo.all_types (id int PRIMARY KEY, {string.Join(", ", Types.Select((type, i) => $"c{i} {type.Type} NULL"))});\nGO\n"
                + string.Join("\nGO\n", Enumerable.Range(0, rowCount + 1).Select(row => $"INSERT dbo.all_types VALUES ({row}, {string.Join(", ", Types.Select(type => row < type.Values.Length ? type.Values[row].Sql : "NULL"))});")));
            await using var client = await ConnectAsync();

            await using (var source = await client.TransferReader.Open("dbo", "all_types"))
            {
                var columns = source.Table.Columns;
                var rows = await RowsAsync(source);

                Assert.Equal(Types.Select(type => type.Shared), columns.Skip(1).Select(column => column.Type.ToString()));
                Assert.Equal(rowCount + 1, rows.Count);
                for (var i = 0; i < Types.Length; i++)
                {
                    var expected = Enumerable.Range(0, rowCount + 1).Select(row => row < Types[i].Values.Length ? Types[i].Values[row].Expected : null);
                    Assert.True(expected.SequenceEqual(rows.OrderBy(row => int.Parse(row[0]!, CultureInfo.InvariantCulture)).Select(row => row[i + 1])),
                        $"{Types[i].Type}: {string.Join(" | ", rows.Select(row => row[i + 1] is { Length: > 200 } value ? value[..200] : row[i + 1] ?? "<null>"))}");
                }
                // The contract, whatever the table above expects.
                Assert.All(rows, row => Assert.All(row.Zip(columns).Where(cell => cell.First is not null), cell => Assert.Equal((cell.First, null), SharedValue.Read(cell.Second.Type, cell.First!))));
                Assert.Empty(source.RowRemarks);
            }
            await AssertAsBeforeAsync(client);
        }

        // Written by a session with the old ANSI_PADDING OFF, the ends are lost already when they are stored; sparse columns change nothing.
        [Fact]
        public async Task Old_and_sparse_columns_are_ordinary_ones()
        {
            await ExecAsync("""
                SET ANSI_PADDING OFF; CREATE TABLE dbo.old (c char(4) NULL, v varchar(4) NULL, b binary(3) NULL, n nchar(4) NULL);
                GO
                INSERT dbo.old VALUES ('a', 'b ', 0x0100, N'c');
                CREATE TABLE dbo.thin (id int, a int SPARSE NULL, b nvarchar(5) SPARSE NULL, cs xml COLUMN_SET FOR ALL_SPARSE_COLUMNS, version rowversion);
                INSERT dbo.thin (id, a) VALUES (1, 5);
                """);
            await using var client = await ConnectAsync();
            await using (var old = await client.TransferReader.Open("dbo", "old"))
            {
                Assert.Equal([["a", "b", "01", "c"]], await RowsAsync(old));
            }
            await using (var thin = await client.TransferReader.Open("dbo", "thin"))
            {
                var row = Assert.Single(await RowsAsync(thin));

                Assert.Equal(["id Int32", "a Int32", "b Text(5)", "version Binary(8)"], thin.Table.Columns.Select(column => $"{column.Name} {column.Type}"));
                Assert.Equal([new LeftOutColumn("cs", "xml", "it is a column set, which only shows the sparse columns together", false)], thin.Table.LeftOut);
                Assert.Equal(["1", "5", null], row.Take(3));
                Assert.Matches("^[0-9A-F]{16}$", row[3]);
            }
        }

        [Theory]
        [InlineData("nvarchar(10)", "CONCAT(N'a', NCHAR(0xD83D))", "it has half of a character (a surrogate without its pair)")]
        [InlineData("nvarchar(max)", "CONCAT(N'a', NCHAR(0xD83D))", "it has half of a character (a surrogate without its pair)")]
        [InlineData("nchar(3)", "CONCAT(N'a', NCHAR(0xDE00))", "it has half of a character (a surrogate without its pair)")]
        [InlineData("ntext", "CONCAT(N'a', NCHAR(0xD83D))", "it has half of a character (a surrogate without its pair)")]
        [InlineData("sql_variant", "CONVERT(nvarchar(10), CONCAT(N'a', NCHAR(0xD83D)))", "it has half of a character (a surrogate without its pair)")]
        [InlineData("varchar(max) " + Utf8, "0x41FF42", "it has bytes that are no character of its code page")]
        public async Task A_value_without_a_shared_form_stops_the_copy(string type, string sql, string problem)
        {
            // The key comes after the value.
            await ExecAsync($"CREATE TABLE dbo.refused (v {type} NULL, id int PRIMARY KEY); INSERT dbo.refused VALUES (NULL, 7); INSERT dbo.refused VALUES ({sql}, 8);");
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "refused"))
            {
                Assert.NotNull(source.Table.Columns[0].StopsIf);

                var exception = await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync(source));

                Assert.Equal($"Row 2, column v: {problem}.", exception.Message);
                Assert.StartsWith($"The row with id = 8, column v: {problem}. The value is \"", exception.MessageWithValue);
            }
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task A_computed_column_that_fails_stops_the_copy_in_the_servers_words()
        {
            await ExecAsync("CREATE TABLE dbo.divided (id int PRIMARY KEY, by_it int, result AS 100 / by_it, sum_it AS id + by_it PERSISTED); INSERT dbo.divided VALUES (1, 4), (2, 0), (3, 1);");
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "divided"))
            {
                Assert.Equal(["Int32", "Int32", "Int32", "Int32"], source.Table.Columns.Select(column => column.Type.ToString()));

                var exception = await Assert.ThrowsAsync<SqlException>(() => RowsAsync(source));

                Assert.Equal((8134, "Division par zéro."), (exception.Number, exception.Message));
            }
            // Without the column it can be copied.
            await using (var source = await client.TransferReader.Open("dbo", "divided"))
            {
                Assert.Equal([["1", "5"], ["2", "2"], ["3", "4"]], await RowsAsync(source, [source.Table.Columns[0], source.Table.Columns[3]]));
            }
            await AssertAsBeforeAsync(client);
        }

        // The errors of a changed table can also come from inside a computed column's function, whenever the column is read. Then nobody
        // changed the table, and trying again wouldn't help.
        [Theory]
        [InlineData("DROP TABLE dbo.other", 208, true)]
        [InlineData("DROP TABLE dbo.other", 208, false)]
        [InlineData("ALTER TABLE dbo.other DROP COLUMN name", 207, true)]
        [InlineData("ALTER TABLE dbo.other DROP COLUMN name", 207, false)]
        [InlineData("ALTER TABLE dbo.other DROP COLUMN name; ALTER TABLE dbo.other ADD name date", 529, true)]
        [InlineData("ALTER TABLE dbo.other DROP COLUMN name; ALTER TABLE dbo.other ADD name date", 529, false)]
        public async Task What_is_wrong_in_a_computed_columns_function_is_told_in_the_servers_words(string change, int number, bool withSnapshot)
        {
            await ExecAsync(WithFunction + "\nGO\n" + change);
            if (!withSnapshot)
            {
                await ExecAsync($"ALTER DATABASE {_database} SET ALLOW_SNAPSHOT_ISOLATION OFF", "master");
            }
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "with_function"))
            {
                Assert.Equal(number, (await Assert.ThrowsAsync<SqlException>(() => RowsAsync(source))).Number);
            }
            // Without the column it can be copied.
            await using (var source = await client.TransferReader.Open("dbo", "with_function"))
            {
                Assert.Equal([["1"], ["2"]], await RowsAsync(source, [source.Table.Columns[0]]));
            }
            await AssertAsBeforeAsync(client);
        }

        private const string WithFunction = """
            CREATE TABLE dbo.other (id int, name int);
            GO
            CREATE FUNCTION dbo.lookup_name (@id int) RETURNS int AS BEGIN RETURN (SELECT CONVERT(int, name) FROM dbo.other WHERE id = @id); END;
            GO
            CREATE TABLE dbo.with_function (id int, n AS dbo.lookup_name(id)); INSERT dbo.with_function VALUES (1), (2);
            """;

        // After such an error the definition is read again. When that isn't possible, the error is still true.
        [Fact]
        public async Task An_error_is_told_as_it_is_when_the_definition_cannot_be_read_again()
        {
            await ExecAsync(WithFunction + "\nGO\nDROP TABLE dbo.other");
            await using var connection = await ImpatientAsync();
            await using var holder = await AdminAsync();
            await using var transaction = (SqlTransaction)await holder.BeginTransactionAsync();
            await using (var source = await new SqlServerTransferReader(connection, _ => Assert.Fail("The connection was left busy.")).Open("dbo", "with_function"))
            {
                using var before = BeforeCommand(TheCatalog, () =>
                {
                    using var command = new SqlCommand("ALTER TABLE dbo.with_function ADD more int", holder, transaction);
                    command.ExecuteNonQuery();
                });

                Assert.Equal(208, (await Assert.ThrowsAsync<SqlException>(() => RowsAsync(source))).Number);
                Assert.True(before.HasRun);
            }
        }

        [Fact]
        public async Task A_connection_that_breaks_when_the_definition_is_read_again_is_said()
        {
            await ExecAsync(WithFunction + "\nGO\nDROP TABLE dbo.other");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "with_function");
            using var before = BeforeCommand(TheCatalog, () => ExecAsync(KillTheReader).GetAwaiter().GetResult());

            Assert.Equal("The connection to the source server broke during the copy.", (await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync(source))).Message);
            Assert.True(before.HasRun);
        }

        // Somebody changes a column's type and changes it back: there is no change to tell of, only what the driver said.
        [Fact]
        public async Task A_value_of_another_type_without_a_change_is_an_unexpected_error()
        {
            await ExecAsync($"ALTER DATABASE {_database} SET ALLOW_SNAPSHOT_ISOLATION OFF", "master");
            // More than the buffers hold, so that the SELECT has to be ended before the catalog can be asked.
            await ExecAsync("CREATE TABLE dbo.wavering (v int, pad char(2000) DEFAULT 'x'); INSERT dbo.wavering (v) SELECT value FROM GENERATE_SERIES(1, 20000);");
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "wavering"))
            {
                await ExecAsync("ALTER TABLE dbo.wavering ALTER COLUMN v bigint");
                using var before = BeforeCommand(TheCatalog, () => ExecAsync("ALTER TABLE dbo.wavering ALTER COLUMN v int").GetAwaiter().GetResult());

                await Assert.ThrowsAsync<InvalidCastException>(() => RowsAsync(source));
                Assert.True(before.HasRun);
            }
            await AssertAsBeforeAsync(client);
        }

        // A stop while the definition is read again, which waits for a lock.
        [Fact]
        public async Task A_stop_after_an_error_leaves_a_connection_that_can_be_used()
        {
            await ExecAsync(WithFunction + "\nGO\nDROP TABLE dbo.other");
            await using var client = await ConnectAsync();
            await using var holder = await AdminAsync();
            await using var transaction = (SqlTransaction)await holder.BeginTransactionAsync();
            using var stop = new CancellationTokenSource();
            var time = new Stopwatch();
            await using (var source = await client.TransferReader.Open("dbo", "with_function"))
            {
                using var before = BeforeCommand(TheCatalog, () =>
                {
                    using var command = new SqlCommand("ALTER TABLE dbo.with_function ADD more int", holder, transaction);
                    command.ExecuteNonQuery();
                    time.Start();
                    stop.CancelAfter(500);
                });

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RowsAsync(source, ct: stop.Token).WaitAsync(Soon));
                Assert.True(before.HasRun);
            }
            // The stop's timer may be a few milliseconds early.
            Assert.InRange(time.Elapsed, TimeSpan.FromSeconds(0.4), AtOnce);
            await transaction.RollbackAsync();
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task A_stop_after_an_error_does_not_wait_for_a_silent_server()
        {
            await ExecAsync(WithFunction + "\nGO\nDROP TABLE dbo.other");
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            using var stop = new CancellationTokenSource();
            var time = new Stopwatch();
            await using (var client = await ConnectAsync(proxy.Port))
            {
                await using var source = await client.TransferReader.Open("dbo", "with_function");
                using var before = BeforeCommand(TheCatalog, () =>
                {
                    proxy.Stall();
                    time.Start();
                    stop.CancelAfter(500);
                });

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RowsAsync(source, ct: stop.Token));
                Assert.True(before.HasRun);
            }
            // The stop's timer may be a few milliseconds early.
            Assert.InRange(time.Elapsed, TimeSpan.FromSeconds(0.4), TimeSpan.FromSeconds(8));
        }

        [Fact]
        public async Task Only_the_columns_asked_for_are_read_and_in_that_order()
        {
            await ExecAsync("CREATE TABLE dbo.several (id int, v sql_variant, bad AS 1 / 0, [Mixed ]].Case] nvarchar(5)); INSERT dbo.several (id, v, [Mixed ]].Case]) VALUES (1, 2, N'x');");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "several");

            Assert.Equal([["x", "2", "1"]], await RowsAsync(source, [source.Table.Columns[3], source.Table.Columns[1], source.Table.Columns[0]]));
        }

        [Fact]
        public async Task The_rows_are_read_once_and_only_of_the_tables_columns()
        {
            await ExecAsync("CREATE TABLE dbo.once (id int);");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "once");

            Assert.Throws<ArgumentException>(() => source.ReadRows([]));
            Assert.Throws<ArgumentException>(() => source.ReadRows([new SharedColumn { Name = "id", Type = SharedType.Int32, SourceType = "int", IsNullable = true }]));
            Assert.Empty(await RowsAsync(source));
            Assert.Throws<InvalidOperationException>(() => source.ReadRows(source.Table.Columns));
        }

        // More rows than a page has, so that the order and the number of the pages count. Each is read on a thread of its own.
        [Fact]
        public async Task Many_rows_arrive_once_each_and_in_order()
        {
            await ExecAsync("CREATE TABLE dbo.many (id int PRIMARY KEY, v nvarchar(max)); INSERT dbo.many SELECT value, REPLICATE(CONVERT(nvarchar(max), N'x'), value % 3000) FROM GENERATE_SERIES(1, 10000);");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "many");

            var rows = await RowsAsync(source);

            Assert.Equal(10000, source.Table.EstimatedRows);
            Assert.Equal(Enumerable.Range(1, 10000).Select(id => (id.ToString(CultureInfo.InvariantCulture), id % 3000)), rows.Select(row => (row[0]!, row[1]!.Length)));
        }

        // 33,554,432 characters in a row is the most: for bytes that is 16 MB. A longer row is refused before the app holds it.
        [Theory]
        [InlineData("varbinary(max)", "'x'", 16 * 1024 * 1024)]
        [InlineData("varchar(max)", "'x'", 32 * 1024 * 1024)]
        [InlineData("nvarchar(max)", "N'x'", 32 * 1024 * 1024)]
        public async Task A_row_that_is_too_long_stops_the_copy(string type, string one, int most)
        {
            var text = type.StartsWith('n') ? "nvarchar(max)" : "varchar(max)";
            await ExecAsync($"""
                CREATE TABLE dbo.long_rows (id int PRIMARY KEY, v {type});
                INSERT dbo.long_rows VALUES (1, CONVERT({type}, REPLICATE(CONVERT({text}, {one}), {most})));
                INSERT dbo.long_rows VALUES (2, CONVERT({type}, REPLICATE(CONVERT({text}, {one}), {most} + 1)));
                """);
            await using var client = await ConnectAsync();
            var sizes = new List<int>();
            await using (var source = await client.TransferReader.Open("dbo", "long_rows"))
            {
                var exception = await Assert.ThrowsAsync<InvalidScriptException>(async () =>
                {
                    await foreach (var row in source.ReadRows([source.Table.Columns[1]]))
                    {
                        sizes.Add(row[0]!.Length);
                    }
                });

                Assert.Equal("Row 2 is too long: as text it has more than 33,554,432 characters, the most that a copy to another database type takes in a row (binary data has two a byte).", exception.Message);
            }
            Assert.Equal([32 * 1024 * 1024], sizes);
            await AssertAsBeforeAsync(client);
        }

        // ---- The description ----

        [Fact]
        public async Task The_catalog_is_read_as_it_is()
        {
            await ExecAsync("""
                CREATE TYPE dbo.short FROM varchar(20) NOT NULL;
                CREATE TYPE dbo.fixed FROM nchar(4);
                CREATE SEQUENCE dbo.[Its numbers] AS int START WITH 1 INCREMENT BY 5;
                GO
                CREATE TABLE dbo.Everything (
                    b int, a bigint IDENTITY (7, 10), own int DEFAULT (NEXT VALUE FOR dbo.[Its numbers]), twice int DEFAULT (NEXT VALUE FOR dbo.[Its numbers] * 2),
                    word nvarchar(10) DEFAULT (NEXT VALUE FOR dbo.[Its numbers]), d dbo.short, f dbo.fixed, s sysname NULL, g AS b * 2, p AS UPPER(d) PERSISTED, big numeric(20, 0),
                    m int MASKED WITH (FUNCTION = 'default()'), v sql_variant, x xml, h hierarchyid, e geography, r rowversion, gone int, [not null] nvarchar(max) NOT NULL,
                    CONSTRAINT pk PRIMARY KEY NONCLUSTERED (a, b));
                ALTER TABLE dbo.Everything DROP COLUMN gone;
                INSERT dbo.Everything (b, d, [not null]) SELECT value, 'y', N'' FROM GENERATE_SERIES(1, 50);
                CREATE TABLE dbo.numbered (id numeric(5, 0) IDENTITY);
                """);
            // The login sees the defaults only with this right; the administrator sees the mask's values.
            await ExecAsync($"GRANT VIEW DEFINITION TO {_login}; GRANT UNMASK TO {_login};");

            var table = await DescribeAsync("EVERYTHING");

            Assert.Equal(("dbo", "Everything", 50L), (table.Schema, table.Name, table.EstimatedRows));
            Assert.Empty(table.Remarks);
            Assert.Empty(table.LeftOut);
            Assert.Equal(["a", "b"], table.Key.Select(column => column.Name));
            Assert.Equal(
            [
                ("b", "int", "Int32", false, false, false, ""),
                ("a", "bigint", "Int64", false, true, false, "The source numbers this column in steps of 10, which isn't copied."),
                ("own", "int", "Int32", true, true, false, "The source numbers this column in steps of 5, which isn't copied."),
                ("twice", "int", "Int32", true, false, false, ""),
                ("word", "nvarchar(10)", "Text(10)", true, false, false, ""),
                ("d", "short (varchar(20))", "Text(20)", false, false, false, ""),
                ("f", "fixed (nchar(4))", "Text(4)", true, false, false, "The blanks that fill up a char are left out."),
                ("s", "sysname (nvarchar(128))", "Text(128)", true, false, false, ""),
                ("g", "int", "Int32", true, false, false, ""),
                ("p", "varchar(20)", "Text(20)", true, false, false, ""),
                ("big", "numeric(20,0)", "Decimal(20,0)", true, false, false, ""),
                ("m", "int", "Int32", true, false, false, "Its mask isn't copied: who may read the copy sees the real values."),
                ("v", "sql_variant", "Text", true, false, true, "The type that each value has isn't copied."),
                ("x", "xml", "Text", true, false, true, ""),
                ("h", "hierarchyid", "Text(4000)", true, false, true, ""),
                ("e", "geography", "Text", true, false, true, "The number of the coordinate system (SRID) isn't in the text."),
                ("r", "rowversion", "Binary(8)", false, false, false, ""),
                ("not null", "nvarchar(max)", "Text", false, false, false, "")
            ], table.Columns.Select(column => (column.Name, column.SourceType, column.Type.ToString(), column.IsNullable, column.IsNumbered, column.IsAsText,
                string.Join(" ", column.Remarks.Select(remark => remark.Text)))));

            var numbered = Assert.Single((await DescribeAsync("numbered")).Columns);
            Assert.False(numbered.IsNumbered);
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "The source numbers this column, which isn't copied for numeric.")], numbered.Remarks);
        }

        // Not those of another index, not what one includes, and not the column that the table is partitioned by.
        [Fact]
        public async Task Only_the_keys_own_columns_are_the_key()
        {
            await ExecAsync("""
                CREATE PARTITION FUNCTION by_year (int) AS RANGE RIGHT FOR VALUES (2025, 2026); CREATE PARTITION SCHEME by_year AS PARTITION by_year ALL TO ([PRIMARY]);
                GO
                CREATE TABLE dbo.parts (year int NOT NULL, note nvarchar(5), id int NOT NULL, CONSTRAINT pk PRIMARY KEY NONCLUSTERED (id) ON [PRIMARY]) ON by_year (year);
                CREATE INDEX other ON dbo.parts (id) INCLUDE (note);
                CREATE CLUSTERED INDEX clustered_one ON dbo.parts (year) ON by_year (year);
                INSERT dbo.parts VALUES (2024, N'a', 1), (2025, N'b', 2), (2026, N'c', 3);
                CREATE TABLE dbo.without (id int CONSTRAINT pk_off PRIMARY KEY NONCLUSTERED); ALTER INDEX pk_off ON dbo.without DISABLE;
                """);
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "parts"))
            {
                Assert.Equal([("year", null), ("note", null), ("id", (int?)1)], source.Table.Columns.Select(column => (column.Name, column.KeyPosition)));
                Assert.Equal(3, source.Table.EstimatedRows);
                Assert.Equal(["1", "2", "3"], (await RowsAsync(source)).Select(row => row[2]).Order());
            }
            var without = await DescribeAsync("without");
            Assert.Empty(without.Key);
            Assert.Null(without.EstimatedRows);
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "The primary key isn't copied, because it is disabled in the source.")], without.Remarks);
        }

        [Fact]
        public async Task What_is_no_table_is_not_found()
        {
            await ExecAsync("""
                CREATE TABLE dbo.base (id int);
                GO
                CREATE VIEW dbo.a_view AS SELECT * FROM dbo.base;
                GO
                CREATE SYNONYM dbo.a_synonym FOR dbo.base; CREATE SEQUENCE dbo.a_sequence;
                """);
            await using var client = await ConnectAsync();

            foreach (var name in new[] { "a_view", "a_synonym", "a_sequence", "missing" })
            {
                Assert.Equal($"Table dbo.{name} was not found.", (await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.TransferReader.Describe("dbo", name))).Message);
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.TransferReader.Open("dbo", name));
            }
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task Special_tables()
        {
            await ExecAsync("""
                CREATE TABLE dbo.node (id int) AS NODE; INSERT dbo.node VALUES (1);
                CREATE TABLE dbo.versions (id int PRIMARY KEY, v int, since datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL, until datetime2 GENERATED ALWAYS AS ROW END NOT NULL,
                    PERIOD FOR SYSTEM_TIME (since, until)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.old_versions));
                GO
                INSERT dbo.versions (id, v) VALUES (1, 1);
                GO
                UPDATE dbo.versions SET v = 2;
                """);
            var node = await DescribeAsync("node");
            await using var client = await ConnectAsync();
            await using var versions = await client.TransferReader.Open("dbo", "versions");

            Assert.Equal(["id"], node.Columns.Select(column => column.Name));
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Blocks, "This is a graph table. Its nodes and edges belong to their own database, so it can't be copied.")], node.Remarks);
            Assert.Equal(["id", "v", "since", "until"], versions.Table.Columns.Select(column => column.Name));
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Only the table's current rows are copied, not their history.")], versions.Table.Remarks);
            var row = Assert.Single(await RowsAsync(versions));
            Assert.Equal(("2", "9999-12-31 23:59:59.9999999"), (row[1], row[3]));
            // The history is an ordinary table.
            Assert.Empty((await DescribeAsync("old_versions")).Remarks);
        }

        // At SNAPSHOT the server refuses it (41332). One statement sees one moment's rows of it at every level.
        [Fact]
        public async Task A_memory_optimized_table_is_read_without_the_databases_snapshot()
        {
            await ExecAsync($"ALTER DATABASE {_database} ADD FILEGROUP mem CONTAINS MEMORY_OPTIMIZED_DATA; ALTER DATABASE {_database} ADD FILE (NAME = 'mem', FILENAME = '/var/opt/mssql/data/{_database}_mem') TO FILEGROUP mem;", "master");
            await ExecAsync("CREATE TABLE dbo.mem (id int PRIMARY KEY NONCLUSTERED HASH WITH (BUCKET_COUNT = 8), v nvarchar(5)) WITH (MEMORY_OPTIMIZED = ON); INSERT dbo.mem VALUES (1, N'a');");
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "mem"))
            {
                Assert.Empty(source.Table.Remarks);
                Assert.Equal(["id"], source.Table.Key.Select(column => column.Name));
                Assert.Equal([["1", "a"]], await RowsAsync(source));
            }
            await AssertAsBeforeAsync(client);
        }

        // ---- Rights ----

        [Fact]
        public async Task A_column_that_may_not_be_read_is_left_out()
        {
            await ExecAsync($"""
                CREATE TABLE dbo.partly (secret nvarchar(5), id int, line int NOT NULL, hidden int NOT NULL, PRIMARY KEY (line, hidden)); INSERT dbo.partly VALUES (N's', 1, 2, 3);
                DENY SELECT ON dbo.partly (secret, hidden) TO {_login};
                """);
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "partly"))
            {
                Assert.Equal([new LeftOutColumn("secret", "nvarchar(5)", "you aren't allowed to read it", false), new LeftOutColumn("hidden", "int", "you aren't allowed to read it", true)], source.Table.LeftOut);
                Assert.Empty(source.Table.Key);
                Assert.Empty(source.Table.Remarks);
                Assert.Equal([["1", "2"]], await RowsAsync(source));
            }
            // Only one column, by a right to it alone.
            await ExecAsync($"REVOKE SELECT FROM {_login}; GRANT SELECT ON dbo.partly (id) TO {_login};");
            await using (var source = await client.TransferReader.Open("dbo", "partly"))
            {
                Assert.Equal([["1"]], await RowsAsync(source));
            }
        }

        [Fact]
        public async Task A_table_that_may_not_be_read_blocks_the_copy()
        {
            await ExecAsync($"CREATE TABLE dbo.closed (id int); REVOKE SELECT FROM {_login}; GRANT VIEW DEFINITION TO {_login};");
            await using var client = await ConnectAsync();

            var described = await client.TransferReader.Describe("dbo", "closed");
            await using var source = await client.TransferReader.Open("dbo", "closed");

            foreach (var table in new[] { described, source.Table })
            {
                Assert.Empty(table.Columns);
                Assert.Single(table.LeftOut);
                Assert.Equal([new TransferRemark(TransferRemarkWeight.Blocks, "You aren't allowed to read this table.")], table.Remarks);
            }
        }

        [Fact]
        public async Task Values_that_the_login_sees_only_masked_are_never_read()
        {
            await ExecAsync("CREATE TABLE dbo.masked (id int PRIMARY KEY, v nvarchar(10) MASKED WITH (FUNCTION = 'default()'), made AS v + N'!'); INSERT dbo.masked VALUES (1, N'secret');");
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "masked"))
            {
                Assert.Equal(
                [
                    new LeftOutColumn("v", "nvarchar(10)", "you see it only masked (you don't have the UNMASK permission)", false),
                    new LeftOutColumn("made", "nvarchar(11)", "it is computed, and you see columns of this table only masked (you don't have the UNMASK permission)", false)
                ], source.Table.LeftOut);
                Assert.Equal([["1"]], await RowsAsync(source));
            }
            await ExecAsync($"GRANT UNMASK TO {_login}");
            await using (var source = await client.TransferReader.Open("dbo", "masked"))
            {
                Assert.Equal([["1", "secret", "secret!"]], await RowsAsync(source));
            }
        }

        // The server answers "no" or nothing at all about a right to a column whose name has a dot or a bracket, unless it is quoted.
        [Fact]
        public async Task Rights_to_columns_with_odd_names_are_known()
        {
            await ExecAsync($"""
                CREATE TABLE dbo.odd (id int PRIMARY KEY, [a.b] int, [[x] nvarchar(10) MASKED WITH (FUNCTION = 'default()'), [y]]] nvarchar(10) MASKED WITH (FUNCTION = 'default()')); INSERT dbo.odd VALUES (1, 2, N'secret', N'open');
                GRANT UNMASK TO {_login}; DENY UNMASK ON dbo.odd ([[x]) TO {_login};
                """);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "odd");

            Assert.Equal([new LeftOutColumn("[x", "nvarchar(10)", "you see it only masked (you don't have the UNMASK permission)", false)], source.Table.LeftOut);
            Assert.Equal([["1", "2", "open"]], await RowsAsync(source));
        }

        [Fact]
        public async Task Encrypted_columns_are_left_out()
        {
            await ExecAsync("""
                CREATE COLUMN MASTER KEY cmk WITH (KEY_STORE_PROVIDER_NAME = 'MSSQL_CERTIFICATE_STORE', KEY_PATH = 'x');
                GO
                CREATE COLUMN ENCRYPTION KEY cek WITH VALUES (COLUMN_MASTER_KEY = cmk, ALGORITHM = 'RSA_OAEP', ENCRYPTED_VALUE = 0x01);
                GO
                CREATE TABLE dbo.encrypted (id int, v int ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = cek, ENCRYPTION_TYPE = RANDOMIZED, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256')); INSERT dbo.encrypted (id) VALUES (1);
                """);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "encrypted");

            Assert.Equal([new LeftOutColumn("v", "int", "it is encrypted (Always Encrypted), and the app doesn't have its key", false)], source.Table.LeftOut);
            Assert.Equal([["1"]], await RowsAsync(source));
        }

        // A policy is itself hidden from who has only SELECT, so before the rows nothing can be said.
        [Fact]
        public async Task Row_level_security_is_said()
        {
            await ExecAsync("""
                CREATE TABLE dbo.secured (id int); INSERT dbo.secured VALUES (1), (2), (3);
                GO
                CREATE FUNCTION dbo.visible (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE @id = 2;
                GO
                CREATE SECURITY POLICY dbo.policy ADD FILTER PREDICATE dbo.visible(id) ON dbo.secured;
                """);
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "secured"))
            {
                Assert.Empty(source.Table.Remarks);
                Assert.Equal([["2"]], await RowsAsync(source));
                Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Copied 1 of the 3 rows that the source's catalog counts. If the table has a row-level security policy, the source login sees only some of them.")], source.RowRemarks);
            }
            await ExecAsync($"GRANT VIEW DEFINITION TO {_login}");
            await using (var source = await client.TransferReader.Open("dbo", "secured"))
            {
                Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Row-level security is on for this table, so only the rows that you may see are copied.")], source.Table.Remarks);
                Assert.Equal([["2"]], await RowsAsync(source));
                Assert.Empty(source.RowRemarks);
            }
        }

        // A right to the table shows its definition, but not a policy in another schema: the missing rows are all there is to notice.
        [Fact]
        public async Task A_policy_that_the_login_cannot_see_is_noticed_by_the_missing_rows()
        {
            await ExecAsync($"""
                CREATE TABLE dbo.secured (id int); INSERT dbo.secured VALUES (1), (2), (3);
                GO
                CREATE SCHEMA sec;
                GO
                CREATE FUNCTION sec.visible (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE @id = 2;
                GO
                CREATE SECURITY POLICY sec.policy ADD FILTER PREDICATE sec.visible(id) ON dbo.secured;
                GO
                GRANT VIEW DEFINITION ON dbo.secured TO {_login};
                """);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "secured");

            Assert.Equal([["2"]], await RowsAsync(source));
            Assert.Empty(source.Table.Remarks);
            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Copied 1 of the 3 rows that the source's catalog counts. If the table has a row-level security policy, the source login sees only some of them.")], source.RowRemarks);
        }

        // It refuses writes and hides nothing.
        [Fact]
        public async Task A_policy_that_only_blocks_writes_is_not_mentioned()
        {
            await ExecAsync($"""
                CREATE TABLE dbo.guarded (id int); INSERT dbo.guarded VALUES (1), (2), (3);
                GO
                CREATE FUNCTION dbo.writable (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE @id = 2;
                GO
                CREATE SECURITY POLICY dbo.policy ADD BLOCK PREDICATE dbo.writable(id) ON dbo.guarded AFTER INSERT;
                GO
                GRANT VIEW DEFINITION TO {_login};
                """);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "guarded");

            Assert.Equal(3, (await RowsAsync(source)).Count);
            Assert.Empty(source.Table.Remarks);
            Assert.Empty(source.RowRemarks);
        }

        // Before SQL Server 2022 only this answers whether the login sees masked columns; here the column's own check hides its answer.
        [Fact]
        public async Task The_right_to_a_database_with_an_odd_name_is_known()
        {
            var odd = $"{_database}.d]b";
            await ExecAsync($"CREATE DATABASE {SqlServerIdentifier.Quote(odd)}", "master");
            try
            {
                await using var connection = await AdminAsync("master");
                await using var command = new SqlCommand($"USE {SqlServerIdentifier.Quote(odd)}; SELECT {SqlServerMasking.MayUnmaskInDatabase};", connection);
                Assert.Equal(1, await command.ExecuteScalarAsync());
            }
            finally
            {
                SqlConnection.ClearAllPools();
                await ExecAsync($"DROP DATABASE {SqlServerIdentifier.Quote(odd)}", "master");
            }
        }

        // ---- The snapshot ----

        // Between the first look at the table and the snapshot. Without the second look the copy would end with "Someone changed ...".
        [Fact]
        public async Task A_change_just_before_the_snapshot_is_part_of_the_table()
        {
            await ExecAsync("CREATE TABLE dbo.early (id int); INSERT dbo.early VALUES (1);");
            await using var client = await ConnectAsync();
            using var before = BeforeCommand("SET TRANSACTION ISOLATION LEVEL SNAPSHOT", () => ExecAsync("ALTER TABLE dbo.early ADD more int NOT NULL DEFAULT 5").GetAwaiter().GetResult());
            await using var source = await client.TransferReader.Open("dbo", "early");

            Assert.True(before.HasRun);
            Assert.Equal(["id", "more"], source.Table.Columns.Select(column => column.Name));
            Assert.Equal([["1", "5"]], await RowsAsync(source));
        }

        [Fact]
        public async Task Rows_changed_meanwhile_are_not_seen_and_nobody_waits()
        {
            await ExecAsync("CREATE TABLE dbo.busy (id int); INSERT dbo.busy VALUES (1), (2);");
            await MakeOwnerAsync();
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "busy"))
            {
                await ExecAsync("SET LOCK_TIMEOUT 200; INSERT dbo.busy VALUES (3); UPDATE dbo.busy SET id = 9 WHERE id = 1; DELETE dbo.busy WHERE id = 2;");

                Assert.Equal(["1", "2"], (await RowsAsync(source)).Select(row => row[0]));
                Assert.Empty(source.Table.Remarks);
            }
            await AssertAsBeforeAsync(client);
        }

        // Between Open and the first row, while the target is being made. Without the statement that takes the snapshot in Open, the
        // emptied table would be copied as an empty one.
        [Theory]
        [InlineData("TRUNCATE TABLE dbo.changed")]
        [InlineData("ALTER TABLE dbo.changed ADD more int")]
        [InlineData("ALTER TABLE dbo.changed ALTER COLUMN v bigint")]
        [InlineData("EXEC sp_rename 'dbo.changed.v', 'w', 'COLUMN'")]
        [InlineData("DROP TABLE dbo.changed")]
        [InlineData("DROP TABLE dbo.changed; CREATE TABLE dbo.changed (id int PRIMARY KEY, v int)")]
        [InlineData("ALTER TABLE dbo.changed ALTER COLUMN v ADD MASKED WITH (FUNCTION = 'default()')")]
        public async Task A_table_changed_meanwhile_stops_the_copy(string change)
        {
            await ExecAsync("CREATE TABLE dbo.changed (id int PRIMARY KEY, v int); INSERT dbo.changed VALUES (1, 1), (2, 2);");
            await MakeOwnerAsync();
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "changed"))
            {
                // Nobody waits for the reader.
                await ExecAsync("SET LOCK_TIMEOUT 200; " + change);

                var exception = await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync(source));

                Assert.Equal("Someone changed the definition of table dbo.changed during the copy. Try again.", exception.Message);
            }
            await AssertAsBeforeAsync(client);
        }

        // What the server itself doesn't refuse is found by comparing the definitions after the last row.
        [Fact]
        public async Task A_right_taken_away_while_the_rows_come_stops_the_copy()
        {
            await ExecAsync($"CREATE TABLE dbo.masked (id int PRIMARY KEY, v nvarchar(10) MASKED WITH (FUNCTION = 'default()')); INSERT dbo.masked VALUES (1, N'secret'); GRANT UNMASK TO {_login};");
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open("dbo", "masked"))
            {
                await ExecAsync($"REVOKE UNMASK FROM {_login}");

                var exception = await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync(source));

                Assert.Equal("Someone changed the definition of table dbo.masked during the copy. Try again.", exception.Message);
            }
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task Without_snapshots_the_copy_says_so_and_still_finds_changes()
        {
            await ExecAsync($"ALTER DATABASE {_database} SET ALLOW_SNAPSHOT_ISOLATION OFF", "master");
            await ExecAsync("CREATE TABLE dbo.busy (id int, v int); INSERT dbo.busy VALUES (1, 1);");
            await using var client = await ConnectAsync();
            var remark = new TransferRemark(TransferRemarkWeight.Loss, "The source database doesn't allow snapshot isolation, so rows that someone changes during the copy may be missing, doubled or half old.");

            Assert.Equal([remark], (await client.TransferReader.Describe("dbo", "busy")).Remarks);
            await using (var source = await client.TransferReader.Open("dbo", "busy"))
            {
                await ExecAsync("INSERT dbo.busy VALUES (2, 2)");
                Assert.Equal([remark], source.Table.Remarks);
                Assert.Equal(2, (await RowsAsync(source)).Count);
            }
            await using (var source = await client.TransferReader.Open("dbo", "busy"))
            {
                await ExecAsync("ALTER TABLE dbo.busy ALTER COLUMN v bigint");
                Assert.Equal("Someone changed the definition of table dbo.busy during the copy. Try again.", (await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync(source))).Message);
            }
            // One statement sees one moment by itself with this setting.
            await ExecAsync($"ALTER DATABASE {_database} SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE", "master");
            SqlConnection.ClearAllPools();
            Assert.Empty((await DescribeAsync("busy")).Remarks);
        }

        // ---- Stop and errors ----

        // 5,000 rows that take the server some 5 ms each, 25 seconds in all. The function counts, because a function can't wait.
        private const string SlowTable = """
            CREATE FUNCTION dbo.slow (@id int, @times int) RETURNS int AS BEGIN DECLARE @i int = 0; WHILE @i < @times SET @i += 1; RETURN @id; END;
            GO
            CREATE TABLE dbo.slow_rows (id int PRIMARY KEY, pad char(2000) DEFAULT 'x', s AS dbo.slow(id, {0})); INSERT dbo.slow_rows (id) SELECT value FROM GENERATE_SERIES(1, 5000);
            """;
        private const string EachRow = "20000";
        private const string TheFirstRow = "200000000";

        // Rows of 2 KB, 80 MB in all: far more than the buffers between the server and the reader hold.
        private const string BigTable = "CREATE TABLE dbo.big (id int PRIMARY KEY, pad char(2000) DEFAULT 'x'); INSERT dbo.big (id) SELECT value FROM GENERATE_SERIES(1, 40000);";

        [Fact]
        public async Task A_stop_ends_the_reading_and_the_servers_work()
        {
            await ExecAsync(SlowTable.Replace("{0}", EachRow));
            await using var client = await ConnectAsync();
            using var stop = new CancellationTokenSource();
            var rows = 0;
            var time = new Stopwatch();
            await using (var source = await client.TransferReader.Open("dbo", "slow_rows"))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in source.ReadRows(source.Table.Columns, stop.Token))
                    {
                        if (++rows == 10)
                        {
                            time.Start();
                            stop.Cancel();
                        }
                    }
                });
            }
            Assert.InRange(time.Elapsed, TimeSpan.Zero, AtOnce);
            Assert.Equal(10, rows);
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task Who_leaves_early_does_not_read_the_rest()
        {
            await ExecAsync(SlowTable.Replace("{0}", EachRow));
            await using var client = await ConnectAsync();
            var time = new Stopwatch();
            await using (var source = await client.TransferReader.Open("dbo", "slow_rows"))
            {
                await foreach (var _ in source.ReadRows(source.Table.Columns))
                {
                    time.Start();
                    break;
                }
            }
            Assert.InRange(time.Elapsed, TimeSpan.Zero, AtOnce);
            await AssertAsBeforeAsync(client);
        }

        // The function takes minutes for the first row.
        [Fact]
        public async Task A_stop_ends_the_waiting_for_the_first_row()
        {
            await ExecAsync(SlowTable.Replace("{0}", TheFirstRow));
            await using var client = await ConnectAsync();
            using var stop = new CancellationTokenSource();
            var time = new Stopwatch();
            await using (var source = await client.TransferReader.Open("dbo", "slow_rows"))
            {
                var reading = RowsAsync(source, ct: stop.Token);
                await WaitUntilAsync("r.status IN ('running', 'runnable', 'suspended') AND r.command = 'SELECT'");
                time.Start();
                stop.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
            }
            Assert.InRange(time.Elapsed, TimeSpan.Zero, AtOnce);
            await AssertAsBeforeAsync(client);
        }

        // A server that sends as fast as it can: 40,000 rows of 100 KB, 4 GB, which it makes up while it sends them.
        [Fact]
        public async Task A_stop_while_rows_pour_in()
        {
            await ExecAsync("CREATE TABLE dbo.big (id int PRIMARY KEY, made AS REPLICATE(CONVERT(varchar(max), 'x'), 100000)); INSERT dbo.big (id) SELECT value FROM GENERATE_SERIES(1, 40000);");
            await using var client = await ConnectAsync();
            using var stop = new CancellationTokenSource();
            var time = new Stopwatch();
            await using (var source = await client.TransferReader.Open("dbo", "big"))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var row in source.ReadRows(source.Table.Columns, stop.Token))
                    {
                        if (row[0] == "500")
                        {
                            time.Start();
                            stop.Cancel();
                        }
                    }
                });
            }
            Assert.InRange(time.Elapsed, TimeSpan.Zero, AtOnce);
            await AssertAsBeforeAsync(client);
        }

        // Before the first row, between two, and when the last one has come: the cancel never reaches the command that follows.
        [Fact]
        public async Task A_stop_at_any_moment_leaves_a_connection_that_can_be_used()
        {
            await ExecAsync("CREATE TABLE dbo.short (id int PRIMARY KEY, v nvarchar(100)); INSERT dbo.short SELECT value, REPLICATE(N'x', 100) FROM GENERATE_SERIES(1, 3000);");
            await using var client = await ConnectAsync();
            var whole = new Stopwatch();
            var stopped = 0;
            // The second reading is timed: the first also compiles the code. The others are stopped, from its start until after its end.
            for (var i = 0; i < 200; i++)
            {
                using var stop = new CancellationTokenSource();
                await using (var source = await client.TransferReader.Open("dbo", "short"))
                {
                    if (i < 2)
                    {
                        whole.Restart();
                        Assert.Equal(3000, (await RowsAsync(source)).Count);
                        whole.Stop();
                        continue;
                    }
                    var moment = whole.Elapsed * (i / 150.0);
                    var stopping = Task.Run(() =>
                    {
                        var time = Stopwatch.StartNew();
                        SpinWait.SpinUntil(() => time.Elapsed >= moment);
                        stop.Cancel();
                    });
                    try
                    {
                        Assert.Equal(3000, (await RowsAsync(source, ct: stop.Token)).Count);
                    }
                    catch (OperationCanceledException)
                    {
                        stopped++;
                    }
                    await stopping;
                }
                await AssertAsBeforeAsync(client);
            }
            Assert.True(stopped > 0);
        }

        // The time for the rows has no limit: the server may need longer for the first than the 30 seconds of the other commands (here 2).
        [Fact]
        public async Task The_rows_have_no_time_limit_but_the_catalog_has()
        {
            await ExecAsync("""
                CREATE FUNCTION dbo.slow (@id int) RETURNS int AS BEGIN DECLARE @start datetime2 = SYSDATETIME(); WHILE DATEDIFF(ms, @start, SYSDATETIME()) < 4000 SET @id += 0; RETURN @id; END;
                GO
                CREATE TABLE dbo.sleepy (id int, s AS dbo.slow(id)); INSERT dbo.sleepy VALUES (1); CREATE TABLE dbo.locked (id int);
                """);
            await using var connection = await ImpatientAsync();
            var reader = new SqlServerTransferReader(connection, _ => Assert.Fail("The connection was left busy."));
            await using (var source = await reader.Open("dbo", "sleepy"))
            {
                Assert.Equal([["1", "1"]], await RowsAsync(source));
            }

            await using var holder = await AdminAsync();
            await using var transaction = (SqlTransaction)await holder.BeginTransactionAsync();
            await using (var command = new SqlCommand("ALTER TABLE dbo.locked ADD more int", holder, transaction))
            {
                await command.ExecuteNonQueryAsync();
            }
            Assert.Equal(-2, (await Assert.ThrowsAsync<SqlException>(() => reader.Describe("dbo", "locked"))).Number);
            Assert.Equal(-2, (await Assert.ThrowsAsync<SqlException>(() => reader.Open("dbo", "locked"))).Number);
        }

        [Fact]
        public async Task A_stop_ends_the_waiting_for_a_lock()
        {
            await ExecAsync("CREATE TABLE dbo.locked (id int);");
            await using var holder = await AdminAsync();
            await using var transaction = (SqlTransaction)await holder.BeginTransactionAsync();
            await using (var command = new SqlCommand("ALTER TABLE dbo.locked ADD more int", holder, transaction))
            {
                await command.ExecuteNonQueryAsync();
            }
            await using var client = await ConnectAsync();
            using var stop = new CancellationTokenSource();

            var opening = client.TransferReader.Open("dbo", "locked", stop.Token);
            await WaitUntilAsync("r.wait_type LIKE 'LCK%'");
            stop.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening.WaitAsync(Soon));
            await transaction.RollbackAsync();
            await AssertAsBeforeAsync(client);
        }

        // The server is there and says nothing: the user's Stop must not wait for it. 0: while the table is opened; 40000: while its
        // definition is read again after the last row.
        [Theory]
        [InlineData(0)]
        [InlineData(5000)]
        [InlineData(40000)]
        public async Task Stop_while_the_server_does_not_answer(int row)
        {
            await ExecAsync(BigTable);
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            using var stop = new CancellationTokenSource();
            var time = new Stopwatch();
            await using (var client = await ConnectAsync(proxy.Port))
            {
                void Stall()
                {
                    proxy.Stall();
                    time.Start();
                    stop.CancelAfter(500);
                }
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    if (row == 0)
                    {
                        Stall();
                    }
                    await using var source = await client.TransferReader.Open("dbo", "big", stop.Token);
                    await foreach (var values in source.ReadRows(source.Table.Columns, stop.Token))
                    {
                        if (values[0] == row.ToString(CultureInfo.InvariantCulture))
                        {
                            Stall();
                        }
                    }
                });
            }
            // The stop's timer may be a few milliseconds early.
            Assert.InRange(time.Elapsed, TimeSpan.FromSeconds(0.4), TimeSpan.FromSeconds(8));
        }

        [Fact]
        public async Task A_broken_connection_is_named_as_the_sources()
        {
            await ExecAsync(BigTable);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open("dbo", "big");

            var exception = await Assert.ThrowsAsync<InvalidScriptException>(async () =>
            {
                await foreach (var row in source.ReadRows(source.Table.Columns))
                {
                    if (row[0] == "1000")
                    {
                        await ExecAsync(KillTheReader);
                    }
                }
            });

            Assert.Equal("The connection to the source server broke during the copy.", exception.Message);
        }

        // ---- What the test's login does on the server ----

        private string KillTheReader => $"DECLARE @kill nvarchar(100) = (SELECT CONCAT('KILL ', session_id) FROM sys.dm_exec_sessions WHERE login_name = '{_login}'); EXEC (@kill);";

        // With 2 seconds for each command instead of 30.
        private async Task<SqlConnection> ImpatientAsync()
        {
            var connection = new SqlConnection(new SqlConnectionStringBuilder
            {
                DataSource = $"tcp:{_fixture.Host},{_fixture.Port}", UserID = _login, Password = Password, InitialCatalog = _database, TrustServerCertificate = true, CommandTimeout = 2, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        // How the query of the table's definition begins.
        private const string TheCatalog = "SELECT s.name AS [Schema]";

        // Something that happens right before the reader sends its next command that begins like this: SqlClient tells about each one,
        // on the thread that sends it.
        private CommandWatch BeforeCommand(string start, Action action) => new(_login, start, action);

        private sealed class CommandWatch : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
        {
            private readonly string _login;
            private readonly string _start;
            private readonly Action _action;
            private readonly IDisposable _listeners;
            private IDisposable? _events;
            private int _runs;

            public CommandWatch(string login, string start, Action action)
            {
                _login = login;
                _start = start;
                _action = action;
                _listeners = DiagnosticListener.AllListeners.Subscribe(this);
            }

            public bool HasRun => _runs > 0;

            public void OnNext(DiagnosticListener listener)
            {
                if (listener.Name == "SqlClientDiagnosticListener")
                {
                    _events = listener.Subscribe(this);
                }
            }

            public void OnNext(KeyValuePair<string, object?> e)
            {
                if (e.Value is SqlClientCommandBefore { Command: var command } && command.CommandText.TrimStart().StartsWith(_start, StringComparison.Ordinal)
                    && command.Connection.ConnectionString.Contains(_login, StringComparison.Ordinal) && Interlocked.Increment(ref _runs) == 1)
                {
                    _action();
                }
            }

            public void OnCompleted()
            {
            }

            public void OnError(Exception error)
            {
            }

            public void Dispose()
            {
                _events?.Dispose();
                _listeners.Dispose();
            }
        }

        private async Task WaitUntilAsync(string condition)
        {
            await using var connection = await AdminAsync("master");
            var time = Stopwatch.StartNew();
            while (true)
            {
                await using var command = new SqlCommand($"SELECT COUNT(*) FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id WHERE s.login_name = '{_login}' AND {condition}", connection);
                if ((int)(await command.ExecuteScalarAsync())! > 0)
                {
                    return;
                }
                Assert.True(time.Elapsed < Soon, $"It never came to: {condition}");
                await Task.Delay(20);
            }
        }
    }
}
