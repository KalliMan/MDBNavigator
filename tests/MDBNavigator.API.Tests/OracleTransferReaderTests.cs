using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Providers.Oracle;
using System.Diagnostics;

namespace MDBNavigator.API.Tests
{
    // Oracle's reading half of a copy between database types, directly against the fixture's server. Written once, run against Oracle Free and XE. Each test has a
    // schema of its own. What only depends on a column's definition is in the provider's unit tests (OracleSourceColumnsTests).
    public abstract class OracleTransferReaderTests : IAsyncLifetime
    {
        private readonly OracleServerFixture _fixture;
        private OracleTestSchema _schema = null!;
        private OracleClient _client = null!;

        protected OracleTransferReaderTests(OracleServerFixture fixture) => _fixture = fixture;

        private bool Has23 => _client.Server.Major >= 23;

        public async Task InitializeAsync()
        {
            _schema = await OracleTestSchema.CreateAsync(_fixture);
            _client = await _schema.ClientAsync();
        }

        public async Task DisposeAsync()
        {
            await _client.DisposeAsync();
            await _schema.DisposeAsync();
        }

        private Task ExecAsync(params string[] statements) => _schema.ExecAsync(statements);

        private Task<SharedTable> DescribeAsync(string table = "T") => _client.TransferReader.Describe(_schema.User, table);

        private static async Task<List<string?[]>> RowsAsync(ITableTransferSource source, IReadOnlyList<SharedColumn>? columns = null, CancellationToken ct = default)
        {
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(columns ?? source.Table.Columns, ct))
            {
                rows.Add(row);
            }
            return rows;
        }

        private async Task<List<string?[]>> RowsAsync(string table = "T")
        {
            await using var source = await _client.TransferReader.Open(_schema.User, table);
            return await RowsAsync(source);
        }

        // A logon trigger, or the server's own settings, can give a session another calendar, in which TO_CHAR and TO_DATE mean other years.
        [Fact]
        public async Task Another_calendar_of_the_account_changes_no_date()
        {
            // An account of its own: the trigger has to be there before the app's first session, or the pool could hand out one without it.
            await using var own = await OracleTestSchema.CreateAsync(_fixture);
            await own.ExecAsync("CREATE TABLE d (a DATE, b TIMESTAMP(3) WITH TIME ZONE)", "INSERT INTO d VALUES (DATE '2026-01-22', TIMESTAMP '2026-01-22 15:19:01.5 +02:00')", "CREATE TABLE e (a DATE)",
                "CREATE OR REPLACE TRIGGER other_calendar AFTER LOGON ON SCHEMA BEGIN EXECUTE IMMEDIATE 'ALTER SESSION SET NLS_CALENDAR=''Thai Buddha'''; END;");
            await using var client = await own.ClientAsync();

            await using (var source = await client.TransferReader.Open(own.User, "D"))
            {
                Assert.Equal(new string?[] { "2026-01-22 00:00:00", "2026-01-22 15:19:01.5+02:00" }, Assert.Single(await RowsAsync(source)));
            }
            var written = new SharedTable { Schema = "dbo", Name = "source", Columns = [new SharedColumn { Name = "A", Type = SharedType.Date, SourceType = "date", IsNullable = true }], EstimatedRows = 1 };
            await using var rows = new FakeTransferSource(written, ["2026-01-22"]);
            await client.TransferWriter.Write(rows, new TableCopySpec { SourceSchema = "dbo", SourceTable = "source", TargetSchema = own.User, TargetTable = "E", Mode = TableCopyMode.Append }, _ => Task.CompletedTask, _ => Task.CompletedTask);
            Assert.Equal("2026-01-22", await own.LineAsync("SELECT TO_CHAR(a, 'YYYY-MM-DD', 'NLS_CALENDAR=GREGORIAN') FROM e"));
        }

        // ---- Values ----

