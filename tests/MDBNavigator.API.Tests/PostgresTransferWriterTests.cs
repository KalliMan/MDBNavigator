using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;
using MDBNavigator.Providers.PostgreSQL;
using Npgsql;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;

namespace MDBNavigator.API.Tests
{
    // PostgreSQL's writing half of a copy between database types, directly against the test container's server, with rows from a
    // source of the test's own (FakeTransferSource). Each test makes its own database and login and drops them. Every copy goes
    // through CopyAsync, which looks at the whole database before and after: a copy that fails leaves nothing, and none changes
    // another table. The login's session settings are the ones that would show if a value were read by one of them.
    [Collection(ApiCollection.Name)]
    public sealed class PostgresTransferWriterTests : IAsyncLifetime
    {
        private const string Password = "Write-a-table-1";
        // So that a copy that never ends fails its test instead of holding all the others.
        private static readonly TimeSpan TooLong = TimeSpan.FromSeconds(60);

        private readonly AppFixture _fixture;
        private readonly string _database = $"transfer_{Guid.NewGuid():N}";
        private readonly string _user = $"writer_{Guid.NewGuid():N}";

        public PostgresTransferWriterTests(AppFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            await RunAsync("postgres", $"create role {_user} login password '{Password}'");
            await MakeDatabaseAsync(_database, "UTF8");
            await RunAsync($"""
                alter role {_user} set timezone = 'America/St_Johns';
                alter role {_user} set datestyle = 'German, DMY';
                alter role {_user} set intervalstyle = 'sql_standard';
                alter role {_user} set bytea_output = 'escape';
                alter role {_user} set extra_float_digits = 0;
                alter role {_user} set xmloption = 'document';
                alter role {_user} set standard_conforming_strings = off;
                alter role {_user} set client_encoding = 'LATIN1';
                alter role {_user} set idle_in_transaction_session_timeout = '700ms';
                create table neighbour (id int generated always as identity primary key, v text);
                insert into neighbour (v) values ('a'), (null);
                """);
        }

        public async Task DisposeAsync()
        {
            foreach (var database in await RowsAsync("postgres", $"select datname from pg_database where datname like '{_database}%'"))
            {
                await RunAsync("postgres", $"drop database {database} with (force)");
            }
            await RunAsync("postgres", $"drop role {_user}");
        }

        // ---- Helpers ----

        private Task MakeDatabaseAsync(string name, string encoding)
            => RunAsync("postgres", $"create database {name} owner {_user} encoding '{encoding}' {(encoding == "UTF8" ? "" : "lc_collate 'C' lc_ctype 'C'")} template template0");

        // As the superuser.
        private async Task<NpgsqlConnection> RootAsync(string database)
        {
            var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder
            {
                Host = _fixture.PgHost, Port = _fixture.PgPort, Username = AppFixture.PgUser, Password = AppFixture.PgPassword, Database = database, Pooling = false
            }.ConnectionString);
            await connection.OpenAsync();
            return connection;
        }

        private async Task RunAsync(string database, string sql)
        {
            await using var connection = await RootAsync(database);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        // As the user, so that the tables are the user's.
        private Task RunAsync(string sql) => RunAsync(_database, $"set role {_user}; {sql}");

        // The rows, each as one text; NULL as "<null>".
        private async Task<List<string>> RowsAsync(string database, string sql)
        {
            await using var connection = await RootAsync(database);
            await using var command = new NpgsqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<null>" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
            }
            return rows;
        }

        private Task<List<string>> RowsAsync(string sql) => RowsAsync(_database, sql);

        private async Task<string> ScalarAsync(string sql) => (await RowsAsync(sql)).Single();

