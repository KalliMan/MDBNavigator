using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Providers.PostgreSQL;
using Npgsql;
using System.Diagnostics;
using System.Net;

namespace MDBNavigator.API.Tests
{
    // PostgreSQL's reading half of a copy to another database type, directly against the test container's server: no endpoint uses
    // it by itself. Each test has a schema and a login of its own. The login's session settings are the ones that would show if
    // the reading half forgot its own.
    [Collection(ApiCollection.Name)]
    public sealed class PostgresTransferReaderTests : IAsyncLifetime
    {
        private const string Password = "Read-a-table-1";
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

        private readonly AppFixture _fixture;
        private readonly string _schema = $"transfer_{Guid.NewGuid():N}";
        private readonly string _user = $"reader_{Guid.NewGuid():N}";

        public PostgresTransferReaderTests(AppFixture fixture) => _fixture = fixture;

        public Task InitializeAsync() => ExecAsync($"""
            create schema {_schema};
            create role {_user} login password '{Password}';
            alter role {_user} set timezone = 'America/St_Johns';
            alter role {_user} set datestyle = 'German, DMY';
            alter role {_user} set intervalstyle = 'iso_8601';
            alter role {_user} set bytea_output = 'escape';
            alter role {_user} set extra_float_digits = 0;
            grant usage on schema {_schema} to {_user};
            alter default privileges in schema {_schema} grant select on tables to {_user};
            """);

        public Task DisposeAsync() => ExecAsync($"drop schema {_schema} cascade; drop owned by {_user}; drop role {_user};");

        // ---- Helpers ----