        // Type, its shared type, then values: ordinary ones, the smallest, the largest, and what is easily mistaken. A row of NULLs comes on top.
        private static readonly (string Type, string Shared, (string Sql, string Expected)[] Values)[] Types =
        [
            ("NUMBER", "Decimal", [("0.1", "0.1"), ("-1.50", "-1.5"), ("1E125", "1" + new string('0', 125)), ("1E-130", "0." + new string('0', 129) + "1"), ("9999999999999999999999999999999999999999", new string('9', 40)),
                ("1/3", "0." + new string('3', 40)), ("-123456789012345678901234567890.0123456789", "-123456789012345678901234567890.0123456789")]),
            ("NUMBER(4)", "Int16", [("-9999", "-9999"), ("9999", "9999"), ("0", "0")]),
            ("NUMBER(9)", "Int32", [("-999999999", "-999999999"), ("999999999", "999999999")]),
            ("NUMBER(18)", "Int64", [("-999999999999999999", "-999999999999999999"), ("999999999999999999", "999999999999999999")]),
            ("NUMBER(38)", "Decimal(38,0)", [("99999999999999999999999999999999999999", "99999999999999999999999999999999999999"), ("-1", "-1")]),
            ("NUMBER(10,2)", "Decimal(10,2)", [("3.10", "3.1"), ("-99999999.99", "-99999999.99"), ("5", "5")]),
            ("NUMBER(2,-2)", "Int16", [("9949", "9900"), ("-50", "-100"), ("49", "0")]),
            ("NUMBER(2,5)", "Decimal(5,5)", [("0.00099", "0.00099"), ("-0.00001", "-0.00001")]),
            ("NUMBER(*,0)", "Decimal(38,0)", [("12345678901234567890123456789012345678", "12345678901234567890123456789012345678")]),
            ("NUMBER(*,2)", "Decimal(38,2)", [("0.125", "0.13"), ("-7", "-7")]),
            ("FLOAT", "Decimal", [("0.1", "0.1"), ("123456789012345678901234567890", "123456789012345678901234567890"), ("1E-130", "0." + new string('0', 129) + "1")]),
            ("FLOAT(10)", "Decimal", [("1.2345", "1.235"), ("98765", "98770")]),
            ("BINARY_FLOAT", "Float32", [("0.1f", "0.1"), ("3.40282347E+38F", "3.4028235E+38"), ("1.17549435E-38F", "1.1754944E-38"), ("BINARY_FLOAT_INFINITY", "Infinity"), ("-BINARY_FLOAT_INFINITY", "-Infinity"), ("BINARY_FLOAT_NAN", "NaN"), ("16777216", "16777216")]),
            ("BINARY_DOUBLE", "Float64", [("0.1d", "0.1"), ("0.1d + 0.2d", "0.30000000000000004"), ("1.7976931348623157E308D", "1.7976931348623157E+308"), ("2.2250738585072014E-308D", "2.2250738585072014E-308"), ("BINARY_DOUBLE_NAN", "NaN"), ("1e15d", "1000000000000000")]),
            ("DATE", "DateTime(0)", [("DATE '2024-02-29'", "2024-02-29 00:00:00"), ("TO_DATE('9999-12-31 23:59:59', 'YYYY-MM-DD HH24:MI:SS')", "9999-12-31 23:59:59"), ("DATE '0001-01-01'", "0001-01-01 00:00:00")]),
            ("TIMESTAMP", "DateTime(6)", [("TIMESTAMP '2026-06-15 10:00:00.120000'", "2026-06-15 10:00:00.12"), ("TIMESTAMP '9999-12-31 23:59:59.999999'", "9999-12-31 23:59:59.999999")]),
            ("TIMESTAMP(0)", "DateTime(0)", [("TIMESTAMP '2026-06-15 10:00:00'", "2026-06-15 10:00:00")]),
            // The eighth and the ninth digit are cut, not rounded.
            ("TIMESTAMP(9)", "DateTime(7)", [("TIMESTAMP '9999-12-31 23:59:59.999999999'", "9999-12-31 23:59:59.9999999"), ("TIMESTAMP '2026-06-15 10:00:00.000000099'", "2026-06-15 10:00:00"), ("TIMESTAMP '0001-01-01 00:00:00.123456789'", "0001-01-01 00:00:00.1234567")]),
            ("TIMESTAMP(3) WITH TIME ZONE", "Instant(3)", [("TIMESTAMP '2026-06-15 10:00:00.125 +05:30'", "2026-06-15 10:00:00.125+05:30"), ("TIMESTAMP '2026-06-15 10:00:00 -11:00'", "2026-06-15 10:00:00-11:00"),
                // The hour that comes twice, both times, and a region before it had whole hours.
                ("TIMESTAMP '2026-10-25 02:30:00 Europe/Berlin CEST'", "2026-10-25 02:30:00+02:00"), ("TIMESTAMP '2026-10-25 02:30:00 Europe/Berlin CET'", "2026-10-25 02:30:00+01:00"),
                ("TIMESTAMP '2026-06-15 10:00:00 Asia/Kolkata'", "2026-06-15 10:00:00+05:30"), ("TIMESTAMP '9999-12-31 23:00:00 +14:00'", "9999-12-31 23:00:00+14:00")]),
            ("TIMESTAMP(9) WITH LOCAL TIME ZONE", "Instant(7)", [("TIMESTAMP '2026-06-15 10:00:00.123456789 +02:00'", "2026-06-15 08:00:00.1234567+00:00"), ("TIMESTAMP '2026-10-25 02:30:00 Europe/Berlin CET'", "2026-10-25 01:30:00+00:00")]),
            ("INTERVAL YEAR TO MONTH", "Text(6)", [("INTERVAL '-1-6' YEAR TO MONTH", "-01-06"), ("INTERVAL '99-11' YEAR TO MONTH", "+99-11")]),
            ("INTERVAL YEAR(9) TO MONTH", "Text(13)", [("INTERVAL '-123456789-11' YEAR(9) TO MONTH", "-123456789-11")]),
            ("INTERVAL DAY TO SECOND", "Text(19)", [("INTERVAL '5 04:03:02.5' DAY TO SECOND", "+05 04:03:02.500000"), ("INTERVAL '-99 23:59:59.999999' DAY TO SECOND", "-99 23:59:59.999999")]),
            ("INTERVAL DAY(9) TO SECOND(0)", "Text(19)", [("INTERVAL '123456789 23:59:59' DAY(9) TO SECOND(0)", "+123456789 23:59:59")]),
            ("CHAR(4)", "Text(4)", [("'ab'", "ab"), ("' a'", " a"), ("'    '", ""), ("'üü'", "üü")]),
            ("CHAR(4 CHAR)", "Text(4)", [("'ü'", "ü")]),
            ("NCHAR(4)", "Text(4)", [("N'ab'", "ab"), (@"UNISTR('\6F22')", "漢")]),
            ("VARCHAR2(10)", "Text(10)", [("'a  '", "a  "), ("'it''s'", "it's"), ("'NULL'", "NULL"), (@"UNISTR('\6F22\D83D\DE00')", "漢😀"), ("CHR(0) || CHR(13) || CHR(10)", "\0\r\n")]),
            ("VARCHAR2(10 CHAR)", "Text(10)", [(@"RPAD(UNISTR('\D83D\DE00'), 20, UNISTR('\D83D\DE00'))", "😀😀😀😀😀😀😀😀😀😀")]),
            ("VARCHAR2(4000)", "Text(4000)", [("RPAD('x', 4000, 'x')", new string('x', 4000))]),
            ("NVARCHAR2(10)", "Text(10)", [(@"UNISTR('\6F22\D83D\DE00 ')", "漢😀 ")]),
            ("CLOB", "Text", [("'c '", "c "), ("EMPTY_CLOB()", ""), (@"TO_CLOB(REPLACE(RPAD('x', 1300, 'x'), 'x', UNISTR('\6F22'))) || TO_CLOB(UNISTR('\D83D\DE00')) || TO_CLOB(RPAD('y', 4000, 'y'))", new string('漢', 1300) + "😀" + new string('y', 4000))]),
            ("NCLOB", "Text", [(@"TO_NCLOB(UNISTR('\6F22\D83D\DE00'))", "漢😀")]),
            ("RAW(2000)", "Binary(2000)", [("HEXTORAW('00FF27')", "00FF27"), ("UTL_RAW.COPIES('AB', 2000)", string.Concat(Enumerable.Repeat("AB", 2000)))]),
            ("BLOB", "Binary", [("TO_BLOB(HEXTORAW('00FF'))", "00FF"), ("EMPTY_BLOB()", "")]),
            ("JSON", "Json", [("JSON('{\"b\": 1.50, \"a\": [1, \"ü\", null, true]}')", "{\"b\":1.5,\"a\":[1,\"ü\",null,true]}"), ("JSON('\"x\"')", "\"x\""), ("JSON('null')", "null"), ("JSON('12345678901234567890123456789')", "12345678901234567890123456789")]),
            ("XMLTYPE", "Text", [("XMLTYPE('<a>  <b>ü</b>x</a>')", "<a><b>ü</b>x</a>")]),
            // Since 23.
            ("BOOLEAN", "Boolean", [("TRUE", "true"), ("FALSE", "false")]),
            ("VECTOR(3, FLOAT64)", "Text", [("TO_VECTOR('[1, -2.5, 0.5]', 3, FLOAT64)", "[1.0E+000,-2.5E+000,5.0E-001]")])
        ];