        // A table's rows in shared texts, as the reading half gives them, in the order they were written.
        private async Task<List<string?[]>> StoredAsync(string table, string schema = "public")
        {
            await using var client = await ConnectAsync();
            await using var source = await client.TransferReader.Open(schema, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return rows;
        }

        // Every relation and type but the target's own (with its key and the sequences of its columns), the neighbour's rows, and where
        // its sequence is.
        private Task<List<string>> StateAsync(TableCopySpec spec) => RowsAsync($"""
            select c.oid::text || c.relname || c.relfilenode from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname not in ('pg_catalog', 'pg_toast', 'information_schema') and c.relname <> '{spec.TargetTable.Replace("'", "''")}'
              and not exists (select 1 from pg_index i join pg_class t on t.oid = i.indrelid where i.indexrelid = c.oid and t.relname = '{spec.TargetTable.Replace("'", "''")}')
              and not exists (select 1 from pg_depend d join pg_class t on t.oid = d.refobjid
                              where d.classid = 'pg_class'::regclass and d.objid = c.oid and d.refclassid = 'pg_class'::regclass and d.deptype = 'i' and t.relname = '{spec.TargetTable.Replace("'", "''")}')
            union all select n::text from neighbour n union all select last_value::text from neighbour_id_seq order by 1
            """);

        private static SharedColumn Column(string name, SharedType type, int? key = null, bool nullable = true, bool numbered = false)
            => new() { Name = name, Type = type, SourceType = "its type", IsNullable = nullable && key is null, KeyPosition = key, IsNumbered = numbered };

        private static SharedTable Table(params SharedColumn[] columns) => new() { Schema = "dbo", Name = "source", Columns = columns, EstimatedRows = 7 };

        private Task<IDatabaseClient> ConnectAsync(string? database = null, int? port = null)
            => new PostgresProvider().ConnectAsync(new ConnectionSettings
            {
                ServerType = ServerType.PostgreSQL, ServerName = _fixture.PgHost, Port = port ?? _fixture.PgPort, UserName = _user, Password = Password, DatabaseName = database ?? _database
            }, [IPAddress.Loopback], database ?? _database);

        private static TableCopySpec Spec(string table, TableCopyMode mode = TableCopyMode.Create, string schema = "public") => new()
        {
            SourceSchema = "dbo", SourceTable = "source", TargetSchema = schema, TargetTable = table, Mode = mode
        };

        private static readonly TableCopySpec Append = Spec("target", TableCopyMode.Append);

        // The rows of the target, or null when it isn't there.
        private async Task<string?> TargetAsync(TableCopySpec spec, string? database = null)
        {
            var name = PostgresName(spec);
            return await ScalarIn("select 'there' from pg_class where oid = to_regclass(@name) and relkind = 'r'", name) is null ? null : await ScalarIn($"select string_agg(t::text, E'\\n') from {name} t", name) ?? "";

            async Task<string?> ScalarIn(string sql, string value)
            {
                await using var connection = await RootAsync(database ?? _database);
                await using var command = new NpgsqlCommand(sql, connection);
                command.Parameters.AddWithValue("name", value);
                return await command.ExecuteScalarAsync() as string;
            }
        }

        private static string PostgresName(TableCopySpec spec) => $"\"{spec.TargetSchema.Replace("\"", "\"\"")}\".\"{spec.TargetTable.Replace("\"", "\"\"")}\"";

        private sealed record Outcome(TableCopyResult? Result, Exception? Error, IReadOnlyList<long> Progress, TableCopyStarted? Started)
        {
            public string ServerError => Assert.IsType<PostgresException>(Error).SqlState;
            public TableCopyResult Completed => Result ?? throw new Xunit.Sdk.XunitException($"The copy failed: {Error}");
            // The text for the user of a copy that was refused or failed.
            public string Refusal => Error switch
            {
                TransferValueException value => value.MessageWithValue,
                InvalidScriptException or DatabaseObjectNotFoundException => Error.Message,
                _ => throw new Xunit.Sdk.XunitException($"Not the expected kind of outcome: {Error?.ToString() ?? "completed"}")
            };
        }

        private async Task<Outcome> CopyAsync(ITableTransferSource source, TableCopySpec spec, CancellationToken ct = default, string? database = null, int? port = null)
        {
            var before = await StateAsync(spec);
            var target = await TargetAsync(spec, database);

            var progress = new List<long>();
            TableCopyStarted? startedWith = null;
            Outcome outcome;
            await using (var client = await ConnectAsync(database, port))
            {
                try
                {
                    var result = await client.TransferWriter.Write(source, spec, started =>
                    {
                        startedWith = started;
                        return Task.CompletedTask;
                    }, rows =>
                    {
                        progress.Add(rows);
                        return Task.CompletedTask;
                    }, ct).WaitAsync(TooLong);
                    outcome = new Outcome(result, null, progress, startedWith);
                }
                catch (Exception ex)
                {
                    outcome = new Outcome(null, ex, progress, startedWith);
                }
            }

            Assert.False(source is FakeTransferSource { IsReading: true }, "The writer still read from the source.");
            Assert.Equal(before, await StateAsync(spec));
            if (outcome.Error is not null and not ChangesKeptException)
            {
                // Whatever went wrong: nothing was written, and no table was made.
                Assert.Equal(target, await TargetAsync(spec, database));
            }
            if (port is null)
            {
                // Back in the pool, without a transaction, and the server is done with it.
                Assert.Equal("0", await SessionsAsync("state <> 'idle'"));
            }
            return outcome;
        }

        private Task<string> SessionsAsync(string which) => ScalarAsync($"select count(*) from pg_stat_activity where usename = '{_user}' and {which}");

        private async Task<TransferReview> ReviewAsync(SharedTable table, TableCopySpec spec, string? database = null)
        {
            await using var client = await ConnectAsync(database);
            return await client.TransferWriter.Review(table, spec);
        }

        private static readonly SharedTable OneNumber = Table(Column("id", SharedType.Int32));

        private static async IAsyncEnumerable<string?[]> NumbersAsync(int count, Func<int, Task>? before = null, [EnumeratorCancellation] CancellationToken ct = default)
        {
            for (var i = 1; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                await (before?.Invoke(i) ?? Task.CompletedTask);
                yield return [SharedValue.FromInteger(i)];
            }
        }

        // ---- A new table ----

        private static readonly SharedTable AllTypes = Table(
            Column("id", SharedType.Int32, key: 1), Column("bo", SharedType.Boolean), Column("i2", SharedType.Int16), Column("i4", SharedType.Int32), Column("i8", SharedType.Int64),
            Column("de", SharedType.Decimal()), Column("d5", SharedType.Decimal(5, 2)), Column("d38", SharedType.Decimal(38, 0)), Column("d1000", SharedType.Decimal(1000, 500)),
            Column("f4", SharedType.Float32), Column("f8", SharedType.Float64),
            Column("te", SharedType.Text()), Column("t0", SharedType.Text(0)), Column("t5", SharedType.Text(5)), Column("t4000", SharedType.Text(4000)),
            Column("by", SharedType.Binary()), Column("b3", SharedType.Binary(3)),
            Column("da", SharedType.Date), Column("ti", SharedType.Time(6)), Column("t_0", SharedType.Time(0)), Column("dt", SharedType.DateTime(6)), Column("dt3", SharedType.DateTime(3)),
            Column("ins", SharedType.Instant(6)), Column("uu", SharedType.Uuid), Column("js", SharedType.Json));

        private static readonly string Nines = new('9', 500);

        // The largest and the smallest, the empty values, the ones that are easily changed, NULLs. The moments and the JSON are as
        // PostgreSQL gives them back; the tests below have those that change.
        private static readonly string?[][] AllValues =
        [
            ["1", "true", "32767", "2147483647", "9223372036854775807",
                new string('9', 2000) + "." + new string('9', 1000), "999.99", new string('9', 38), Nines + "." + Nines,
                "3.4028235E+38", "1.7976931348623157E+308",
                "a'b\\c \U0001F600 漢字 ж\t\r\n\u0001 end  ", "", "ab\U0001F600\U0001F600 ", new string('x', 4000),
                "00FF005C5C6E0A", "0A0B00",
                "9999-12-31", "23:59:59.999999", "23:59:59", "9999-12-31 23:59:59.999999", "9999-12-31 23:59:59.999",
                "9999-12-31 23:59:59.999999+00:00", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{\"a\": 2, \"b\": [null, 1.50, \"\U0001F600\"]}"],
            ["2", "false", "-32768", "-2147483648", "-9223372036854775808",
                "-0." + new string('0', 999) + "1", "-999.99", "-" + new string('9', 38), "-0." + new string('0', 499) + "1",
                "-3.4028235E+38", "-1.7976931348623157E+308",
                "\\N", "", "     ", "\\.",
                "", "",
                "0001-01-01", "00:00:00", "00:00:00", "0001-01-01 00:00:00", "0001-01-01 00:00:00.001",
                "0001-01-01 00:00:00+00:00", "00000000-0000-0000-0000-000000000000", "null"],
            ["3", "true", "0", "0", "0", "0", "0", "0", "0", "-0", "-0", "", "", "", "\\\\N\\t\\", "5C78", "",
                "2024-02-29", "00:00:00.000001", "12:00:00", "2026-01-02 03:04:05.1", "2026-01-02 03:04:05.12", "2026-01-02 03:04:05.000001+00:00",
                "ffffffff-ffff-ffff-ffff-ffffffffffff", "1.50"],
            ["4", "false", "-1", "-1", "-1", "0.0000000001", "0.1", "1", "0.1", "1E-45", "5E-324", " ", "", " a", "a ", "FF", "FFFFFF",
                "1752-12-31", "01:02:03.04", "01:02:03", "1582-10-10 01:02:03", "1899-12-31 00:00:00", "1970-01-01 00:00:00+00:00",
                "01234567-89ab-cdef-0123-456789abcdef", "\"\""],
            ["5", "false", "1", "1", "1", "1000", "100", "1000", "0.5", "NaN", "NaN", "NULL", "", "01/02", "0x00", "", "",
                "2026-02-01", "12:00:00", "12:00:00", "2026-02-01 00:00:00", "2026-02-01 00:00:00", "2026-02-01 00:00:00+00:00", "01234567-89ab-cdef-0123-456789abcdef", "[]"],
            ["6", "false", "1", "1", "1", "1", "1", "1", "1", "-Infinity", "Infinity", new string('ж', 200_000), "", "", "", "", "",
                "2026-02-01", "12:00:00", "12:00:00", "2026-02-01 00:00:00", "2026-02-01 00:00:00", "2026-02-01 00:00:00+00:00", "01234567-89ab-cdef-0123-456789abcdef", "[]"],
            ["7", .. new string?[24]]
        ];

        [Fact]
        public async Task Every_shared_type_arrives_as_it_was_in_a_new_table()
        {
            Assert.All(AllValues, row => Assert.Equal(row, row.Select((text, i) => text is null ? null : SharedValue.Read(AllTypes.Columns[i].Type, text).Text)));

            var outcome = await CopyAsync(new FakeTransferSource(AllTypes, AllValues), Spec("all_types"));

            Assert.Equal(AllValues.Length, outcome.Completed.RowsCopied);
            Assert.Equal(AllValues, await StoredAsync("all_types"));
            var types = (await ReviewAsync(AllTypes, Spec("other"))).Columns.Select(column => column.TargetType!).ToList();
            Assert.Equal(["integer", "boolean", "smallint", "integer", "bigint", "numeric", "numeric(5,2)", "numeric(38,0)", "numeric(1000,500)", "real", "double precision", "text", "character varying(1)", "character varying(5)",
                "character varying(4000)", "bytea", "bytea", "date", "time(6) without time zone", "time(0) without time zone", "timestamp(6) without time zone", "timestamp(3) without time zone", "timestamp(6) with time zone",
                "uuid", "jsonb"], types);
            // The review names the types as the server does.
            Assert.Equal(types, await RowsAsync("select format_type(atttypid, atttypmod) from pg_attribute where attrelid = 'all_types'::regclass and attnum > 0 order by attnum"));
        }

        // What a new table keeps in another way, which the review says: the moment without its offset, six digits of a second, cut and
        // not rounded (rounding would end at 24:00:00 and in the year 10000), and JSON by its value.
        [Fact]
        public async Task What_changes_in_a_new_table_is_what_the_review_says()
        {
            var table = Table(Column("ins", SharedType.Instant(7)), Column("ti", SharedType.Time(7)), Column("dt", SharedType.DateTime(7)), Column("js", SharedType.Json), Column("b0", SharedType.Binary(0)));

            var outcome = await CopyAsync(new FakeTransferSource(table,
                ["0001-01-01 14:00:00+14:00", "23:59:59.9999999", "9999-12-31 23:59:59.9999999", "{\"b\":1, \"a\":2, \"b\":[1.50 ,1E+2]}", ""],
                ["9999-12-31 09:59:59.9999999-14:00", "00:00:00.0000001", "0001-01-01 00:00:00.0000009", " null ", ""],
                ["2026-02-01 00:30:00.1234567+02:00", "12:00:00.1", "2026-02-01 12:00:00.1234567", "-0", ""]), Spec("changed"));

            Assert.Equal((IEnumerable<string?[]>)[
                ["0001-01-01 00:00:00+00:00", "23:59:59.999999", "9999-12-31 23:59:59.999999", "{\"a\": 2, \"b\": [1.50, 100]}", ""],
                ["9999-12-31 23:59:59.999999+00:00", "00:00:00", "0001-01-01 00:00:00", "null", ""],
                ["2026-01-31 22:30:00.123456+00:00", "12:00:00.1", "2026-02-01 12:00:00.123456", "0", ""]], await StoredAsync("changed"));
            Assert.Equal([
                "Column ins: PostgreSQL keeps 6 digits of a second; a seventh is cut.",
                "Column ins: PostgreSQL keeps the moment, not the offset it was written in.",
                "Column ti: PostgreSQL keeps 6 digits of a second; a seventh is cut.",
                "Column dt: PostgreSQL keeps 6 digits of a second; a seventh is cut.",
                "Column js: JSON is kept by its value, not character by character: jsonb drops blanks and the order of the names, and when a name comes twice it keeps the last one.",
                "Column b0: The limit of 0 bytes is not kept: bytea has none.",
                "Said by the rows."], outcome.Completed.Notes);
        }

        private const string DefinitionOf = """
            select a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, k.conkey::text, pg_get_constraintdef(k.oid)
            from pg_attribute a left join pg_constraint k on k.conrelid = a.attrelid and k.contype = 'p' where a.attnum > 0 and a.attrelid = 'public.
            """;

        [Fact]
        public async Task The_reviews_statement_makes_the_same_table_as_the_copy()
        {
            var table = Table([.. AllTypes.Columns.Skip(1), Column("line\"\n--no", SharedType.Int64, key: 2), Column("Order Id", SharedType.Text(20), key: 1), Column("n", SharedType.Int32, nullable: false)]);

            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [[.. AllValues[0].Skip(1), "5", "x", "1"]]), Spec("copied"))).Completed.RowsCopied);
            var statement = (await ReviewAsync(table, Spec("by_script"))).CreateTable!;
            await RunAsync(statement);

            var made = await RowsAsync(DefinitionOf.TrimEnd() + "copied'::regclass order by a.attnum");
            Assert.Equal(made, await RowsAsync(DefinitionOf.TrimEnd() + "by_script'::regclass order by a.attnum"));
            Assert.Equal(["line\"\n--no|bigint|True", "Order Id|character varying(20)|True", "n|integer|True"], made.TakeLast(3).Select(row => row[..row.IndexOf("|{", StringComparison.Ordinal)]));
            Assert.EndsWith("    \"n\" integer NOT NULL,\n    PRIMARY KEY (\"Order Id\", \"line\"\"\n--no\")\n);", statement);
        }

        [Fact]
        public async Task Names_are_kept_as_they_are()
        {
            const string schema = "My \"schema's. 漢]";
            await RunAsync("create schema \"My \"\"schema's. 漢]\"");
            var longest = new string('漢', 21);
            var table = Table(Column("id.x", SharedType.Int32, key: 1), Column("a\"b", SharedType.Int32), Column(" c ", SharedType.Int32), Column("select", SharedType.Int32), Column("x'y\\z\r\n", SharedType.Int32),
                Column("ID.X", SharedType.Int32), Column(" ", SharedType.Int32), Column("XMIN", SharedType.Int32), Column(longest, SharedType.Int32));

            foreach (var name in new[] { "a.b]c 'd' \"e\" \U0001F600", longest, " " })
            {
                Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["1", "2", "3", "4", "5", "6", "7", "8", "9"]]), Spec(name, schema: schema))).Completed.RowsCopied);
                Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["2", "2", "3", "4", "5", "6", "7", "8", "9"]]), Spec(name, TableCopyMode.Append, schema))).Completed.RowsCopied);
                Assert.Equal((string?[])["1", "2", "3", "4", "5", "6", "7", "8", "9"], (await StoredAsync(name, schema))[0]);
            }
        }

        [Fact]
        public async Task What_speaks_against_a_new_table_is_in_the_review_and_nothing_is_read()
        {
            await RunAsync("create view a_view as select 1; create type a_type as enum ('x'); create domain a_domain as int; create sequence a_sequence");
            var table = Table(Column("id", SharedType.Int32, key: 1));
            async Task<string?> BlockerAsync(SharedTable source, TableCopySpec spec)
            {
                var blocker = (await ReviewAsync(source, spec)).Blocker;
                var rows = new FakeTransferSource(source, [["1"]]);
                var outcome = await CopyAsync(rows, spec);
                Assert.Equal(blocker, outcome.Refusal);
                Assert.Null(outcome.Started);
                Assert.Null(rows.Asked);
                return blocker;
            }

            // A type too: a table has a type of its name.
            foreach (var taken in new[] { "neighbour", "neighbour_pkey", "a_view", "a_type", "a_domain", "a_sequence" })
            {
                Assert.Equal($"Something named public.{taken} already exists in {_database}. Choose another name, or add the rows to it if it is a table.", await BlockerAsync(table, Spec(taken)));
            }
            Assert.Null((await ReviewAsync(table, Spec("NEIGHBOUR"))).Blocker);
            // An array's type makes room for a table.
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["1"]]), Spec("_neighbour"))).Completed.RowsCopied);
            Assert.Equal($"Schema nowhere does not exist in {_database}.", await BlockerAsync(table, Spec("t", schema: "nowhere")));
            Assert.Equal("The table name is longer than PostgreSQL's limit of 63 bytes.", await BlockerAsync(table, Spec(new string('漢', 22))));
            Assert.Equal($"Column {new string('漢', 22)}: The column name is longer than PostgreSQL's limit of 63 bytes.", await BlockerAsync(Table(Column(new string('漢', 22), SharedType.Int32)), Spec("t")));
            Assert.Equal("Column xmin: Every table of PostgreSQL has a hidden column of this name, so no other can have it.", await BlockerAsync(Table(Column("xmin", SharedType.Int32)), Spec("t")));
            Assert.Equal("No column of the table can be copied.", await BlockerAsync(Table(), Spec("t")));
            // Names that can't even be sent to the server: U+0000, and half of a character, which SQL Server has in names.
            foreach (var name in new[] { "a" + (char)0, "a" + (char)0xD83D })
            {
                const string problem = "name has a character that PostgreSQL doesn't take in a name, or none at all.";
                Assert.Equal("The table " + problem, (await ReviewAsync(table, Spec(name))).Blocker);
                Assert.Equal($"Column {name}: The column " + problem, (await ReviewAsync(Table(Column(name, SharedType.Int32)), Spec("t"))).Blocker);
                await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ReviewAsync(table, Spec(name, TableCopyMode.Append)));
            }
            Assert.Equal("A table can have at most 1,600 columns in PostgreSQL, and this one has 1,601.",
                await BlockerAsync(Table([.. Enumerable.Range(0, 1601).Select(i => Column($"c{i}", SharedType.Int32))]), Spec("t")));
        }

        [Fact]
        public async Task A_table_as_wide_as_it_can_be()
        {
            var table = Table([.. Enumerable.Range(0, 1600).Select(i => Column($"c{i}", i == 0 ? SharedType.Int32 : SharedType.Boolean, key: i == 0 ? 1 : null))]);
            var rows = Enumerable.Range(1, 200).Select(row => Enumerable.Range(0, 1600).Select(i => i == 0 ? $"{row}" : i % 3 == 0 ? null : "true").ToArray()).ToArray();

            Assert.Equal(200, (await CopyAsync(new FakeTransferSource(table, rows), Spec("wide"))).Completed.RowsCopied);
            Assert.Equal(rows, await StoredAsync("wide"));
        }

        [Fact]
        public async Task A_table_without_rows_is_made_with_its_key()
        {
            var outcome = await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1), Column("v", SharedType.Text()))), Spec("empty"));

            Assert.Equal(0, outcome.Completed.RowsCopied);
            Assert.Equal("1", await ScalarAsync("select count(*) from pg_index where indrelid = 'empty'::regclass and indisprimary"));
        }

        [Fact]
        public async Task The_result_has_the_reviews_words_and_those_of_the_rows()
        {
            var table = new SharedTable
            {
                Schema = "dbo", Name = "source", EstimatedRows = 7, Columns = [Column("id", SharedType.Int32, key: 1, numbered: true), Column("v", SharedType.Binary(4))],
                LeftOut = [new LeftOutColumn("shape", "geometry", "it has no text form", false)], Remarks = [new TransferRemark(TransferRemarkWeight.Loss, "Said by the source.")]
            };
            var review = await ReviewAsync(table, Spec("t"));

            var outcome = await CopyAsync(new FakeTransferSource(table, [["1", "FF"], ["2", null]]), Spec("t"));

            Assert.Equal([.. review.Notes(), "Said by the rows."], outcome.Completed.Notes);
            Assert.Equal(["Said by the source.", "Column id: PostgreSQL numbers new rows by itself: the next one gets a number above the highest copied one, at least 1, wherever the source's numbering stands.",
                "Column v: The limit of 4 bytes is not kept: bytea has none.", "Column shape: Not copied: it has no text form.", "Said by the rows."], outcome.Completed.Notes);
            Assert.Equal(7, outcome.Started!.EstimatedRows);
            Assert.Empty(outcome.Completed.SkippedColumns);
        }

        // ---- Automatic numbering ----

        // The copied rows, and the number of the next one. Without a key a number can come twice.
        [Theory]
        [InlineData("smallint", "71", "5", "70", "3")]
        [InlineData("integer", "1", "-5", "-50")]
        [InlineData("integer", "1", "0")]
        [InlineData("integer", "1")]
        [InlineData("bigint", "9223372036854775807", "9223372036854775806", "9223372036854775806")]
        public async Task A_new_table_goes_on_numbering_after_the_copied_rows(string type, string next, params string[] copied)
        {
            var shared = type switch { "smallint" => SharedType.Int16, "integer" => SharedType.Int32, _ => SharedType.Int64 };
            var hasTwins = copied.Distinct().Count() < copied.Length;
            var table = Table(Column("It's \"id\"", shared, key: hasTwins ? null : 1, nullable: false, numbered: true), Column("v", SharedType.Int32));

            var outcome = await CopyAsync(new FakeTransferSource(table, [.. copied.Select(number => new[] { number, "0" })]), Spec("Numbered 'x'"));

            Assert.Equal(copied.Length, outcome.Completed.RowsCopied);
            Assert.Equal(copied.OrderBy(number => long.Parse(number, CultureInfo.InvariantCulture)), await RowsAsync("select \"It's \"\"id\"\"\" from \"Numbered 'x'\" order by 1"));
            await RunAsync("insert into \"Numbered 'x'\" (v) values (1)");
            Assert.Equal(next, await ScalarAsync("select \"It's \"\"id\"\"\" from \"Numbered 'x'\" where v = 1"));
            Assert.Equal(type, (await ReviewAsync(table, Spec("other"))).Columns[0].TargetType);
        }

        // Two numbered columns, each with a sequence of its own; one that can be NULL, and one whose type can't be numbered. An error
        // at the end leaves nothing, the sequences neither (CopyAsync looks).
        [Fact]
        public async Task Several_columns_are_numbered_and_what_cannot_be_is_a_plain_number()
        {
            var table = Table(Column("a", SharedType.Int16, nullable: false, numbered: true), Column("n", SharedType.Int32, numbered: true), Column("d", SharedType.Decimal(20, 0), nullable: false, numbered: true),
                Column("id", SharedType.Int32, key: 1, numbered: true), Column("v", SharedType.Int32));

            Assert.Equal(2, (await CopyAsync(new FakeTransferSource(table, [["70", null, "18446744073709551615", "1", "0"], ["7", "8", "9", "2", "0"]]), Spec("several"))).Completed.RowsCopied);
            await RunAsync("insert into several (d, v) values (0, 1)");
            Assert.Equal(["70|<null>|18446744073709551615|1|0", "7|8|9|2|0", "71|<null>|0|3|1"], await RowsAsync("select * from several order by id"));
            Assert.Equal(["a|d", "n|", "d|", "id|d", "v|"], await RowsAsync("select attname, attidentity::text from pg_attribute where attrelid = 'several'::regclass and attnum > 0 order by attnum"));

            Assert.Equal(PostgresErrorCodes.UniqueViolation, (await CopyAsync(new FakeTransferSource(table, [["1", null, "1", "1", "0"], ["2", null, "1", "1", "0"]]), Spec("twice"))).ServerError);
        }

        // The way of Open as script: the table by hand, and then the rows added to it.
        [Fact]
        public async Task The_reviews_table_goes_on_numbering_after_rows_that_are_added()
        {
            var table = Table(Column("id", SharedType.Int32, key: 1, numbered: true), Column("v", SharedType.Int32));
            await RunAsync((await ReviewAsync(table, Spec("target"))).CreateTable!);

            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["41", "0"]]), Append)).Completed.RowsCopied);

            await RunAsync("insert into target (v) values (1)");
            Assert.Equal("42", await ScalarAsync("select id from target where v = 1"));
        }

        // Too long for an index, and not to be compressed; and two keys that are one when their seventh digit is cut.
        [Fact]
        public async Task A_key_that_PostgreSQL_cannot_make_undoes_all()
        {
            var random = new Random(211);
            var value = string.Concat(Enumerable.Range(0, 3000).Select(_ => (char)random.Next('0', 'z')));
            var texts = Table(Column("k", SharedType.Text(3000), key: 1));
            Assert.Equal("the values of a key take more than about 2,700 bytes", (await ReviewAsync(texts, Spec("keyed"))).Columns[0].StopsIf!.Split(", or if ").Last());
            Assert.Equal(PostgresErrorCodes.ProgramLimitExceeded, (await CopyAsync(new FakeTransferSource(texts, [["a"], [value]]), Spec("keyed"))).ServerError);
            Assert.Equal(2, (await CopyAsync(new FakeTransferSource(texts, [["a"], ["A"]]), Spec("keyed"))).Completed.RowsCopied);

            var times = Table(Column("k", SharedType.DateTime(7), key: 1));
            Assert.Contains("When two keys of the source differ only in the seventh digit of a second, the copy fails.", (await ReviewAsync(times, Spec("timed"))).Notes());
            Assert.Equal(PostgresErrorCodes.UniqueViolation, (await CopyAsync(new FakeTransferSource(times, [["2026-01-01 00:00:00.1234561"], ["2026-01-01 00:00:00.1234562"]]), Spec("timed"))).ServerError);
        }

        // ---- Values that stop the copy ----

        private static SharedType TypeOf(string type)
        {
            var parts = type.Split('(', ',', ')');
            int? Number(int i) => parts.Length > i && int.TryParse(parts[i], CultureInfo.InvariantCulture, out var number) ? number : null;
            return parts[0] switch
            {
                "Int64" => SharedType.Int64, "Float64" => SharedType.Float64, "Json" => SharedType.Json, "Binary" => SharedType.Binary(), "Date" => SharedType.Date,
                "Decimal" => Number(1) is { } precision ? SharedType.Decimal(precision, Number(2)!.Value) : SharedType.Decimal(),
                "Text" => SharedType.Text(Number(1)), "DateTime" => SharedType.DateTime(Number(1)!.Value), "Instant" => SharedType.Instant(Number(1)!.Value), "Time" => SharedType.Time(Number(1)!.Value),
                _ => throw new ArgumentException(type)
            };
        }

        public static TheoryData<string, string, string> RefusedByANewTable => new()
        {
            { "Text", "a" + (char)0, "it has the character U+0000, which PostgreSQL can't store" },
            { "Decimal", "1" + new string('0', 131_072), "numeric has room for 131072 digits before the point, and the value has more" },
            { "Decimal", "0." + new string('0', 16_383) + "1", "numeric keeps 16383 decimal places, and the value has more" }
        };

        [Theory]
        [MemberData(nameof(RefusedByANewTable))]
        public async Task A_value_that_the_new_column_cannot_hold_stops_the_copy(string kind, string value, string problem)
        {
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", TypeOf(kind)));
            Assert.Equal(value, SharedValue.Read(TypeOf(kind), value).Text);

            var outcome = await CopyAsync(new FakeTransferSource(table, [["7", null], ["8", value], ["9", null]]), Spec("refused"));

            Assert.NotNull((await ReviewAsync(table, Spec("refused"))).Columns[1].StopsIf);
            var error = Assert.IsType<TransferValueException>(outcome.Error);
            Assert.Equal($"Row 2, column v: {problem}.", error.Message);
            Assert.StartsWith($"The row with id = 8, column v: {problem}. The value is \"{value[..1]}", error.MessageWithValue);
        }

        // What jsonb can't hold only the server sees, when the row is gone.
        [Theory]
        [InlineData("\"a\\u0000b\"", "22P05")]
        [InlineData("\"\\ud83d\"", "22P02")]
        [InlineData("1E+200000", "22003")]
        public async Task JSON_that_jsonb_cannot_hold_stops_the_copy(string value, string state)
        {
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", SharedType.Json));

            var outcome = await CopyAsync(new FakeTransferSource(table, [["7", null], ["8", value], ["9", null]]), Spec("refused"));

            Assert.Equal("JSON has the character \\u0000 or half of a surrogate pair in a text, or a number beyond numeric", (await ReviewAsync(table, Spec("refused"))).Columns[1].StopsIf);
            Assert.StartsWith($"Row 2, column v: {state}: ", Assert.IsType<TransferValueException>(outcome.Error).Message);
        }

        // Any number and moment comes back as the same one.
        [Fact]
        public async Task Numbers_at_random_come_back_as_they_were()
        {
            var random = new Random(211);
            var rows = Enumerable.Range(1, 20_000).Select(id =>
            {
                var ticks = random.NextInt64(DateTime.MaxValue.Ticks / 10) * 10;
                return new string?[] { SharedValue.FromInteger(id), SharedValue.FromDouble(BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue))),
                    SharedValue.FromSingle(BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue))), SharedValue.FromDouble(random.Next(-100_000, 100_000) / 100.0),
                    SharedValue.FromDateTime(new DateTime(ticks)), SharedValue.FromInstant(new DateTimeOffset(ticks, TimeSpan.Zero)) };
            }).ToArray();
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("d", SharedType.Float64), Column("f", SharedType.Float32), Column("s", SharedType.Float64),
                Column("t", SharedType.DateTime(6)), Column("i", SharedType.Instant(6)));

            Assert.Equal(rows.Length, (await CopyAsync(new FakeTransferSource(table, rows), Spec("numbers"))).Completed.RowsCopied);
            Assert.Equal(rows, await StoredAsync("numbers"));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Rows_are_added_to_columns_of_other_types()
        {
            await RunAsync("""
                create type mood as enum ('sad', 'happy');
                create domain short as varchar(5) check (value <> 'no');
                create table target ("ID" int not null primary key, bo smallint, i2 bigint, i4 boolean, i8 numeric(20,1), d5 real, d38 bigint, f8 numeric(10,3), f4 double precision,
                    te short, t5 char(8), xm xml, da timestamp, dt timestamp(0), ti time(3), ins timestamp(2), uu varchar(36), js json, tn int, tg uuid, mo mood, ar int[], iv interval, nm name, tj jsonb,
                    added int not null default 42, twice int generated always as ("ID" * 2) stored);
                insert into target ("ID") values (-1);
                """);
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("bo", SharedType.Boolean), Column("i2", SharedType.Int16), Column("i4", SharedType.Int32), Column("i8", SharedType.Int64),
                Column("d5", SharedType.Decimal(5, 2)), Column("d38", SharedType.Decimal(38, 5)), Column("f8", SharedType.Float64), Column("f4", SharedType.Float32), Column("te", SharedType.Text()), Column("t5", SharedType.Text(5)),
                Column("xm", SharedType.Text()), Column("da", SharedType.Date), Column("dt", SharedType.DateTime(6)), Column("ti", SharedType.Time(6)), Column("ins", SharedType.Instant(6)), Column("uu", SharedType.Uuid),
                Column("js", SharedType.Json), Column("tn", SharedType.Text()), Column("tg", SharedType.Text(36)), Column("mo", SharedType.Text()), Column("ar", SharedType.Text()), Column("iv", SharedType.Text()), Column("nm", SharedType.Text()),
                Column("tj", SharedType.Text()), Column("only here", SharedType.Int32), Column("TWICE", SharedType.Int32));
            var source = new FakeTransferSource(table,
                ["1", "true", "255", "1", "9223372036854775807", "999.99", "9223372036854775807", "1E+06", "0.1", "при  ", "ab", "a <b/> c", "1753-01-01", "2026-12-23 13:45:00", "13:45:07.123",
                    "2026-12-23 13:45:07.12+02:00", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "{ \"ж\" : 1, \"ж\": \"\\u0000\" }", "-5", "6f9619ff-8b86-d011-b42d-00c04fc964ff", "happy", "{1, 2}", "-1 day 02:00", new string('n', 63), "[1 ]", "1", "2"],
                ["2", .. new string?[26]]);

            var outcome = await CopyAsync(source, Append);

            Assert.Equal(2, outcome.Completed.RowsCopied);
            Assert.Equal(["only here"], outcome.Completed.SkippedColumns);
            Assert.Equal(["only here"], outcome.Started!.SkippedColumns);
            Assert.Contains("Column TWICE: Not copied: PostgreSQL fills the target's column itself.", outcome.Completed.Notes);
            // Values that aren't written aren't read either.
            Assert.DoesNotContain(source.Asked!, column => column.Name is "only here" or "TWICE");
            // -1 day 02:00 is minus one day and plus two hours, which intervalstyle sql_standard would read as minus two.
            Assert.Equal(["-1" + string.Concat(Enumerable.Repeat("|<null>", 24)) + "|42|-2",
                "1|1|255|True|9223372036854775807.0|999.99|9223372036854775807|1000000.000|0.1|при  |ab      |a <b/> c|1753-01-01 00:00:00|2026-12-23 13:45:00|13:45:07.123|2026-12-23 11:45:07.12|6f9619ff-8b86-d011-b42d-00c04fc964ff|"
                    + "{ \"ж\" : 1, \"ж\": \"\\u0000\" }|-5|6f9619ff-8b86-d011-b42d-00c04fc964ff|happy|{1,2}|-1 days +02:00:00|" + new string('n', 63) + "|[1]|42|2",
                "2" + string.Concat(Enumerable.Repeat("|<null>", 24)) + "|42|4"],
                await RowsAsync("""select "ID", bo, i2, i4, i8::text, d5::text, d38, f8::text, f4, te, t5::char(8), xm::text, da::text, dt::text, ti::text, ins::text, uu, js::text, tn, tg::text, mo::text, ar::text, iv::text, nm::text, tj::text, added, twice from target order by 1"""));
        }

        [Fact]
        public async Task An_instant_is_stored_in_UTC_where_the_column_keeps_no_offset()
        {
            await RunAsync("create table target (id int, ts timestamp, tz timestamptz, tx text)");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("ts", SharedType.Instant(7)), Column("tz", SharedType.Instant(7)), Column("tx", SharedType.Instant(7)));

            var outcome = await CopyAsync(new FakeTransferSource(table,
                ["1", "2026-02-01 00:30:00.1234567+02:00", "2026-02-01 00:30:00.1234567+02:00", "2026-02-01 00:30:00.1234567+02:00"],
                ["2", "0001-01-01 14:00:00+14:00", "0001-01-01 14:00:00+14:00", "0001-01-01 14:00:00+14:00"],
                ["3", "9999-12-31 09:59:59.9999999-14:00", "9999-12-31 09:59:59.9999999-14:00", null]), Append);

            Assert.Equal((IEnumerable<string?[]>)[
                ["1", "2026-01-31 22:30:00.123456", "2026-01-31 22:30:00.123456+00:00", "2026-02-01 00:30:00.1234567+02:00"],
                ["2", "0001-01-01 00:00:00", "0001-01-01 00:00:00+00:00", "0001-01-01 14:00:00+14:00"],
                ["3", "9999-12-31 23:59:59.999999", "9999-12-31 23:59:59.999999+00:00", null]], await StoredAsync("target"));
            Assert.Contains("Column ts: The target's column keeps no offset: the times are stored in UTC.", outcome.Completed.Notes);
            Assert.Contains("Column tz: PostgreSQL keeps the moment, not the offset it was written in.", outcome.Completed.Notes);
        }

        // Each of these PostgreSQL would take, and store something else.
        public static TheoryData<string, string, string, string> RefusedByAnExistingColumn => new()
        {
            { "Int64", "smallint", "32768", "smallint takes a whole number from -32768 to 32767" },
            { "Int64", "boolean", "2", "boolean takes true or false, 1 or 0" },
            { "Int64", "double precision", "9007199254740993", "double precision keeps about 15 digits and would change the value" },
            { "Decimal", "numeric(10,2)", "1.005", "numeric(10,2) keeps 2 decimal places, and the value has more" },
            { "Decimal", "numeric(5,2)", "1000", "numeric(5,2) has room for 3 digits before the point, and the value has more" },
            { "Decimal", "numeric(5,-2)", "12345", "numeric(5,-2) can't hold the number exactly" },
            { "Float64", "bigint", "NaN", "bigint takes a whole number from -9223372036854775808 to 9223372036854775807" },
            { "Float64", "numeric", "NaN", "numeric gets no NaN and no infinite number" },
            { "Float64", "real", "0.123456789", "real keeps about 7 digits and would change the value" },
            { "DateTime(6)", "timestamp(3)", "2026-12-23 13:45:07.0001", "timestamp(3) without time zone keeps 3 digits of a second's fraction, and the value has more" },
            { "DateTime(7)", "timestamp(3)", "2026-12-23 13:45:07.0001", "timestamp(3) without time zone keeps 3 digits of a second's fraction, and the value has more" },
            { "Time(6)", "time(0)", "23:59:59.9", "time(0) without time zone keeps no digits of a second's fraction, and the value has more" },
            { "Instant(6)", "timestamptz(0)", "2026-12-23 13:45:07.5+00:00", "timestamp(0) with time zone keeps no digits of a second's fraction, and the value has more" },
            { "Text", "varchar(3)", "abc ", "it has 4 characters, more than character varying(3) has room for" },
            { "Text", "name", "жжжжжжжжжжжжжжжжжжжжжжжжжжжжжжжж", "it has 64 bytes, more than name has room for" },
            { "Text", "integer", "007", "the text isn't written exactly as a value of the target's type integer is" },
            { "Text", "date", "now", "the text isn't written exactly as a value of the target's type date is" },
            { "Text", "boolean", "yes", "the text isn't written exactly as a value of the target's type boolean is" },
            { "Text", "timestamptz", "2026-12-23 13:45:07", "the text isn't written exactly as a value of the target's type timestamp with time zone is" },
            { "Text", "uuid", "{6f9619ff-8b86-d011-b42d-00c04fc964ff}", "the text isn't written exactly as a value of the target's type uuid is" }
        };

        [Theory]
        [MemberData(nameof(RefusedByAnExistingColumn))]
        public async Task A_value_that_an_existing_column_cannot_hold_stops_the_copy(string kind, string target, string value, string problem)
        {
            await RunAsync($"create table target (id int, v {target}); insert into target values (0, null)");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", TypeOf(kind)));
            Assert.Equal(value, SharedValue.Read(TypeOf(kind), value).Text);

            var outcome = await CopyAsync(new FakeTransferSource(table, [["1", null], ["2", value], ["3", null]]), Append);

            Assert.NotNull((await ReviewAsync(table, Append)).Columns[1].StopsIf);
            Assert.Equal($"The row with id = 2, column v: {problem}. The value is \"{value}\".", outcome.Refusal);
        }

        // What only the server can judge. Its message names the value, so the exception has it as its cause (LoggedError).
        [Theory]
        [InlineData("a_mood", "angry", "22P02")]
        [InlineData("a_domain", "no", "23514")]
        [InlineData("json", "{", "22P02")]
        [InlineData("xml", "<a>", "2200N")]
        [InlineData("int[]", "1,2", "22P02")]
        [InlineData("inet", "1.2.3", "22P02")]
        [InlineData("bit(3)", "10", "22026")]
        [InlineData("regclass", "nothing", "42P01")]
        public async Task A_value_that_the_server_refuses_stops_the_copy(string type, string value, string state)
        {
            await RunAsync($"create type a_mood as enum ('sad'); create domain a_domain as text check (value <> 'no'); create table target (id int, v {type})");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", SharedType.Text()));

            var outcome = await CopyAsync(new FakeTransferSource(table, [["1", null], ["2", value], ["3", null]]), Append);

            var error = Assert.IsType<TransferValueException>(outcome.Error);
            Assert.StartsWith($"Row 2, column v: {state}: ", error.Message);
            Assert.DoesNotContain("CONTEXT", error.Message);
            Assert.IsType<PostgresException>(error.InnerException);
        }

        [Fact]
        public async Task A_NULL_for_a_column_that_takes_none_stops_the_copy()
        {
            await RunAsync("create domain needed as int not null; create table target (id int not null, v needed default 1)");
            var table = Table(Column("id", SharedType.Int32, key: 1), Column("v", SharedType.Int32));

            Assert.Equal("a value is NULL", (await ReviewAsync(table, Append)).Columns[1].StopsIf);
            Assert.Equal("The row with id = 2, column v: the target's column takes no NULL.", (await CopyAsync(new FakeTransferSource(table, [["1", "1"], ["2", null]]), Append)).Refusal);
        }

        [Fact]
        public async Task What_speaks_against_an_existing_table_is_in_the_review()
        {
            await RunAsync("create table target (id int not null, needed int not null, bytes bytea, price money); create view a_view as select id from target; create temp table a_temp (id int)");
            var number = Table(Column("id", SharedType.Int32));

            var review = await ReviewAsync(Table(Column("id", SharedType.Int32), Column("bytes", SharedType.Text()), Column("price", SharedType.Text())), Append);
            Assert.Null(review.CreateTable);
            Assert.Equal("Column needed of the target takes no NULL and has no default, and no column of the source goes into it.", review.Blocker);
            Assert.Equal(new TransferRemark(TransferRemarkWeight.Blocks, "Its values can't go into the target's column, which is bytea."), Assert.Single(review.Columns[1].Remarks));
            Assert.Equal(new TransferRemark(TransferRemarkWeight.Blocks, "Its values can't go into the target's column, which is money."), Assert.Single(review.Columns[2].Remarks));
            Assert.Equal(review.Blocker, (await CopyAsync(new FakeTransferSource(number, [["1"]]), Append)).Refusal);

            Assert.Equal("No column of the table can be copied.", (await ReviewAsync(Table(Column("other", SharedType.Int32)), Spec("neighbour", TableCopyMode.Append))).Blocker);
            foreach (var name in new[] { "nothing", "a_view", "a_temp", "NEIGHBOUR" })
            {
                Assert.Equal($"Table public.{name} was not found in {_database}.", (await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => ReviewAsync(number, Spec(name, TableCopyMode.Append)))).Message);
                Assert.IsType<DatabaseObjectNotFoundException>((await CopyAsync(new FakeTransferSource(number, [["1"]]), Spec(name, TableCopyMode.Append))).Error);
            }
        }

        [Theory]
        [InlineData("id int generated always as identity primary key")]
        [InlineData("id serial primary key")]
        [InlineData("id smallint generated by default as identity primary key")]
        public async Task The_next_number_moves_past_the_copied_ones_and_never_back(string column)
        {
            await RunAsync($"create table target ({column}, v text); insert into target (v) select 'a' from generate_series(1, 5)");
            var table = Table(Column("id", SharedType.Int64), Column("v", SharedType.Text()));

            Assert.Equal(2, (await CopyAsync(new FakeTransferSource(table, [["100", "b"], ["-3", "c"]]), Append)).Completed.RowsCopied);
            await RunAsync("insert into target (v) values ('d'); delete from target where id >= 100");
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["50", "e"]]), Append)).Completed.RowsCopied);
            await RunAsync("insert into target (v) values ('f')");
            Assert.Equal(["-3", "1", "2", "3", "4", "5", "50", "102"], await RowsAsync("select id from target order by id"));

            // Only numbers below the sequence's first: nothing to move, and nothing fails.
            await RunAsync("truncate target restart identity");
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["-7", "g"]]), Append)).Completed.RowsCopied);
        }

        // The next number, and not only the last one that was used, stays ahead.
        [Theory]
        [InlineData("create table target (id int generated always as identity (start 1000), v text)")]
        [InlineData("create table target (id int generated always as identity, v text); alter table target alter id restart with 1000")]
        [InlineData("create schema \"S 2\"; create sequence \"S 2\".\"it's %s\" start 1000; create table target (id int default nextval('\"S 2\".\"it''s %s\"'), v text)")]
        public async Task A_sequence_that_starts_higher_stays_there(string made)
        {
            await RunAsync(made);
            var table = Table(Column("id", SharedType.Int32), Column("v", SharedType.Text()));

            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["50", "a"]]), Append)).Completed.RowsCopied);
            await RunAsync("insert into target (v) values ('b')");
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["1001", "c"]]), Append)).Completed.RowsCopied);
            await RunAsync("insert into target (v) values ('d')");

            Assert.Equal(["50", "1000", "1001", "1002"], await RowsAsync("select id from target order by id"));
        }

        // A partition's identity is the whole table's, and the sequence depends on that one only (PostgreSQL 17).
        [Fact]
        public async Task A_partitions_next_number_moves_and_one_that_counts_down_is_said()
        {
            await RunAsync("create table whole (v text, id int generated by default as identity) partition by list (v); create table target partition of whole default;"
                + "create table downwards (id int generated by default as identity (increment -1))");
            var table = Table(Column("id", SharedType.Int32), Column("v", SharedType.Text()));

            Assert.Empty((await CopyAsync(new FakeTransferSource(table, [["50", "a"]]), Append)).Completed.Notes.SkipLast(1));
            await RunAsync("insert into whole (v) values ('b')");
            Assert.Equal(["50", "51"], await RowsAsync("select id from whole order by id"));

            var spec = Spec("downwards", TableCopyMode.Append);
            Assert.Equal("Column id: The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.",
                (await CopyAsync(new FakeTransferSource(OneNumber, [["-5"]]), spec)).Completed.Notes[0]);
        }

        [Fact]
        public async Task A_rule_of_the_table_that_one_row_breaks_undoes_all()
        {
            await RunAsync("create table target (id int primary key, v int check (v > 0), n int references neighbour deferrable initially deferred); insert into target values (1, 1, 1);"
                + "create table parted (id int) partition by range (id); create table part partition of parted for values from (0) to (10); create table itself (id int primary key, up int references itself)");
            var table = Table(Column("id", SharedType.Int32), Column("v", SharedType.Int32), Column("n", SharedType.Int32));
            async Task<string> ErrorAsync(params string?[] row) => (await CopyAsync(new FakeTransferSource(table, [["7", "1", "1"], row]), Append)).ServerError;

            Assert.Equal(PostgresErrorCodes.CheckViolation, await ErrorAsync("8", "0", "1"));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, await ErrorAsync("1", "1", "1"));
            // Only the commit finds it, and it is no "outcome unknown".
            Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await ErrorAsync("8", "1", "99"));

            var parted = Spec("parted", TableCopyMode.Append);
            Assert.Equal(PostgresErrorCodes.CheckViolation, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"], ["10"]]), parted)).ServerError);
            Assert.Equal(2, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"], ["9"]]), parted)).Completed.RowsCopied);
            // The first row refers to the last.
            var itself = Table(Column("id", SharedType.Int32), Column("up", SharedType.Int32));
            Assert.Equal(20_000, (await CopyAsync(new FakeTransferSource(itself, [.. Enumerable.Range(1, 20_000).Select(i => new[] { $"{i}", $"{20_001 - i}" })]), Spec("itself", TableCopyMode.Append))).Completed.RowsCopied);
        }

        [Fact]
        public async Task Triggers_run_and_rules_and_row_security_are_said()
        {
            await RunAsync("""
                create table target (id int); create table log (id int);
                create function tenfold() returns trigger language plpgsql as 'begin new.id := new.id * 10; return new; end';
                create function refuse() returns trigger language plpgsql as 'begin raise exception ''refused''; end';
                create trigger t before insert on target for each row execute function tenfold();
                create rule r as on insert to target do also insert into log values (new.id);
                """);

            Assert.Equal(["The target has triggers. Those for new rows run, and may change or remove the copied rows or add others.", "The target has rules for INSERT. PostgreSQL doesn't apply them to copied rows."], (await ReviewAsync(OneNumber, Append)).Notes());
            Assert.Equal(2, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"], ["2"]]), Append)).Completed.RowsCopied);
            Assert.Equal(["10", "20"], await RowsAsync("select id from target order by id"));
            Assert.Equal("0", await ScalarAsync("select count(*) from log"));

            await RunAsync("create trigger u after insert on target for each statement execute function refuse()");
            Assert.Equal("P0001", (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Append)).ServerError);

            await RunAsync("alter table log enable row level security, force row level security");
            var log = Spec("log", TableCopyMode.Append);
            Assert.Equal("The target's row-level security applies to you, and PostgreSQL's COPY, which writes the rows, doesn't work with it.", (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), log)).Refusal);
        }

        // ---- A database that isn't in UTF-8 ----

        [Fact]
        public async Task A_database_with_another_encoding()
        {
            var latin = _database + "_latin1";
            await MakeDatabaseAsync(latin, "LATIN1");
            var table = Table(Column("é", SharedType.Text(5)), Column("ł", SharedType.Json));

            var review = await ReviewAsync(table, Spec("t"), latin);
            Assert.Equal("Column ł: The column name has a character that the database's encoding lacks (LATIN1).", review.Blocker);
            Assert.EndsWith(", or if a text has a character that the database's encoding lacks (LATIN1)", review.Columns[0].StopsIf);
            Assert.Equal("The table name has a character that the database's encoding lacks (LATIN1).", (await ReviewAsync(table, Spec("ł"), latin)).Blocker);

            var texts = Table(Column("é", SharedType.Text(5)));
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(texts, [["ééééé"]]), Spec("t"), database: latin)).Completed.RowsCopied);
            Assert.Equal(["ééééé|5"], await RowsAsync(latin, "select é, octet_length(é) from t"));
            // Refused by the server, which says where.
            var refused = await CopyAsync(new FakeTransferSource(texts, [["a"], ["ł"]]), Spec("t", TableCopyMode.Append), database: latin);
            Assert.Equal(PostgresErrorCodes.UntranslatableCharacter, refused.ServerError);
            Assert.StartsWith("COPY t, line 2", ((PostgresException)refused.Error!).Where);
        }

        [Fact]
        public async Task A_database_without_an_encoding_counts_bytes()
        {
            var ascii = _database + "_ascii";
            await MakeDatabaseAsync(ascii, "SQL_ASCII");
            var table = Table(Column("v", SharedType.Text(5)));

            Assert.Equal("a text takes more than 5 bytes, or if a text has the character U+0000, which PostgreSQL can't store", (await ReviewAsync(table, Spec("t"), ascii)).Columns[0].StopsIf);
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(table, [["éé "]]), Spec("t"), database: ascii)).Completed.RowsCopied);
            Assert.Equal(["C3A9C3A920"], await RowsAsync(ascii, "select upper(encode(v::bytea, 'hex')) from t"));
            Assert.Equal("Row 1, column v: it has 6 bytes, more than character varying(5) has room for. The value is \"éé  \".", (await CopyAsync(new FakeTransferSource(table, [["éé  "]]), Spec("t", TableCopyMode.Append), database: ascii)).Refusal);
        }

        // ---- While it runs ----

        // The login ends an idle transaction after 0.7 seconds. A COPY that waits for its rows isn't idle.
        [Fact]
        public async Task A_slow_source_and_the_progress()
        {
            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(4, i => Task.Delay(500))), Spec("made"));

            Assert.Equal(4, outcome.Completed.RowsCopied);
            Assert.Equal([1L, 2, 3, 4, 4], outcome.Progress);
        }

        [Fact]
        public async Task An_error_of_the_source_is_passed_on_as_it_is()
        {
            foreach (var error in new Exception[] { new InvalidScriptException("The connection to the source server broke during the copy."), new InvalidOperationException("Something else."), new TransferValueException(OneNumber, OneNumber.Columns, ["x"], 7000, 0, "it isn't a whole number") })
            {
                Assert.Same(error, (await CopyAsync(new FakeTransferSource(OneNumber, NumbersAsync(100_000, i => i == 70_000 ? throw error : Task.CompletedTask)), Spec("made"))).Error);
            }
        }

        [Fact]
        public async Task An_error_of_the_caller_ends_the_copy()
        {
            await using var client = await ConnectAsync();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(int.MaxValue));

            Assert.Equal("gone", (await Assert.ThrowsAsync<IOException>(() => client.TransferWriter.Write(source, Spec("made"), _ => Task.CompletedTask, _ => throw new IOException("gone")))).Message);
            Assert.Equal("early", (await Assert.ThrowsAsync<IOException>(() => client.TransferWriter.Write(new FakeTransferSource(OneNumber, [["1"]]), Spec("made"), _ => throw new IOException("early"), _ => Task.CompletedTask))).Message);

            Assert.False(source.IsReading);
            Assert.Null(await TargetAsync(Spec("made")));
        }

        [Fact]
        public async Task Stop_while_the_source_is_read()
        {
            using var stop = new CancellationTokenSource();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(int.MaxValue, async i =>
            {
                if (i == 120_000)
                {
                    await stop.CancelAsync();
                    // Stop is passed on by another thread.
                    await Task.Delay(200);
                }
            }));

            Assert.IsAssignableFrom<OperationCanceledException>((await CopyAsync(source, Spec("made"), stop.Token)).Error);
            Assert.InRange(source.Given, 119_999, 120_000);
        }

        [Fact]
        public async Task Stop_while_the_target_is_locked()
        {
            await RunAsync("create table target (id int)");
            await using var other = await RootAsync(_database);
            await using var transaction = await other.BeginTransactionAsync();
            await new NpgsqlCommand("lock table target in share mode", other, transaction).ExecuteNonQueryAsync();
            using var stop = new CancellationTokenSource(1500);
            var source = new FakeTransferSource(OneNumber, [["1"], ["2"]]);
            await using var client = await ConnectAsync();
            var clock = Stopwatch.StartNew();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferWriter.Write(source, Append, _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token));

            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.4), TimeSpan.FromSeconds(10));
            Assert.Null(source.Asked);
            await transaction.RollbackAsync();
            Assert.Equal("", await TargetAsync(Append));
        }

        // Another session changes the target after the review, and commits while the copy waits: what counts is the table as it is then.
        [Fact]
        public async Task A_target_that_changes_before_the_copy_is_looked_at_again_and_then_kept()
        {
            await RunAsync("create table target (v varchar(10))");
            var table = Table(Column("v", SharedType.Text()));
            await using var other = await RootAsync(_database);
            await using var transaction = await other.BeginTransactionAsync();
            await new NpgsqlCommand("alter table target alter v type varchar(2)", other, transaction).ExecuteNonQueryAsync();

            // Not CopyAsync, whose look at the table would wait too.
            await using var client = await ConnectAsync();
            var copy = client.TransferWriter.Write(new FakeTransferSource(table, [["ab "]]), Append, _ => Task.CompletedTask, _ => Task.CompletedTask);
            await Task.Delay(1000);
            Assert.False(copy.IsCompleted);
            await transaction.CommitAsync();
            Assert.Equal("Row 1, column v: it has 3 characters, more than character varying(2) has room for.", (await Assert.ThrowsAsync<TransferValueException>(() => copy)).Message);
            Assert.Equal("", await TargetAsync(Append));

            await client.TransferWriter.Write(new FakeTransferSource(table, [["ab"]]), Append, async _ =>
                Assert.Equal(PostgresErrorCodes.LockNotAvailable, (await Assert.ThrowsAsync<PostgresException>(() => RunAsync("set lock_timeout = '300ms'; alter table target alter v type varchar(1)"))).SqlState),
                _ => Task.CompletedTask);
        }

        // Where the server doesn't read what is sent, or works on after the last row: only a cancel at the server ends it soon.
        [Theory]
        [InlineData("before insert on target for each row", 5000, 100_000)]
        [InlineData("before insert on target for each row", 10, 3)]
        [InlineData("after insert on target for each statement", 10, 3)]
        public async Task Stop_while_the_server_is_busy_with_the_rows(string trigger, int length, int count)
        {
            await RunAsync("create table target (v text); create function slow() returns trigger language plpgsql as 'begin perform pg_sleep(30); return new; end';"
                + $"create trigger s {trigger} execute function slow()");
            using var stop = new CancellationTokenSource(1500);
            var clock = Stopwatch.StartNew();
            var source = new FakeTransferSource(Table(Column("v", SharedType.Text())), Enumerable.Range(0, count).Select(i => new string?[] { new('x', length) }).ToAsyncEnumerable());

            // CopyAsync finds no session that is still busy.
            Assert.IsAssignableFrom<OperationCanceledException>((await CopyAsync(source, Append, stop.Token)).Error);

            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.4), TimeSpan.FromSeconds(10));
        }

        // A value that is refused while the server is still busy with the rows before it.
        [Fact]
        public async Task An_error_while_the_server_is_busy_with_the_rows()
        {
            await RunAsync("create table target (v varchar(5000)); create function slow() returns trigger language plpgsql as 'begin perform pg_sleep(30); return new; end';"
                + "create trigger s before insert on target for each row execute function slow()");
            var clock = Stopwatch.StartNew();
            var rows = Enumerable.Range(1, 100).Select(i => new string?[] { new('x', i == 100 ? 5001 : 5000) }).ToArray();

            Assert.IsType<TransferValueException>((await CopyAsync(new FakeTransferSource(Table(Column("v", SharedType.Text())), rows), Append)).Error);

            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        }

        // The same when the server can't be told to stop: the login may have one connection only. The connection is broken off then,
        // and the user still reads what was wrong with the value.
        [Fact]
        public async Task An_error_says_what_it_is_also_when_the_connection_has_to_be_broken_off()
        {
            await RunAsync("create table target (v varchar(5000)); create function slow() returns trigger language plpgsql as 'begin perform pg_sleep(30); return new; end';"
                + "create trigger s before insert on target for each row execute function slow()");
            await RunAsync("postgres", $"alter role {_user} connection limit 1");
            await using var client = await ConnectAsync();
            var rows = Enumerable.Range(1, 100).Select(i => new string?[] { new('x', i == 100 ? 5001 : 5000) }).ToArray();

            var error = await Assert.ThrowsAsync<TransferValueException>(() => client.TransferWriter.Write(new FakeTransferSource(Table(Column("v", SharedType.Text())), rows), Append, _ => Task.CompletedTask, _ => Task.CompletedTask).WaitAsync(TooLong));

            Assert.Equal("Row 100, column v: it has 5001 characters, more than character varying(5000) has room for.", error.Message);
        }

        // The second connection takes longer than the copy waits for it. When its cancel comes, the copy is over, and its connection
        // is used by somebody else: here by another copy.
        [Fact]
        public async Task A_cancel_that_comes_late_stops_nobody_else()
        {
            await RunAsync("create table target (v text); create function slow() returns trigger language plpgsql as 'begin perform pg_sleep(4); return null; end';"
                + "create trigger s after insert on target for each statement execute function slow()");
            var table = Table(Column("v", SharedType.Text()));
            await using var proxy = new TcpProxy(_fixture.PgHost, _fixture.PgPort);
            await using (var client = await ConnectAsync(port: proxy.Port))
            {
                proxy.WaitBeforeConnecting = TimeSpan.FromSeconds(5);
                using var stop = new CancellationTokenSource(1000);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferWriter.Write(new FakeTransferSource(table, [["stopped"]]), Append, _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token));
            }

            // From the pool, so it runs at once: from about 4 to 8 seconds, and the cancel comes at 6.
            await using var other = await ConnectAsync(port: proxy.Port);
            await other.TransferWriter.Write(new FakeTransferSource(table, [["kept"]]), Append, _ => Task.CompletedTask, _ => Task.CompletedTask).WaitAsync(TooLong);

            Assert.Equal("(kept)", await TargetAsync(Append));
        }

        // Who may write only some columns can't lock the table, so the start of the COPY waits. Npgsql breaks the connection there.
        [Fact]
        public async Task Stop_while_the_start_of_the_COPY_waits_is_only_a_stop()
        {
            await RunAsync(_database, $"create table target (id int, v int); grant insert (id) on target to {_user}");
            await using var other = await RootAsync(_database);
            await using var transaction = await other.BeginTransactionAsync();
            await new NpgsqlCommand("lock table target in share mode", other, transaction).ExecuteNonQueryAsync();
            using var stop = new CancellationTokenSource(1500);
            await using var client = await ConnectAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferWriter.Write(new FakeTransferSource(OneNumber, [["1"]]), Append, _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token).WaitAsync(TooLong));

            await transaction.RollbackAsync();
            Assert.Equal("", await TargetAsync(Append));
        }

        // An event trigger makes the key's ALTER TABLE slow.
        [Fact]
        public async Task Stop_while_the_key_is_made()
        {
            await RunAsync(_database, "create function slow() returns event_trigger language plpgsql as 'begin perform pg_sleep(30); end'; create event trigger s on ddl_command_end when tag in ('ALTER TABLE') execute function slow()");
            using var stop = new CancellationTokenSource(1500);
            var clock = Stopwatch.StartNew();

            Assert.IsAssignableFrom<OperationCanceledException>((await CopyAsync(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1)), [["1"]]), Spec("made"), stop.Token)).Error);

            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.4), TimeSpan.FromSeconds(10));
        }

        // A commit can't be taken back: a Stop that comes too late is no error.
        [Fact]
        public async Task Stop_while_the_rows_are_saved_is_too_late()
        {
            await RunAsync("create table target (id int); create function slow() returns trigger language plpgsql as 'begin perform pg_sleep(3); return new; end';"
                + "create constraint trigger s after insert on target deferrable initially deferred for each row execute function slow()");
            using var stop = new CancellationTokenSource(1500);

            var outcome = await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Append, stop.Token);

            Assert.True(stop.IsCancellationRequested);
            Assert.Equal(1, outcome.Completed.RowsCopied);
            Assert.Equal("(1)", await TargetAsync(Append));
        }

        // The server is there and says nothing: the user's Stop must not wait for it, and the source must be free.
        [Theory]
        [InlineData(0, 3)]
        [InlineData(1, 100_000)]
        [InlineData(50_000, 1_000_000)]
        [InlineData(3, 3)]
        public async Task Stop_while_the_server_does_not_answer(int stallAt, int count)
        {
            await using var proxy = new TcpProxy(_fixture.PgHost, _fixture.PgPort);
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();
            var source = new FakeTransferSource(OneNumber, NumbersAsync(count, i =>
            {
                if (i == stallAt)
                {
                    proxy.Stall();
                    clock.Start();
                    stop.CancelAfter(1000);
                }
                return Task.CompletedTask;
            }));
            var client = await ConnectAsync(port: proxy.Port);
            if (stallAt == 0)
            {
                // Before the first command.
                proxy.Stall();
                clock.Start();
                stop.CancelAfter(1000);
            }

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TransferWriter.Write(source, Spec("made"), _ => Task.CompletedTask, _ => Task.CompletedTask, stop.Token).WaitAsync(TooLong));
            Assert.False(source.IsReading);
            await client.DisposeAsync();

            // The stop's timer may be a few milliseconds early.
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(15));
        }

        [Fact]
        public async Task A_connection_that_the_server_ends_says_which_one()
        {
            var source = new FakeTransferSource(OneNumber, NumbersAsync(3_000_000, async i =>
            {
                if (i == 100_000)
                {
                    await RunAsync(_database, $"select pg_terminate_backend(pid) from pg_stat_activity where usename = '{_user}' and query like 'copy %'");
                }
            }));

            var refusal = (await CopyAsync(source, Spec("made"))).Refusal;
            Assert.StartsWith("The connection to the target server broke during the copy. ", refusal);
            // The first error, and not one from the clean-up after it.
            Assert.DoesNotContain("Object reference", refusal);
        }

        [Fact]
        public async Task Without_the_right_to_write_nothing_happens()
        {
            await RunAsync(_database, "create schema closed; create table closed.target (id int, v int); create table closed.numbered (id serial, v int); create table neighbours (id int);"
                + $"grant usage on schema closed to {_user}; grant insert (id) on closed.target to {_user}; grant insert on closed.numbered to {_user}; revoke create on database {_database} from {_user}; alter schema public owner to postgres; revoke create on schema public from public, {_user}");

            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("made"))).ServerError);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("neighbours", TableCopyMode.Append))).ServerError);
            // A right for one column is enough for a COPY of that column.
            Assert.Equal(1, (await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("target", TableCopyMode.Append, "closed"))).Completed.RowsCopied);
            var numbered = await CopyAsync(new FakeTransferSource(OneNumber, [["1"]]), Spec("numbered", TableCopyMode.Append, "closed"));
            Assert.Equal("Column id: The target numbers this column, and the copy can't move its next number past the copied ones: new rows can get a number that is taken.", numbered.Completed.Notes[0]);
        }

        [Theory]
        [InlineData(TableCopyMode.Create, false)]
        [InlineData(TableCopyMode.Create, true)]
        [InlineData(TableCopyMode.Append, false)]
        [InlineData(TableCopyMode.Append, true)]
        public async Task A_connection_that_breaks_at_any_moment_leaves_all_rows_or_none_and_the_answer_is_true(TableCopyMode mode, bool deliver)
        {
            var (unknown, failed) = (0, 0);
            var spec = Spec("broken", mode);
            for (var (moment, tries) = (1, 0); tries < 100; moment++, tries++)
            {
                await RunAsync($"drop table if exists broken; {(mode == TableCopyMode.Append ? "create table broken (id int)" : "")}");
                await using var proxy = new TcpProxy(_fixture.PgHost, _fixture.PgPort);
                await using var client = await ConnectAsync(port: proxy.Port);
                proxy.Arm(moment, deliver);

                var error = await Record.ExceptionAsync(() => client.TransferWriter.Write(new FakeTransferSource(Table(Column("id", SharedType.Int32, key: 1, numbered: true)), NumbersAsync(100)), spec, _ => Task.CompletedTask, _ => Task.CompletedTask));

                var rows = await TargetAsync(spec);
                var nothing = mode == TableCopyMode.Create ? null : "";
                if (!proxy.HasBroken)
                {
                    Assert.Null(error);
                    if (unknown > 0)
                    {
                        break;
                    }
                    // The number of pieces differs by one or two between copies, so the commit may have been missed.
                    moment -= 4;
                }
                else if (error is ChangesKeptException)
                {
                    unknown++;
                    Assert.Equal($"The connection to the target server broke while the copy was being saved, so it isn't known whether it was. Look at public.broken in {_database}: "
                        + (mode == TableCopyMode.Create ? "if the table is there, it is complete." : "either all 100 rows were added, or none."), error.Message);
                    // The COMMIT arrived, but the server may still be at it, and a count in PostgreSQL waits for nobody.
                    for (var waited = 0; deliver && waited < 50 && rows?.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length != 100; waited++)
                    {
                        await Task.Delay(200);
                        rows = await TargetAsync(spec);
                    }
                    Assert.Equal(deliver ? 100 : 0, rows?.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length ?? 0);
                }
                else if (error is null)
                {
                    // The last goodbye broke.
                    Assert.Equal(100, rows?.Split('\n').Length);
                }
                else
                {
                    failed++;
                    Assert.StartsWith("The connection to the target server broke during the copy. ", Assert.IsType<InvalidScriptException>(error).Message);
                    Assert.DoesNotContain("Object reference", error.Message);
                    Assert.Equal(nothing, rows);
                }
            }
            Assert.True(unknown > 0 && failed > 5, $"{unknown} unknown, {failed} failed");
        }
    }
}