        // As the superuser, in the test's schema.
        private async Task ExecAsync(string sql, string database = AppFixture.Database)
        {
            await using var connection = await RootAsync(database);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        private async Task<NpgsqlConnection> RootAsync(string database = AppFixture.Database)
        {
            var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = _fixture.PgHost, Port = _fixture.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword, Database = database,
                SearchPath = $"{_schema}, public", Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        private Task<IDatabaseClient> ConnectAsync(string database = AppFixture.Database)
            => new PostgresProvider().ConnectAsync(new ConnectionSettings
            {
                ServerType = ServerType.PostgreSQL, ServerName = _fixture.PgHost, Port = _fixture.PgPort, UserName = _user, Password = Password, DatabaseName = database
            }, [IPAddress.Loopback], database);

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
            return await client.TransferReader.Describe(_schema, table);
        }

        // The client can still be used, and its session has the login's settings again.
        private async Task AssertAsBeforeAsync(IDatabaseClient client)
        {
            await ExecAsync("create table if not exists after_it (at timestamptz primary key); insert into after_it values ('2026-01-02 12:00+00') on conflict do nothing;");
            var rows = await client.TableData.GetRows(_schema, "after_it", null, 10, 100);
            Assert.Equal("02.01.2026 08:30:00 NST", Assert.Single(rows.Rows).Values[0]);
        }

        // ---- Values ----

        // name, type, then the four rows: ordinary values, the smallest, the largest, and what is easily mistaken. "=" in place of
        // the expected text: the same. A row of NULLs comes on top.
        private static readonly (string Type, string Shared, (string Sql, string Expected)[] Values)[] Types =
        [
            ("boolean", "Boolean", [("true", "true"), ("false", "false")]),
            ("smallint", "Int16", [("7", "7"), ("-32768", "-32768"), ("32767", "32767")]),
            ("integer", "Int32", [("7", "7"), ("-2147483648", "-2147483648"), ("2147483647", "2147483647")]),
            ("bigint", "Int64", [("7", "7"), ("-9223372036854775808", "-9223372036854775808"), ("9223372036854775807", "9223372036854775807")]),
            ("numeric", "Decimal", [("1.500", "1.5"), ("-0.000", "0"), ("1e-20", "0.00000000000000000001"), ("1e30", "1000000000000000000000000000000"), ("12345678901234567890.12345678901234567890", "12345678901234567890.1234567890123456789")]),
            ("numeric(10,2)", "Decimal(10,2)", [("3.1", "3.1"), ("-99999999.99", "-99999999.99"), ("5", "5")]),
            ("numeric(5,-2)", "Decimal(7,0)", [("12345", "12300"), ("9999900", "9999900")]),
            ("numeric(3,5)", "Decimal(5,5)", [("0.00999", "0.00999"), ("-0.00001", "-0.00001")]),
            ("real", "Float32", [("0.1", "0.1"), ("3.4028235e38", "3.4028235E+38"), ("1e-45", "1E-45"), ("'-0'", "-0"), ("'NaN'", "NaN"), ("16777216", "16777216")]),
            ("double precision", "Float64", [("0.1", "0.1"), ("1e15", "1000000000000000"), ("1e20", "1E+20"), ("1.7976931348623157e308", "1.7976931348623157E+308"), ("5e-324", "5E-324"), ("'-0'", "-0"), ("'Infinity'", "Infinity"), ("'-Infinity'", "-Infinity"), ("0.1::float8 + 0.2", "0.30000000000000004")]),
            ("text", "Text", [("''", ""), (@"E'tab\there\nline\r\\back \\N\b\f\v'", "tab\there\nline\r\\back \\N\b\f\v"), ("' 😀 ü '", " 😀 ü "), (@"E'\\N'", "\\N"), ("'NULL'", "NULL"), ("repeat('ü😀', 50000)", string.Concat(Enumerable.Repeat("ü😀", 50000)))]),
            ("varchar(5)", "Text(5)", [("'😀😀😀😀😀'", "😀😀😀😀😀"), ("'a  '", "a  ")]),
            ("char(4)", "Text(4)", [("'ab'", "ab"), ("' a'", " a"), ("''", ""), ("'😀😀😀😀'", "😀😀😀😀")]),
            ("name", "Text(63)", [("repeat('n', 63)", new string('n', 63))]),
            ("bytea", "Binary", [(@"'\x'", ""), (@"'\x00ff0a5c'", "00FF0A5C")]),
            ("date", "Date", [("'2026-12-23'", "2026-12-23"), ("'0001-01-01'", "0001-01-01"), ("'9999-12-31'", "9999-12-31")]),
            ("time", "Time(6)", [("'13:45:07.5'", "13:45:07.5"), ("'00:00'", "00:00:00"), ("'23:59:59.999999'", "23:59:59.999999")]),
            ("time(0)", "Time(0)", [("'13:45:07'", "13:45:07")]),
            ("timestamp", "DateTime(6)", [("'2026-12-23 13:45:07.120'", "2026-12-23 13:45:07.12"), ("'0001-01-01'", "0001-01-01 00:00:00"), ("'9999-12-31 23:59:59.999999'", "9999-12-31 23:59:59.999999")]),
            ("timestamptz(3)", "Instant(3)", [("'2026-12-23 13:45:07.125+05:30'", "2026-12-23 08:15:07.125+00:00"), ("'0001-01-01 00:00+00'", "0001-01-01 00:00:00+00:00"), ("'9999-12-31 23:59:59.999+00'", "9999-12-31 23:59:59.999+00:00")]),
            ("uuid", "Uuid", [("'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "6f9619ff-8b86-d011-b42d-00c04fc964ff")]),
            ("json", "Json", [("""'{"b":1.50, "a":2, "b":3}'""", """{"b":1.50, "a":2, "b":3}"""), (@"E'[1,\n 2]'", "[1,\n 2]"), ("'null'", "null"), (@"'""\ud800""'", @"""\ud800""")]),
            ("jsonb", "Json", [("""'{"b":1.50, "a":2, "b":3}'""", """{"a": 2, "b": 3}"""), ("'null'", "null"), ("repeat('[', 3000)::text || repeat(']', 3000)", new string('[', 3000) + new string(']', 3000))]),
            // As text, in PostgreSQL's own words for them.
            ("interval", "Text", [("'1 year 2 mons -3 days 04:05:06.7'", "1 year 2 mons -3 days +04:05:06.7")]),
            ("timetz", "Text", [("'13:45:07.5+05:30'", "13:45:07.5+05:30")]),
            ("bit(5)", "Text", [("B'01010'", "01010")]),
            ("oid", "Text", [("4294967295", "4294967295")]),
            ("xml", "Text", [("'<a>&lt;</a>'", "<a>&lt;</a>")]),
            ("inet", "Text", [("'192.168.1.1'", "192.168.1.1"), ("'::1/64'", "::1/64")]),
            ("tstzrange", "Text", [("'[2026-01-01 01:00+01,)'", "[\"2026-01-01 00:00:00+00\",)")]),
            ("text[]", "Text", [("array['a', null, 'NULL', 'q\"r', 'x,y', E'b\\\\c', '']", "{a,NULL,\"NULL\",\"q\\\"r\",\"x,y\",\"b\\\\c\",\"\"}"), ("'{}'", "{}")]),
            ("float8[]", "Text", [("array[0.1, 1e20]", "{0.1,1e+20}")]),
            ("point", "Text", [("'(1.5,2)'", "(1.5,2)")])
        ];

        [Fact]
        public async Task Every_type_arrives_in_its_shared_form()
        {
            var rowCount = Types.Max(type => type.Values.Length);
            await ExecAsync($"create table all_types (id int primary key, {string.Join(", ", Types.Select((type, i) => $"c{i} {type.Type}"))});"
                + string.Concat(Enumerable.Range(0, rowCount + 1).Select(row => $"insert into all_types values ({row}, {string.Join(", ", Types.Select(type =>
                    row < type.Values.Length ? $"({type.Values[row].Sql})::{type.Type}" : "null"))});")));
            await using var client = await ConnectAsync();

            await using (var source = await client.TransferReader.Open(_schema, "all_types"))
            {
                var columns = source.Table.Columns;
                var rows = await RowsAsync(source);

                Assert.Equal(Types.Select(type => type.Shared), columns.Skip(1).Select(column => column.Type.ToString()));
                Assert.Equal(rowCount + 1, rows.Count);
                for (var i = 0; i < Types.Length; i++)
                {
                    var expected = Enumerable.Range(0, rowCount + 1).Select(row => row < Types[i].Values.Length ? Types[i].Values[row].Expected : null);
                    Assert.True(expected.SequenceEqual(rows.OrderBy(row => int.Parse(row[0]!)).Select(row => row[i + 1])),
                        $"{Types[i].Type}: {string.Join(" | ", rows.Select(row => row[i + 1] ?? "<null>"))}");
                }
                // The contract, whatever the table above expects.
                Assert.All(rows, row => Assert.All(row.Zip(columns).Where(cell => cell.First is not null), cell => Assert.Equal((cell.First, null), SharedValue.Read(cell.Second.Type, cell.First!))));
                Assert.Empty(source.RowRemarks);
            }
            await AssertAsBeforeAsync(client);
        }

        [Theory]
        [InlineData("numeric", "'NaN'", "NaN", "it isn't a number in plain digits")]
        [InlineData("numeric(5,2)", "'NaN'", "NaN", "it isn't a number in plain digits")]
        [InlineData("numeric", "'-Infinity'", "-Infinity", "it isn't a number in plain digits")]
        [InlineData("date", "'infinity'", "infinity", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("date", "'0044-03-15 BC'", "0044-03-15 BC", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("date", "'10000-01-01'", "10000-01-01", "it isn't a date from 0001-01-01 to 9999-12-31")]
        [InlineData("time", "'24:00'", "24:00:00", "it isn't a time from 00:00:00 to 23:59:59.9999999")]
        [InlineData("timestamp", "'-infinity'", "-infinity", "it isn't a date and time in the years 0001 to 9999")]
        [InlineData("timestamptz", "'0044-03-15 12:00+00 BC'", "0044-03-15 12:00:00+00 BC", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("timestamptz", "'infinity'", "infinity", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        public async Task A_value_without_a_shared_form_stops_the_copy(string type, string sql, string shown, string problem)
        {
            // The key comes after the value.
            await ExecAsync($"create table refused (v {type}, id int primary key); insert into refused values (null, 7), ({sql}, 8);");
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open(_schema, "refused"))
            {
                Assert.NotNull(source.Table.Columns[0].StopsIf);

                var exception = await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync(source));

                Assert.Equal($"Row 2, column v: {problem}.", exception.Message);
                Assert.Equal($"The row with id = 8, column v: {problem}. The value is \"{shown}\".", exception.MessageWithValue);
            }
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task Only_the_columns_asked_for_are_read_and_in_that_order()
        {
            await ExecAsync("create table several (id int primary key, bad date, \"Mixed \"\"Case\" text); insert into several values (1, 'infinity', 'x');");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "several");

            Assert.Equal([["x", "1"]], await RowsAsync(source, [source.Table.Columns[2], source.Table.Columns[0]]));
        }

        [Fact]
        public async Task The_rows_are_read_once_and_only_of_the_tables_columns()
        {
            await ExecAsync("create table once (id int);");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "once");

            Assert.Throws<ArgumentException>(() => source.ReadRows([]));
            Assert.Throws<ArgumentException>(() => source.ReadRows([new SharedColumn { Name = "id", Type = SharedType.Int32, SourceType = "integer", IsNullable = true }]));
            Assert.Empty(await RowsAsync(source));
            Assert.Throws<InvalidOperationException>(() => source.ReadRows(source.Table.Columns));
        }

        // The server refuses to send bytes that are no UTF-8, so none becomes another character on the way.
        [Fact]
        public async Task Bytes_without_an_encoding_are_not_guessed()
        {
            var database = $"ascii_{Guid.NewGuid():N}";
            await ExecAsync($"create database {database} encoding 'SQL_ASCII' lc_collate 'C' lc_ctype 'C' template template0");
            try
            {
                await ExecAsync($"create table public.raw (v text); insert into public.raw values ('a' || chr(228) || 'b'); grant select on public.raw to {_user};", database);
                await using var client = await ConnectAsync(database);
                await using var source = await client.TransferReader.Open("public", "raw");

                Assert.Equal(PostgresErrorCodes.CharacterNotInRepertoire, (await Assert.ThrowsAsync<PostgresException>(() => RowsAsync(source))).SqlState);
            }
            finally
            {
                await ExecAsync($"drop database {database} with (force)");
            }
        }

        // ---- The description ----

        [Fact]
        public async Task The_catalog_is_read_as_it_is()
        {
            await ExecAsync($"""
                create type mood as enum ('sad', 'ok');
                create domain short as varchar(20) not null check (value <> 'x');
                create domain shorter as short;
                create domain amount as numeric(8,3);
                create domain few as int[];
                create domain code as char(4);
                create type pair as (a int, b text);
                create sequence shared_numbers increment 5;
                create table everything (
                    b int, a bigint generated always as identity (increment by 10), s serial, own int default nextval('shared_numbers'), twice int default nextval('shared_numbers') * 2,
                    word text default nextval('shared_numbers'), d shorter, m amount, f few, c code, e mood, p pair, g int generated always as (3 * 2) stored, gone int, "not null" text not null,
                    primary key (a, b));
                alter table everything drop column gone;
                insert into everything (b, d, "not null") select g, 'y', '' from generate_series(1, 50) g;
                analyze everything;
                """);

            var table = await DescribeAsync("everything");

            Assert.Equal((_schema, "everything", 50L), (table.Schema, table.Name, table.EstimatedRows));
            Assert.Empty(table.Remarks);
            Assert.Empty(table.LeftOut);
            Assert.Equal(["a", "b"], table.Key.Select(column => column.Name));
            const string checks = "The checks of its domain aren't copied.";
            const string blanks = "The blanks that fill up a char are left out.";
            Assert.Equal(
            [
                ("b", "integer", "Int32", false, false, false, ""),
                ("a", "bigint", "Int64", false, true, false, "The source numbers this column in steps of 10, which isn't copied."),
                ("s", "integer", "Int32", false, true, false, ""),
                ("own", "integer", "Int32", true, true, false, "The source numbers this column in steps of 5, which isn't copied."),
                ("twice", "integer", "Int32", true, false, false, ""),
                ("word", "text", "Text", true, false, false, ""),
                ("d", "S.shorter (character varying(20))", "Text(20)", false, false, false, checks),
                ("m", "S.amount (numeric(8,3))", "Decimal(8,3)", true, false, false, ""),
                ("f", "S.few (integer[])", "Text", true, false, true, ""),
                ("c", "S.code (character(4))", "Text(4)", true, false, false, blanks),
                ("e", "S.mood", "Text(63)", true, false, true, ""),
                ("p", "S.pair", "Text", true, false, true, ""),
                ("g", "integer", "Int32", true, false, false, ""),
                ("not null", "text", "Text", false, false, false, "")
            ], table.Columns.Select(column => (column.Name, column.SourceType.Replace(_schema, "S"), column.Type.ToString(), column.IsNullable, column.IsNumbered, column.IsAsText,
                string.Join(" ", column.Remarks.Select(remark => remark.Text)))));
        }

        [Fact]
        public async Task A_char_under_a_domain_loses_its_blanks_too()
        {
            await ExecAsync("create domain code as char(4); create table codes (c code, d bpchar); insert into codes values ('ab', 'cd  ');");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "codes");

            Assert.Equal([["ab", "cd"]], await RowsAsync(source));
        }

        [Fact]
        public async Task A_column_that_the_keys_index_only_includes_is_not_part_of_the_key()
        {
            await ExecAsync("create table covered (id int, note text, primary key (id) include (note));");

            var table = await DescribeAsync("covered");

            Assert.Equal([("id", (int?)1), ("note", null)], table.Columns.Select(column => (column.Name, column.KeyPosition)));
        }

        [Fact]
        public async Task A_partitioned_table_gives_the_rows_of_its_partitions()
        {
            await ExecAsync("""
                create table parts (id int primary key) partition by range (id);
                create table parts_1 partition of parts for values from (0) to (10);
                create table parts_2 partition of parts for values from (10) to (20);
                insert into parts values (1), (11);
                analyze parts;
                """);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "parts");

            Assert.Null(source.Table.EstimatedRows);
            Assert.Equal(["1", "11"], (await RowsAsync(source)).Select(row => row[0]).Order());
        }

        [Fact]
        public async Task What_is_no_table_is_not_found()
        {
            await ExecAsync("create table base (id int); create view a_view as select * from base; create materialized view a_matview as select * from base; create sequence a_sequence;");
            await using var client = await ConnectAsync();

            foreach (var name in new[] { "a_view", "a_matview", "a_sequence", "missing", "BASE" })
            {
                Assert.Equal($"Table {_schema}.{name} was not found.", (await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.TransferReader.Describe(_schema, name))).Message);
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.TransferReader.Open(_schema, name));
            }
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task A_table_without_columns_has_none()
        {
            await ExecAsync("create table empty ();");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "empty");

            Assert.Empty(source.Table.Columns);
            // TransferReview.Of says that nothing can be copied.
            Assert.Empty(source.Table.Remarks);
        }

        // ---- Rights ----

        [Fact]
        public async Task A_column_that_may_not_be_read_is_left_out()
        {
            await ExecAsync($"""
                create table partly (id int, secret text, line int, primary key (line, secret));
                insert into partly values (1, 's', 2);
                revoke all on partly from {_user}; grant select (id, line) on partly to {_user};
                """);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "partly");

            Assert.Equal([new LeftOutColumn("secret", "text", "you aren't allowed to read it", true)], source.Table.LeftOut);
            Assert.Empty(source.Table.Key);
            Assert.Empty(source.Table.Remarks);
            Assert.Equal([["1", "2"]], await RowsAsync(source));
        }