        [Fact]
        public async Task Every_type_arrives_in_its_shared_form()
        {
            var types = Types.Where(type => Has23 || type.Type is not ("BOOLEAN" or "VECTOR(3, FLOAT64)")).ToArray();
            await ExecAsync($"CREATE TABLE t (id NUMBER(9) PRIMARY KEY, {string.Join(", ", types.Select((type, i) => $"c{i} {type.Type}"))})", "INSERT INTO t (id) VALUES (0)");
            // One value a row: a statement with all of them would have too many large ones.
            var expected = new List<(int Id, int Column, string Text)>();
            // 21 writes XML with line breaks of its own.
            string OnThis(string text) => Has23 ? text : text.Replace("<a><b>", "<a>\n  <b>").Replace("x</a>", "x</a>\n");
            var inserts = new List<string>();
            for (var i = 0; i < types.Length; i++)
            {
                foreach (var (sql, text) in types[i].Values)
                {
                    expected.Add((expected.Count + 1, i, OnThis(text)));
                    inserts.Add($"INSERT INTO t (id, c{i}) VALUES ({expected.Count}, {sql})");
                }
            }
            await ExecAsync([.. inserts]);

            await using var source = await _client.TransferReader.Open(_schema.User, "T");
            var rows = (await RowsAsync(source)).OrderBy(row => int.Parse(row[0]!)).ToList();

            Assert.Equal(types.Select(type => $"{type.Type}: {type.Shared}"), source.Table.Columns.Skip(1).Zip(types, (column, type) => $"{type.Type}: {column.Type}"));
            Assert.Empty(source.Table.LeftOut);
            Assert.All(rows[0].Skip(1), Assert.Null);
            Assert.Equal(expected.Select(value => $"{types[value.Column].Type} {value.Text}"), rows.Skip(1).Zip(expected, (row, value) => $"{types[value.Column].Type} {row[value.Column + 1]}"));
            Assert.All(rows.Skip(1), row => Assert.Equal(2, row.Count(text => text is not null)));
            // Every text is the shared form of its type, so the writing halves may rely on it.
            Assert.All(rows, row => Assert.All(row.Zip(source.Table.Columns), value => Assert.True(value.First is null || value.Second.Type.Kind == SharedTypeKind.Json || SharedValue.Read(value.Second.Type, value.First).Text == value.First, $"{value.Second.Type}: {value.First}")));
        }

