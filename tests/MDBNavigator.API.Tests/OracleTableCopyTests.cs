using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Oracle;
using Oracle.ManagedDataAccess.Client;
using System.Diagnostics;
using System.Globalization;

namespace MDBNavigator.API.Tests
{
    // Oracle's table copy, directly against the fixture's server (the way through the API is in OracleTableCopyApiTests). Written once, run against Oracle Free and
    // XE. Each test makes its own two schemas and drops them. Every copy goes through CopyAsync, which compares both whole schemas before and after it, through
    // connections of its own: nothing but the target table may ever differ, and after a failure nothing at all.
    public abstract class OracleTableCopyTests : IAsyncLifetime
    {
        private readonly OracleServerFixture _fixture;
        private OracleTestSchema _source = null!;
        private OracleTestSchema _target = null!;
        private OracleClient _sourceClient = null!;
        private OracleClient _targetClient = null!;

        protected OracleTableCopyTests(OracleServerFixture fixture) => _fixture = fixture;

        private bool Has23 => _targetClient.Server.Major >= 23;

        public async Task InitializeAsync()
        {
            _source = await OracleTestSchema.CreateAsync(_fixture);
            _target = await OracleTestSchema.CreateAsync(_fixture);
            await _target.ExecAsync("CREATE TABLE neighbour (id NUMBER PRIMARY KEY, v VARCHAR2(10))", "INSERT INTO neighbour SELECT level, 'a' FROM dual CONNECT BY level <= 2");
            _sourceClient = await _source.ClientAsync();
            _targetClient = await _target.ClientAsync();
        }

        public async Task DisposeAsync()
        {
            await _sourceClient.DisposeAsync();
            await _targetClient.DisposeAsync();
            await _source.DisposeAsync();
            await _target.DisposeAsync();
        }

        // ---- Helpers ----

        private sealed record Outcome(TableCopyResult? Result, Exception? Error, TableCopyStarted? Started)
        {
            public TableCopyResult Completed => Result ?? throw new Xunit.Sdk.XunitException($"Not copied: {Error}");
            public string Refusal => Error is InvalidScriptException and not ChangesKeptException ? Error.Message : throw Unexpected();
            public string Kept => Error is ChangesKeptException ? Error.Message : throw Unexpected();
            public bool WasStopped => Error is OperationCanceledException ? true : throw Unexpected();
            private Xunit.Sdk.XunitException Unexpected() => new($"Not the expected end: {Error?.ToString() ?? $"{Result?.RowsCopied} rows copied"}");
        }