        [Theory]
        [InlineData("revoke all on closed from @user")]
        [InlineData("revoke usage on schema @schema from @user")]
        public async Task A_table_that_may_not_be_read_blocks_the_copy(string sql)
        {
            await ExecAsync("create table closed (id int);" + sql.Replace("@user", _user).Replace("@schema", _schema));
            await using var client = await ConnectAsync();

            var described = await client.TransferReader.Describe(_schema, "closed");
            await using var source = await client.TransferReader.Open(_schema, "closed");

            foreach (var table in new[] { described, source.Table })
            {
                Assert.Empty(table.Columns);
                Assert.Single(table.LeftOut);
                Assert.Equal([new TransferRemark(TransferRemarkWeight.Blocks, "You aren't allowed to read this table.")], table.Remarks);
            }
        }

        [Fact]
        public async Task Row_level_security_is_said()
        {
            await ExecAsync($"create table secured (id int); insert into secured values (1), (2); alter table secured enable row level security; create policy second on secured to {_user} using (id = 2);");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "secured");

            Assert.Equal([new TransferRemark(TransferRemarkWeight.Loss, "Row-level security is on for this table, so only the rows that you may see are copied.")], source.Table.Remarks);
            Assert.Equal([["2"]], await RowsAsync(source));
        }

        // ---- The snapshot ----

