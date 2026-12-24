using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using static MDBNavigator.API.Tests.Infrastructure.MySqlCopyServer;

namespace MDBNavigator.API.Tests
{
    // MySQL's and MariaDB's reading half (MySqlTransferReader) by itself, against real servers. Each test has a database of its own.
    // What a copy makes of it is in ToSqlServerCopyTests.
    public abstract class MySqlTransferReaderTests : IAsyncLifetime
    {
        // How long the rows may take to end after a stop: the server gets 3 seconds.
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(6);

        private readonly MySqlCopyServer _server;
        private readonly string _database = $"read_{Guid.NewGuid():N}";
        private readonly string _login = $"r_{Guid.NewGuid():N}"[..30];

        protected MySqlTransferReaderTests(MySqlServerFixture fixture) => _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);

        private bool IsMariaDb => _server.IsMariaDb;

        public Task InitializeAsync() => _server.ExecAsync("", $"CREATE DATABASE {_database} CHARACTER SET utf8mb4");

        public Task DisposeAsync() => _server.ExecAsync("", $"DROP DATABASE {_database}; DROP USER IF EXISTS '{_login}'@'%'");

        // ---- Helpers ----

        // Without a mode, so that every value can be stored.
        private Task ExecAsync(string sql) => _server.ExecAsync(_database, "SET SESSION sql_mode = ''; " + sql);

        private Task<IDatabaseClient> ConnectAsync(string? user = null, int? port = null, bool isPlain = false)
            => _server.ConnectAsync(user is null ? new Place(_server, _database, "") { Port = port, IsPlain = isPlain }
                : new Place(_server, _database, "") { User = user, Password = "Reader-1-reader", Port = port, IsPlain = isPlain });

        // Whose statements have a second, unless they say something else. The app's have the driver's 30.
        private async Task<MySqlClient> HurriedAsync()
        {
            var dataSource = new MySqlDataSourceBuilder(new MySqlConnectionStringBuilder(_server.Root(_database).ConnectionString)
            {
                Password = MySqlServerFixture.RootPassword, DefaultCommandTimeout = 1
            }.ConnectionString).Build();
            return new MySqlClient(await dataSource.OpenConnectionAsync(), dataSource);
        }

        // A login with these rights ("SELECT (id) ON t").
        private async Task<IDatabaseClient> LimitedAsync(params string[] grants)
        {
            await _server.ExecAsync(_database, $"CREATE USER '{_login}'@'%' IDENTIFIED BY 'Reader-1-reader'; " + string.Concat(grants.Select(grant => $"GRANT {grant} TO '{_login}'@'%'; ")));
            return await ConnectAsync(_login);
        }

        private async Task<SharedTable> DescribeAsync(string table)
        {
            await using var client = await ConnectAsync();
            return await client.TransferReader.Describe(_database, table);
        }