        [Fact]
        public async Task The_old_long_types_and_row_addresses_arrive()
        {
            await ExecAsync("CREATE TABLE t (id NUMBER(4), v LONG)", "CREATE TABLE r (v LONG RAW)", "CREATE TABLE a (a ROWID, u UROWID)", "INSERT INTO t VALUES (1, RPAD('ü', 2000, 'ü'))", "INSERT INTO r VALUES (HEXTORAW('00FF'))",
                "INSERT INTO a SELECT rowid, rowid FROM t");

            Assert.Equal((string?[])["1", new string('ü', 2000)], (await RowsAsync())[0]);
            Assert.Equal("00FF", (await RowsAsync("R"))[0][0]);
            var address = (await RowsAsync("A"))[0];
            Assert.Equal(await _schema.LineAsync("SELECT ROWIDTOCHAR(rowid) FROM t"), address[0]);
            Assert.Equal(address[0], address[1]);
        }

        [Theory]
        [InlineData("DATE", "TO_DATE('-0044-03-15', 'SYYYY-MM-DD')", "it is before the year 1. The value is \"-0044-03-15 00:00:00\"")]
        [InlineData("DATE", "TO_DATE('1500-02-29', 'YYYY-MM-DD')", "it isn't a date and time in the years 0001 to 9999. The value is \"1500-02-29 00:00:00\"")]
        [InlineData("TIMESTAMP WITH TIME ZONE", "TIMESTAMP '0001-01-01 00:00:00 +05:00'", "it isn't a moment in the years 0001 to 9999 with an offset of at most 14 hours")]
        [InlineData("NUMBER(*,0)", "9999999999999999999999999999999999999999", "it has more than 38 digits before the point")]
        [InlineData("VARCHAR2(10)", "UTL_RAW.CAST_TO_VARCHAR2('61FF')", "it has bytes that are no character of its character set, or it is hidden from this user")]
        [InlineData("NVARCHAR2(10)", @"UNISTR('\D83D')", "it has bytes that are no character of its character set, or it is hidden from this user")]
        public async Task A_value_without_a_shared_form_stops_the_copy(string type, string sql, string problem)
        {
            await ExecAsync($"CREATE TABLE t (v {type}, id NUMBER(4) PRIMARY KEY)", $"INSERT INTO t VALUES (NULL, 1)", $"INSERT INTO t VALUES ({sql}, 2)");

            await using var source = await _client.TransferReader.Open(_schema.User, "T");
            var seen = new List<string?[]>();
            var refused = await Assert.ThrowsAsync<TransferValueException>(async () =>
            {
                await foreach (var row in source.ReadRows(source.Table.Columns))
                {
                    seen.Add(row);
                }
            });

            // The row before it was handed out, and the one with the value is named by its key.
            Assert.Equal((string?[])[null, "1"], Assert.Single(seen));
            Assert.StartsWith("The row with ID = 2, column V: ", refused.MessageWithValue);
            Assert.Contains(problem, refused.MessageWithValue);
            Assert.DoesNotContain("1500", refused.Message);
        }