        [Fact]
        public async Task Rows_changed_meanwhile_are_not_seen_and_the_table_stays_as_described()
        {
            await ExecAsync("create table busy (id int); insert into busy values (1), (2);");
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open(_schema, "busy"))
            {
                // Others go on reading and writing.
                await ExecAsync("insert into busy values (3); update busy set id = 9 where id = 1; delete from busy where id = 2;");
                foreach (var change in new[] { "alter table busy alter id type text", "drop table busy", "truncate busy" })
                {
                    Assert.Equal(PostgresErrorCodes.LockNotAvailable, (await Assert.ThrowsAsync<PostgresException>(() => ExecAsync("set lock_timeout = '200ms'; " + change))).SqlState);
                }

                Assert.Equal(["1", "2"], (await RowsAsync(source)).Select(row => row[0]));
            }
            await ExecAsync("set lock_timeout = '5s'; drop table busy");
            await AssertAsBeforeAsync(client);
        }

        // With the snapshot before the lock, the table would be empty here: a rewritten table isn't there for older snapshots.
        [Theory]
        [InlineData("alter table rewritten alter id type bigint", "Int64")]
        [InlineData("create table other as select * from rewritten; truncate rewritten; insert into rewritten select * from other", "Int32")]
        public async Task A_change_that_was_waited_for_is_seen(string change, string type)
        {
            await ExecAsync("create table rewritten (id int); insert into rewritten values (1), (2);");
            await using var changer = await RootAsync();
            await using var transaction = await changer.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand(change, changer, transaction))
            {
                await command.ExecuteNonQueryAsync();
            }
            await using var client = await ConnectAsync();

            var opening = client.TransferReader.Open(_schema, "rewritten");
            await WaitUntilAsync("wait_event_type = 'Lock'");
            await transaction.CommitAsync();
            await using var source = await opening;

            Assert.Equal(type, source.Table.Columns[0].Type.ToString());
            Assert.Equal(["1", "2"], (await RowsAsync(source)).Select(row => row[0]));
        }

        // This login can't use LOCK TABLE, and the query that locks instead has its snapshot already.
        [Fact]
        public async Task Who_may_read_some_columns_does_not_wait_for_a_change()
        {
            await ExecAsync($"create table changing (id int, v text); revoke all on changing from {_user}; grant select (id) on changing to {_user};");
            await using var changer = await RootAsync();
            await using var transaction = await changer.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand("alter table changing alter id type bigint", changer, transaction))
            {
                await command.ExecuteNonQueryAsync();
            }
            await using var client = await ConnectAsync();

            var exception = await Assert.ThrowsAsync<InvalidScriptException>(() => client.TransferReader.Open(_schema, "changing"));

            Assert.Equal($"Table {_schema}.changing is being changed right now. Try again when that is done.", exception.Message);
            await transaction.CommitAsync();
            await using (var source = await client.TransferReader.Open(_schema, "changing"))
            {
                Assert.Equal(SharedType.Int64, Assert.Single(source.Table.Columns).Type);
            }
            await AssertAsBeforeAsync(client);
        }

        // LOCK TABLE locks the partitions by itself; the query that locks for this login has to touch them.
        [Fact]
        public async Task Partitions_are_locked_for_who_may_read_some_columns()
        {
            await ExecAsync($"""
                create table split (id int, v text) partition by range (id);
                create table split_1 partition of split for values from (0) to (10);
                create table split_2 partition of split for values from (10) to (20);
                insert into split values (1, 'a'), (11, 'b');
                revoke all on split from {_user}; grant select (id) on split to {_user};
                """);
            await using var client = await ConnectAsync();
            await using (var source = await client.TransferReader.Open(_schema, "split"))
            {
                var exception = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync("set lock_timeout = '200ms'; truncate split_1"));

                Assert.Equal(PostgresErrorCodes.LockNotAvailable, exception.SqlState);
                Assert.Equal(["1", "11"], (await RowsAsync(source)).Select(row => row[0]).Order());
            }
            await ExecAsync("set lock_timeout = '5s'; truncate split_1");
        }

        [Fact]
        public async Task A_table_dropped_while_it_is_waited_for_is_not_found()
        {
            await ExecAsync("create table leaving (id int);");
            await using var changer = await RootAsync();
            await using var transaction = await changer.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand("drop table leaving", changer, transaction))
            {
                await command.ExecuteNonQueryAsync();
            }
            await using var client = await ConnectAsync();

            var opening = client.TransferReader.Open(_schema, "leaving");
            await WaitUntilAsync("wait_event_type = 'Lock'");
            await transaction.CommitAsync();

            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => opening);
            await AssertAsBeforeAsync(client);
        }

        // ---- Stop and errors ----

        // 5,000 rows of 2 KB, each held back 5 ms by a row policy (the login isn't the owner): reading them all takes 25 seconds, so
        // who ends it sooner than that has ended the server's work too. {0}: "is not null" lets every row through, "is null" none.
        private const string SlowTable = @"create table slow_rows as select g as id, repeat('x', 2000) as v from generate_series(1, 5000) g;