        // mayChange: the test itself changes something meanwhile, so it compares by itself.
        private async Task<Outcome> CopyAsync(string table, string? target = null, TableCopyMode mode = TableCopyMode.Create, Func<Task>? onStarted = null, Func<long, Task>? onProgress = null,
            bool mayChange = false, OracleClient? source = null, OracleClient? into = null, CancellationToken ct = default)
        {
            target ??= table;
            var (sourceBefore, before, others) = mayChange ? ("", "", "") : (await _source.StateAsync(), await _target.StateAsync(), await _target.StateAsync(target));
            TableCopyStarted? started = null;
            var (result, error) = ((TableCopyResult?)null, (Exception?)null);
            var spec = new TableCopySpec { SourceSchema = _source.User, SourceTable = table, TargetSchema = _target.User, TargetTable = target, Mode = mode };
            try
            {
                result = await (into ?? _targetClient).TableCopy.CopyFrom(source ?? _sourceClient, spec, info =>
                {
                    started = info;
                    return onStarted?.Invoke() ?? Task.CompletedTask;
                }, rows => onProgress?.Invoke(rows) ?? Task.CompletedTask, ct);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            if (!mayChange)
            {
                Assert.Equal(sourceBefore, await _source.StateAsync());
                Assert.Equal(others, await _target.StateAsync(target));
                if (error is not null)
                {
                    Assert.Equal(before, await _target.StateAsync());
                }
            }
            return new Outcome(result, error, started);
        }

        private Task<Outcome> AppendAsync(string table, string? target = null) => CopyAsync(table, target, TableCopyMode.Append);

        private async Task AssertSameRowsAsync(string table, string? target = null)
        {
            var rows = await _source.DumpAsync(table);
            Assert.NotEmpty(rows);
            Assert.Equal(rows, await _target.DumpAsync(target ?? table));
        }

        private const string Numbers = "SELECT level FROM dual CONNECT BY level <= ";

        // ---- Values ----

        private async Task MakeTypesAsync()
        {
            await _source.ExecAsync($"""
                CREATE TABLE types (id NUMBER PRIMARY KEY, n NUMBER, n2 NUMBER(10,2), n0 NUMBER(*,0), nn NUMBER(5,-2), ns NUMBER(3,5), f FLOAT, f5 FLOAT(20), bf BINARY_FLOAT, bd BINARY_DOUBLE,
                  da DATE, ts TIMESTAMP, t9 TIMESTAMP(9), t0 TIMESTAMP(0), tz TIMESTAMP(9) WITH TIME ZONE, tl TIMESTAMP(9) WITH LOCAL TIME ZONE, ds INTERVAL DAY(9) TO SECOND(9), ym INTERVAL YEAR(9) TO MONTH,
                  ch CHAR(5), cc CHAR(5 CHAR), v VARCHAR2(4000), vc VARCHAR2(20 CHAR), nc NCHAR(5), nv NVARCHAR2(2000), c CLOB, cn NCLOB, r RAW(2000), b BLOB, j JSON{(Has23 ? ", bo BOOLEAN" : "")})
                """,
                // Ordinary values.
                """
                INSERT INTO types (id, n, n2, n0, nn, ns, f, f5, bf, bd, da, ts, t9, t0, tz, tl, ds, ym, ch, cc, v, vc, nc, nv, c, cn, r, b, j) VALUES
                  (1, 0.1, -1.5, 7, 12300, 0.00123, 1.5, 3.25, 0.1, 0.1, DATE '2026-02-28', TIMESTAMP '2026-06-15 10:00:00.123456', TIMESTAMP '2026-06-15 10:00:00.123456789', TIMESTAMP '2026-06-15 10:00:00',
                   TIMESTAMP '2026-10-25 02:30:00 Europe/Berlin CET', TIMESTAMP '2026-01-02 03:04:05.000000001', INTERVAL '5 01:02:03.000000004' DAY TO SECOND, INTERVAL '-3-4' YEAR TO MONTH,
                   'a', 'ü', 'it''s' || CHR(13) || CHR(10) || UNISTR('\6F22\D83D\DE00') || CHR(0) || ' ', 'ü  ', N'x', UNISTR('\6F22\D83D\DE00'), TO_CLOB(UNISTR('\6F22\D83D\DE00')) || ' x ', TO_NCLOB('n'), HEXTORAW('00FF27'), TO_BLOB(HEXTORAW('00FF')),
                   JSON_OBJECT('d' VALUE SYSTIMESTAMP, 'f' VALUE TO_BINARY_DOUBLE(0.1), 'n' VALUE 1.10, 't' VALUE 'ü', 'x' VALUE JSON('{"$numberLong": "5"}') RETURNING JSON))
                """,
                // The ends of the ranges, and the hour that comes twice once more.
                """
                INSERT INTO types (id, n, n2, n0, nn, ns, f, f5, bf, bd, da, ts, t9, t0, tz, tl, ds, ym, ch, v, c, cn, r, b, j) VALUES
                  (-2, 9.9999999999999999999999999999999999999E125, 99999999.99, -99999999999999999999999999999999999999, -9999900, 0.00999, -1E-130, 1E100, BINARY_FLOAT_INFINITY, BINARY_DOUBLE_NAN,
                   DATE '-4712-01-01', TIMESTAMP '9999-12-31 23:59:59.999999', TIMESTAMP '0001-01-01 00:00:00.000000001', TIMESTAMP '1969-12-31 23:59:59',
                   TIMESTAMP '2026-10-25 02:30:00 Europe/Berlin CEST', TIMESTAMP '2026-06-02 03:04:05', INTERVAL '-999999999 23:59:59.999999999' DAY(9) TO SECOND(9), INTERVAL '999999999-11' YEAR(9) TO MONTH,
                   '     ', ' ', EMPTY_CLOB(), EMPTY_CLOB(), HEXTORAW('00'), EMPTY_BLOB(), JSON('null'))
                """,
                """
                INSERT INTO types (id, n, n0, f, bf, bd, da, tz, c, b, j) VALUES (3.5, -1E-130, 0, 1/3, 1.17549435E-38F, 4.94065645841247E-324D, DATE '2026-03-29', TIMESTAMP '2026-06-15 10:00:00.5 -08:00', NULL, EMPTY_BLOB(), JSON('[1, "a", {"b": {}}]'))
                """,
                "INSERT INTO types (id, n, f, bf, bd, tz, c, v, j) VALUES (4, 1/3, 123456789012345678901234567890, 3.40282347E+38F, 1.7976931348623157E308D, TIMESTAMP '1883-11-18 12:00:00 America/New_York', 'c', NULL, JSON('\"x\"'))",
                "INSERT INTO types (id) VALUES (5)",
                // Longer than what comes with a row, and than a parameter of 32,767 bytes.
                """
                DECLARE c CLOB; b BLOB; some VARCHAR2(12000 BYTE) := RPAD(UNISTR('\6F22\D83D\DE00'), 3000, 'abü');
                BEGIN
                  INSERT INTO types (id, c, cn, b, v, nv, r, j) VALUES (6, EMPTY_CLOB(), EMPTY_CLOB(), EMPTY_BLOB(), RPAD('v', 4000, 'w'), RPAD(N'ü', 2000, N'ä'), UTL_RAW.COPIES('AB', 2000), JSON('{"long": "' || RPAD('j', 3900, 'k') || '"}'))
                    RETURNING c, b INTO c, b;
                  FOR i IN 1 .. 30 LOOP
                    DBMS_LOB.WRITEAPPEND(c, LENGTH2(some), some);
                    DBMS_LOB.WRITEAPPEND(b, 2000, UTL_RAW.COPIES(HEXTORAW('0A00'), 1000));
                  END LOOP;
                  UPDATE types SET cn = TO_NCLOB(c) WHERE id = 6;
                  COMMIT;
                END;
                """);
            if (Has23)
            {
                await _source.ExecAsync("UPDATE types SET bo = CASE id WHEN 1 THEN TRUE WHEN -2 THEN FALSE END");
            }
        }

        [Fact]
        public async Task Every_type_arrives_exactly_in_a_new_table_and_an_existing_one()
        {
            await MakeTypesAsync();

            var created = (await CopyAsync("TYPES")).Completed;

            Assert.Equal(6, created.RowsCopied);
            Assert.Empty(created.SkippedColumns);
            Assert.Empty(created.Notes);
            await AssertSameRowsAsync("TYPES");
            Assert.Equal(await _source.ColumnsAsync("TYPES"), await _target.ColumnsAsync("TYPES"));
            Assert.Equal(["ID"], await _target.LinesAsync("SELECT k.column_name FROM user_constraints c JOIN user_cons_columns k USING (constraint_name) WHERE c.table_name = 'TYPES' AND c.constraint_type = 'P'"));

            await _target.ExecAsync("CREATE TABLE again AS SELECT * FROM types WHERE 1 = 0");
            var added = (await AppendAsync("TYPES", "AGAIN")).Completed;
            Assert.Equal(6, added.RowsCopied);
            Assert.Empty(added.Notes);
            await AssertSameRowsAsync("TYPES", "AGAIN");
        }

        [Theory]
        [InlineData("LONG", "RPAD('ü漢', 3999, 'x')")]
        [InlineData("LONG RAW", "HEXTORAW('00FF27')")]
        public async Task The_old_long_types_arrive_too(string type, string value)
        {
            await _source.ExecAsync($"CREATE TABLE old (l {type}, id NUMBER, v VARCHAR2(4000))", $"INSERT INTO old VALUES ({value}, 1, RPAD('v', 4000, 'v'))", "INSERT INTO old VALUES (NULL, 2, NULL)");

            Assert.Equal(2, (await CopyAsync("OLD")).Completed.RowsCopied);
            await AssertSameRowsAsync("OLD");
            await _target.ExecAsync($"CREATE TABLE lob (id NUMBER, l {(type == "LONG" ? "CLOB" : "BLOB")}, v CLOB)");
            Assert.Equal(2, (await AppendAsync("OLD", "LOB")).Completed.RowsCopied);
            // V is a VARCHAR2 in one, shown by its bytes, and a CLOB in the other.
            static string WithoutV(string dump) => string.Join('\n', dump.Split('\n').Select(line => line[..line.IndexOf(" | V=", StringComparison.Ordinal)]));
            Assert.Equal(WithoutV(await _source.DumpAsync("OLD")), WithoutV(await _target.DumpAsync("LOB")));
            Assert.Equal("4000", await _target.LineAsync("SELECT LENGTH(v) FROM lob WHERE id = 1"));
        }

        // Every region that the server knows, in winter, in summer and around the change of the clocks.
        [Fact]
        public async Task Time_zones_keep_their_names_and_moments()
        {
            await _source.ExecAsync("CREATE TABLE zones (tz TIMESTAMP WITH TIME ZONE)", """
                INSERT INTO zones
                SELECT FROM_TZ(TO_TIMESTAMP(start_at, 'YYYY-MM-DD HH24:MI') + NUMTODSINTERVAL(n * step, 'HOUR'), '+00:00') AT TIME ZONE tzname
                FROM (SELECT DISTINCT tzname FROM v$timezone_names), (SELECT level - 1 AS n FROM dual CONNECT BY level <= 8),
                     (SELECT '2026-10-24 22:30' AS start_at, 1 AS step FROM dual UNION ALL SELECT '1950-07-01 00:00', 1234 FROM dual)
                """);

            Assert.True((await CopyAsync("ZONES")).Completed.RowsCopied > 5000);

            await AssertSameRowsAsync("ZONES");
        }

        // Numbers as the driver's decimal would round them, and every exponent.
        [Fact]
        public async Task Numbers_arrive_digit_for_digit()
        {
            await _source.ExecAsync("CREATE TABLE numbers (id NUMBER, n NUMBER, d BINARY_DOUBLE, f BINARY_FLOAT)", """
                BEGIN
                  DBMS_RANDOM.SEED(221);
                  FOR i IN -130 .. 125 LOOP
                    FOR s IN 1 .. 12 LOOP
                      INSERT INTO numbers VALUES (i, TO_NUMBER(SUBSTR(TO_CHAR(TRUNC(DBMS_RANDOM.VALUE(1E39, 9.9E39))), 1, 3 * s) || 'E' || (i - 3 * s)) * (CASE WHEN MOD(s, 2) = 0 THEN -1 ELSE 1 END),
                        TO_BINARY_DOUBLE(DBMS_RANDOM.VALUE) * POWER(10D, i), TO_BINARY_FLOAT(DBMS_RANDOM.VALUE) * POWER(10D, i / 4));
                    END LOOP;
                  END LOOP;
                  COMMIT;
                END;
                """);

            Assert.Equal(256 * 12, (await CopyAsync("NUMBERS")).Completed.RowsCopied);

            await AssertSameRowsAsync("NUMBERS");
        }

        [Fact]
        public async Task A_row_that_is_too_long_is_refused_and_a_long_one_arrives()
        {
            await _source.ExecAsync("CREATE TABLE long_rows (id NUMBER, b BLOB)", """
                DECLARE b BLOB;
                BEGIN
                  INSERT INTO long_rows VALUES (1, EMPTY_BLOB()) RETURNING b INTO b;
                  FOR i IN 1 .. 620 LOOP DBMS_LOB.WRITEAPPEND(b, 32000, UTL_RAW.CAST_TO_RAW(RPAD('x', 32000, 'x'))); END LOOP;
                  COMMIT;
                END;
                """);
            Assert.Equal(1, (await CopyAsync("LONG_ROWS")).Completed.RowsCopied);
            Assert.Equal(["19840000"], await _target.LinesAsync("SELECT DBMS_LOB.GETLENGTH(b) FROM long_rows"));

            await _source.ExecAsync("DECLARE b BLOB; BEGIN SELECT b INTO b FROM long_rows FOR UPDATE; DBMS_LOB.APPEND(b, b); COMMIT; END;");
            Assert.Equal("Row 1 of the source is too long: a copy takes at most 32 MB in a row, counting two bytes for each character.", (await CopyAsync("LONG_ROWS", "OTHER")).Refusal);
        }

        // The server gives the first large value to the JSON column, so that one has to come first: both texts are JSON here, and nothing would refuse them.
        [Fact]
        public async Task Large_texts_around_a_JSON_column_stay_in_their_columns()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, a CLOB, b BLOB, j JSON, c CLOB)", """
                DECLARE one CLOB; two CLOB; some VARCHAR2(32000) := RPAD('x', 30000, 'x');
                BEGIN
                  one := '{"first": "' || some || some || '"}';
                  two := '{"json": "' || some || some || '"}';
                  INSERT INTO t VALUES (1, one, TO_BLOB(UTL_RAW.CAST_TO_RAW('{"blob": 1}')), JSON(two), one);
                  INSERT INTO t VALUES (2, '{}', NULL, JSON(two), NULL);
                  INSERT INTO t VALUES (3, one, NULL, JSON('{}'), two);
                  COMMIT;
                END;
                """);

            Assert.Equal(3, (await CopyAsync("T")).Completed.RowsCopied);

            await AssertSameRowsAsync("T");
        }

        // The driver finds no parameter behind them (OracleRowWriter.NameProblem).
        [Fact]
        public async Task Two_hyphens_in_a_name_are_refused()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, \"a--b\" NUMBER)", "INSERT INTO t VALUES (1, 2)");

            Assert.Equal("Column a--b: The column name has two hyphens in a row (--), and Oracle's driver can't add rows then.", (await CopyAsync("T")).Refusal);
        }

        // ---- A new table ----

        [Fact]
        public async Task A_new_table_gets_the_columns_and_the_key_and_the_notes_name_the_rest()
        {
            await _source.ExecAsync("CREATE TABLE other (id NUMBER PRIMARY KEY)", "INSERT INTO other VALUES (1)", "CREATE SEQUENCE s", """
                CREATE TABLE shop ("Order Id" NUMBER(10), line NUMBER(5) NOT NULL, name VARCHAR2(20 BYTE) DEFAULT 'it''s' NOT NULL, "größe" NUMBER(6,2) DEFAULT 1.5, made DATE DEFAULT SYSDATE, state VARCHAR2(5) DEFAULT ON NULL 'new',
                  upper_name AS (UPPER(name)), twice NUMBER(12,2) GENERATED ALWAYS AS ("größe" * 2) VIRTUAL, hidden NUMBER INVISIBLE, number_ NUMBER DEFAULT s.NEXTVAL, other_id NUMBER,
                  CONSTRAINT shop_pk PRIMARY KEY (line, "Order Id"), CONSTRAINT shop_u UNIQUE (name), CONSTRAINT shop_c CHECK (line > 0), CONSTRAINT shop_f FOREIGN KEY (other_id) REFERENCES other (id))
                """, "CREATE INDEX shop_i ON shop (made)", "CREATE TRIGGER shop_t BEFORE INSERT ON shop FOR EACH ROW BEGIN NULL; END;", "COMMENT ON TABLE shop IS 'c'",
                "INSERT INTO shop (\"Order Id\", line, name, hidden) VALUES (1, 2, 'n', 5)");

            var copied = (await CopyAsync("SHOP", "New Shop")).Completed;

            Assert.Equal(["The new table doesn't have these of the source's: unique constraints SHOP_U; foreign keys SHOP_F; check constraints SHOP_C; indexes SHOP_I; triggers SHOP_T; comments.",
                "The defaults of these columns come from a sequence, which isn't copied, so they have none in the new table: NUMBER_."], copied.Notes);
            Assert.Equal(await _source.ColumnsAsync("SHOP"), await _target.ColumnsAsync("New Shop"));
            await AssertSameRowsAsync("SHOP", "New Shop");
            Assert.Equal(["LINE|1", "Order Id|2"], await _target.LinesAsync(
                "SELECT k.column_name, k.position FROM user_constraints c JOIN user_cons_columns k USING (constraint_name) WHERE c.table_name = 'New Shop' AND c.constraint_type = 'P' ORDER BY k.position"));
        }

        // Oracle keeps the comment with the default, and what stands behind it on its line is part of it.
        [Fact]
        public async Task A_comment_after_a_default_takes_nothing_of_the_column_with_it()
        {
            await _source.ExecAsync("CREATE TABLE t (a NUMBER DEFAULT 1 -- one\n, v AS (a + 1 -- more\n), c NUMBER DEFAULT 7 -- seven\n NOT NULL)", "INSERT INTO t (a, c) VALUES (2, 3)");

            Assert.Empty((await CopyAsync("T")).Completed.Notes);

            Assert.Equal(await _source.ColumnsAsync("T"), await _target.ColumnsAsync("T"));
            await AssertSameRowsAsync("T");
            await _target.ExecAsync("INSERT INTO t (a) VALUES (DEFAULT)");
            Assert.Equal(["1|2|7"], await _target.LinesAsync("SELECT a, v, c FROM t WHERE a = 1"));
            Assert.Equal(1400, (await Assert.ThrowsAsync<OracleException>(() => _target.ExecAsync("INSERT INTO t (c) VALUES (NULL)"))).Number);
        }

        // Behind the last column only its NOT NULL stands, so nothing failed: the new column took NULL.
        [Fact]
        public async Task A_comment_after_the_last_default_keeps_its_NOT_NULL()
        {
            await _source.ExecAsync("CREATE TABLE t (c NUMBER DEFAULT 7 -- seven\n NOT NULL)", "INSERT INTO t VALUES (3)");

            Assert.Empty((await CopyAsync("T")).Completed.Notes);

            Assert.Equal(await _source.ColumnsAsync("T"), await _target.ColumnsAsync("T"));
            Assert.Equal(1400, (await Assert.ThrowsAsync<OracleException>(() => _target.ExecAsync("INSERT INTO t VALUES (NULL)"))).Number);
        }

        // Its rows don't have to keep to it.
        [Fact]
        public async Task A_disabled_key_is_left_out_and_named()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, CONSTRAINT k PRIMARY KEY (id) DISABLE)", "INSERT INTO t VALUES (1)", "INSERT INTO t VALUES (1)");

            Assert.Equal(["The new table doesn't have these of the source's: disabled primary key K."], (await CopyAsync("T")).Completed.Notes);
            await AssertSameRowsAsync("T");
        }

        // The sequence of a default belongs to the source's schema, which the target's user may not use.
        [Fact]
        public async Task A_default_that_the_target_does_not_have_is_an_error_that_names_the_columns()
        {
            await _source.ExecAsync("CREATE FUNCTION f (n NUMBER) RETURN NUMBER DETERMINISTIC IS BEGIN RETURN n; END;", "CREATE TABLE t (id NUMBER, v AS (f(id)))", "INSERT INTO t (id) VALUES (1)");

            Assert.StartsWith("The target server doesn't take the definition of the new table. It may be an expression of V. ORA-", (await CopyAsync("T")).Refusal);
        }

        [Theory]
        [InlineData("GENERATED ALWAYS AS IDENTITY", "ALWAYS", "8", "9")]
        [InlineData("GENERATED BY DEFAULT AS IDENTITY (START WITH 100 INCREMENT BY 5)", "BY DEFAULT", "135", "140")]
        [InlineData("GENERATED BY DEFAULT ON NULL AS IDENTITY (START WITH -1 INCREMENT BY -1 CACHE 5)", "BY DEFAULT", "-8", "-9")]
        // At the end of its numbers.
        [InlineData("GENERATED ALWAYS AS IDENTITY (START WITH 3 MAXVALUE 10 NOCACHE)", "ALWAYS", "10", null)]
        public async Task A_new_table_goes_on_with_the_next_number(string identity, string generation, string highest, string? next)
        {
            await _source.ExecAsync($"CREATE TABLE t (id NUMBER {identity} PRIMARY KEY, v NUMBER)", "INSERT INTO t (v) SELECT level FROM dual CONNECT BY level <= 8");

            var notes = (await CopyAsync("T")).Completed.Notes;

            await AssertSameRowsAsync("T");
            Assert.Equal(next is null ? ["The numbers of ID have come to their end in the source. The new table begins with them again, so give the column other numbers before you add rows."] : Array.Empty<string>(), notes);
            Assert.Equal([generation], await _target.LinesAsync("SELECT generation_type FROM user_tab_identity_cols WHERE table_name = 'T'"));
            if (next is null)
            {
                return;
            }
            await _target.ExecAsync("INSERT INTO t (v) VALUES (0)");
            Assert.Equal([$"{highest}|{next}"], await _target.LinesAsync("SELECT (SELECT id FROM t WHERE v = 8), (SELECT id FROM t WHERE v = 0) FROM dual"));
        }

        [Fact]
        public async Task Without_rows_the_numbers_begin_as_the_sources_do()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER GENERATED ALWAYS AS IDENTITY (START WITH 50), v NUMBER)");

            Assert.Equal(0, (await CopyAsync("T")).Completed.RowsCopied);

            await _target.ExecAsync("INSERT INTO t (v) VALUES (0)");
            Assert.Equal(["50|ALWAYS"], await _target.LinesAsync("SELECT id, (SELECT generation_type FROM user_tab_identity_cols WHERE table_name = 'T') FROM t"));
        }

        [Fact]
        public async Task A_name_that_is_taken_or_not_allowed_changes_nothing()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)");
            await _target.ExecAsync("CREATE VIEW v AS SELECT * FROM dual", "CREATE SEQUENCE q", "CREATE SYNONYM y FOR dual");

            foreach (var taken in new[] { "NEIGHBOUR", "V", "Q", "Y" })
            {
                var outcome = await CopyAsync("T", taken);
                Assert.Equal($"Something named {taken} already exists in {_target.User}. Choose another name, or add the rows to it if it is a table.", outcome.Refusal);
                Assert.Null(outcome.Started);
            }
            // 65 letters with two bytes each.
            Assert.StartsWith("The name \"" + new string('É', 65) + "\" is too long: Oracle takes 128 bytes", (await CopyAsync("T", new string('É', 65))).Refusal);
            Assert.Equal(1, (await CopyAsync("T", new string('É', 64))).Completed.RowsCopied);
            Assert.Equal($"Table {_source.User}.MISSING was not found.", Assert.IsType<DatabaseObjectNotFoundException>((await CopyAsync("MISSING")).Error).Message);
        }

        [Fact]
        public async Task A_table_with_the_new_name_made_during_the_copy_stays_as_it_is()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)");

            var outcome = await CopyAsync("T", onStarted: () => _target.ExecAsync("CREATE TABLE t (other NUMBER)", "INSERT INTO t VALUES (5)"), mayChange: true);

            Assert.Equal($"Something named T was made in {_target.User} during the copy. Choose another name.", outcome.Refusal);
            Assert.Equal("NEIGHBOUR,T", await _target.LineAsync("SELECT table_name FROM user_tables ORDER BY 1"));
            Assert.Equal(["5"], await _target.LinesAsync("SELECT other FROM t"));
            Assert.Empty(await _target.LinesAsync("SELECT object_name FROM user_recyclebin"));
        }

        // A rehearsal (TableCopyRunner.CheckAsync) ends the copy from here.
        [Theory]
        [InlineData(TableCopyMode.Create)]
        [InlineData(TableCopyMode.Append)]
        public async Task A_copy_that_ends_before_its_first_row_leaves_nothing(TableCopyMode mode)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER)");

            Assert.True((await CopyAsync("T", mode == TableCopyMode.Create ? "N" : "U", mode, onStarted: () => throw new OperationCanceledException())).WasStopped);

            // And the connections go on.
            Assert.Equal(1, (await AppendAsync("T", "U")).Completed.RowsCopied);
        }

        [Fact]
        public async Task A_source_that_was_only_just_made_can_be_read()
        {
            for (var i = 0; i < 3; i++)
            {
                await _source.ExecAsync($"CREATE TABLE t{i} AS SELECT level AS id FROM dual CONNECT BY level <= 3");
                Assert.Equal(3, (await CopyAsync($"T{i}")).Completed.RowsCopied);
            }
        }

        // ---- An existing table ----

        [Fact]
        public async Task Append_matches_names_and_leaves_the_rest_to_the_target()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, \"Name\" VARCHAR2(10), note VARCHAR2(10), twice AS (id * 2), only_here NUMBER, num NUMBER, calc NUMBER)",
                "INSERT INTO t (id, \"Name\", note, only_here, num, calc) VALUES (1, 'a', NULL, 5, 70, 9)");
            await _target.ExecAsync("CREATE TABLE u (num NUMBER GENERATED ALWAYS AS IDENTITY, note VARCHAR2(10) DEFAULT 'x', name VARCHAR2(50), id NUMBER, twice NUMBER, calc AS (id * 3), more NUMBER DEFAULT 4)",
                "INSERT INTO u (id) VALUES (0)");

            var outcome = await AppendAsync("T", "U");

            Assert.Equal(["ONLY_HERE", "CALC"], outcome.Completed.SkippedColumns);
            Assert.Equal(outcome.Completed.SkippedColumns, outcome.Started!.SkippedColumns);
            Assert.Equal(["The target numbers NUM itself (GENERATED ALWAYS), so the new rows have other numbers there than in the source."], outcome.Completed.Notes);
            Assert.Equal(["1|x||0||0|4", "2||a|1|2|3|4"], await _target.LinesAsync("SELECT num, note, name, id, twice, calc, more FROM u ORDER BY num"));
        }

        [Theory]
        [InlineData("", true, "41")]
        // Its next number is behind them already, and doesn't go back to 41.
        [InlineData("(START WITH 500)", true, "500")]
        [InlineData("(START WITH 500 NOCACHE)", true, "501")]
        [InlineData("", false, null)]
        public async Task Append_moves_the_next_number_behind_the_rows(string options, bool mayMove, string? next)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (40)", "INSERT INTO t VALUES (7)");
            await _target.ExecAsync($"CREATE TABLE u (id NUMBER GENERATED BY DEFAULT AS IDENTITY {options} PRIMARY KEY, v NUMBER)", "INSERT INTO u (v) VALUES (1)", "DELETE FROM u WHERE id = 500", "INSERT INTO u (id) VALUES (3)");
            OracleConnection? holder = null;
            if (!mayMove)
            {
                holder = await _target.OpenAsync();
                _ = holder.BeginTransaction();
                await OracleTestSchema.ExecAsync(holder, "UPDATE u SET v = 2 WHERE id = 3");
            }

            var copied = (await AppendAsync("T", "U")).Completed;

            Assert.Equal(2, copied.RowsCopied);
            if (next is not null)
            {
                Assert.Empty(copied.Notes);
                await _target.ExecAsync("INSERT INTO u (v) VALUES (9)");
                var number = await _target.LineAsync("SELECT id FROM u WHERE v = 9");
                // What is left of a block of numbers is skipped.
                Assert.True(next == "500" ? int.Parse(number, CultureInfo.InvariantCulture) is > 500 and < 600 : number == next, number);
                return;
            }
            var note = Assert.Single(copied.Notes);
            Assert.Matches("^The next number of ID may not be behind the new rows yet: the server refused to move it \\(ORA-00054: .+\\)\\. If a later row gets a number that is taken, run: "
                + $"ALTER TABLE {_target.User}\\.U MODIFY \\(ID GENERATED BY DEFAULT AS IDENTITY \\(START WITH LIMIT VALUE\\)\\)$", note);
            await holder!.DisposeAsync();
            await _target.ExecAsync(note[(note.LastIndexOf("run: ", StringComparison.Ordinal) + 5)..], "INSERT INTO u (v) VALUES (9)");
            Assert.Equal("41", await _target.LineAsync("SELECT id FROM u WHERE v = 9"));
        }

        // The server takes larger blocks of numbers then than the sequence's cache says, so the catalog doesn't tell which one is next.
        [Fact]
        public async Task Append_moves_the_next_number_also_after_many_quick_ones()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t SELECT level + 501 FROM dual CONNECT BY level <= 100");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, v NUMBER)", "INSERT INTO u (v) SELECT level FROM dual CONNECT BY level <= 500");

            Assert.Empty((await AppendAsync("T", "U")).Completed.Notes);

            await _target.ExecAsync("INSERT INTO u (v) SELECT 0 FROM dual CONNECT BY level <= 3000");
            Assert.Equal("3600", await _target.LineAsync("SELECT COUNT(*) FROM u"));
        }

        // The numbers that the server keeps ahead reach beyond the column's last one here: the next one stayed there, and every later insert failed.
        [Theory]
        [InlineData(-5, false)]
        [InlineData(40, true)]
        public async Task Append_leaves_an_identity_the_numbers_it_has(int copied, bool usedUp)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", $"INSERT INTO t VALUES ({copied})");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER GENERATED BY DEFAULT AS IDENTITY (MAXVALUE 40 CACHE 20) PRIMARY KEY, v NUMBER)", "INSERT INTO u (v) SELECT level FROM dual CONNECT BY level <= 30");

            var notes = (await AppendAsync("T", "U")).Completed.Notes;

            if (usedUp)
            {
                Assert.Equal(["The next number of ID wasn't moved: a row has the last number that the column can give, or one beyond it. A later row can get a number that is taken, so give the column other numbers before you add rows."], notes);
                return;
            }
            Assert.Empty(notes);
            await _target.ExecAsync("INSERT INTO u (v) VALUES (0)");
            Assert.Equal("31", await _target.LineAsync("SELECT id FROM u WHERE v = 0"));
        }

        // Oracle takes no fraction as the next number, also not when it looks for the highest row itself.
        [Theory]
        [InlineData("", "41.5", "42")]
        [InlineData("(START WITH -1 INCREMENT BY -1)", "-41.5", "-42")]
        public async Task Append_goes_on_after_a_number_with_a_fraction(string options, string furthest, string next)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", $"INSERT INTO t VALUES ({furthest})");
            await _target.ExecAsync($"CREATE TABLE u (id NUMBER GENERATED BY DEFAULT AS IDENTITY {options}, v NUMBER)");

            Assert.Empty((await AppendAsync("T", "U")).Completed.Notes);

            await _target.ExecAsync("INSERT INTO u (v) VALUES (0)");
            Assert.Equal(next, await _target.LineAsync("SELECT id FROM u WHERE v = 0"));
        }

        // Oracle's own look at an existing table goes on with the number after the highest one, not a step further, so a column with a large step isn't used up yet.
        [Theory]
        [InlineData("(START WITH 5 INCREMENT BY 10 MAXVALUE 45)", "41", "42")]
        [InlineData("(START WITH -5 INCREMENT BY -10 MINVALUE -45)", "-41", "-42")]
        public async Task Append_counts_from_the_highest_row_whatever_the_step_is(string options, string furthest, string next)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", $"INSERT INTO t VALUES ({furthest})");
            await _target.ExecAsync($"CREATE TABLE u (id NUMBER GENERATED BY DEFAULT AS IDENTITY {options}, v NUMBER)");

            Assert.Empty((await AppendAsync("T", "U")).Completed.Notes);

            await _target.ExecAsync("INSERT INTO u (v) VALUES (0)");
            Assert.Equal(next, await _target.LineAsync("SELECT id FROM u WHERE v = 0"));
        }

        // An audit policy runs a procedure during the app's first look at the highest row, which stands in for another session that uses many numbers right after it.
        [Fact]
        public async Task Append_looks_again_after_the_next_number_was_moved()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (40)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER GENERATED BY DEFAULT AS IDENTITY (START WITH 500), v NUMBER)", "INSERT INTO u (v) VALUES (1)", "CREATE TABLE looks (n NUMBER)", "INSERT INTO looks VALUES (0)", """
                CREATE PROCEDURE watch_u (s VARCHAR2, t VARCHAR2, p VARCHAR2) IS
                  PRAGMA AUTONOMOUS_TRANSACTION;
                  look NUMBER;
                BEGIN
                  IF SYS_CONTEXT('USERENV', 'CURRENT_SQL') LIKE 'SELECT MAX(%' THEN
                    UPDATE looks SET n = n + 1 RETURNING n INTO look;
                    IF look = 1 THEN INSERT INTO u (id) VALUES (100000); END IF;
                    COMMIT;
                  END IF;
                END;
                """);
            await _fixture.RunAsSysAsync($"""
                begin
                  dbms_fga.add_policy(object_schema => '{_target.User}', object_name => 'U', policy_name => 'U', handler_schema => '{_target.User}', handler_module => 'WATCH_U', statement_types => 'SELECT');
                end;
                /
                """);

            Assert.Empty((await CopyAsync("T", "U", TableCopyMode.Append, mayChange: true)).Completed.Notes);

            await _target.ExecAsync("INSERT INTO u (v) VALUES (0)");
            Assert.Equal("100001", await _target.LineAsync("SELECT id FROM u WHERE v = 0"));
        }

        // The source's numbers are beyond what the new column has, which has no SCALE.
        [Fact]
        public async Task A_new_table_says_that_it_has_no_numbers_of_the_servers_own()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER GENERATED BY DEFAULT AS IDENTITY (MAXVALUE 9999999999 SCALE EXTEND), v NUMBER)", "INSERT INTO t (v) VALUES (1)");

            Assert.Equal(["The numbers of ID have one of the server's own in front in the source (SCALE). The new table doesn't put any in front, and counts from where the source's column began."],
                (await CopyAsync("T")).Completed.Notes);

            await _target.ExecAsync("INSERT INTO t (v) VALUES (2)");
            Assert.Equal("1", await _target.LineAsync("SELECT id FROM t WHERE v = 2"));
        }

        // Moved, every later insert would fail.
        [Theory]
        [InlineData("SCALE")]
        [InlineData("SCALE EXTEND")]
        public async Task Numbers_with_one_of_the_servers_own_before_them_go_on(string option)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (7)");
            await _target.ExecAsync($"CREATE TABLE u (id NUMBER GENERATED BY DEFAULT AS IDENTITY (MAXVALUE 9999999999 {option}) PRIMARY KEY, v NUMBER)", "INSERT INTO u (v) VALUES (1)");

            Assert.StartsWith("The next number of ID wasn't moved: ", Assert.Single((await AppendAsync("T", "U")).Completed.Notes));

            await _target.ExecAsync("INSERT INTO u (v) VALUES (2)");
            Assert.Equal("3", await _target.LineAsync("SELECT COUNT(*) FROM u"));
        }

        // Replace the rows would attach the children to other parents, without an error.
        [Fact]
        public async Task Numbers_that_foreign_keys_point_to_are_not_given_anew()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, v NUMBER)", "INSERT INTO t VALUES (5, 1)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY, v NUMBER)", "CREATE TABLE child (up NUMBER REFERENCES u (id))");

            Assert.StartsWith("U numbers ID itself (GENERATED ALWAYS), so the new rows would have other numbers than in the source, and foreign keys point to them.", (await AppendAsync("T", "U")).Refusal);
        }

        // ---- Texts that aren't what they say ----

        // From a client that said it sends the server's character set, and didn't. The driver makes other texts of them without an error.
        [Theory]
        [InlineData("VARCHAR2(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('4DFC6C6C6572'))")]
        [InlineData("VARCHAR2(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('52656EE9'))")]
        [InlineData("CHAR(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('4DFC6C6C'))")]
        [InlineData("NVARCHAR2(20)", "UNISTR('a\\D800b')")]
        // Half of a character, as older clients store an emoji: as many bytes as the U+FFFD that the driver makes of it.
        [InlineData("VARCHAR2(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('EDB080'))")]
        // Read as another text of the same length.
        [InlineData("VARCHAR2(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('C1F041ED'))")]
        [InlineData("VARCHAR2(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('41C1F07FF4'))")]
        // Two texts whose faults even each other out.
        [InlineData("VARCHAR2(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('E0'))", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('F09F9880C0E042'))")]
        [InlineData("VARCHAR2(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('F09F98'))", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('C1F09F00'))")]
        [InlineData("VARCHAR2(20)", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('F5'))", "UTL_RAW.CAST_TO_VARCHAR2(HEXTORAW('C1F4C3A4'))")]
        public async Task A_text_that_cannot_be_read_as_it_is_stored_is_not_copied(string type, string value, string other = "'ok'")
        {
            await _source.ExecAsync($"CREATE TABLE t (id NUMBER, v {type}, w VARCHAR2(20))", "INSERT INTO t VALUES (1, 'ok', 'ok')", $"INSERT INTO t VALUES (2, {value}, {other})");

            Assert.Equal("Row 2 of the source has a text in V that can't be read as it is stored: it has bytes that are no characters of the server's character set (AL32UTF8), or it is hidden from this user.",
                (await CopyAsync("T")).Refusal);
        }

        [Fact]
        public async Task A_stored_replacement_character_is_a_character()
        {
            await _source.ExecAsync("CREATE TABLE t (v VARCHAR2(20), n NVARCHAR2(20), c CHAR(9))", "INSERT INTO t VALUES (UNISTR('a\\FFFDb'), UNISTR('\\FFFD'), UNISTR('\\FFFD'))", "INSERT INTO t VALUES (NULL, NULL, NULL)",
                "INSERT INTO t VALUES ('ü漢😀', N'漢', 'é')");

            Assert.Equal(3, (await CopyAsync("T")).Completed.RowsCopied);

            await AssertSameRowsAsync("T");
        }

        [Fact]
        public async Task An_append_that_makes_no_sense_or_is_not_safe_is_refused()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, v VARCHAR2(10), c CLOB, d TIMESTAMP(6), x XMLTYPE)", "INSERT INTO t (id) VALUES (1)", "CREATE GLOBAL TEMPORARY TABLE temp (id NUMBER)");
            await _target.ExecAsync("CREATE TABLE u (v CHAR(10), c VARCHAR2(4000), d DATE, id NUMBER)", "CREATE TABLE w (z NUMBER)", "CREATE TABLE ro (id NUMBER)", "ALTER TABLE ro READ ONLY",
                "CREATE GLOBAL TEMPORARY TABLE temp (id NUMBER)", "CREATE MATERIALIZED VIEW mv AS SELECT 1 AS id FROM dual", "CREATE VIEW v AS SELECT 1 AS id FROM dual", "CREATE TABLE xm (id NUMBER, x VARCHAR2(10))");

            Assert.Equal("Some values could change on the way: V VARCHAR2(10 BYTE) into CHAR(10 BYTE), C CLOB into VARCHAR2(4000 BYTE), D TIMESTAMP(6) into DATE. Change the target's columns, or copy into a new table.", (await AppendAsync("T", "U")).Refusal);
            Assert.StartsWith("Some values could change on the way: X ", (await AppendAsync("T", "XM")).Refusal);
            Assert.Equal("The two tables have no column names in common, so there is nothing to copy.", (await AppendAsync("T", "W")).Refusal);
            Assert.Equal("RO is switched to read-only (ALTER TABLE ... READ ONLY), so no rows can be added to it.", (await AppendAsync("T", "RO")).Refusal);
            Assert.Equal("TEMP is a temporary table: each session sees only its own rows in it, so no rows can be added to it.", (await AppendAsync("T", "TEMP")).Refusal);
            Assert.Equal("TEMP is a temporary table: each session sees only its own rows in it, so there is nothing to copy.", (await CopyAsync("TEMP", "N")).Refusal);
            Assert.Equal("MV is a materialized view: Oracle fills it from its query, so no rows can be added to it.", (await AppendAsync("T", "MV")).Refusal);
            Assert.Equal($"Table {_target.User}.V was not found.", Assert.IsType<DatabaseObjectNotFoundException>((await AppendAsync("T", "V")).Error).Message);
            Assert.Equal("The column X has the type XMLTYPE, which the app can't copy yet.", (await CopyAsync("T", "N")).Refusal);
        }

        [Fact]
        public async Task A_table_is_not_copied_into_itself()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)");
            await using var second = await _source.ClientAsync();
            var spec = new TableCopySpec { SourceSchema = _source.User, SourceTable = "T", TargetSchema = _source.User, TargetTable = "T", Mode = TableCopyMode.Append };

            var refused = await Assert.ThrowsAsync<InvalidScriptException>(() => second.TableCopy.CopyFrom(_sourceClient, spec, _ => Task.CompletedTask, _ => Task.CompletedTask));

            Assert.Equal("A table can't be copied into itself.", refused.Message);
            Assert.Equal(["1"], await _source.LinesAsync("SELECT COUNT(*) FROM t"));
        }

        // which: the first row that the target refuses. Oracle gives the rows in an order of its own, which the test asks for. Most are in the second statement.
        [Theory]
        [InlineData("id NUMBER, v VARCHAR2(20), CONSTRAINT c UNIQUE (v)", "v = 'bad'", ": ORA-00001: ")]
        [InlineData("id NUMBER, v VARCHAR2(20) CHECK (v <> 'bad')", "v = 'bad'", ": ORA-02290: ")]
        [InlineData("id NUMBER(3), v VARCHAR2(20)", "id > 999", ": ORA-01438: ")]
        [InlineData("id NUMBER, v VARCHAR2(4)", "LENGTH(v) > 4", ": ORA-12899: ")]
        [InlineData("id NUMBER, v VARCHAR2(20), must NUMBER NOT NULL", "1 = 1", ": ORA-01400: ")]
        [InlineData("id NUMBER DEFAULT ON NULL 5, v VARCHAR2(20)", "id IS NULL", " has a NULL in ID, for which the target's column ID would take its default (DEFAULT ON NULL).")]
        [InlineData("id NUMBER(8,1), v VARCHAR2(20)", "id = 1.25", " has a number in ID with more decimal places than the target's column ID keeps, so it would be rounded. Nothing was copied.")]
        public async Task A_row_that_the_target_refuses_undoes_all_of_them(string target, string which, string problem)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, v VARCHAR2(20))", "INSERT INTO t SELECT level, 'v' || level FROM dual CONNECT BY level <= 5000", "INSERT INTO t VALUES (2500, 'bad')",
                "INSERT INTO t VALUES (NULL, 'null')", "INSERT INTO t VALUES (1.25, '1.25')");
            await _target.ExecAsync($"CREATE TABLE u ({target})");
            if (target.Contains("UNIQUE"))
            {
                await _target.ExecAsync("INSERT INTO u VALUES (0, 'bad')");
            }
            var row = await _source.LineAsync($"SELECT MIN(place) FROM (SELECT ROWNUM AS place, t.id, t.v FROM t) WHERE {which}");

            Assert.StartsWith($"Row {row} of the source{problem}", (await AppendAsync("T", "U")).Refusal);
        }

        [Fact]
        public async Task A_refused_row_names_its_column_and_not_the_temporary_table()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, v VARCHAR2(20))", "INSERT INTO t VALUES (1, NULL)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER, v VARCHAR2(20) NOT NULL)");

            Assert.Equal($"Row 1 of the source: ORA-01400: cannot insert NULL into (\"{_target.User}\".\"U\".\"V\")", (await AppendAsync("T", "U")).Refusal.Split('\n')[0]);
        }

        [Fact]
        public async Task A_constraint_that_is_checked_at_the_commit_undoes_everything()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (-1)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER CONSTRAINT late CHECK (id > 0) DEFERRABLE INITIALLY DEFERRED)");

            Assert.StartsWith("ORA-02091: ", (await AppendAsync("T", "U")).Refusal);
        }

        [Fact]
        public async Task Triggers_run_and_the_notes_say_so()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER, seen NUMBER)", "CREATE TRIGGER mark BEFORE INSERT ON u FOR EACH ROW BEGIN :NEW.seen := 1; END;", "CREATE TRIGGER off BEFORE INSERT ON u BEGIN NULL; END;", "ALTER TRIGGER off DISABLE",
                "CREATE TRIGGER other BEFORE UPDATE ON u BEGIN NULL; END;");

            Assert.Equal(["The target's triggers (MARK) ran for the new rows, and may have changed them or other tables."], (await AppendAsync("T", "U")).Completed.Notes);
            Assert.Equal(["1|1"], await _target.LinesAsync("SELECT id, seen FROM u"));
        }

        [Fact]
        public async Task What_a_trigger_saves_by_itself_is_said()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)", "INSERT INTO t VALUES (1)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER PRIMARY KEY)", "CREATE TABLE seen (id NUMBER)",
                "CREATE TRIGGER audit_u BEFORE INSERT ON u FOR EACH ROW DECLARE PRAGMA AUTONOMOUS_TRANSACTION; BEGIN INSERT INTO seen VALUES (:NEW.id); COMMIT; END;");

            var kept = (await CopyAsync("T", "U", TableCopyMode.Append, mayChange: true)).Kept;

            Assert.StartsWith("Row 2 of the source: ORA-00001: ", kept);
            Assert.EndsWith(" No rows were added to U, but it has a trigger that saves in a transaction of its own (AUDIT_U), and what that wrote stays.", kept);
            Assert.Equal("0|2", await _target.LineAsync("SELECT (SELECT COUNT(*) FROM u), (SELECT COUNT(*) FROM seen) FROM dual"));
        }

        // ---- Other sessions ----

        [Fact]
        public async Task Writers_of_the_source_do_not_wait_and_their_changes_are_not_copied()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, v VARCHAR2(100))", "INSERT INTO t SELECT level, RPAD('x', 100) FROM dual CONNECT BY level <= 20000");
            var before = await _source.DumpAsync("T");

            var copied = await CopyAsync("T", mayChange: true, onProgress: async rows =>
            {
                if (rows == OracleRowWriter.MaxRows)
                {
                    await _source.ExecAsync("DELETE FROM t WHERE id > 10000", "UPDATE t SET v = 'changed'", "ALTER TABLE t ADD more NUMBER");
                }
            });

            Assert.Equal(20000, copied.Completed.RowsCopied);
            Assert.Equal(before, await _target.DumpAsync("T"));
        }

        [Fact]
        public async Task A_locked_table_is_told_after_a_while()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER)");
            await using var holder = await _target.OpenAsync();
            _ = holder.BeginTransaction();
            await OracleTestSchema.ExecAsync(holder, "LOCK TABLE u IN EXCLUSIVE MODE");

            Assert.Equal("Another session has locked U, and didn't let go within 10 seconds. Nothing was written; try again when it is done.", (await AppendAsync("T", "U")).Refusal);
        }

        // The insert waits for the other session's row, which a Cancel doesn't end: it is given up, and must never be saved.
        [Fact]
        public async Task Stop_ends_a_copy_that_waits_for_a_locked_row()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)", "INSERT INTO t VALUES (2)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER PRIMARY KEY)");
            await using var holder = await _target.OpenAsync();
            var held = holder.BeginTransaction();
            await OracleTestSchema.ExecAsync(holder, "INSERT INTO u VALUES (2)");
            using var stop = new CancellationTokenSource();
            await using var client = await _target.ClientAsync();
            var copying = CopyAsync("T", "U", TableCopyMode.Append, mayChange: true, into: client, ct: stop.Token);
            await WaitsAsync(_target.User);
            var clock = Stopwatch.StartNew();

            await stop.CancelAsync();

            Assert.True((await copying).WasStopped);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"Took {clock.Elapsed}.");
            held.Rollback();
            Assert.True(await _fixture.NothingRunsAsync(_target.User, TimeSpan.FromSeconds(20)));
            Assert.Equal("0", await _target.LineAsync("SELECT COUNT(*) FROM u"));
        }

        private async Task WaitsAsync(string user)
        {
            var clock = Stopwatch.StartNew();
            while (await _fixture.ScalarAsync($"SELECT COUNT(*) FROM v$session WHERE username = '{user}' AND event LIKE 'enq:%'") == 0)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "Nothing waits.");
                await Task.Delay(50);
            }
        }

        // With the driver's Cancel in the middle of an array about one in fifty of these saved some of the rows.
        [Fact]
        public async Task Stop_at_any_moment_leaves_no_row()
        {
            await _source.ExecAsync("CREATE TABLE t AS SELECT level AS id, RPAD('x', 100, 'x') AS v FROM dual CONNECT BY level <= 9000");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER, v VARCHAR2(100))");
            var random = new Random(20270101);
            var (stopped, clock) = (0, Stopwatch.StartNew());

            for (var round = 0; round < 150 && clock.Elapsed < TimeSpan.FromSeconds(25); round++)
            {
                using var stop = new CancellationTokenSource();
                var wait = TimeSpan.FromMilliseconds(random.Next(0, 120));
                var outcome = await CopyAsync("T", "U", TableCopyMode.Append, onStarted: () =>
                {
                    stop.CancelAfter(wait);
                    return Task.CompletedTask;
                }, ct: stop.Token, mayChange: true);

                var rows = await _target.LineAsync("SELECT COUNT(*) FROM u");
                Assert.True(outcome.Result is null ? outcome.WasStopped && rows == "0" : rows == "9000", $"Round {round}, stopped after {wait}: {rows} rows, {outcome.Error?.ToString() ?? "a success"}");
                stopped += outcome.Result is null ? 1 : 0;
                await _target.ExecAsync("TRUNCATE TABLE u");
            }
            Assert.True(stopped > 20, $"Only {stopped} were stopped.");
        }

        [Theory]
        [InlineData(TableCopyMode.Create)]
        [InlineData(TableCopyMode.Append)]
        public async Task Stop_ends_a_running_copy_soon_and_leaves_nothing(TableCopyMode mode)
        {
            await _source.ExecAsync("CREATE TABLE t NOLOGGING AS SELECT level AS id, RPAD('x', 2000, 'x') AS v FROM dual CONNECT BY level <= 15000");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER, v VARCHAR2(2000))");
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();

            var outcome = await CopyAsync("T", mode == TableCopyMode.Create ? "N" : "U", mode, onProgress: _ =>
            {
                if (!stop.IsCancellationRequested)
                {
                    clock.Start();
                    stop.CancelAfter(50);
                }
                return Task.CompletedTask;
            }, ct: stop.Token, mayChange: true);

            Assert.True(outcome.WasStopped);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"Took {clock.Elapsed}.");
            Assert.Equal("NEIGHBOUR,U", await _target.LineAsync("SELECT table_name FROM user_tables ORDER BY 1"));
            Assert.Equal("0", await _target.LineAsync("SELECT COUNT(*) FROM u"));
            Assert.Empty(await _target.LinesAsync("SELECT object_name FROM user_recyclebin"));
        }

        private Task KillAsync(string user) => _target.AsSystemAsync($"""
            BEGIN
              FOR s IN (SELECT sid, serial# AS serial_number FROM v$session WHERE username = '{user}') LOOP
                BEGIN
                  EXECUTE IMMEDIATE 'ALTER SYSTEM KILL SESSION ''' || s.sid || ',' || s.serial_number || ''' IMMEDIATE';
                EXCEPTION WHEN OTHERS THEN
                  IF SQLCODE != -31 THEN RAISE; END IF;
                END;
              END LOOP;
            END;
            """);

        [Theory]
        [InlineData(TableCopyMode.Create, true)]
        [InlineData(TableCopyMode.Append, true)]
        [InlineData(TableCopyMode.Create, false)]
        public async Task When_a_connection_is_lost_nothing_is_left(TableCopyMode mode, bool atTarget)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER, v VARCHAR2(200))", "INSERT INTO t SELECT level, RPAD('x', 200, 'x') FROM dual CONNECT BY level <= 30000");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER, v VARCHAR2(200))");
            await using var source = await _source.ClientAsync();
            await using var target = await _target.ClientAsync();

            var outcome = await CopyAsync("T", mode == TableCopyMode.Create ? "N" : "U", mode, source: source, into: target,
                onProgress: rows => rows == OracleRowWriter.MaxRows ? KillAsync(atTarget ? _target.User : _source.User) : Task.CompletedTask);

            Assert.Equal($"The connection to the {(atTarget ? "target" : "source")} server broke during the copy.", outcome.Refusal);
        }

        // As the driver did when its Cancel hit an array of rows: it closed the connection, and the rows that were in were saved.
        [Fact]
        public async Task A_connection_that_was_closed_in_the_middle_is_said()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t SELECT level FROM dual CONNECT BY level <= 5000");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER)");
            await using var client = await _target.ClientAsync();

            var outcome = await CopyAsync("T", "U", TableCopyMode.Append, mayChange: true, into: client, onProgress: _ =>
            {
                client.Connection.Close();
                return Task.CompletedTask;
            });

            Assert.Equal($"The connection to the target server broke during the copy. The connection was closed in the middle of the copy, so it isn't known whether some of the rows were saved. Look at U in {_target.User}.", outcome.Kept);
        }

        // Without rows nothing locks the table, so this works at any moment.
        [Theory]
        [InlineData("ALTER TABLE {0} RENAME TO mine")]
        [InlineData("DROP TABLE {0} PURGE")]
        public async Task When_someone_takes_the_unfinished_table_away_the_copy_says_so(string statement)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)");

            var outcome = await CopyAsync("T", mayChange: true, onProgress: async rows =>
            {
                var unfinished = await _target.LineAsync("SELECT table_name FROM user_tables WHERE table_name LIKE 'MDBNAVIGATOR%'");
                Assert.Equal(30, unfinished.Length);
                await _target.ExecAsync(string.Format(CultureInfo.InvariantCulture, statement, unfinished));
            });

            Assert.Matches($"^Someone renamed or removed the unfinished table MDBNAVIGATOR_[0-9A-F]{{17}} meanwhile, so T wasn't made\\. Look at {_target.User}\\.$", outcome.Kept);
            Assert.Equal(statement.StartsWith("DROP") ? "NEIGHBOUR" : "MINE,NEIGHBOUR", await _target.LineAsync("SELECT table_name FROM user_tables ORDER BY 1"));
        }

        // What the user reads when nobody knows: the COMMIT is the next piece after the last progress.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_commit_without_an_answer_is_said(bool deliver)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER)");
            await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
            await using var client = await _target.ClientAsync(proxy.Port);

            var outcome = await CopyAsync("T", "U", TableCopyMode.Append, mayChange: true, into: client, onProgress: _ =>
            {
                proxy.Arm(1, deliver);
                return Task.CompletedTask;
            });

            Assert.Equal($"The target server didn't confirm that it saved the copy, so it isn't known whether it did. Look at U in {_target.User}: either all 1 rows were added, or none.", outcome.Kept);
            Assert.Equal(deliver ? "1" : "0", await _target.LineAsync("SELECT COUNT(*) FROM u"));
        }

        // At every moment: the answer is true, whatever it is, and an unfinished table stays only when the server can't be reached any more, and is named.
        [Theory]
        [InlineData(TableCopyMode.Create, true, true)]
        [InlineData(TableCopyMode.Create, false, true)]
        [InlineData(TableCopyMode.Create, false, false)]
        [InlineData(TableCopyMode.Append, true, true)]
        public async Task A_connection_that_breaks_at_any_moment(TableCopyMode mode, bool deliver, bool staysBroken)
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER GENERATED ALWAYS AS IDENTITY, v NUMBER)", "INSERT INTO t (v) VALUES (1)");
            await _target.ExecAsync("CREATE TABLE u (v NUMBER)");
            var target = mode == TableCopyMode.Create ? "N" : "U";
            for (var piece = 1; ; piece++)
            {
                Assert.True(piece < 60, "The copy has too many round trips.");
                await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
                await using var client = await _target.ClientAsync(proxy.Port);
                using var isOver = new CancellationTokenSource();
                proxy.Arm(piece, deliver);
                var repairing = staysBroken ? Task.CompletedTask : Task.Run(async () =>
                {
                    while (!isOver.IsCancellationRequested)
                    {
                        if (proxy.HasBroken)
                        {
                            proxy.Arm(int.MaxValue, deliver: false);
                            return;
                        }
                        await Task.Delay(5);
                    }
                });
                var outcome = await CopyAsync("T", target, mode, mayChange: true, into: client);
                await isOver.CancelAsync();
                await repairing;

                var tables = await _target.LinesAsync("SELECT table_name FROM user_tables");
                var rows = tables.Contains(target) ? await _target.LineAsync($"SELECT COUNT(*) FROM {target}") : "-";
                var unfinished = tables.SingleOrDefault(table => table.StartsWith("MDBNAVIGATOR", StringComparison.Ordinal));
                var nothing = mode == TableCopyMode.Create ? "-" : "0";
                if (unfinished is not null)
                {
                    Assert.True(staysBroken, $"Piece {piece}: {unfinished} stayed after {outcome.Error}");
                    Assert.Contains(unfinished, outcome.Kept);
                }
                Assert.True(outcome.Result is not null ? rows == "1" : outcome.Error is ChangesKeptException || rows == nothing, $"Piece {piece}: {rows} rows after {outcome.Error?.ToString() ?? "a success"}");
                await _target.ExecAsync(["DELETE FROM u", .. tables.Where(table => table is "N" || table == unfinished).Select(table => $"DROP TABLE {table} PURGE")]);
                if (!proxy.HasBroken)
                {
                    break;
                }
            }
        }

        // ---- Rights ----

        [Fact]
        public async Task The_rights_a_copy_needs()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER GENERATED ALWAYS AS IDENTITY PRIMARY KEY)", "INSERT INTO t VALUES (DEFAULT)");
            await using var reader = await OracleTestSchema.CreateAsync(_fixture, "CREATE SESSION");
            Task<TableCopyResult> IntoAsync(OracleClient client, string schema) => client.TableCopy.CopyFrom(_sourceClient,
                new TableCopySpec { SourceSchema = _source.User, SourceTable = "T", TargetSchema = schema, TargetTable = "N", Mode = TableCopyMode.Create }, _ => Task.CompletedTask, _ => Task.CompletedTask);

            await using (var own = await reader.ClientAsync())
            {
                Assert.Equal($"A copy into a new table in {reader.User} needs the rights CREATE TABLE, CREATE SEQUENCE, which this user doesn't have.",
                    (await Assert.ThrowsAsync<InvalidScriptException>(() => IntoAsync(own, reader.User))).Message);
            }
            await using (var other = await reader.ClientAsync(schema: _target.User))
            {
                Assert.Equal($"A copy into a new table in {_target.User} needs the rights CREATE ANY TABLE, INSERT ANY TABLE, ALTER ANY TABLE, DROP ANY TABLE, CREATE ANY INDEX, CREATE ANY SEQUENCE, SELECT ANY SEQUENCE, ALTER ANY SEQUENCE, DROP ANY SEQUENCE, which this user doesn't have.",
                    (await Assert.ThrowsAsync<InvalidScriptException>(() => IntoAsync(other, _target.User))).Message);
            }

            await _target.AsSystemAsync($"GRANT CREATE ANY TABLE, INSERT ANY TABLE, ALTER ANY TABLE, DROP ANY TABLE, CREATE ANY INDEX, CREATE ANY SEQUENCE, SELECT ANY SEQUENCE, ALTER ANY SEQUENCE, DROP ANY SEQUENCE TO {reader.User}");
            await using (var other = await reader.ClientAsync(schema: _target.User))
            {
                Assert.Equal(1, (await IntoAsync(other, _target.User)).RowsCopied);
            }
            Assert.Equal("1", await _target.LineAsync("SELECT COUNT(*) FROM n"));
            Assert.Equal("N,NEIGHBOUR", await _target.LineAsync("SELECT table_name FROM user_tables ORDER BY 1"));
        }

        // Who may only add rows can't move the next number, and learns it.
        [Fact]
        public async Task The_right_to_insert_is_enough_for_an_existing_table()
        {
            await _source.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (5)");
            await _target.ExecAsync("CREATE TABLE u (id NUMBER GENERATED BY DEFAULT AS IDENTITY)");
            await using var reader = await OracleTestSchema.CreateAsync(_fixture, "CREATE SESSION");
            await _target.ExecAsync($"GRANT INSERT ON u TO {reader.User}");
            await using var client = await reader.ClientAsync(schema: _target.User);

            var copied = (await CopyAsync("T", "U", TableCopyMode.Append, into: client)).Completed;

            Assert.Equal(1, copied.RowsCopied);
            Assert.StartsWith("The next number of ID may not be behind the new rows yet: the server refused to move it (ORA-01031: ", Assert.Single(copied.Notes));
        }

        // ---- Keys and the deletion before a copy that replaces the rows ----

        [Fact]
        public async Task The_keys_between_tables_are_read()
        {
            await _target.ExecAsync("CREATE TABLE parent (id NUMBER PRIMARY KEY)", "CREATE TABLE child (id NUMBER PRIMARY KEY, up REFERENCES parent (id), me REFERENCES child (id))", $"GRANT REFERENCES ON parent TO {_source.User}");
            await _source.ExecAsync($"CREATE TABLE far (up NUMBER REFERENCES {_target.User}.parent (id))", $"GRANT SELECT ON far TO {_target.User}");
            var clock = Stopwatch.StartNew();

            var keys = await _targetClient.TableSets.ReadKeys(_target.User, ["PARENT", "CHILD"]);

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"Took {clock.Elapsed}.");
            Assert.False(keys.IgnoreCase);
            Assert.Equal([$"{_source.User}.FAR>{_target.User}.PARENT", $"{_target.User}.CHILD>{_target.User}.CHILD", $"{_target.User}.CHILD>{_target.User}.PARENT"],
                keys.Keys.Select(key => $"{key.FromSchema}.{key.FromTable}>{key.ToSchema}.{key.ToTable}").Order(StringComparer.Ordinal).ToArray().OrderBy(key => key.Contains(".FAR>") ? 0 : 1).ToArray());
        }

        [Fact]
        public async Task The_rows_of_several_tables_go_together_or_not_at_all()
        {
            await _target.ExecAsync("CREATE TABLE parent (id NUMBER PRIMARY KEY)", "CREATE TABLE child (id NUMBER PRIMARY KEY, up REFERENCES parent (id), me REFERENCES child (id))",
                "INSERT INTO parent VALUES (1)", "INSERT INTO child VALUES (1, 1, NULL)", "INSERT INTO child VALUES (2, 1, 1)");
            var before = await _target.StateAsync();

            Assert.StartsWith("ORA-02292: ", (await Assert.ThrowsAnyAsync<Exception>(() => _targetClient.TableSets.Empty(_target.User, ["PARENT"]))).Message);
            Assert.Equal(before, await _target.StateAsync());
            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => _targetClient.TableSets.Empty(_target.User, ["CHILD", "MISSING"]));
            Assert.Equal(before, await _target.StateAsync());

            await _targetClient.TableSets.Empty(_target.User, ["CHILD", "PARENT"]);

            Assert.Equal("0|0", await _target.LineAsync("SELECT (SELECT COUNT(*) FROM parent), (SELECT COUNT(*) FROM child) FROM dual"));
        }

        [Fact]
        public async Task A_trigger_that_keeps_rows_undoes_the_deletion()
        {
            await _target.ExecAsync("CREATE TABLE t (id NUMBER)", "INSERT INTO t VALUES (1)", "CREATE TRIGGER back AFTER DELETE ON t BEGIN INSERT INTO t VALUES (2); END;");

            await Assert.ThrowsAsync<InvalidScriptException>(() => _targetClient.TableSets.Empty(_target.User, ["NEIGHBOUR", "T"]));

            Assert.Equal("1|2", await _target.LineAsync("SELECT (SELECT MIN(id) FROM t), (SELECT COUNT(*) FROM neighbour) FROM dual"));
        }

        [Fact]
        public async Task Stop_ends_a_deletion_that_waits()
        {
            await using var holder = await _target.OpenAsync();
            var held = holder.BeginTransaction();
            await OracleTestSchema.ExecAsync(holder, "UPDATE neighbour SET v = 'b' WHERE id = 2");
            using var stop = new CancellationTokenSource();
            await using var client = await _target.ClientAsync();
            var emptying = client.TableSets.Empty(_target.User, ["NEIGHBOUR"], stop.Token);
            await WaitsAsync(_target.User);

            await stop.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => emptying.WaitAsync(TimeSpan.FromSeconds(8)));
            held.Rollback();
            Assert.True(await _fixture.NothingRunsAsync(_target.User, TimeSpan.FromSeconds(20)));
            Assert.Equal("2", await _target.LineAsync("SELECT COUNT(*) FROM neighbour"));
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleTableCopyTestsOnFree : OracleTableCopyTests
    {
        public OracleTableCopyTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleTableCopyTestsOnXe : OracleTableCopyTests
    {
        public OracleTableCopyTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