        [Fact]
        public async Task Only_the_columns_asked_for_are_read_and_in_that_order()
        {
            await ExecAsync("CREATE TABLE t (a NUMBER(4), b VARCHAR2(5), c DATE)", "INSERT INTO t VALUES (1, 'x', DATE '2026-01-01')");
            await using var source = await _client.TransferReader.Open(_schema.User, "T");
            var columns = source.Table.Columns;

            Assert.Throws<ArgumentException>(() => source.ReadRows([]));
            Assert.Throws<ArgumentException>(() => source.ReadRows([new SharedColumn { Name = "A", Type = SharedType.Int16, SourceType = "x", IsNullable = true }]));
            Assert.Equal((string?[])["2026-01-01 00:00:00", "1"], Assert.Single(await RowsAsync(source, [columns[2], columns[0]])));
            Assert.Throws<InvalidOperationException>(() => source.ReadRows(columns));
        }

        [Fact]
        public async Task Many_rows_arrive_once_each()
        {
            await ExecAsync("CREATE TABLE t AS SELECT level AS id, RPAD('x', MOD(level, 300), 'ü') AS v, MOD(level, 7) AS n FROM dual CONNECT BY level <= 30000");

            var rows = await RowsAsync();

            Assert.Equal(Enumerable.Range(1, 30000), rows.Select(row => int.Parse(row[0]!)).Order());
            Assert.All(rows, row => Assert.Equal((int.Parse(row[0]!) % 7).ToString(), row[2]));
        }