alter table slow_rows enable row level security; create policy slow on slow_rows using (pg_sleep(0.005) {0});";
        private static readonly TimeSpan FarSooner = TimeSpan.FromSeconds(5);

        // Rows of 2 KB, 200 MB in all: far more than the buffers between the server and the reader hold.
        private const string BigTable = "create table big as select g as id, repeat('x', 2000) as v from generate_series(1, 100000) g;";

        [Fact]
        public async Task A_stop_ends_the_reading_and_the_servers_work()
        {
            await ExecAsync(string.Format(SlowTable, "is not null"));
            await using var client = await ConnectAsync();
            using var stop = new CancellationTokenSource();
            var rows = 0;
            var time = new Stopwatch();
            await using (var source = await client.TransferReader.Open(_schema, "slow_rows"))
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
            Assert.InRange(time.Elapsed, TimeSpan.Zero, FarSooner);
            Assert.Equal(10, rows);
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task Who_leaves_early_does_not_read_the_rest()
        {
            await ExecAsync(string.Format(SlowTable, "is not null"));
            await using var client = await ConnectAsync();
            var rows = 0;
            var time = new Stopwatch();
            await using (var source = await client.TransferReader.Open(_schema, "slow_rows"))
            {
                await foreach (var _ in source.ReadRows(source.Table.Columns))
                {
                    if (++rows == 10)
                    {
                        time.Start();
                        break;
                    }
                }
                Assert.Equal("0", await ActiveAsync("query like 'copy %'"));
            }
            Assert.InRange(time.Elapsed, TimeSpan.Zero, FarSooner);
            await AssertAsBeforeAsync(client);
        }

        // No row gets through the policy, so the server is still looking for the first one.
        [Fact]
        public async Task A_stop_ends_the_waiting_for_the_first_row()
        {
            await ExecAsync(string.Format(SlowTable, "is null"));
            await using var client = await ConnectAsync();
            using var stop = new CancellationTokenSource();
            await using (var source = await client.TransferReader.Open(_schema, "slow_rows"))
            {
                var reading = RowsAsync(source, ct: stop.Token);
                await WaitUntilAsync("query like 'select from %'");
                stop.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(FarSooner));
            }
            await AssertAsBeforeAsync(client);
        }

        // For the review, which nobody can stop but by closing the page. With no time limit for the catalog's queries this never ended,
        // not even when the token was cancelled. Now 2 seconds here, and 30 that Npgsql gives its own request to cancel. The reader has a
        // connection of the test's own, as in the test below.
        [Fact]
        public async Task A_server_that_goes_silent_does_not_hold_the_description_for_ever()
        {
            await ExecAsync("create table silent (id int);");
            var proxy = new TcpProxy(_fixture.PgHost, _fixture.PgPort);
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = "127.0.0.1", Port = proxy.Port, Username = _user, Password = Password, Database = AppFixture.Database, CommandTimeout = 2, Pooling = false
            }.ConnectionString);
            try
            {
                await connection.OpenAsync();
                var type = typeof(PostgresProvider).Assembly.GetType("MDBNavigator.Providers.PostgreSQL.PostgresTransferReader", throwOnError: true)!;
                var reader = (ITableTransferReader)Activator.CreateInstance(type, connection)!;
                await reader.Describe(_schema, "silent");

                proxy.Stall();

                await Assert.ThrowsAnyAsync<NpgsqlException>(() => reader.Describe(_schema, "silent").WaitAsync(TimeSpan.FromSeconds(45)));
            }
            finally
            {
                // Before the connection: to close one with a command that never ends would never end either.
                await proxy.DisposeAsync();
            }
        }

        // The policy takes 3 seconds for the one row. The query that waits for the first row has no time limit; the start of the
        // COPY has the connection's, here 2 seconds. The app's connections have no setting for it, so the reader, which is internal,
        // gets a connection of the test's own.
        [Fact]
        public async Task A_copy_that_does_not_start_in_time_says_why()
        {
            await ExecAsync("create table sleepy (id int); insert into sleepy values (1); alter table sleepy enable row level security; create policy slow on sleepy using (pg_sleep(3) is not null);");
            await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = _fixture.PgHost, Port = _fixture.PgPort, Username = _user, Password = Password, Database = AppFixture.Database,
                CommandTimeout = 2, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            var type = typeof(PostgresProvider).Assembly.GetType("MDBNavigator.Providers.PostgreSQL.PostgresTransferReader", throwOnError: true)!;
            var reader = (ITableTransferReader)Activator.CreateInstance(type, connection)!;
            await using var source = await reader.Open(_schema, "sleepy");

            var exception = await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync(source));

            Assert.Equal("The source server took more than 2 seconds to send the first rows, so the copy was given up. A row-level security policy that is slow for every row can cause that.", exception.Message);
        }

        [Fact]
        public async Task A_stop_ends_the_waiting_for_a_lock()
        {
            await ExecAsync("create table locked (id int);");
            await using var holder = await RootAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand("lock table locked", holder, transaction))
            {
                await command.ExecuteNonQueryAsync();
            }
            await using var client = await ConnectAsync();
            using var stop = new CancellationTokenSource();

            var opening = client.TransferReader.Open(_schema, "locked", stop.Token);
            await WaitUntilAsync("wait_event_type = 'Lock'");
            stop.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening.WaitAsync(Soon));
            await transaction.RollbackAsync();
            await AssertAsBeforeAsync(client);
        }

        [Fact]
        public async Task A_broken_connection_is_named_as_the_sources()
        {
            await ExecAsync(BigTable);
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "big");

            var exception = await Assert.ThrowsAsync<InvalidScriptException>(async () =>
            {
                await foreach (var row in source.ReadRows(source.Table.Columns))
                {
                    if (row[0] == "1000")
                    {
                        await ExecAsync($"select pg_terminate_backend(pid) from pg_stat_activity where usename = '{_user}'");
                    }
                }
            });

            Assert.Equal("The connection to the source server broke during the copy.", exception.Message);
        }

        // A limit that the login has is the server's own refusal, in its words.
        [Fact]
        public async Task The_logins_own_time_limit_holds()
        {
            await ExecAsync(BigTable + $"alter role {_user} set statement_timeout = '500ms'");
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(_schema, "big");

            var exception = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await foreach (var row in source.ReadRows(source.Table.Columns))
                {
                    if (row[0] == "1000")
                    {
                        // As a slow target would.
                        await Task.Delay(1000);
                    }
                }
            });

            Assert.Equal(PostgresErrorCodes.QueryCanceled, exception.SqlState);
        }

        // ---- What the test's login does on the server ----

        private async Task<string> ActiveAsync(string condition)
        {
            await using var connection = await RootAsync();
            await using var command = new NpgsqlCommand($"select count(*)::text from pg_stat_activity where usename = '{_user}' and state = 'active' and {condition}", connection);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        private async Task WaitUntilAsync(string condition)
        {
            var time = Stopwatch.StartNew();
            while (await ActiveAsync(condition) == "0")
            {
                Assert.True(time.Elapsed < Soon, $"It never came to: {condition}");
                await Task.Delay(20);
            }
        }
    }
}