        private static async Task<List<string?[]>> RowsAsync(ITableTransferSource source, IReadOnlyList<SharedColumn>? columns = null, CancellationToken ct = default)
        {
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(columns ?? source.Table.Columns, ct))
            {
                rows.Add(row);
            }
            return rows;
        }

        private async Task<List<string?[]>> RowsAsync(string table)
        {
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, table);
            return await RowsAsync(source);
        }

        private static string[] Remarks(IEnumerable<TransferRemark> remarks) => [.. remarks.Select(remark => $"{remark.Weight}: {remark.Text}")];

        // Rows 1 to count, in the order of the key.
        private Task MakeRowsAsync(string table, int count, string more = "", string engine = "InnoDB") => ExecAsync($"""
            CREATE TABLE {table} (id int NOT NULL PRIMARY KEY, v varchar(200) NOT NULL{more}) ENGINE = {engine};
            CREATE TABLE digits (d int); INSERT INTO digits VALUES (0),(1),(2),(3),(4),(5),(6),(7),(8),(9);
            INSERT INTO {table} (id, v) SELECT 1 + a.d + 10 * b.d + 100 * c.d + 1000 * d.d + 10000 * e.d + 100000 * f.d AS n, REPEAT('x', 100)
            FROM digits a, digits b, digits c, digits d, digits e, digits f HAVING n <= {count} ORDER BY n;
            DROP TABLE digits;
            """);

        // The settings that a source changes, and whether a transaction is open.
        private async Task<string> SessionAsync(IDatabaseClient client)
        {
            await using var command = new MySqlCommand("SELECT CONCAT_WS('|', @@SESSION.sql_mode, @@SESSION.character_set_results, @@SESSION.wait_timeout, @@SESSION.net_write_timeout, "
                + (IsMariaDb ? "@@SESSION.max_statement_time, @@SESSION.idle_transaction_timeout, @@SESSION.idle_readonly_transaction_timeout, @@SESSION.sql_quote_show_create, @@SESSION.in_transaction)"
                    : "@@SESSION.max_execution_time, (SELECT COUNT(*) FROM information_schema.INNODB_TRX WHERE trx_mysql_thread_id = CONNECTION_ID()))"), ConnectionOf(client));
            return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)!;
        }

        // What the server has sent to the client's session so far.
        private static async Task<long> BytesSentAsync(IDatabaseClient client)
        {
            await using var command = new MySqlCommand("SHOW SESSION STATUS LIKE 'Bytes_sent'", ConnectionOf(client));
            await using var reader = await command.ExecuteReaderAsync();
            await reader.ReadAsync();
            // While a source is open, the session sends its texts as bytes.
            return long.Parse(reader.GetValue(1) is byte[] bytes ? Encoding.ASCII.GetString(bytes) : reader.GetString(1), CultureInfo.InvariantCulture);
        }

        private static MySqlConnection ConnectionOf(IDatabaseClient client) => ((MySqlClient)client).Connection;

        // ---- Types and values ----

        private const string Zoned = "'2026-12-23 13:45:07.125'";

        // Type, shared type, then each value as SQL and in its shared form.
        private static readonly (string Type, string Shared, (string Sql, string? Text)[] Values)[] BothTypes =
        [
            ("tinyint(1)", "Int16", [("1", "1"), ("-128", "-128"), ("127", "127")]),
            ("tinyint unsigned", "Int16", [("0", "0"), ("255", "255")]),
            ("smallint", "Int16", [("-32768", "-32768"), ("32767", "32767")]),
            ("smallint unsigned", "Int32", [("0", "0"), ("65535", "65535")]),
            ("mediumint", "Int32", [("-8388608", "-8388608"), ("8388607", "8388607")]),
            ("mediumint unsigned", "Int32", [("0", "0"), ("16777215", "16777215")]),
            ("int", "Int32", [("-2147483648", "-2147483648"), ("2147483647", "2147483647")]),
            ("int unsigned", "Int64", [("0", "0"), ("4294967295", "4294967295")]),
            ("int(8) zerofill", "Int64", [("42", "42"), ("0", "0")]),
            ("bigint", "Int64", [("-9223372036854775808", "-9223372036854775808"), ("9223372036854775807", "9223372036854775807")]),
            ("bigint unsigned", "Decimal(20,0)", [("0", "0"), ("18446744073709551615", "18446744073709551615")]),
            ("decimal(65,30)", "Decimal(65,30)", [("-99999999999999999999999999999999999.999999999999999999999999999999", "-99999999999999999999999999999999999.999999999999999999999999999999"), ("1.50", "1.5"), ("1e-30", "0.000000000000000000000000000001")]),
            ("decimal(5)", "Decimal(5,0)", [("-99999", "-99999"), ("-0.0", "0")]),
            ("decimal(10,2) unsigned zerofill", "Decimal(10,2)", [("1.5", "1.5"), ("99999999.99", "99999999.99")]),
            ("float", "Float32", [("0.1", "0.1"), ("3.4028234e38", "3.4028235E+38"), ("-1.4e-45", "-1E-45"), ("16777216", "16777216")]),
            ("float(7,3)", "Float32", [("1.234", "1.234"), ("9999.999", "9999.999")]),
            ("double", "Float64", [("0.1e0 + 0.2e0", "0.30000000000000004"), ("1.7976931348623157e308", "1.7976931348623157E+308"), ("-5e-324", "-5E-324"), ("-1.2345678901234568e-300", "-1.2345678901234568E-300")]),
            // The server shows 1.61.
            ("double(20,2)", "Float64", [("1.61", "1.6099999999999999"), ("0.1", "0.1")]),
            ("bit(1)", "Int16", [("0", "0"), ("1", "1")]),
            ("bit(16)", "Int32", [("65535", "65535")]),
            ("bit(32)", "Int64", [("4294967295", "4294967295")]),
            ("bit(64)", "Decimal(20,0)", [("5", "5"), ("18446744073709551615", "18446744073709551615")]),
            ("year", "Int16", [("0", "0"), ("1901", "1901"), ("2155", "2155")]),
            ("date", "Date", [("'0001-01-01'", "0001-01-01"), ("'2024-02-29'", "2024-02-29"), ("'9999-12-31'", "9999-12-31")]),
            ("datetime", "DateTime(0)", [("'0001-01-01'", "0001-01-01 00:00:00"), ("'9999-12-31 23:59:59'", "9999-12-31 23:59:59")]),
            ("datetime(6)", "DateTime(6)", [("'9999-12-31 23:59:59.999999'", "9999-12-31 23:59:59.999999"), ("'2026-12-23 13:45:07.500'", "2026-12-23 13:45:07.5")]),
            ("timestamp NULL", "Instant(0)", [("'1970-01-01 00:00:01'", "1970-01-01 00:00:01+00:00"), ("'2038-01-19 03:14:07'", "2038-01-19 03:14:07+00:00")]),
            ("timestamp(6) NULL", "Instant(6)", [("'2001-09-09 01:46:40.000001'", "2001-09-09 01:46:40.000001+00:00"), ("'2038-01-19 03:14:07.999999'", "2038-01-19 03:14:07.999999+00:00")]),
            ("timestamp(3) NULL", "Instant(3)", [(Zoned, "2026-12-23 13:45:07.125+00:00")]),
            ("time", "Time(0)", [("'00:00:00'", "00:00:00"), ("'23:59:59'", "23:59:59")]),
            ("time(6)", "Time(6)", [("'00:00:00.000001'", "00:00:00.000001"), ("'23:59:59.999999'", "23:59:59.999999")]),
            ("char(4)", "Text(4)", [("'ab  '", "ab"), ("''", ""), ("'😀😀😀😀'", "😀😀😀😀")]),
            ("varchar(5)", "Text(5)", [("'a   '", "a   "), ("'漢漢漢漢漢'", "漢漢漢漢漢"), ("CONCAT('a', CHAR(9), CHAR(10), CHAR(0))", "a\t\n\0")]),
            ("varchar(0)", "Text(0)", [("''", "")]),
            ("tinytext", "Text(255)", [("REPEAT('x', 255)", new string('x', 255))]),
            ("text", "Text", [("REPEAT('ü', 5000)", new string('ü', 5000))]),
            ("mediumtext", "Text", [("REPEAT('漢', 100000)", new string('漢', 100000))]),
            ("longtext", "Text", [("'?�'", "?�")]),
            ("varchar(9) character set utf8mb3", "Text(9)", [("'é漢?'", "é漢?")]),
            ("varchar(9) character set ucs2", "Text(9)", [("'é漢'", "é漢")]),
            ("varchar(9) character set utf16", "Text(9)", [("'é漢😀'", "é漢😀")]),
            ("varchar(9) character set utf16le", "Text(9)", [("'é漢😀'", "é漢😀")]),
            ("varchar(9) character set utf32", "Text(9)", [("'é漢😀'", "é漢😀")]),
            ("varchar(9) character set latin1", "Text(9)", [("'é€?'", "é€?"), ("X'81'", "\u0081")]),
            ("varchar(9) character set ascii", "Text(9)", [("'a?'", "a?")]),
            ("varchar(9) character set sjis", "Text(9)", [("'?漢字ｱ'", "?漢字ｱ"), ("''", "")]),
            // Two codes for the same character: both are read, although only one of them is written back.
            ("varchar(9) character set cp932", "Text(9)", [("X'81E0'", "≒"), ("X'8790'", "≒")]),
            ("text character set gbk", "Text", [("REPEAT('中?', 5000)", string.Concat(Enumerable.Repeat("中?", 5000)))]),
            ("char(3) character set big5", "Text(3)", [("'中'", "中")]),
            ("binary(4)", "Binary(4)", [("'ab'", "61620000"), ("X'00FF0A20'", "00FF0A20")]),
            ("varbinary(4)", "Binary(4)", [("X'00FF'", "00FF"), ("''", "")]),
            ("char(2) character set binary", "Binary(2)", [("X'FF20'", "FF20")]),
            ("tinyblob", "Binary(255)", [("X'EDA0BD'", "EDA0BD")]),
            ("blob", "Binary", [("REPEAT(X'AB', 9000)", string.Concat(Enumerable.Repeat("AB", 9000)))]),
            ("mediumblob", "Binary", [("X'01'", "01")]),
            ("longblob", "Binary", [("X'02'", "02")]),
            ("enum('small','é漢','it''s')", "Text(5)", [("'it''s'", "it's"), ("2", "é漢"), ("0", "")]),
            ("enum('a','é') character set latin1", "Text(1)", [("'é'", "é")]),
            ("set('a','b','漢')", "Text(5)", [("'a,漢'", "a,漢"), ("''", "")]),
            ("json", "Json", [("""'{"a": 1.5, "é": [null, "\\u00e9😀"]}'""", null), ("'[]'", "[]"), ("'null'", "null")]),
            ("point", "Text", [("ST_GeomFromText('POINT(1.5 -2)')", "POINT(1.5 -2)")]),
            ("geometry", "Text", [("ST_GeomFromText('GEOMETRYCOLLECTION(POINT(1 1),LINESTRING(0 0,1e300 1))')", null)])
        ];

        private static readonly (string Type, string Shared, (string Sql, string? Text)[] Values)[] MariaDbTypes =
        [
            ("uuid", "Uuid", [("'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "6f9619ff-8b86-d011-b42d-00c04fc964ff"), ("'00000000-0000-0000-0000-000000000000'", "00000000-0000-0000-0000-000000000000")]),
            ("inet4", "Text(15)", [("'255.255.255.255'", "255.255.255.255"), ("'0.0.0.0'", "0.0.0.0")]),
            ("inet6", "Text(39)", [("'2001:db8:1111:2222:3333:4444:5555:6666'", "2001:db8:1111:2222:3333:4444:5555:6666"), ("'::'", "::"), ("'::ffff:192.168.0.1'", "::ffff:192.168.0.1")]),
            ("vector(3)", "Text", [("VEC_FromText('[1.5,-2,0.1]')", "[1.5,-2,0.1]"), ("VEC_FromText('[1e18,1.5e-30,0]')", "[1E+18,1.5E-30,0]")]),
            ("varchar(100) compressed", "Text(100)", [("'packed'", "packed")]),
            ("longtext compressed", "Text", [("REPEAT('packed', 100)", string.Concat(Enumerable.Repeat("packed", 100)))]),
            ("timestamp(6) NULL", "Instant(6)", [("'2106-02-07 06:28:15.999999'", "2106-02-07 06:28:15.999999+00:00")])
        ];

        private static readonly (string Type, string Shared, (string Sql, string? Text)[] Values)[] MySqlTypes =
        [
            ("double", "Float64", [("-0e0", "-0")]),
            ("json", "Json", [("""'{"b":1.0,"a":[1e100,18446744073709551615]}'""", """{"a": [1e100, 18446744073709551615], "b": 1.0}""")]),
            ("varchar(9) character set gb18030", "Text(9)", [("'中😀€'", "中😀€"), ("'�'", "�")])
        ];

        [Fact]
        public async Task Every_type_arrives_in_its_shared_form()
        {
            var types = BothTypes.Concat(IsMariaDb ? MariaDbTypes : MySqlTypes).ToList();
            var rows = types.Max(type => type.Values.Length);
            // The session's zone is another one than UTC, in which ExecAsync writes: a timestamp has to come as the same moment.
            await using var zone = await _server.WithGlobalAsync("time_zone", "+05:30");
            for (var part = 0; part < types.Count; part += 20)
            {
                var some = types.Skip(part).Take(20).ToList();
                await ExecAsync($"CREATE TABLE types{part} (id int PRIMARY KEY, {string.Join(", ", some.Select((type, i) => $"c{i} {type.Type}"))})");
                for (var row = 0; row <= rows; row++)
                {
                    await ExecAsync($"INSERT INTO types{part} VALUES ({row}, {string.Join(", ", some.Select(type => row < type.Values.Length ? type.Values[row].Sql : "NULL"))})");
                }

                await using var client = await ConnectAsync();
                await using var source = await client.TransferReader.Open(_database, $"types{part}");
                var read = await RowsAsync(source);

                Assert.Equal(["Int32", .. some.Select(type => type.Shared)], source.Table.Columns.Select(column => column.Type.ToString()));
                Assert.Equal(rows + 1, read.Count);
                for (var row = 0; row <= rows; row++)
                {
                    for (var i = 0; i < some.Count; i++)
                    {
                        var value = read[row][i + 1];
                        var expected = row < some[i].Values.Length ? some[i].Values[row] : ("NULL", null);
                        if (expected is ("NULL", _))
                        {
                            Assert.Null(value);
                            continue;
                        }
                        Assert.True(value is not null && (expected.Item2 ?? value) == value, $"{some[i].Type}, {expected.Item1}: {value ?? "NULL"}");
                        // What every writing half may count on.
                        Assert.Equal((value, null), SharedValue.Read(source.Table.Columns[i + 1].Type, value!));
                    }
                }
            }
        }

        public static TheoryData<string, string, string, string> Refused => new()
        {
            { "date", "'0000-00-00'", "it isn't a date from 0001-01-01 to 9999-12-31", "0000-00-00" },
            { "date", "'2024-00-10'", "it isn't a date from 0001-01-01 to 9999-12-31", "2024-00-10" },
            { "datetime", "'0000-00-00'", "it isn't a date and time in the years 0001 to 9999", "0000-00-00 00:00:00" },
            { "datetime(3)", "'2024-02-31 10:00:00.5'", "it isn't a date and time in the years 0001 to 9999", "2024-02-31 10:00:00.500" },
            { "timestamp NULL", "'0000-00-00'", "it isn't a moment", "0000-00-00 00:00:00" },
            { "time", "'-00:00:01'", "it isn't a time from 00:00:00 to 23:59:59.9999999", "-00:00:01" },
            { "time", "'24:00:00'", "it isn't a time from 00:00:00 to 23:59:59.9999999", "24:00:00" },
            { "time(6)", "'838:59:59'", "it isn't a time from 00:00:00 to 23:59:59.9999999", "838:59:59.000000" },
            // No character of the set, and characters that the server can't convert: it would put a "?" or nothing in their place.
            { "varchar(9) character set gbk", "CONCAT('a?', X'A140', 'b')", "it has bytes that are no character of its character set", "a??b" },
            { "text character set sjis", "X'EB40'", "it has bytes that are no character of its character set", "?" },
            { "varchar(9) character set tis620", "X'DB'", "it has bytes that are no character of its character set", "�" },
            { "varchar(9) character set cp1250", "X'81'", "it has bytes that are no character of its character set", "?" }
        };

        // The user learns the row's key and the value, the log only the row's number.
        [Theory]
        [MemberData(nameof(Refused))]
        public async Task A_value_without_a_shared_form_stops_the_copy(string type, string sql, string problem, string shown)
        {
            // The mode that lets a date like 2024-02-31 in.
            await _server.ExecAsync(_database, $"SET SESSION sql_mode = 'ALLOW_INVALID_DATES'; CREATE TABLE t (v {type}, id int PRIMARY KEY); INSERT INTO t VALUES (NULL, 1), ({sql}, 42);");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            Assert.NotNull(source.Table.Columns[0].StopsIf);

            var refused = await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync(source));

            Assert.Equal((2L, "v"), (refused.Row, refused.Column));
            Assert.Equal($"Row 2, column v: {problem}.", refused.Message);
            Assert.Equal($"The row with id = 42, column v: {problem}. The value is \"{shown}\".", refused.MessageWithValue);
        }

        // What other programs write for an empty point, say. ST_AsText is NULL for it on MySQL, and has other numbers on MariaDB.
        [Theory]
        [InlineData("point NOT NULL", "0101000000000000000000F87F000000000000F87F", false)]
        [InlineData("point", "0101000000000000000000F07F0000000000005940", false)]
        [InlineData("geometry", "01020000000200000000000000000000000000000000000000000000000000F03F000000000000F87F", false)]
        [InlineData("geometry", "0107000000010000000101000000000000000000F87F000000000000F87F", false)]
        // Only MariaDB stores these.
        [InlineData("geometry", "010300000000000000", true)]
        [InlineData("geometry", "010200000000000000", true)]
        public async Task A_geometry_whose_text_would_not_say_it_stops_the_copy(string type, string bytes, bool isEmpty)
        {
            if (isEmpty && !IsMariaDb)
            {
                return;
            }
            await ExecAsync($"CREATE TABLE t (id int PRIMARY KEY, v {type}); INSERT INTO t VALUES (1, ST_GeomFromText('POINT(1 2)')), (42, X'00000000{bytes}')");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            Assert.StartsWith("a geometry has a coordinate that is no number (NaN or infinity)", source.Table.Columns[1].StopsIf);

            var refused = await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync(source));

            // Without the value: the server's text for it is wrong.
            Assert.Equal($"The row with id = 42, column v: {(isEmpty ? "it has a part without points, or its bytes are no whole geometry" : "it has a coordinate that is no number (NaN or infinity)")}.",
                refused.MessageWithValue);
        }

        // The checks of a geometry leave these alone, NULL too.
        [Fact]
        public async Task Other_geometries_arrive()
        {
            await ExecAsync("""
                CREATE TABLE t (id int AUTO_INCREMENT PRIMARY KEY, v geometry);
                INSERT INTO t (v) VALUES (ST_GeomFromText('POLYGON((0 0,1e300 0,1e300 1e300,0 0),(1 1,2 1,2 2,1 1))')), (ST_GeomFromText('POINT(10.5 120.25)', 4326)), (NULL),
                    (ST_GeomFromText('GEOMETRYCOLLECTION EMPTY')), (ST_GeomFromText('MULTIPOLYGON(((0 0,1 0,1 1,0 0)),((5 5,6 5,6 6,5 5)))')),
                    (ST_GeomFromText('MULTILINESTRING((0 0,1 1),(2 2,3 3))')), (X'0F27000001010000000000000000000000000000000000F03F');
                """);

            Assert.Equal(["POLYGON((0 0,1e300 0,1e300 1e300,0 0),(1 1,2 1,2 2,1 1))", "POINT(10.5 120.25)", null, "GEOMETRYCOLLECTION EMPTY",
                "MULTIPOLYGON(((0 0,1 0,1 1,0 0)),((5 5,6 5,6 6,5 5)))", "MULTILINESTRING((0 0,1 1),(2 2,3 3))", "POINT(0 1)"], (await RowsAsync("t")).Select(row => row[1]));
        }

        // A half surrogate pair, which MariaDB stores in utf8mb3 and both store in ucs2. MySQL refuses it in utf8mb3.
        [Theory]
        [InlineData("utf8mb3")]
        [InlineData("ucs2")]
        public async Task Half_of_a_character_stops_the_copy(string set)
        {
            if (set == "utf8mb3" && !IsMariaDb)
            {
                return;
            }
            await ExecAsync($"CREATE TABLE t (id int PRIMARY KEY, v varchar(9) character set {set}); INSERT INTO t VALUES (1, CONCAT('a', CONVERT(_ucs2 X'D83D' USING {set})))");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");

            Assert.Equal("a text has half of a character (a surrogate without its pair)", source.Table.Columns[1].StopsIf);
            var refused = await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync(source));
            Assert.Equal("Row 1, column v: it has bytes that are no character of its character set.", refused.Message);
        }

        [Fact]
        public async Task A_json_that_only_the_server_takes_stops_the_copy()
        {
            if (!IsMariaDb)
            {
                return;
            }
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, v json); INSERT INTO t VALUES (1, '[1.]')");

            Assert.Equal("Row 1, column v: it isn't valid JSON.", (await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync("t"))).Message);
        }

        // ---- The columns asked for ----

        [Fact]
        public async Task Only_the_columns_asked_for_are_read_and_in_that_order()
        {
            await ExecAsync("CREATE TABLE t (a int, b varchar(5) character set gbk, c text, d varchar(5) character set sjis); INSERT INTO t VALUES (1, 'b', 'c', 'd')");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            var columns = source.Table.Columns;

            Assert.Equal([["d", "c", "1", "b"]], await RowsAsync(source, [columns[3], columns[2], columns[0], columns[1]]));
        }

        [Fact]
        public async Task The_rows_are_read_once_and_only_of_the_tables_columns()
        {
            await ExecAsync("CREATE TABLE t (a int)");
            await using var client = await ConnectAsync();
            var other = (await client.TransferReader.Describe(_database, "t")).Columns;
            await using var source = await client.TransferReader.Open(_database, "t");

            Assert.Throws<ArgumentException>(() => source.ReadRows([]));
            Assert.Throws<ArgumentException>(() => source.ReadRows(other));
            Assert.Empty(await RowsAsync(source));
            Assert.Throws<InvalidOperationException>(() => source.ReadRows(source.Table.Columns));
        }

        [Fact]
        public async Task Names_with_quotes_are_names()
        {
            await ExecAsync("CREATE TABLE `a``b'c\"\\\\ d` (`x``y'` int, `é \\\\` int); INSERT INTO `a``b'c\"\\\\ d` VALUES (1, 2)");
            var name = (await _server.RowsAsync(_database, "SHOW TABLES")).Single();
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, name);

            Assert.Equal([["1", "2"]], await RowsAsync(source));
            Assert.Equal("x`y'", source.Table.Columns[0].Name);
        }

        // ---- Long rows ----

        // More than max_allowed_packet, which limits what a function gives, and not what a column does.
        [Fact]
        public async Task Values_longer_than_a_packet_arrive_whole()
        {
            await ExecAsync("""
                CREATE TABLE t (id int PRIMARY KEY, a longtext, b longblob, c longtext character set latin1, d longtext character set gbk, e geometry);
                INSERT INTO t VALUES (1, REPEAT('é', 1500000), REPEAT(X'AB', 1500000), REPEAT('é', 1500000), REPEAT('中', 1500000),
                    ST_GeomFromText(CONCAT('LINESTRING(', REPEAT('1.123456789012345 1.123456789012345,', 40000), '1 1)')));
                """);
            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", "1048576");

            var row = Assert.Single(await RowsAsync("t"));

            Assert.Equal([1, 1500000, 3000000, 1500000, 1500000, 1440015], row.Select(value => value!.Length));
        }

        [Fact]
        public async Task A_json_longer_than_a_packet_is_not_an_empty_text()
        {
            if (IsMariaDb)
            {
                return;
            }
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, v json); INSERT INTO t VALUES (1, '1'), (2, CONCAT('[', REPEAT('1,', 1000000), '1]'))");
            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", "1048576");

            var refused = await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync("t"));

            Assert.Equal("Row 2 is too long: the text of the json in column v has more bytes than the source server's max_allowed_packet.", refused.Message);
        }

        // What a function can't give because of max_allowed_packet stops the copy, and never arrives as NULL or for another reason.
        [Fact]
        public async Task A_value_that_a_function_cannot_give_is_not_NULL()
        {
            await ExecAsync($"CREATE TABLE t (id int PRIMARY KEY, v longtext character set ascii); INSERT INTO t VALUES (1, 'a?'), (2, REPEAT('?', 600000)){(IsMariaDb
                ? "; CREATE TABLE u (id int PRIMARY KEY, v vector(1536) NOT NULL); INSERT INTO u VALUES (1, REPEAT(X'0000803F', 1536))" : "")}");
            await using (await _server.WithGlobalAsync("max_allowed_packet", "1048576"))
            {
                Assert.Equal("Row 2, column v: the server can't check whether all its characters can be converted, because it is longer than the server's max_allowed_packet.",
                    (await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync("t"))).Message);
            }
            if (IsMariaDb)
            {
                await using var packet = await _server.WithGlobalAsync("max_allowed_packet", "8192");
                Assert.Equal("Row 1, column v: the server gives no text for it, as it does when the text would be longer than its max_allowed_packet.",
                    (await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync("u"))).Message);
            }
        }

        // MariaDB's sql_mode in which '' is NULL for a function.
        [Fact]
        public async Task An_empty_text_is_no_lost_character()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, v varchar(9) character set sjis, w varchar(9) character set latin1); INSERT INTO t VALUES (1, '', ''), (2, NULL, NULL)");
            await using var mode = await _server.WithGlobalAsync("sql_mode", IsMariaDb ? "ORACLE" : "ANSI");

            Assert.Equal([["1", "", ""], ["2", null, null]], await RowsAsync("t"));
        }

        // a and b together. In bytes the row that is allowed is the longer one of the two.
        [Theory]
        [InlineData("longtext", "é", 33554432, 0, true)]
        [InlineData("longtext", "é", 33554432, 1, false)]
        [InlineData("longblob", "x", 16777216, 0, true)]
        [InlineData("longblob", "x", 16777216, 1, false)]
        [InlineData("longblob", "x", 120000000, 120000000, false)]
        public async Task A_row_that_is_too_long_stops_the_copy(string type, string one, int a, int b, bool fits)
        {
            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", "134217728");
            await ExecAsync($"CREATE TABLE t (a {type}, b {type}); INSERT INTO t VALUES (REPEAT('{one}', {a}), ''); UPDATE t SET b = REPEAT('{one}', {b})");
            if (fits)
            {
                Assert.Equal(MaxChars, Assert.Single(await RowsAsync("t"))[0]!.Length);
                return;
            }
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            var refused = await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync(source));

            Assert.Equal("Row 1 is too long: as text it has more than 33,554,432 characters, the most that a copy to another database type takes in a row (binary data has two a byte).", refused.Message);
            if (a > MaxChars)
            {
                // Such a row doesn't come at all.
                Assert.InRange(await BytesSentAsync(client), 1, 1_000_000);
            }
        }

        private const int MaxChars = 33554432;

        // ---- The description ----

        [Fact]
        public async Task The_catalog_is_read_as_it_is()
        {
            await ExecAsync("""
                CREATE TABLE parts (
                    a varchar(10) NOT NULL, id bigint unsigned NOT NULL AUTO_INCREMENT, k int NOT NULL, u int UNIQUE, twice int AS (k * 2) VIRTUAL, thrice int AS (k * 3) STORED,
                    hidden int INVISIBLE, z int(5) zerofill, f float(7,3), c char(3), g geometry, b text character set cp932,
                    PRIMARY KEY (k, a(5)), KEY (id));
                INSERT INTO parts (a, k) VALUES ('x', 7); ANALYZE TABLE parts;
                """);

            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "parts");
            var table = source.Table;

            Assert.Equal((_database, "parts", 1L), (table.Schema, table.Name, table.EstimatedRows));
            Assert.Empty(table.Remarks);
            Assert.Empty(table.LeftOut);
            Assert.Equal(["k", "a"], table.Key.Select(column => column.Name));
            Assert.Equal(["a", "id", "k"], table.Columns.Where(column => !column.IsNullable).Select(column => column.Name));
            Assert.Equal(["id"], table.Columns.Where(column => column.IsNumbered).Select(column => column.Name));
            Assert.Equal(["g"], table.Columns.Where(column => column.IsAsText).Select(column => column.Name));
            Assert.Equal(IsMariaDb ? "bigint(20) unsigned" : "bigint unsigned", table.Columns[1].SourceType);
            Assert.Equal(["Fact: The column is invisible in the source: SELECT * doesn't show it."], Remarks(table.Columns[6].Remarks));
            Assert.Equal(["Fact: The zeros that the server shows in front of a number (zerofill) aren't copied."], Remarks(table.Columns[7].Remarks));
            Assert.Equal(["Fact: The server shows this number rounded to 3 digits after the point. The stored number is copied, which can have more."], Remarks(table.Columns[8].Remarks));
            Assert.Equal(["Fact: The blanks that fill up a char are left out."], Remarks(table.Columns[9].Remarks));
            Assert.Equal("Loss: The number of the coordinate system (SRID) isn't in the text.", Remarks(table.Columns[10].Remarks)[0]);
            Assert.Equal("a text has bytes that are no character of its character set", table.Columns[11].StopsIf);
            Assert.Equal([["x", "1", "7", null, "14", "21", null, null, null, null, null, null]], await RowsAsync(source));
        }

        // A unique key without NULL looks like a primary key to clients: COLUMN_KEY says PRI.
        [Fact]
        public async Task Only_the_primary_key_is_the_key()
        {
            await ExecAsync("CREATE TABLE t (id int NOT NULL, UNIQUE KEY `PRIMARY KEY` (id))");

            Assert.Empty((await DescribeAsync("t")).Key);
        }

        // Names that differ only in case or accents are the same to MariaDB's catalog, when it compares them as texts.
        [Fact]
        public async Task A_table_with_almost_the_same_name_is_another_one()
        {
            await ExecAsync("""
                CREATE TABLE users (id int PRIMARY KEY, a int); CREATE TABLE Users (id int, a int, b int, PRIMARY KEY (a));
                CREATE TABLE cafe (id int PRIMARY KEY, a int); CREATE TABLE `café` (id int, a int, PRIMARY KEY (a));
                CREATE TABLE items (id int PRIMARY KEY, a int); CREATE TABLE Items (id int PRIMARY KEY, a int);
                CREATE TABLE names (e int, `é` int PRIMARY KEY);
                """);

            foreach (var (name, key, columns) in new[] { ("users", "id", "id,a"), ("Users", "a", "id,a,b"), ("cafe", "id", "id,a"), ("café", "a", "id,a"), ("items", "id", "id,a"), ("names", "é", "e,é") })
            {
                var table = await DescribeAsync(name);
                Assert.Equal((name, key, columns), (table.Name, string.Join(',', table.Key.Select(column => column.Name)), string.Join(',', table.Columns.Select(column => column.Name))));
            }
        }

        [Fact]
        public async Task What_is_no_table_is_not_found()
        {
            await ExecAsync("CREATE TABLE t (id int); CREATE VIEW v AS SELECT * FROM t;" + (IsMariaDb ? "CREATE SEQUENCE s;" : ""));
            await using var client = await ConnectAsync();

            foreach (var name in new[] { "missing", "v", "s", "T'x" })
            {
                var missing = await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.TransferReader.Open(_database, name));
                Assert.Equal($"Table {_database}.{name} was not found.", missing.Message);
            }
            await Assert.ThrowsAsync<InvalidScriptException>(() => client.TransferReader.Describe("mysql", "user"));
            // And the session goes on.
            Assert.Single((await client.TransferReader.Describe(_database, "t")).Columns);
        }

        [Fact]
        public async Task Special_tables()
        {
            await ExecAsync("""
                CREATE TABLE parted (id int PRIMARY KEY) PARTITION BY HASH (id) PARTITIONS 3; INSERT INTO parted VALUES (1), (2), (3);
                CREATE TABLE slow (id int) ENGINE = MyISAM; CREATE TABLE memory (id int) ENGINE = MEMORY; CREATE TABLE lines_ (id int NOT NULL) ENGINE = CSV;
                CREATE TABLE merged (id int) ENGINE = MERGE UNION = (slow);
                """);
            Assert.Empty((await DescribeAsync("parted")).Remarks);
            Assert.Equal(3, (await RowsAsync("parted")).Count);
            foreach (var (table, engine) in new[] { ("slow", "MyISAM"), ("memory", "MEMORY"), ("lines_", "CSV") })
            {
                Assert.Equal([$"Fact: While the rows are read, others can't change them: the storage engine {engine} locks the table."], Remarks((await DescribeAsync(table)).Remarks));
            }
            Assert.StartsWith("Loss: The app doesn't know whether the storage engine MRG_MyISAM keeps others", Assert.Single(Remarks((await DescribeAsync("merged")).Remarks)), StringComparison.OrdinalIgnoreCase);
            if (!IsMariaDb)
            {
                return;
            }

            await ExecAsync("""
                CREATE SEQUENCE numbers INCREMENT BY 5;
                CREATE TABLE history (id int PRIMARY KEY, v int, made timestamp(6) GENERATED ALWAYS AS ROW START, gone timestamp(6) GENERATED ALWAYS AS ROW END, PERIOD FOR SYSTEM_TIME (made, gone)) WITH SYSTEM VERSIONING;
                INSERT INTO history (id, v) VALUES (1, 1); UPDATE history SET v = 2;
                CREATE TABLE periods (id int, d1 date, d2 date, PERIOD FOR p (d1, d2), PRIMARY KEY (id, p WITHOUT OVERLAPS));
                CREATE TABLE numbered (a bigint DEFAULT nextval(numbers), b int DEFAULT (nextval(numbers) + 1), c varchar(9) DEFAULT nextval(numbers));
                CREATE TABLE aria (id int) ENGINE = Aria;
                """);
            var history = await DescribeAsync("history");
            Assert.Equal(["Loss: Only the table's current rows are copied, not their history."], Remarks(history.Remarks));
            Assert.Equal(["id", "v", "made", "gone"], history.Columns.Select(column => column.Name));
            Assert.Equal("2", Assert.Single(await RowsAsync("history"))[1]);
            Assert.Equal(["Loss: The primary key also keeps periods from overlapping (WITHOUT OVERLAPS), which isn't copied."], Remarks((await DescribeAsync("periods")).Remarks));
            Assert.Equal(["id", "d2", "d1"], (await DescribeAsync("periods")).Key.Select(column => column.Name));
            var numbered = await DescribeAsync("numbered");
            Assert.Equal([true, false, false], numbered.Columns.Select(column => column.IsNumbered));
            Assert.Equal(["Loss: The source numbers this column with a sequence. Its steps and limits aren't copied."], Remarks(numbered.Columns[0].Remarks));
            Assert.Equal(["Loss: The source numbers this column, which isn't copied for varchar."], Remarks(numbered.Columns[2].Remarks));
            Assert.StartsWith("Fact: While the rows are read", Assert.Single(Remarks((await DescribeAsync("aria")).Remarks)));
        }

        // ---- Rights ----

        [Fact]
        public async Task Columns_that_may_not_be_read_are_left_out()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, secret int, v int, last int); INSERT INTO t VALUES (1, 2, 3, 4)");
            await using var client = await LimitedAsync("SELECT (id, v), INSERT (secret) ON t");
            await using var source = await client.TransferReader.Open(_database, "t");

            Assert.Equal([["1", "3"]], await RowsAsync(source));
            var secret = Assert.Single(source.Table.LeftOut);
            Assert.Equal(("secret", "you aren't allowed to read it", false), (secret.Name, secret.Reason, secret.IsInKey));
            // The server doesn't show "last" at all.
            Assert.Equal(["Loss: You have rights to single columns of this table only. If it has more columns, the server doesn't show them, and they aren't copied."], Remarks(source.Table.Remarks));
            Assert.Equal(["id"], source.Table.Key.Select(column => column.Name));
        }

        // A right to the table that isn't one to read it: the definition has the column that the catalog hides.
        [Theory]
        [InlineData("DELETE ON t")]
        [InlineData("DROP ON t")]
        [InlineData("ALTER ON t")]
        [InlineData("TRIGGER ON t")]
        [InlineData("DELETE ON *")]
        public async Task A_column_that_the_catalog_hides_is_left_out_with_a_reason(string right)
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, secret decimal(5,2) unsigned, last json); INSERT INTO t VALUES (1, 2, '3')");
            await using var client = await LimitedAsync("SELECT (id) ON t", right);
            await using var source = await client.TransferReader.Open(_database, "t");

            Assert.Equal([["1"]], await RowsAsync(source));
            Assert.Equal([new LeftOutColumn("secret", "decimal(5,2) unsigned", "you aren't allowed to read it", false), new LeftOutColumn("last", "json", "you aren't allowed to read it", false)],
                source.Table.LeftOut);
            Assert.Equal(["id"], source.Table.Key.Select(column => column.Name));
            Assert.Empty(source.Table.Remarks);
        }

        // The rest of a key would be another key.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_key_with_a_hidden_column_is_no_key(bool hasTableRight)
        {
            await ExecAsync("CREATE TABLE t (a int, secret int, v int, PRIMARY KEY (a, secret))");
            await using var client = await LimitedAsync(hasTableRight ? ["SELECT (a, v) ON t", "DELETE ON t"] : ["SELECT (a, v) ON t"]);

            var table = await client.TransferReader.Describe(_database, "t");

            Assert.Equal(["a", "v"], table.Columns.Select(column => column.Name));
            Assert.Empty(table.Key);
            if (hasTableRight || !IsMariaDb)
            {
                Assert.Equal([new LeftOutColumn("secret", hasTableRight ? IsMariaDb ? "int(11)" : "int" : "unknown", "you aren't allowed to read it", true)], table.LeftOut);
            }
            else
            {
                Assert.Contains("Loss: The server doesn't tell you whether the table has a primary key, so none is copied.", Remarks(table.Remarks));
            }
        }

        // MariaDB shows the check of a json column in information_schema only to who may do more.
        [Fact]
        public async Task A_right_to_the_table_is_enough_for_everything()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, v json); INSERT INTO t VALUES (1, '{}')");
            await using var quotes = await _server.WithGlobalAsync("sql_quote_show_create", "0");
            await using var client = await LimitedAsync("SELECT ON t");
            await using var source = await client.TransferReader.Open(_database, "t");

            Assert.Empty(source.Table.Remarks);
            Assert.Equal("Json", source.Table.Columns[1].Type.ToString());
            Assert.Equal("json", source.Table.Columns[1].SourceType);
            Assert.Equal([["1", "{}"]], await RowsAsync(source));
        }

        [Fact]
        public async Task A_table_that_may_not_be_read_blocks_the_copy()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY); CREATE TABLE other (id int)");
            await using var client = await LimitedAsync("INSERT ON t");

            var table = await client.TransferReader.Describe(_database, "t");

            Assert.Equal(["Blocks: You aren't allowed to read this table."], Remarks(table.Remarks));
            Assert.Empty(table.Columns);
            Assert.True(Assert.Single(table.LeftOut).IsInKey);
            // Without any right the server doesn't show it.
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.TransferReader.Describe(_database, "other"));
        }

        // ---- One consistent picture ----

        [Fact]
        public async Task Rows_changed_meanwhile_are_not_seen_and_nobody_waits()
        {
            await MakeRowsAsync("t", 300000);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            var rows = 0;
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                if (++rows == 1)
                {
                    await ExecAsync("SET SESSION innodb_lock_wait_timeout = 3; UPDATE t SET v = 'changed'; DELETE FROM t WHERE id > 299000; INSERT INTO t VALUES (400000, 'new')");
                }
                Assert.Equal(new string('x', 100), row[1]);
            }

            Assert.Equal(300000, rows);
        }

        // Between Open and the first row, and while the rows come.
        [Theory]
        [InlineData("TRUNCATE TABLE t", false)]
        [InlineData("ALTER TABLE t ADD more int", false)]
        [InlineData("RENAME TABLE t TO u", false)]
        [InlineData("DROP TABLE t", false)]
        [InlineData("ALTER TABLE t MODIFY v varbinary(200)", true)]
        [InlineData("TRUNCATE TABLE t", true)]
        public async Task Who_changes_the_table_waits_for_the_copy(string change, bool whileReading)
        {
            await MakeRowsAsync("t", 100000);
            await using var client = await ConnectAsync();
            Task changing = Task.CompletedTask;
            await using (var source = await client.TransferReader.Open(_database, "t"))
            {
                async Task ChangeAsync()
                {
                    changing = ExecAsync(change);
                    await Task.Delay(1000);
                }
                if (!whileReading)
                {
                    await ChangeAsync();
                }
                var rows = 0;
                await foreach (var row in source.ReadRows(source.Table.Columns))
                {
                    if (++rows == 1 && whileReading)
                    {
                        await ChangeAsync();
                    }
                    Assert.Equal(new string('x', 100), row[1]);
                }
                Assert.Equal(100000, rows);
                Assert.False(changing.IsCompleted);
            }
            await changing.WaitAsync(TimeSpan.FromSeconds(30));
        }

        [Fact]
        public async Task Rows_that_nobody_has_saved_are_not_read()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1)");
            await using var level = await _server.WithGlobalAsync(IsMariaDb ? "tx_isolation" : "transaction_isolation", "READ-UNCOMMITTED");
            await using var other = _server.Root(_database);
            await other.OpenAsync();
            await using var transaction = await other.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
            await new MySqlCommand("INSERT INTO t VALUES (2)", other, transaction).ExecuteNonQueryAsync();

            Assert.Equal([["1"]], await RowsAsync("t"));
        }

        // ---- The session ----

        [Fact]
        public async Task The_session_is_left_as_it_was()
        {
            await ExecAsync("CREATE TABLE t (id int, c char(3)); INSERT INTO t VALUES (1, 'a')");
            await using var client = await ConnectAsync();
            await new MySqlCommand("SET SESSION sql_mode = 'PAD_CHAR_TO_FULL_LENGTH,ANSI_QUOTES', net_write_timeout = 77, wait_timeout = 78", ConnectionOf(client)).ExecuteNonQueryAsync();
            var before = await SessionAsync(client);
            Assert.StartsWith("ANSI_QUOTES,PAD_CHAR_TO_FULL_LENGTH|utf8mb4|78|77|", before);
            Assert.EndsWith("|0", before);

            await client.TransferReader.Describe(_database, "t");
            Assert.Equal(before, await SessionAsync(client));
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.TransferReader.Open(_database, "missing"));
            Assert.Equal(before, await SessionAsync(client));
            await using (var source = await client.TransferReader.Open(_database, "t"))
            {
                // Without the blanks, although the session's mode would add them.
                Assert.Equal([["1", "a"]], await RowsAsync(source));
            }
            Assert.Equal(before, await SessionAsync(client));
        }

        // The servers settle such a subtraction in the mode of the session that opens the table, and keep the opened table.
        [Fact]
        public async Task A_virtual_column_has_the_value_that_others_see()
        {
            await using var mode = await _server.WithGlobalAsync("sql_mode", "NO_UNSIGNED_SUBTRACTION");
            await _server.ExecAsync(_database, "CREATE TABLE t (a int unsigned, b bigint AS (a - 5) VIRTUAL); INSERT INTO t (a) VALUES (1); FLUSH TABLES");

            Assert.Equal([["1", "-4"]], await RowsAsync("t"));
        }

        // A server that ends what takes long, or what waits.
        [Fact]
        public async Task The_servers_time_limits_do_not_end_a_copy()
        {
            await MakeRowsAsync("t", 300000);
            await using var idle = await _server.WithGlobalAsync("wait_timeout", "1");
            await using var write = await _server.WithGlobalAsync("net_write_timeout", "1");
            await using var statement = await _server.WithGlobalAsync(IsMariaDb ? "max_statement_time" : "max_execution_time", IsMariaDb ? "1" : "1000");
            await using var transaction = IsMariaDb ? await _server.WithGlobalAsync("idle_transaction_timeout", "1") : null;
            await using var readOnly = IsMariaDb ? await _server.WithGlobalAsync("idle_readonly_transaction_timeout", "1") : null;
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");

            await Task.Delay(2500);
            var rows = 0;
            await foreach (var _ in source.ReadRows(source.Table.Columns))
            {
                if (++rows == 10)
                {
                    await Task.Delay(4000);
                }
            }

            Assert.Equal(300000, rows);
        }

        // ---- Stop ----

        private async Task<bool> NothingRunsAsync()
        {
            for (var i = 0; i < 25; i++)
            {
                if (await _server.TextAsync("", $"SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE DB = '{_database}' AND COMMAND = 'Query'") == "0")
                {
                    return true;
                }
                await Task.Delay(100);
            }
            return false;
        }

        [Fact]
        public async Task A_stop_ends_the_reading_and_the_servers_work()
        {
            await MakeRowsAsync("t", 1000000);
            await using var client = await ConnectAsync();
            using var stop = new CancellationTokenSource();
            var rows = 0;
            await using (var source = await client.TransferReader.Open(_database, "t"))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in source.ReadRows(source.Table.Columns, stop.Token))
                    {
                        if (++rows == 100)
                        {
                            await stop.CancelAsync();
                        }
                    }
                });
                Assert.Equal(100, rows);
                Assert.True(await NothingRunsAsync());
            }
            Assert.Single((await client.TransferReader.Describe(_database, "t")).Key);
        }

        [Fact]
        public async Task Who_leaves_early_does_not_read_the_rest()
        {
            // More than 100 MB. The network holds some of it for a client that doesn't read.
            await MakeRowsAsync("t", 1000000);
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open(_database, "t"))
            {
                await foreach (var _ in source.ReadRows(source.Table.Columns))
                {
                    break;
                }
            }

            Assert.InRange(await BytesSentAsync(client), 1, 50_000_000);
            Assert.Single((await client.TransferReader.Describe(_database, "t")).Key);
        }

        // Who stops doesn't wait for the driver, which connects a second time to end the statement.
        [Fact]
        public async Task A_stop_ends_the_waiting_for_the_first_row()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, v int) ENGINE = MyISAM; INSERT INTO t VALUES (1, 1)");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            await using var other = _server.Root(_database);
            await other.OpenAsync();
            // MyISAM lets one write at a time, and nobody read meanwhile.
            var writing = new MySqlCommand("UPDATE t SET v = SLEEP(8)", other).ExecuteNonQueryAsync();
            await Task.Delay(300);
            using var stop = new CancellationTokenSource();
            var reading = RowsAsync(source, ct: stop.Token);
            await Task.Delay(300);
            Assert.False(reading.IsCompleted);
            var watch = Stopwatch.StartNew();
            stop.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
            await writing;
        }

        [Fact]
        public async Task A_stop_ends_the_waiting_for_more_rows()
        {
            // The first 300 rows come at once, and then the server needs long for each: the next ones that it sends are seconds away.
            // The slow column comes last, because MySQL would compute it for its log when a row is written.
            await MakeRowsAsync("t", 3000);
            await ExecAsync("UPDATE t SET v = '' WHERE id > 300; ALTER TABLE t ADD slow char(8) AS (IF(id <= 300, '', LEFT(SHA2(REPEAT('x', 15000000), 512), 8))) VIRTUAL");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            using var stop = new CancellationTokenSource();
            var rows = 0;
            var reading = Task.Run(async () =>
            {
                await foreach (var _ in source.ReadRows(source.Table.Columns, stop.Token))
                {
                    Interlocked.Increment(ref rows);
                }
            });
            await Task.Delay(1500);
            Assert.InRange(Volatile.Read(ref rows), 1, 300);
            Assert.False(reading.IsCompleted);
            var watch = Stopwatch.StartNew();
            stop.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");
        }

        [Fact]
        public async Task A_stop_at_any_moment_leaves_a_connection_that_can_be_used()
        {
            await MakeRowsAsync("t", 3000);
            await using var client = await ConnectAsync();
            var random = new Random(11);
            var (stopped, finished) = (0, 0);
            // How long a whole reading takes here, so that the stops come in every part of it and some after it. The middle one of
            // ten: on a busy machine one of them takes many times as long, and with the longest nearly every stop came after the end.
            var times = new List<double>();
            for (var i = 0; i < 20; i++)
            {
                var watch = Stopwatch.StartNew();
                await using var source = await client.TransferReader.Open(_database, "t");
                await RowsAsync(source);
                if (i >= 10)
                {
                    times.Add(watch.Elapsed.TotalMilliseconds);
                }
            }
            times.Sort();
            var whole = times[times.Count / 2];
            for (var i = 0; i < 200; i++)
            {
                using var stop = new CancellationTokenSource();
                try
                {
                    var stopping = Task.Run(async () =>
                    {
                        var watch = Stopwatch.StartNew();
                        var wait = random.NextDouble() * whole * 1.5;
                        while (watch.Elapsed.TotalMilliseconds < wait)
                        {
                            await Task.Yield();
                        }
                        stop.Cancel();
                    });
                    await using (var source = await client.TransferReader.Open(_database, "t", stop.Token))
                    {
                        Assert.Equal(3000, (await RowsAsync(source, ct: stop.Token)).Count);
                    }
                    finished++;
                    await stopping;
                }
                catch (OperationCanceledException)
                {
                    stopped++;
                }
                // A cancel that comes late would end this.
                await new MySqlCommand("DO SLEEP(0.002)", ConnectionOf(client)).ExecuteNonQueryAsync();
            }
            Assert.True(stopped > 20 && finished > 5, $"{stopped} stopped, {finished} finished");
        }

        // ---- Time limits and broken connections ----

        [Fact]
        public async Task A_table_that_is_being_changed_is_waited_for_until_the_connections_time_limit()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1)");
            await using var hurried = await HurriedAsync();
            await using var client = await ConnectAsync();
            await using var other = _server.Root(_database);
            await other.OpenAsync();
            await new MySqlCommand("LOCK TABLES t WRITE", other).ExecuteNonQueryAsync();
            var message = $"Table {_database}.t is being changed right now. Try again when that is done.";

            Assert.Equal(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => hurried.TransferReader.Describe(_database, "t"))).Message);
            // A server that gives up earlier says it in its own way.
            await new MySqlCommand("SET SESSION lock_wait_timeout = 1", ConnectionOf(client)).ExecuteNonQueryAsync();
            Assert.Equal(message, (await Assert.ThrowsAsync<InvalidScriptException>(() => client.TransferReader.Open(_database, "t"))).Message);

            await new MySqlCommand("SET SESSION lock_wait_timeout = 100", ConnectionOf(client)).ExecuteNonQueryAsync();
            using var stop = new CancellationTokenSource(500);
            var watch = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferReader.Open(_database, "t", stop.Token));
            Assert.True(watch.Elapsed < StopTimeout, $"{watch.Elapsed}");

            var waiting = client.TransferReader.Describe(_database, "t");
            await Task.Delay(500);
            await new MySqlCommand("UNLOCK TABLES", other).ExecuteNonQueryAsync();
            Assert.Single((await waiting).Columns);
        }

        // Not even before the first one.
        [Fact]
        public async Task The_rows_have_no_time_limit()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY, v int) ENGINE = MyISAM; INSERT INTO t VALUES (1, 1)");
            await using var client = await HurriedAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            await using var other = _server.Root(_database);
            await other.OpenAsync();
            // MyISAM lets nobody read while someone writes.
            var writing = new MySqlCommand("UPDATE t SET v = SLEEP(4)", other).ExecuteNonQueryAsync();
            await Task.Delay(300);

            Assert.Equal([["1", "0"]], await RowsAsync(source));
            await writing;
        }

        // Silent: the connection is open, but nothing comes any more.
        [Theory]
        [InlineData("the description")]
        [InlineData("the first row")]
        [InlineData("more rows")]
        public async Task Stop_while_the_server_does_not_answer(string waitsFor)
        {
            await MakeRowsAsync("t", 300000);
            await using var proxy = new TcpProxy("127.0.0.1", _server.Port);
            await using var client = await ConnectAsync(port: proxy.Port);
            using var stop = new CancellationTokenSource();
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var whenStopped = stop.Token.Register(() => stopped.TrySetResult());
            var source = waitsFor == "the description" ? null : await client.TransferReader.Open(_database, "t");
            async Task ReadAsync()
            {
                var rows = 0;
                await foreach (var _ in source!.ReadRows(source.Table.Columns, stop.Token))
                {
                    proxy.Stall();
                    // The proxy holds back what the app sends, and the rows that the server is sending keep coming: a fast machine
                    // read all of them before the stop. So after some of them the next one is asked for only when the stop is here.
                    if (++rows == 1000)
                    {
                        await stopped.Task;
                    }
                }
            }
            if (waitsFor != "more rows")
            {
                proxy.Stall();
            }
            var watch = Stopwatch.StartNew();
            var reading = source is null ? client.TransferReader.Describe(_database, "t", stop.Token) : ReadAsync();
            await Task.Delay(300);
            Assert.False(reading.IsCompleted);
            var stopping = Stopwatch.StartNew();
            stop.Cancel();
            // Who stops doesn't wait for the network.
            Assert.True(stopping.Elapsed < TimeSpan.FromSeconds(1), $"{stopping.Elapsed}");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(20)));
            if (source is not null)
            {
                await source.DisposeAsync();
            }
            Assert.True(watch.Elapsed < StopTimeout, $"{watch.Elapsed}");
        }

        // Closing a reader while a cancel is under way, the driver asks the server something, and waits for the answer on the thread that
        // closes it, without a time limit. All rows are here, so nothing before that waits either.
        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        public async Task Stop_when_all_rows_are_here_but_the_server_does_not_answer(int stopAt)
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1), (2), (3)");
            for (var round = 0; round < 2; round++)
            {
                await using var proxy = new TcpProxy("127.0.0.1", _server.Port);
                await using var client = await ConnectAsync(port: proxy.Port);
                var source = await client.TransferReader.Open(_database, "t");
                using var stop = new CancellationTokenSource();
                // On another thread, because the one that reads is the one that would wait.
                var reading = Task.Run(async () =>
                {
                    await foreach (var row in source.ReadRows(source.Table.Columns, stop.Token))
                    {
                        if (row[0] == stopAt.ToString(CultureInfo.InvariantCulture))
                        {
                            proxy.Stall();
                            stop.Cancel();
                            await Task.Delay(200);
                        }
                    }
                });

                // After the last row there is nothing left to stop.
                var error = await Record.ExceptionAsync(() => reading.WaitAsync(TimeSpan.FromSeconds(15)));
                Assert.True(error is null ? stopAt == 3 : error is OperationCanceledException, $"Round {round}: {error}");
                await source.DisposeAsync();
            }
        }

        // While rows that have come are still read, the driver could wait for its own cancel, and a silent server doesn't answer that
        // either: that took 10 seconds more. Several at a time, because the stop has to come in the right moment.
        [Fact]
        public async Task Stop_while_rows_are_here_but_the_server_does_not_answer()
        {
            await MakeRowsAsync("t", 300000);
            async Task<TimeSpan> StopAfterAsync(int milliseconds)
            {
                await using var proxy = new TcpProxy("127.0.0.1", _server.Port);
                await using var client = await ConnectAsync(port: proxy.Port);
                var source = await client.TransferReader.Open(_database, "t");
                using var stop = new CancellationTokenSource();
                var watch = new Stopwatch();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in source.ReadRows(source.Table.Columns, stop.Token))
                    {
                        if (!watch.IsRunning)
                        {
                            proxy.Stall();
                            watch.Start();
                            stop.CancelAfter(milliseconds);
                        }
                    }
                });
                await source.DisposeAsync();
                return watch.Elapsed;
            }

            for (var round = 0; round < 4; round++)
            {
                var times = await Task.WhenAll(Enumerable.Range(6 * round, 6).Select(StopAfterAsync));
                Assert.All(times, time => Assert.True(time < TimeSpan.FromSeconds(9), $"{time}"));
            }
        }

        [Fact]
        public async Task A_source_is_closed_also_when_the_server_does_not_answer()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY)");
            await using var proxy = new TcpProxy("127.0.0.1", _server.Port);
            await using var client = await ConnectAsync(port: proxy.Port);
            var source = await client.TransferReader.Open(_database, "t");
            proxy.Stall();

            await source.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
        }

        [Fact]
        public async Task A_broken_connection_is_named_as_the_sources()
        {
            await MakeRowsAsync("t", 300000);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_database, "t");
            var rows = 0;

            var broken = await Assert.ThrowsAsync<InvalidScriptException>(async () =>
            {
                await foreach (var _ in source.ReadRows(source.Table.Columns))
                {
                    if (++rows == 10)
                    {
                        await _server.ExecAsync("", $"KILL {ConnectionOf(client).ServerThread}");
                    }
                }
            });

            Assert.Equal("The connection to the source server broke during the copy.", broken.Message);
        }

        // The server's own refusal goes on as it is.
        [Fact]
        public async Task A_right_taken_away_before_the_rows_is_the_servers_error()
        {
            await ExecAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1)");
            await using var client = await LimitedAsync("SELECT ON t");
            await using var source = await client.TransferReader.Open(_database, "t");
            await _server.ExecAsync(_database, $"REVOKE SELECT ON t FROM '{_login}'@'%'");

            Assert.Equal(1142, (await Assert.ThrowsAsync<MySqlException>(() => RowsAsync(source))).Number);
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlTransferReaderTestsOnMySql : MySqlTransferReaderTests
    {
        public MySqlTransferReaderTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlTransferReaderTestsOnMariaDb : MySqlTransferReaderTests
    {
        public MySqlTransferReaderTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