        [Fact]
        public async Task A_row_that_is_too_long_stops_the_copy_and_a_long_one_arrives()
        {
            await ExecAsync("CREATE TABLE t (id NUMBER(4) PRIMARY KEY, c CLOB, b BLOB)", """
                DECLARE c CLOB; b BLOB; chunk VARCHAR2(32000) := RPAD('x', 32000, 'y');
                BEGIN
                  INSERT INTO t VALUES (1, EMPTY_CLOB(), EMPTY_BLOB()) RETURNING c, b INTO c, b;
                  FOR i IN 1 .. 100 LOOP
                    DBMS_LOB.WRITEAPPEND(c, 32000, chunk);
                    DBMS_LOB.WRITEAPPEND(b, 16000, UTL_RAW.CAST_TO_RAW(SUBSTR(chunk, 1, 16000)));
                  END LOOP;
                  COMMIT;
                END;
                """);

            var row = Assert.Single(await RowsAsync());
            Assert.Equal((3_200_000, 3_200_000), (row[1]!.Length, row[2]!.Length));

            await ExecAsync("""
                DECLARE b BLOB; one BLOB;
                BEGIN
                  SELECT b INTO one FROM t WHERE id = 1;
                  INSERT INTO t VALUES (2, 'x', EMPTY_BLOB()) RETURNING b INTO b;
                  FOR i IN 1 .. 11 LOOP DBMS_LOB.APPEND(b, one); END LOOP;
                  COMMIT;
                END;
                """);
            Assert.Equal("Row 2 is too long: as text it has more than 33,554,432 characters, the most that a copy to another database type takes in a row (binary data has two a byte).",
                (await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync())).Message);
        }

        // ---- The table ----

        private static string[] Told(IEnumerable<TransferRemark> remarks) => [.. remarks.Select(remark => $"{remark.Weight}: {remark.Text}")];

        [Fact]
        public async Task The_catalog_is_read_as_it_is()
        {
            await ExecAsync("CREATE SEQUENCE numbers", """
                CREATE TABLE t ("Key b" NUMBER(4) NOT NULL, v VARCHAR2(5) DEFAULT 'x' NOT NULL, a NUMBER(4) NOT NULL, i NUMBER(9) GENERATED ALWAYS AS IDENTITY, s NUMBER(9) DEFAULT numbers.NEXTVAL, d AS (a * 2), h NUMBER(4) INVISIBLE,
                  f BFILE, PRIMARY KEY (a, "Key b"))
                """, "INSERT INTO t (\"Key b\", a) SELECT level, level FROM dual CONNECT BY level <= 50", "BEGIN DBMS_STATS.GATHER_TABLE_STATS(USER, 'T'); END;");

            var table = await DescribeAsync();

            Assert.Equal((_schema.User, "T", 50L), (table.Schema, table.Name, table.EstimatedRows));
            Assert.Equal(["Key b/Int16/NUMBER(4)/2", "V/Text(5)/VARCHAR2(5 BYTE)/", "A/Int16/NUMBER(4)/1", "I/Int32/NUMBER(9)/#", "S/Int32/NUMBER(9)/?#", "D/Decimal/NUMBER/?", "H/Int16/NUMBER(4)/?"],
                table.Columns.Select(column => $"{column.Name}/{column.Type}/{column.SourceType}/{(column.IsNullable ? "?" : "")}{column.KeyPosition}{(column.IsNumbered ? "#" : "")}"));
            Assert.Equal(["A", "Key b"], table.Key.Select(column => column.Name));
            Assert.Equal([new LeftOutColumn("F", "BFILE", "the app can't read its type", false)], table.LeftOut);
            Assert.Empty(table.Remarks);
            Assert.Equal((string?[])["2", "x", "2", "2", "2", "4", null], (await RowsAsync()).Single(row => row[0] == "2"));
        }

        [Fact]
        public async Task A_key_that_the_server_does_not_keep_is_none()
        {
            await ExecAsync("CREATE TABLE t (id NUMBER(4) PRIMARY KEY DISABLE, u NUMBER(4) UNIQUE)", "CREATE TYPE point AS OBJECT (x NUMBER)", "CREATE TABLE p (k NUMBER(4), v point, PRIMARY KEY (k))", "INSERT INTO p VALUES (1, point(1))");

            Assert.Empty((await DescribeAsync()).Key);
            var table = await DescribeAsync("P");
            Assert.Equal(["V"], table.LeftOut.Select(column => column.Name));
            Assert.Equal(["K"], table.Key.Select(column => column.Name));
            Assert.Equal((string?[])["1"], Assert.Single(await RowsAsync("P")));
        }

        [Fact]
        public async Task What_is_no_table_is_not_found()
        {
            await ExecAsync("CREATE VIEW v AS SELECT 1 AS x FROM dual");

            foreach (var name in new[] { "V", "t", "NONE" })
            {
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => DescribeAsync(name));
            }
        }

        [Fact]
        public async Task Special_tables()
        {
            await ExecAsync("CREATE GLOBAL TEMPORARY TABLE t (x NUMBER) ON COMMIT PRESERVE ROWS", "CREATE TABLE iot (x NUMBER(4) PRIMARY KEY, y CLOB) ORGANIZATION INDEX", "INSERT INTO iot VALUES (1, 'a')",
                "CREATE TABLE parts (x NUMBER(4)) PARTITION BY RANGE (x) (PARTITION a VALUES LESS THAN (10), PARTITION b VALUES LESS THAN (MAXVALUE))", "INSERT INTO parts SELECT level FROM dual CONNECT BY level <= 20",
                "CREATE TABLE \"it's \"\"x\"\"\" (\"a \"\"b\"\"\" NUMBER(4))".Replace("\"\"", "'"), "INSERT INTO \"it's 'x'\" VALUES (7)");

            Assert.Equal(["Blocks: This is a temporary table: each session sees only its own rows in it, so there is nothing to copy."], Told((await DescribeAsync()).Remarks));
            Assert.Equal((string?[])["1", "a"], Assert.Single(await RowsAsync("IOT")));
            Assert.Equal(20, (await RowsAsync("PARTS")).Count);
            Assert.Equal((string?[])["7"], Assert.Single(await RowsAsync("it's 'x'")));
        }

        // 23 says it with another number than 21.
        [Fact]
        public async Task A_table_that_may_not_be_read_blocks_the_copy()
        {
            await ExecAsync("CREATE TABLE t (id NUMBER(4))", "INSERT INTO t VALUES (1)");
            await using var other = await OracleTestSchema.CreateAsync(_fixture, "CREATE SESSION");
            await ExecAsync($"GRANT INSERT ON t TO {other.User}");
            await using var client = await other.ClientAsync(schema: _schema.User);

            Assert.Equal(["Blocks: You aren't allowed to read this table."], Told((await client.TransferReader.Describe(_schema.User, "T")).Remarks));

            await ExecAsync($"GRANT READ ON t TO {other.User}");
            await using var source = await client.TransferReader.Open(_schema.User, "T");
            Assert.Empty(source.Table.Remarks);
            Assert.Equal((string?[])["1"], Assert.Single(await RowsAsync(source)));
        }

        [Fact]
        public async Task A_policy_that_hides_rows_is_said()
        {
            await ExecAsync("CREATE TABLE t (id NUMBER(4), v VARCHAR2(10))", "INSERT INTO t SELECT level, 'x' FROM dual CONNECT BY level <= 4", "CREATE FUNCTION some_rows(s VARCHAR2, o VARCHAR2) RETURN VARCHAR2 IS BEGIN RETURN 'id <= 2'; END;");
            await _schema.AsSystemAsync($"BEGIN DBMS_RLS.ADD_POLICY('{_schema.User}', 'T', 'P1', '{_schema.User}', 'SOME_ROWS', 'SELECT'); END;");

            Assert.Equal(["Loss: The table has a security policy, which can hide rows or values. Only what you are allowed to see is copied."], Told((await DescribeAsync()).Remarks));
            Assert.Equal(2, (await RowsAsync()).Count);

            // One that only hides a text is noticed by the server's hash of it: the copy would have NULL there, and nobody would know.
            await _schema.AsSystemAsync($"BEGIN DBMS_RLS.DROP_POLICY('{_schema.User}', 'T', 'P1'); DBMS_RLS.ADD_POLICY('{_schema.User}', 'T', 'P2', '{_schema.User}', 'SOME_ROWS', 'SELECT', sec_relevant_cols => 'V', sec_relevant_cols_opt => DBMS_RLS.ALL_ROWS); END;");
            Assert.Single((await DescribeAsync()).Remarks);
        }

        // ---- Changes meanwhile ----

        [Fact]
        public async Task A_table_that_was_only_just_made_can_be_read()
        {
            for (var i = 0; i < 3; i++)
            {
                await ExecAsync($"CREATE TABLE new{i} (id NUMBER(4))", $"INSERT INTO new{i} VALUES (1)");
                Assert.Single(await RowsAsync($"NEW{i}"));
            }
        }

        [Fact]
        public async Task Rows_changed_meanwhile_are_not_seen_and_nobody_waits()
        {
            await ExecAsync("CREATE TABLE t AS SELECT level AS id, RPAD('x', 100) AS v FROM dual CONNECT BY level <= 20000");
            await using var source = await _client.TransferReader.Open(_schema.User, "T");

            await ExecAsync("DELETE FROM t WHERE id > 10", "INSERT INTO t VALUES (-1, 'new')");

            var rows = await RowsAsync(source);
            Assert.Equal(20000, rows.Count);
            Assert.DoesNotContain(rows, row => row[0] == "-1");
        }

        [Theory]
        [InlineData("DROP TABLE t PURGE")]
        [InlineData("TRUNCATE TABLE t")]
        public async Task A_table_changed_before_the_rows_stops_the_copy(string change)
        {
            await ExecAsync("CREATE TABLE t AS SELECT level AS id, RPAD('x', 100) AS v FROM dual CONNECT BY level <= 20000");
            await using var source = await _client.TransferReader.Open(_schema.User, "T");

            await ExecAsync(change);

            Assert.Equal("Someone changed the definition of the source's table during the copy. Try again.", (await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync(source))).Message);
        }

        // To the server both are the same: a name that it doesn't know. Trying again helps only once.
        [Theory]
        [InlineData("ALTER TABLE t DROP COLUMN v")]
        [InlineData("DROP FUNCTION twice")]
        public async Task A_column_that_cant_be_read_any_more_stops_the_copy_with_the_servers_words(string change)
        {
            await ExecAsync("CREATE FUNCTION twice(n NUMBER) RETURN NUMBER DETERMINISTIC IS BEGIN RETURN 2 * n; END;", "CREATE TABLE t (id NUMBER(4), v NUMBER(4), w NUMBER AS (twice(id)))", "INSERT INTO t (id, v) VALUES (1, 2)");
            await using var source = await _client.TransferReader.Open(_schema.User, "T");

            await ExecAsync(change);

            Assert.StartsWith("Someone changed the definition of the source's table during the copy, or one of its columns is computed with something that is gone. The server says: ORA-00904: ",
                (await Assert.ThrowsAsync<InvalidScriptException>(() => RowsAsync(source))).Message);
        }

        [Fact]
        public async Task An_infinite_number_stops_the_copy()
        {
            await ExecAsync("CREATE TABLE t (n NUMBER)", "INSERT INTO t VALUES (UTL_RAW.CAST_TO_NUMBER('FF65'))");
            await using var source = await _client.TransferReader.Open(_schema.User, "T");

            Assert.Contains("it is infinite", (await Assert.ThrowsAsync<TransferValueException>(() => RowsAsync(source))).Message);
        }

        // ---- Stop, and what breaks ----

        [Fact]
        public async Task A_stop_ends_the_reading_and_the_servers_work()
        {
            await ExecAsync("CREATE TABLE t AS SELECT level AS id, RPAD('x', 200) AS v FROM dual CONNECT BY level <= 100000");
            await using var client = await _schema.ClientAsync();
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();
            var seen = 0;

            await using (var source = await client.TransferReader.Open(_schema.User, "T"))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in source.ReadRows(source.Table.Columns, stop.Token))
                    {
                        if (++seen == 3000)
                        {
                            clock.Start();
                            await stop.CancelAsync();
                        }
                    }
                });
            }

            Assert.True(seen < 100000 && clock.Elapsed < TimeSpan.FromSeconds(5), $"{seen} rows, {clock.Elapsed}");
            Assert.True(await _fixture.NothingRunsAsync(_schema.User, TimeSpan.FromSeconds(10)));
            // The connection is as before.
            await using var again = await client.TransferReader.Open(_schema.User, "T");
            await foreach (var _ in again.ReadRows(again.Table.Columns))
            {
                break;
            }
        }

        [Fact]
        public async Task A_broken_connection_is_named_as_the_sources()
        {
            await ExecAsync("CREATE TABLE t AS SELECT level AS id, RPAD('x', 1000) AS v FROM dual CONNECT BY level <= 20000");
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            await using var client = await _schema.ClientAsync(proxy.Port);
            await using var source = await client.TransferReader.Open(_schema.User, "T");
            var seen = 0;

            var error = await Assert.ThrowsAsync<InvalidScriptException>(async () =>
            {
                await foreach (var _ in source.ReadRows(source.Table.Columns))
                {
                    if (seen++ == 0)
                    {
                        proxy.Arm(1, deliver: false);
                    }
                }
            });

            Assert.Equal("The connection to the source server broke during the copy.", error.Message);
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleTransferReaderTestsOnFree : OracleTransferReaderTests
    {
        public OracleTransferReaderTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleTransferReaderTestsOnXe : OracleTransferReaderTests
    {
        public OracleTransferReaderTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
