using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;

namespace MDBNavigator.API.Tests
{
    // SQL Server's table copy, directly against the fixture's SQL Server (the way through the API is in
    // SqlServerTableCopyApiTests). Each test makes its own two databases, the target with another collation, and drops them.
    // Every copy goes through CopyAsync below, which compares both whole databases before and after it, value by value and
    // through a connection of its own: nothing but the target table may ever differ.
    [Collection(SqlServerCollection.Name)]
    public sealed class SqlServerTableCopyTests : IAsyncLifetime
    {
        private readonly SqlServerAppFixture _fixture;
        private readonly string _source = $"copy_source_{Guid.NewGuid():N}";
        private readonly string _target = $"copy_target_{Guid.NewGuid():N}";

        public SqlServerTableCopyTests(SqlServerAppFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            // The provider's class sets SqlClient up for this process (SqlServerClient.ManagedNetworkingSwitch), and that has
            // to happen before the process's first SqlConnection.
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(SqlServerClient).TypeHandle);
            await RunAsync("master", $"CREATE DATABASE {_source} COLLATE SQL_Latin1_General_CP1_CI_AS;\nGO\nCREATE DATABASE {_target} COLLATE Polish_CS_AS;"
                + $"\nGO\nALTER DATABASE {_source} SET ALLOW_SNAPSHOT_ISOLATION ON;\nGO\nALTER DATABASE {_target} SET RECOVERY SIMPLE;");
            // Something beside the copied tables that must not change either.
            await RunAsync(_target, "CREATE TABLE dbo.neighbour (id int PRIMARY KEY, v nvarchar(10)); INSERT dbo.neighbour VALUES (1, N'a'), (2, NULL);");
        }

        public Task DisposeAsync()
        {
            // Waits a moment for the copies' connections to end: ending them by SINGLE_USER takes SQL Server up to ten seconds.
            SqlConnection.ClearAllPools();
            return RunAsync("master", string.Join("\nGO\n", new[] { _source, _target }.Select(database => $"""
                DECLARE @i int = 0;
                WHILE @i < 50 AND EXISTS (SELECT 1 FROM sys.dm_exec_sessions WHERE database_id = DB_ID('{database}')) BEGIN SET @i += 1; WAITFOR DELAY '00:00:00.05'; END;
                ALTER DATABASE {database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {database};
                """)));
        }

        // ---- Helpers ----

        private SqlConnection Connection(string database) => new(new SqlConnectionStringBuilder
        {
            DataSource = $"tcp:{_fixture.Host},{_fixture.Port}", UserID = SqlServerAppFixture.SaUser, Password = SqlServerAppFixture.SaPassword,
            InitialCatalog = database, TrustServerCertificate = true, ApplicationName = "MDBNavigator tests"
        }.ConnectionString);

        private async Task RunAsync(string database, string sql)
        {
            await using var connection = Connection(database);
            await connection.OpenAsync();
            foreach (var batch in sql.Replace("\r\n", "\n").Split("\nGO\n").Where(batch => batch.Trim() != ""))
            {
                await using var command = new SqlCommand(batch, connection) { CommandTimeout = 300 };
                await command.ExecuteNonQueryAsync();
            }
        }

        // The rows, each as one text; NULL as "<null>".
        private async Task<List<string>> RowsAsync(string database, string sql)
        {
            await using var connection = Connection(database);
            await connection.OpenAsync();
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = 300 };
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "<null>" : reader.GetValue(i) is bool bit ? bit ? "1" : "0"
                    : reader.GetValue(i) is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
            }
            return rows;
        }

        private async Task<string> ScalarAsync(string database, string sql) => (await RowsAsync(database, sql)).Single();

        // Every value of a table as SQL Server's own bytes, so nothing that only looks the same counts as the same. Sorted, as
        // a table has no order. Without the columns that a copy can't keep.
        private async Task<List<string>> ContentAsync(string database, string table)
        {
            var columns = (await RowsAsync(database, $"""
                SELECT CASE WHEN TYPE_NAME(c.system_type_id) = 'xml' THEN 'CONVERT(varbinary(max), CONVERT(nvarchar(max), ' + QUOTENAME(c.name) + ', 1))'
                            WHEN TYPE_NAME(c.system_type_id) = 'text' THEN 'CONVERT(varbinary(max), CONVERT(varchar(max), ' + QUOTENAME(c.name) + '))'
                            WHEN TYPE_NAME(c.system_type_id) = 'ntext' THEN 'CONVERT(varbinary(max), CONVERT(nvarchar(max), ' + QUOTENAME(c.name) + '))'
                            WHEN TYPE_NAME(c.system_type_id) = 'sql_variant' THEN 'CONVERT(nvarchar(4000), ' + QUOTENAME(c.name) + ', 126)'
                            ELSE 'CONVERT(varbinary(max), ' + QUOTENAME(c.name) + ')' END
                FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'{table.Replace("'", "''")}') AND c.system_type_id <> 189 AND c.is_column_set = 0 AND c.graph_type IS NULL AND c.encryption_type IS NULL ORDER BY c.column_id
                """));
            // No such table: no columns.
            return columns.Count == 0 ? [] : [.. (await RowsAsync(database, $"SELECT {string.Join(", ", columns)} FROM {table}")).Order(StringComparer.Ordinal)];
        }

        // A whole database as text: every table's rows, and its objects with their last change. Without one table.
        private async Task<string> StateAsync(string database, string? except = null)
        {
            var text = new StringBuilder();
            foreach (var table in await RowsAsync(database, "SELECT QUOTENAME(s.name) + '.' + QUOTENAME(t.name) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id ORDER BY t.object_id"))
            {
                if (table != except)
                {
                    text.AppendLine(table).AppendJoin('\n', await ContentAsync(database, table)).AppendLine();
                }
            }
            var other = except is null ? "" : $"AND o.object_id <> ISNULL(OBJECT_ID(N'{except.Replace("'", "''")}'), 0) AND o.parent_object_id <> ISNULL(OBJECT_ID(N'{except.Replace("'", "''")}'), -1)";
            text.AppendJoin('\n', await RowsAsync(database, $"SELECT o.name, o.type, CONVERT(varchar(30), o.modify_date, 126) FROM sys.objects o WHERE o.is_ms_shipped = 0 {other} ORDER BY o.object_id"));
            text.AppendJoin('\n', await RowsAsync(database, $"SELECT OBJECT_NAME(object_id), name, CONVERT(nvarchar(50), last_value) FROM sys.identity_columns o WHERE OBJECTPROPERTY(object_id, 'IsMSShipped') = 0 {other.Replace("o.parent_object_id", "o.object_id")} ORDER BY object_id"));
            return text.ToString();
        }

        private sealed record Place(string Database, string Table, string Schema = "dbo", string? User = null, string? Password = null, int? Port = null)
        {
            public string Name => $"[{Schema.Replace("]", "]]")}].[{Table.Replace("]", "]]")}]";
        }

        private Place From(string table, string schema = "dbo") => new(_source, table, schema);
        private Place To(string table, string schema = "dbo") => new(_target, table, schema);

        private async Task<IDatabaseClient> ConnectAsync(Place place)
            => await new SqlServerProvider().ConnectAsync(new ConnectionSettings
            {
                ServerType = ServerType.MSSQLServer, ServerName = _fixture.Host, Port = place.Port ?? _fixture.Port,
                UserName = place.User ?? SqlServerAppFixture.SaUser, Password = place.Password ?? SqlServerAppFixture.SaPassword, DatabaseName = place.Database
            }, [IPAddress.Loopback], place.Database);

        private sealed record Outcome(TableCopyResult? Result, Exception? Error, IReadOnlyList<long> Progress, TableCopyStarted? Started)
        {
            public TableCopyResult Completed => Result ?? throw new Xunit.Sdk.XunitException($"The copy failed: {Error}");
            public string Refusal => Error is InvalidScriptException or SqlException or DatabaseObjectNotFoundException ? Error.Message
                : throw new Xunit.Sdk.XunitException($"Not the expected kind of outcome: {Error?.ToString() ?? "completed"}");
        }

        private async Task<Outcome> CopyAsync(Place from, Place to, TableCopyMode mode = TableCopyMode.Create, Func<Task>? onStarted = null,
            CancellationToken ct = default, Action<TcpProxy>? arm = null, TcpProxy? proxy = null)
        {
            var sourceBefore = await StateAsync(from.Database, from.Database == to.Database ? to.Name : null);
            var targetBefore = await StateAsync(to.Database, to.Name);
            var rowsBefore = mode == TableCopyMode.Append ? await ContentAsync(to.Database, to.Name) : [];

            var progress = new ConcurrentQueue<long>();
            TableCopyStarted? startedWith = null;
            Outcome outcome;
            await using (var target = await ConnectAsync(to))
            await using (var source = await ConnectAsync(from))
            {
                if (proxy is not null)
                {
                    arm!(proxy);
                }
                try
                {
                    var result = await target.TableCopy.CopyFrom(source,
                        new TableCopySpec { SourceSchema = from.Schema, SourceTable = from.Table, TargetSchema = to.Schema, TargetTable = to.Table, Mode = mode },
                        async started =>
                        {
                            startedWith = started;
                            await (onStarted?.Invoke() ?? Task.CompletedTask);
                        },
                        rows =>
                        {
                            progress.Enqueue(rows);
                            return Task.CompletedTask;
                        }, ct);
                    outcome = new Outcome(result, null, [.. progress], startedWith);
                }
                catch (Exception ex)
                {
                    outcome = new Outcome(null, ex, [.. progress], startedWith);
                }
            }

            Assert.Equal(sourceBefore, await StateAsync(from.Database, from.Database == to.Database ? to.Name : null));
            Assert.Equal(targetBefore, await StateAsync(to.Database, to.Name));
            if (outcome.Error is not null and not ChangesKeptException)
            {
                // Whatever went wrong: nothing was written, and no table was made.
                if (mode == TableCopyMode.Append)
                {
                    Assert.Equal(rowsBefore, await ContentAsync(to.Database, to.Name));
                }
                else if (!outcome.Error.Message.Contains("already exists"))
                {
                    Assert.Equal("<null>", await ScalarAsync(to.Database, $"SELECT OBJECT_ID(N'{to.Name.Replace("'", "''")}')"));
                }
            }
            return outcome;
        }

        // Which row and which value differ: Assert.Equal shows only the beginning of two long lists.
        private static void AssertSame(List<string> expected, List<string> actual)
        {
            Assert.Equal(expected.Count, actual.Count);
            foreach (var (left, right) in expected.Zip(actual))
            {
                foreach (var ((a, b), column) in left.Split('|').Zip(right.Split('|')).Select((pair, i) => (pair, i)))
                {
                    Assert.True(a == b, $"Value {column} of the row {left[..Math.Min(40, left.Length)]}… differs: {a[..Math.Min(200, a.Length)]} became {b[..Math.Min(200, b.Length)]}");
                }
            }
        }

        // A copy into a new table that must have every row and value of the source.
        private async Task<TableCopyResult> CreateAsync(Place from, Place to)
        {
            var result = (await CopyAsync(from, to)).Completed;
            var expected = await ContentAsync(from.Database, from.Name);
            AssertSame(expected, await ContentAsync(to.Database, to.Name));
            Assert.Equal(expected.Count, result.RowsCopied);
            return result;
        }

        // ---- A new table ----

        // Two rows with the extremes of every type, one with the empty values, one with only NULLs.
        private const string AllTypes = """
            CREATE TYPE dbo.phone FROM nvarchar(25) NOT NULL;
            GO
            CREATE TABLE dbo.types (
                id bigint IDENTITY(-5, 3) NOT NULL PRIMARY KEY,
                c1 bit, c2 tinyint, c3 smallint, c4 int, c5 bigint, c6 decimal(38, 0), c7 numeric(38, 38), c8 decimal(19, 4), c9 money, c10 smallmoney, c11 float, c12 real,
                d1 date, d2 time, d3 time(0), d4 datetime, d5 datetime2, d6 datetime2(3), d7 smalldatetime, d8 datetimeoffset, d9 datetimeoffset(2),
                s1 char(10), s2 varchar(8000), s3 varchar(max), s4 nchar(7), s5 nvarchar(4000), s6 nvarchar(max), s7 text, s8 ntext, s9 sysname NULL,
                s10 varchar(20) COLLATE Greek_CI_AS, s11 varchar(20) COLLATE Cyrillic_General_CI_AS, s12 varchar(40) COLLATE Latin1_General_100_CI_AS_SC_UTF8, s13 nvarchar(10) COLLATE Japanese_CI_AS,
                b1 binary(5), b2 varbinary(8000), b3 varbinary(max), b4 image,
                u1 uniqueidentifier ROWGUIDCOL, x1 xml, v1 sql_variant, h1 hierarchyid, g1 geometry, g2 geography, p1 dbo.phone NULL);
            GO
            SET QUOTED_IDENTIFIER ON;
            INSERT dbo.types VALUES
                (1, 255, 32767, 2147483647, 9223372036854775807, 99999999999999999999999999999999999999, 0.99999999999999999999999999999999999999, 123456789012345.6789, 922337203685477.5807, 214748.3647, 1.7976931348623157E308, 3.4028235E38,
                 '9999-12-31', '23:59:59.9999999', '23:59:59', '9999-12-31T23:59:59.997', '9999-12-31T23:59:59.9999999', '9999-12-31T23:59:59.999', '2079-06-06T23:59:00', '9999-12-31T23:59:59.9999999+00:00', '2024-01-02T03:04:05.67-13:45',
                 'a  b', 'tab' + CHAR(9) + CHAR(13) + CHAR(10) + CHAR(0) + 'end  ', REPLICATE(CONVERT(varchar(max), 'é€'), 50000), N'漢字 ', N'🙂 trailing  ', REPLICATE(CONVERT(nvarchar(max), N'漢🙂'), 50000), 'ÿ ', N'漢 ', N'sysname',
                 N'αβγ ', N'абв', N'漢字🙂é', N'日本 ', 0x0102030400, 0x00FF00, CONVERT(varbinary(max), REPLICATE(CONVERT(varchar(max), 'xyz'), 60000)), 0x0000,
                 '12345678-90AB-CDEF-1234-567890ABCDEF', N'<a b="1">x &amp; y&#x0D;<c/><![CDATA[<z>]]></a>', CONVERT(sql_variant, CONVERT(datetime2, '2024-01-02T03:04:05.678')), '/1/2.5/', geometry::STGeomFromText('POLYGON((0 0,3 0,3 3,0 0))', 4326), geography::Point(47.1, 8.2, 4326), N'+1'),
                (0, 0, -32768, -2147483648, -9223372036854775808, -99999999999999999999999999999999999999, -0.00000000000000000000000000000000000001, -0.0001, -922337203685477.5808, -214748.3648, 2.2250738585072014E-308, -1.1754944E-38,
                 '0001-01-01', '00:00', '00:00:01', '1753-01-01', '0001-01-01', '0001-01-01T00:00:00.001', '1900-01-01', '0001-01-01T00:00:00+00:00', '2024-01-02T03:04:05.01+14:00',
                 '', ' ', '  ', N'', N' ', N'  ', ' ', N' ', N' ', N' ', N' ', N' ', N' ', 0x, 0x00, 0x00, 0x00, NEWID(), N'text only', CONVERT(sql_variant, N'漢 '), '/', geometry::STGeomFromText('POINT EMPTY', 0), geography::STGeomFromText('LINESTRING(1 2, 3 4)', 4326), N' '),
                (0, 1, 1, 1, 1, 1, 0.1, 1, 1, 1, 0.1, 0.1, '2024-02-29', '12:00', '12:00', '2024-02-29', '2024-02-29', '2024-02-29', '2024-02-29', '2024-02-29', '2024-02-29',
                 '', '', '', N'', N'', N'', '', N'', N'', '', '', '', N'', 0x, 0x, 0x, 0x, NULL, N'', CONVERT(sql_variant, CONVERT(decimal(5, 2), 1.5)), NULL, NULL, NULL, N''),
                (NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
                 NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
            """;

        [Fact]
        public async Task Every_type_arrives_bit_for_bit_in_a_database_with_another_collation()
        {
            await RunAsync(_source, AllTypes);

            var result = await CreateAsync(From("types"), To("types"));

            Assert.Equal(4, result.RowsCopied);
            Assert.Empty(result.SkippedColumns);
            Assert.Equal(2, result.Notes.Count);
            Assert.Equal("Column [p1] has the type nvarchar(25): the target database has no type [dbo].[phone] like the source's.", result.Notes[0]);
            Assert.StartsWith("The values of the sql_variant column [v1] are the same", result.Notes[1]);

            // The columns are the source's too: type, size, NOT NULL, identity with its seed, ROWGUIDCOL, and the collation, which
            // isn't the target database's.
            const string columns = """
                SELECT c.name, TYPE_NAME(c.system_type_id), c.max_length, c.precision, c.scale, c.collation_name, c.is_nullable, c.is_identity, c.is_rowguidcol, CONVERT(nvarchar(50), i.seed_value), CONVERT(nvarchar(50), i.increment_value), CONVERT(nvarchar(50), i.last_value)
                FROM sys.columns c LEFT JOIN sys.identity_columns i ON i.object_id = c.object_id AND i.column_id = c.column_id WHERE c.object_id = OBJECT_ID('dbo.types') ORDER BY c.column_id
                """;
            Assert.Equal(await RowsAsync(_source, columns), await RowsAsync(_target, columns));
        }

        [Fact]
        public async Task A_new_table_gets_the_columns_rules_and_primary_key_and_the_notes_name_the_rest()
        {
            await RunAsync(_source, """
                CREATE TABLE dbo.parent (id int PRIMARY KEY);
                CREATE TABLE dbo.t (
                    a int NOT NULL, [b ]]"x'] int NOT NULL CONSTRAINT DF_named DEFAULT (7), c AS a * 2 PERSISTED NOT NULL, d nvarchar(20) NOT NULL DEFAULT (N'it''s'),
                    r rowversion, s int SPARSE NULL, cs xml COLUMN_SET FOR ALL_SPARSE_COLUMNS, m nvarchar(20) MASKED WITH (FUNCTION = 'partial(1,"x''x",1)'), p int REFERENCES dbo.parent (id),
                    CONSTRAINT PK_named PRIMARY KEY NONCLUSTERED ([b ]]"x'] DESC, a), CONSTRAINT UQ_d UNIQUE (d), CONSTRAINT CK_a CHECK (a > 0));
                CREATE INDEX IX_p ON dbo.t (p);
                INSERT dbo.parent VALUES (1);
                INSERT dbo.t (a, [b ]]"x'], d, s, m, p) VALUES (1, 2, N'x', 3, N'secret', 1), (2, 1, N'y', NULL, NULL, NULL);
                GO
                CREATE TRIGGER dbo.tr ON dbo.t AFTER INSERT AS RETURN;
                """);

            var result = await CreateAsync(From("t"), To("t"));

            Assert.Equal(string.Join('\n', [
                "The new table doesn't have these of the source's: unique constraints [UQ_d]; check constraints [CK_a]; foreign keys " + await ScalarAsync(_source, "SELECT QUOTENAME(name) FROM sys.foreign_keys") + "; indexes [IX_p]; triggers [tr].",
                "SQL Server gives the rowversion column [r] new values.",
                "The column set [cs] is not copied; the sparse columns it shows are."]), string.Join('\n', result.Notes));
            Assert.Equal(["a|<null>|0|0|<null>", "b ]\"x'|((7))|0|0|<null>", "c|<null>|1|0|<null>", "d|(N'it''s')|0|0|<null>", "r|<null>|0|0|<null>", "s|<null>|0|1|<null>", "m|<null>|0|0|partial(1, \"x''x\", 1)", "p|<null>|0|0|<null>"],
                await RowsAsync(_target, """
                    SELECT c.name, d.definition, c.is_computed, c.is_sparse, m.masking_function FROM sys.columns c LEFT JOIN sys.default_constraints d ON d.object_id = c.default_object_id
                    LEFT JOIN sys.masked_columns m ON m.object_id = c.object_id AND m.column_id = c.column_id WHERE c.object_id = OBJECT_ID('dbo.t') ORDER BY c.column_id
                    """));
            Assert.Equal(["NONCLUSTERED|b ]\"x'|1", "NONCLUSTERED|a|0"], await RowsAsync(_target, """
                SELECT i.type_desc, COL_NAME(i.object_id, ic.column_id), ic.is_descending_key FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                WHERE i.object_id = OBJECT_ID('dbo.t') AND i.is_primary_key = 1 ORDER BY ic.key_ordinal
                """));
        }

        [Fact]
        public async Task Names_with_brackets_quotes_dots_and_blanks()
        {
            const string schema = "My] \"schema's. 漢";
            const string table = "a.b]c 'd' [e] 🙂";
            foreach (var database in new[] { _source, _target })
            {
                await RunAsync(database, $"CREATE SCHEMA [{schema.Replace("]", "]]")}]");
            }
            await RunAsync(_source, $"CREATE TABLE [{schema.Replace("]", "]]")}].[{table.Replace("]", "]]")}] ([id.x] int PRIMARY KEY, [a]]b] int, [ c ] int, [select] int, [x'y\"z] int, [[] int);"
                + $"INSERT [{schema.Replace("]", "]]")}].[{table.Replace("]", "]]")}] VALUES (1, 2, 3, 4, 5, 6), (7, 8, 9, 10, 11, 12);");

            await CreateAsync(From(table, schema), To(table, schema));

            Assert.Equal(2, (await CopyAsync(From(table, schema), To(new string('漢', 128), schema))).Completed.RowsCopied);
            Assert.Contains("limit of 128 characters", (await CopyAsync(From(table, schema), To(new string('x', 129), schema))).Refusal);
            Assert.Contains("temporary table", (await CopyAsync(From(table, schema), To("#t"))).Refusal);
        }

        // In one database: the new table's catalog rows aren't committed while the source is read and checked again.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Within_one_database_with_the_types_that_belong_to_it(bool snapshot)
        {
            await RunAsync(_source, $"""
                ALTER DATABASE {_source} SET ALLOW_SNAPSHOT_ISOLATION {(snapshot ? "ON" : "OFF")};
                GO
                CREATE TYPE dbo.phone FROM nvarchar(25);
                GO
                CREATE XML SCHEMA COLLECTION dbo.xsc AS N'<xsd:schema xmlns:xsd="http://www.w3.org/2001/XMLSchema"><xsd:element name="root" type="xsd:string"/></xsd:schema>';
                GO
                CREATE TABLE dbo.t (id int PRIMARY KEY, p dbo.phone, x xml(dbo.xsc)); INSERT dbo.t VALUES (1, N'+1', N'<root>a</root>');
                CREATE TABLE dbo.t3 (id int PRIMARY KEY, x xml(dbo.xsc)); CREATE TABLE dbo.untyped (id int, x xml);
                """);

            var result = await CreateAsync(From("t"), From("t2"));
            Assert.Equal(1, (await CopyAsync(From("t"), From("t3"), TableCopyMode.Append)).Completed.RowsCopied);
            Assert.Contains("[x] xml into xml with the XML schema collection [dbo].[xsc], which can rewrite values", (await CopyAsync(From("untyped"), From("t3"), TableCopyMode.Append)).Refusal);

            Assert.Equal(snapshot ? 0 : 1, result.Notes.Count);
            Assert.Equal("phone|xsc", await ScalarAsync(_source, """
                SELECT TYPE_NAME((SELECT user_type_id FROM sys.columns WHERE object_id = OBJECT_ID('dbo.t2') AND name = 'p')),
                       (SELECT x.name FROM sys.columns c JOIN sys.xml_schema_collections x ON x.xml_collection_id = c.xml_collection_id WHERE c.object_id = OBJECT_ID('dbo.t2') AND c.name = 'x')
                """));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Append_matches_names_keeps_numbers_and_NULLs_and_leaves_the_rest_to_the_target()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (ID int PRIMARY KEY, [Näme] nvarchar(10), v int, other int); INSERT dbo.t VALUES (10, N'a ', NULL, 1), (12, NULL, 2, 2);");
            await RunAsync(_target, """
                CREATE TABLE dbo.t (id int IDENTITY(1, 1) PRIMARY KEY, [näme] nvarchar(20) DEFAULT (N'd'), v bigint DEFAULT (9), extra nvarchar(10) DEFAULT (N'e'), r rowversion, twice AS v * 2);
                INSERT dbo.t ([näme]) VALUES (N'old');
                """);

            var result = (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Completed;

            Assert.Equal(2, result.RowsCopied);
            Assert.Equal(["other"], result.SkippedColumns);
            Assert.Empty(result.Notes);
            Assert.Equal(["1|[old]|9|e|18", "10|[a ]|<null>|e|<null>", "12|<null>|2|e|4"],
                await RowsAsync(_target, "SELECT id, N'[' + [näme] + N']', v, extra, twice FROM dbo.t ORDER BY id"));
            // The identity goes on after the copied numbers.
            Assert.Equal("12", await ScalarAsync(_target, "SELECT IDENT_CURRENT('dbo.t')"));
        }

        // Without an identity to write, a login needs only INSERT and SELECT.
        [Fact]
        public async Task The_rights_a_copy_needs()
        {
            await RunAsync(_source, $"CREATE USER u FOR LOGIN {SqlServerAppFixture.LimitedUser}; CREATE TABLE dbo.t (id int PRIMARY KEY, v int, w int); INSERT dbo.t VALUES (1, 2, 3); CREATE TABLE dbo.t2 (v int); INSERT dbo.t2 VALUES (5); CREATE TABLE dbo.t3 (v int);"
                + " GRANT SELECT ON dbo.t TO u; GRANT SELECT ON dbo.t2 TO u; GRANT VIEW DEFINITION ON dbo.t3 TO u;");
            await RunAsync(_target, $"CREATE USER u FOR LOGIN {SqlServerAppFixture.LimitedUser}; CREATE TABLE dbo.t (id int IDENTITY PRIMARY KEY, v int); GRANT SELECT, INSERT ON dbo.t TO u; CREATE TABLE dbo.hidden (id int);");
            var reads = From("t") with { User = SqlServerAppFixture.LimitedUser, Password = SqlServerAppFixture.LimitedPassword };
            var writes = To("t") with { User = SqlServerAppFixture.LimitedUser, Password = SqlServerAppFixture.LimitedPassword };

            Assert.Equal(1, (await CopyAsync(reads with { Table = "t2" }, writes, TableCopyMode.Append)).Completed.RowsCopied);
            // Writing the identity's numbers needs ALTER on the table.
            Assert.Contains("dbo.t", (await CopyAsync(reads, writes, TableCopyMode.Append)).Refusal);
            Assert.Contains("CREATE TABLE permission denied", (await CopyAsync(reads, writes with { Table = "new" })).Refusal);
            Assert.Contains("was not found", (await CopyAsync(reads with { Table = "hidden" }, writes, TableCopyMode.Append)).Refusal);
            Assert.Contains("was not found", (await CopyAsync(reads, writes with { Table = "hidden" }, TableCopyMode.Append)).Refusal);
            Assert.Contains("SELECT permission was denied", (await CopyAsync(reads with { Table = "t3" }, To("new"))).Refusal);
            await RunAsync(_source, "DENY SELECT ON dbo.t (w) TO u");
            Assert.Contains("SELECT permission was denied on the column 'w'", (await CopyAsync(reads, To("new"))).Refusal);
            // Nobody can create over a table that the login can't see.
            Assert.Contains("hidden", (await CopyAsync(From("t"), To("hidden"))).Refusal);
        }

        [Fact]
        public async Task What_would_change_a_value_is_refused()
        {
            await RunAsync(_source, """
                CREATE TABLE dbo.t (id int PRIMARY KEY, amount decimal(10, 4), name nvarchar(10), made datetime2, code varchar(10) COLLATE Polish_CI_AS);
                INSERT dbo.t VALUES (1, 1.5, N'x', '2024-01-01', 'x');
                """);
            await RunAsync(_target, "CREATE TABLE dbo.t (id int PRIMARY KEY, amount decimal(10, 2), name varchar(10), made datetime, code varchar(10) COLLATE Greek_CI_AS); INSERT dbo.t (id) VALUES (0);");

            Assert.Equal("Some values could change on the way: [amount] decimal(10,4) into decimal(10,2); [name] nvarchar(10) into varchar(10); [made] datetime2(7) into datetime; "
                + "[code] varchar(10) (Polish_CI_AS) into varchar(10) (Greek_CI_AS). Change the target's columns, or copy into a new table.",
                (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Refusal);
        }

        // Every pair of types that is allowed, with values at both ends of the source's type: converted back to the source's type,
        // each is the same to the byte. A column's types: the source's, its values, the targets'.
        private static readonly (string Type, string Values, string Targets)[] Pairs =
        [
            ("bit", "1;0", "bit,tinyint,smallint,int,bigint"),
            ("tinyint", "0;255", "smallint,int,bigint,decimal(3),money,smallmoney,float,real"),
            ("smallint", "-32768;32767", "int,bigint,numeric(5),decimal(38,30),money,smallmoney,float,real"),
            ("int", "-2147483648;2147483647", "bigint,decimal(10),money,float"),
            ("int", "-5;214748", "smallmoney"),
            ("bigint", "-9223372036854775808;9223372036854775807", "decimal(19),numeric(38,19)"),
            ("bigint", "-922337203685477;922337203685477", "money"),
            ("bigint", "-32768;32767", "int,smallint"),
            ("decimal(38,4)", "-9999999999999999999999999999999999.9999;0.0001", "decimal(38,4),numeric(38,4)"),
            ("decimal(19,4)", "-922337203685477.5808;922337203685477.5807", "money,decimal(38,20)"),
            ("decimal(19,0)", "-9223372036854775808;9223372036854775807", "bigint,decimal(38,18)"),
            ("money", "-922337203685477.5808;922337203685477.5807", "decimal(19,4),decimal(38,10)"),
            ("smallmoney", "-214748.3648;214748.3647", "money,decimal(10,4)"),
            ("real", "-3.4028235E38;1.1754944E-38", "float"),
            ("date", "'0001-01-01';'9999-12-31'", "datetime2,datetime2(0)"),
            ("date", "'1753-01-01';'9999-12-31'", "datetime"),
            ("smalldatetime", "'1900-01-01';'2079-06-06T23:59:00'", "datetime,datetime2(0)"),
            ("datetime", "'1753-01-01';'9999-12-31T23:59:59.997'", "datetime2(3),datetime2"),
            ("time(3)", "'00:00';'23:59:59.999'", "time(3),time(7)"),
            ("datetime2(3)", "'0001-01-01';'9999-12-31T23:59:59.999'", "datetime2(4),datetime2"),
            ("datetimeoffset(3)", "'0001-01-01T00:00:00+00:00';'9999-12-31T09:59:59.999-14:00'", "datetimeoffset(5)"),
            ("varchar(10)", "'é€ ';''", "char(10),varchar(max),nvarchar(10),nchar(10),text,ntext,varchar(20) COLLATE Latin1_General_BIN2"),
            ("varchar(10) COLLATE Greek_CI_AS", "N'αβ ';''", "nvarchar(10) COLLATE Polish_CI_AS,nvarchar(max) COLLATE Japanese_CI_AS,ntext"),
            ("text", "'é ';''", "varchar(max),nvarchar(max)"),
            ("nvarchar(10)", "N'漢🙂 ';N''", "nchar(10),nvarchar(max),ntext,nvarchar(10) COLLATE Cyrillic_General_CI_AS"),
            ("ntext", "N'漢🙂 ';N''", "nvarchar(max) COLLATE Japanese_CI_AS"),
            ("binary(3)", "0x010200;0x", "binary(3),varbinary(3),varbinary(max),image"),
            ("varbinary(5)", "0x010200;0x", "varbinary(max),image"),
        ];

        [Fact]
        public async Task Values_survive_every_pair_of_types_that_is_allowed()
        {
            foreach (var ((type, values, targets), number) in Pairs.Select((pair, index) => (pair, index)))
            {
                var columns = System.Text.RegularExpressions.Regex.Split(targets, @",(?![\d)])");
                string List(Func<int, string> item) => string.Join(", ", columns.Select((_, i) => item(i)));
                // The text columns have the source database's code page where none is given.
                static string Collated(string t) => (t.Contains("char") || t.Contains("text")) && !t.Contains("COLLATE") ? t + " COLLATE SQL_Latin1_General_CP1_CI_AS" : t;
                var table = $"pair{number}";
                await RunAsync(_source, $"CREATE TABLE dbo.{table} (id int PRIMARY KEY, {List(i => $"c{i} {type}")});"
                    + string.Concat(values.Split(';').Select((value, row) => $" INSERT dbo.{table} VALUES ({row}, {List(_ => value)});")) + $" INSERT dbo.{table} (id) VALUES (9);");
                await RunAsync(_target, $"CREATE TABLE dbo.{table} (id int PRIMARY KEY, {List(i => $"c{i} {Collated(columns[i])}")});");

                var result = (await CopyAsync(From(table), To(table), TableCopyMode.Append)).Completed;

                Assert.Equal(values.Split(';').Length + 1, result.RowsCopied);
                string Back(int i, string of)
                {
                    var parts = Collated(type).Split(" COLLATE ");
                    var plain = parts[0].Replace("ntext", "nvarchar(max)").Replace("text", "varchar(max)");
                    if (parts.Length == 1)
                    {
                        return $"CONVERT({plain}, c{i})";
                    }
                    var text = of.StartsWith("ntext") ? $"CONVERT(nvarchar(max), c{i})" : of.StartsWith("text") ? $"CONVERT(varchar(max), c{i})" : $"c{i}";
                    var back = $"CONVERT({plain}, {text} COLLATE {parts[1]})";
                    // A fixed length adds its blanks.
                    return columns[i].StartsWith("char") || columns[i].StartsWith("nchar") ? $"RTRIM({back})" : back;
                }
                Assert.Equal(await RowsAsync(_source, $"SELECT id, {List(i => $"CONVERT(varbinary(max), {Back(i, type)})")} FROM dbo.{table} ORDER BY id"),
                    await RowsAsync(_target, $"SELECT id, {List(i => $"CONVERT(varbinary(max), {Back(i, columns[i])})")} FROM dbo.{table} ORDER BY id"));
            }
        }

        // ---- Failures write nothing (CopyAsync checks that) ----

        [Fact]
        public async Task Rows_the_target_refuses()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int, v nvarchar(max), n bigint); INSERT dbo.t SELECT value, N'x', value FROM GENERATE_SERIES(1, 3000); UPDATE dbo.t SET v = N'too long' WHERE id = 2999;");

            async Task<string> RefusalAsync(string columns, string more = "")
            {
                await RunAsync(_target, $"DROP TABLE IF EXISTS dbo.t; CREATE TABLE dbo.t ({columns});\nGO\n{more}");
                return (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Refusal;
            }

            Assert.StartsWith("A value ", await RefusalAsync("id int, v nvarchar(5)"));
            Assert.StartsWith("A value doesn't fit", await RefusalAsync("id int, n tinyint"));
            Assert.Contains("CK_t", await RefusalAsync("id int CONSTRAINT CK_t CHECK (id < 2000)"));
            Assert.Contains("duplicate key", await RefusalAsync("id int PRIMARY KEY, v nvarchar(max)", "INSERT dbo.t VALUES (2500, N'old')"));
            Assert.Contains("IGNORE_DUP_KEY", await RefusalAsync("id int PRIMARY KEY WITH (IGNORE_DUP_KEY = ON), v nvarchar(max)", "INSERT dbo.t VALUES (2500, N'old')"));
            Assert.Contains("Cannot insert the value NULL", await RefusalAsync("id int, must int NOT NULL"));
            Assert.Contains("foreign key", (await RefusalAsync("id int REFERENCES dbo.neighbour (id)")).ToLowerInvariant());
            Assert.Contains("no column names in common", await RefusalAsync("a int, b int"));
            await RunAsync(_source, "ALTER TABLE dbo.t ADD d date; \nGO\nUPDATE dbo.t SET n = 9223372036854775807, d = '0001-01-01' WHERE id = 2999;");
            Assert.StartsWith("A value doesn't fit", await RefusalAsync("id int, n money"));
            Assert.StartsWith("A value doesn't fit", await RefusalAsync("id int, d datetime"));
            Assert.Contains("column set", await RefusalAsync("id int, s int SPARSE, cs xml COLUMN_SET FOR ALL_SPARSE_COLUMNS"));
        }

        [Fact]
        public async Task Values_that_would_change_on_the_way_stop_the_copy()
        {
            await RunAsync(_source, """
                CREATE TABLE dbo.half (id int PRIMARY KEY, v nvarchar(20)); INSERT dbo.half VALUES (1, N'a🙂b'), (2, N'漢' + LEFT(N'🙂', 1) + N'x');
                CREATE TABLE dbo.variant (id int PRIMARY KEY, v sql_variant); INSERT dbo.variant VALUES (1, 1); INSERT dbo.variant VALUES (2, NCHAR(0xDE42));
                CREATE TABLE dbo.longvariant (id int PRIMARY KEY, v sql_variant); INSERT dbo.longvariant VALUES (1, REPLICATE('x', 4000)), (2, REPLICATE('x', 4001));
                CREATE TABLE dbo.utf8 (id int PRIMARY KEY, v varchar(max) COLLATE Latin1_General_100_CI_AS_SC_UTF8); INSERT dbo.utf8 VALUES (1, N'漢🙂');
                CREATE TABLE dbo.blanks (id int PRIMARY KEY, v xml); INSERT dbo.blanks VALUES (1, N'<a><b/></a>'), (2, CONVERT(xml, N'<a> <b/></a>', 1));
                CREATE TABLE dbo.japanese (id int PRIMARY KEY, v varchar(10) COLLATE Japanese_CI_AS); INSERT dbo.japanese VALUES (1, N'漢字');
                """);

            // Bytes that are no character get into a column only from a database with its collation.
            foreach (var (collation, insert) in new[] { ("Japanese_CI_AS", "japanese SELECT 2, CONVERT(varchar(10), 0x41ED40)"), ("Latin1_General_100_CI_AS_SC_UTF8", "utf8 SELECT 2, CONVERT(varchar(max), 0x41C3)") })
            {
                await RunAsync("master", $"CREATE DATABASE {_source}_j COLLATE {collation};");
                try
                {
                    await RunAsync($"{_source}_j", $"INSERT {_source}.dbo.{insert};");
                }
                finally
                {
                    await RunAsync("master", $"ALTER DATABASE {_source}_j SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {_source}_j;");
                }
            }

            Assert.StartsWith("Column [v] has text with bytes that are no character of its code page (932)", (await CopyAsync(From("japanese"), To("t"))).Refusal);
            Assert.StartsWith("Column [v] has text with half a character", (await CopyAsync(From("half"), To("t"))).Refusal);
            Assert.StartsWith("Column [v] has text with half a character", (await CopyAsync(From("variant"), To("t"))).Refusal);
            Assert.StartsWith("Column [v] has XML that was stored with the blanks", (await CopyAsync(From("blanks"), To("t"))).Refusal);
            Assert.StartsWith("The sql_variant column [v] has a varchar text of more than 4,000 bytes.", (await CopyAsync(From("longvariant"), To("t"))).Refusal);
            Assert.StartsWith("Column [v] has text with bytes that are no character of its code page (65001)", (await CopyAsync(From("utf8"), To("t"))).Refusal);
            // As long as a value that the copy keeps can be, and longer in Unicode.
            await RunAsync(_source, "DELETE dbo.longvariant WHERE id = 2; INSERT dbo.longvariant VALUES (3, REPLICATE(N'漢', 4000)), (4, REPLICATE(CHAR(241), 4000)); DELETE dbo.utf8 WHERE id = 2;");
            await CreateAsync(From("longvariant"), To("longvariant"));
            await CreateAsync(From("utf8"), To("utf8"));
        }

        [Fact]
        public async Task Something_with_the_new_name_stays_as_it_is()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int); INSERT dbo.t VALUES (1);");
            await RunAsync(_target, "CREATE TABLE dbo.t (id int, v int); INSERT dbo.t VALUES (5, 6);\nGO\nCREATE VIEW dbo.v AS SELECT 1 AS a;");

            Assert.StartsWith($"Something named dbo.t already exists in {_target}.", (await CopyAsync(From("t"), To("t"))).Refusal);
            Assert.Contains("already exists", (await CopyAsync(From("t"), To("v"))).Refusal);
            Assert.Equal("5|6", await ScalarAsync(_target, "SELECT * FROM dbo.t"));
            // A view is neither a source nor a target.
            Assert.Contains("was not found", (await CopyAsync(new Place(_target, "v"), To("new"))).Refusal);
            Assert.Contains("was not found", (await CopyAsync(From("t"), To("missing", "nowhere"), TableCopyMode.Append)).Error!.Message);
        }

        // However it is written: the collation of this database doesn't tell T from t.
        [Fact]
        public async Task A_table_is_never_copied_into_itself()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int); INSERT dbo.t VALUES (1);");

            Assert.Equal("A table can't be copied into itself.", (await CopyAsync(From("t"), From("T", "DBO"), TableCopyMode.Append)).Refusal);
            // The same name in another database is another table.
            await RunAsync(_target, "CREATE TABLE dbo.t (id int);");
            Assert.Equal(1, (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Completed.RowsCopied);
        }

        [Fact]
        public async Task Tables_and_columns_that_cannot_be_copied_are_refused()
        {
            await RunAsync(_source, $"""
                CREATE TABLE dbo.node (id int) AS NODE;
                CREATE TABLE dbo.masked (id int, v nvarchar(10) MASKED WITH (FUNCTION = 'default()')); INSERT dbo.masked VALUES (1, N'secret');
                CREATE USER u FOR LOGIN {SqlServerAppFixture.LimitedUser}; GRANT SELECT ON dbo.masked TO u;
                GO
                CREATE COLUMN MASTER KEY cmk WITH (KEY_STORE_PROVIDER_NAME = 'MSSQL_CERTIFICATE_STORE', KEY_PATH = 'x');
                GO
                CREATE COLUMN ENCRYPTION KEY cek WITH VALUES (COLUMN_MASTER_KEY = cmk, ALGORITHM = 'RSA_OAEP', ENCRYPTED_VALUE = 0x01);
                GO
                CREATE TABLE dbo.encrypted (id int, v int ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = cek, ENCRYPTION_TYPE = RANDOMIZED, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256'));
                """);
            await RunAsync(_target, "CREATE TABLE dbo.node (id int) AS NODE; CREATE TABLE dbo.t (id int);");
            var limited = From("masked") with { User = SqlServerAppFixture.LimitedUser, Password = SqlServerAppFixture.LimitedPassword };

            Assert.StartsWith("The source is a graph table", (await CopyAsync(From("node"), To("new"))).Refusal);
            Assert.StartsWith("The target is a graph table", (await CopyAsync(From("masked"), To("node"), TableCopyMode.Append)).Refusal);
            Assert.StartsWith("Column [v] is encrypted", (await CopyAsync(From("encrypted"), To("new"))).Refusal);
            Assert.StartsWith("Column [v] is masked for the source login", (await CopyAsync(limited, To("new"))).Refusal);
            // Without the column it can be copied.
            Assert.Equal(["v"], (await CopyAsync(limited, To("t"), TableCopyMode.Append)).Completed.SkippedColumns);
            await RunAsync(_source, "GRANT UNMASK TO u");
            Assert.Equal(1, (await CopyAsync(limited, To("unmasked"))).Completed.RowsCopied);
            Assert.Equal("1|secret", await ScalarAsync(_target, "SELECT * FROM dbo.unmasked"));
            // The right to the whole database doesn't count where it is taken away again.
            foreach (var on in new[] { "dbo.masked (v)", "dbo.masked", "SCHEMA::dbo" })
            {
                await RunAsync(_source, $"DENY UNMASK ON {on} TO u");
                Assert.StartsWith("Column [v] is masked for the source login", (await CopyAsync(limited, To("new"))).Refusal);
                await RunAsync(_source, $"REVOKE UNMASK ON {on} TO u");
            }
            // Made from a masked one: not marked as masked, but no real values either.
            await RunAsync(_source, "REVOKE UNMASK TO u; ALTER TABLE dbo.masked ADD twice AS v + v;");
            await RunAsync(_target, "ALTER TABLE dbo.t ADD twice nvarchar(20);");
            Assert.StartsWith("Column [twice] is computed, and the table has columns that are masked", (await CopyAsync(limited, To("t"), TableCopyMode.Append)).Refusal);
        }

        [Fact]
        public async Task Temporal_partitioned_and_memory_optimized_tables_become_ordinary_ones()
        {
            await RunAsync(_source, """
                CREATE TABLE dbo.temporal (id int PRIMARY KEY, v int, f datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL, t datetime2 GENERATED ALWAYS AS ROW END HIDDEN NOT NULL, PERIOD FOR SYSTEM_TIME (f, t)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.history));
                INSERT dbo.temporal (id, v) VALUES (1, 1), (2, 2);
                GO
                UPDATE dbo.temporal SET v = 3 WHERE id = 1;
                CREATE PARTITION FUNCTION pf (int) AS RANGE LEFT FOR VALUES (10, 20);
                CREATE PARTITION SCHEME ps AS PARTITION pf ALL TO ([PRIMARY]);
                CREATE TABLE dbo.partitioned (id int NOT NULL, v int) ON ps (id); INSERT dbo.partitioned SELECT value, value FROM GENERATE_SERIES(1, 30);
                """);
            await RunAsync("master", $"ALTER DATABASE {_source} ADD FILEGROUP mo CONTAINS MEMORY_OPTIMIZED_DATA;\nGO\nALTER DATABASE {_source} ADD FILE (NAME = 'mo', FILENAME = '/var/opt/mssql/data/{_source}_mo') TO FILEGROUP mo;");
            await RunAsync(_source, "CREATE TABLE dbo.memory (id int NOT NULL PRIMARY KEY NONCLUSTERED, v nvarchar(10)) WITH (MEMORY_OPTIMIZED = ON);\nGO\nINSERT dbo.memory VALUES (1, N'a'), (2, N'b');");

            foreach (var table in new[] { "temporal", "history", "partitioned", "memory" })
            {
                await CreateAsync(From(table), To(table));
                Assert.Equal("0|0|1", await ScalarAsync(_target, $"SELECT temporal_type, is_memory_optimized, (SELECT COUNT(*) FROM sys.partitions WHERE object_id = t.object_id AND index_id < 2) FROM sys.tables t WHERE name = '{table}'"));
            }
            // And back, into a temporal and a memory-optimized table: SQL Server fills the period.
            await RunAsync(_source, "DELETE dbo.temporal; DELETE dbo.memory;");
            Assert.Contains("[f], [t].", (await CopyAsync(To("temporal"), From("temporal"), TableCopyMode.Append)).Completed.Notes[0]);
            Assert.Equal(2, (await CopyAsync(To("memory"), From("memory"), TableCopyMode.Append)).Completed.RowsCopied);
        }

        // ---- Triggers ----

        [Fact]
        public async Task A_trigger_runs_once_and_cannot_commit_half_a_copy()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int); INSERT dbo.t SELECT value FROM GENERATE_SERIES(1, 3000); CREATE TABLE dbo.empty (id int);");

            async Task<Outcome> WithTriggerAsync(string body, string kind = "AFTER", string from = "t")
            {
                await RunAsync(_target, $"DROP TABLE IF EXISTS dbo.t; CREATE TABLE dbo.t (id int, runs int DEFAULT (0));\nGO\nCREATE TRIGGER dbo.tr ON dbo.t {kind} INSERT AS {body}");
                return await CopyAsync(From(from), To("t"), TableCopyMode.Append);
            }

            var result = (await WithTriggerAsync("UPDATE dbo.t SET runs = runs + 1;")).Completed;
            Assert.Equal(["The target has triggers, which run for the rows that are added and may change or remove them or add others: [tr]."], result.Notes);
            Assert.Equal("3000|1|1", await ScalarAsync(_target, "SELECT COUNT(*), MIN(runs), MAX(runs) FROM dbo.t"));
            // The trigger runs without rows too, and its own count is none of the copy's.
            Assert.Equal(0, (await WithTriggerAsync("DECLARE @x int; SELECT @x = 1;", from: "empty")).Completed.RowsCopied);

            Assert.Contains("INSTEAD OF trigger [tr]", (await WithTriggerAsync("INSERT dbo.t (id) SELECT id FROM inserted WHERE id = 1;", "INSTEAD OF")).Refusal);
            Assert.Contains("my rule", (await WithTriggerAsync("THROW 50000, 'my rule', 1;")).Refusal);
            Assert.Contains("ended in the trigger", (await WithTriggerAsync("ROLLBACK;")).Refusal);
            Assert.Contains("ended the copy's transaction", (await WithTriggerAsync("COMMIT;")).Refusal);

            // Committing every level can't be prevented, but is never called "nothing was written".
            var kept = await WithTriggerAsync("WHILE @@TRANCOUNT > 0 COMMIT;");
            Assert.Equal("A trigger of dbo.t saved the rows before the copy was checked. Look at dbo.t before you go on.", Assert.IsType<ChangesKeptException>(kept.Error).Message);
            Assert.Equal("3000", await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.t"));
            // Nor when the trigger then fails for another reason.
            Assert.IsType<ChangesKeptException>((await WithTriggerAsync("WHILE @@TRANCOUNT > 0 COMMIT; THROW 50000, 'my rule', 1;")).Error);
            Assert.Equal("3000", await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.t"));
            // Nor when it begins as many transactions as there were, or breaks the connection.
            Assert.Equal("The copy's transaction ended, and it isn't known whether a trigger of dbo.t saved the rows before that. Look at dbo.t before you go on.",
                Assert.IsType<ChangesKeptException>((await WithTriggerAsync("WHILE @@TRANCOUNT > 0 COMMIT; WHILE @@TRANCOUNT < 32 BEGIN TRANSACTION;")).Error).Message);
            Assert.Equal("3000", await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.t"));
            Assert.Equal("The connection to the target server broke, and it isn't known whether a trigger of dbo.t saved the rows before that. Look at dbo.t before you go on.",
                Assert.IsType<ChangesKeptException>((await WithTriggerAsync("WHILE @@TRANCOUNT > 0 COMMIT; RAISERROR('gone', 20, 1) WITH LOG;")).Error).Message);
            Assert.Equal("3000", await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.t"));
            // Undone, and as many transactions begun as there were: no rows, and no success.
            Assert.Contains("it isn't known", (await WithTriggerAsync("DECLARE @n int = @@TRANCOUNT; ROLLBACK; WHILE @@TRANCOUNT < @n BEGIN TRANSACTION;")).Error!.Message);
            Assert.Equal("0", await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.t"));
        }

        // A trigger of the whole database runs for the new table and again for its primary key.
        [Fact]
        public async Task A_trigger_of_the_database_cannot_hide_what_it_did_to_the_new_table()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int PRIMARY KEY); INSERT dbo.t SELECT value FROM GENERATE_SERIES(1, 3000);");
            const string commitAll = "WHILE @@TRANCOUNT > 0 COMMIT; WHILE @@TRANCOUNT < 32 BEGIN TRANSACTION;";
            const string undoAll = "ROLLBACK; WHILE @@TRANCOUNT < 32 BEGIN TRANSACTION;";

            async Task<Outcome> WithTriggerAsync(string onCreate, string onKey)
            {
                await RunAsync(_target, "IF EXISTS (SELECT 1 FROM sys.triggers WHERE parent_class = 0) DROP TRIGGER tr ON DATABASE; DROP TABLE IF EXISTS dbo.t;"
                    + $"\nGO\nCREATE TRIGGER tr ON DATABASE FOR CREATE_TABLE, ALTER_TABLE AS IF EVENTDATA().value('(/EVENT_INSTANCE/EventType)[1]', 'sysname') = 'CREATE_TABLE' BEGIN {onCreate} END ELSE BEGIN {onKey} END");
                return await CopyAsync(From("t"), To("t"));
            }

            Assert.Equal(3000, (await WithTriggerAsync("RETURN;", "RETURN;")).Completed.RowsCopied);
            // Saved too early, but whole.
            Assert.Equal(3000, (await WithTriggerAsync("RETURN;", commitAll)).Completed.RowsCopied);
            Assert.Equal("3000", await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.t"));
            foreach (var (onCreate, onKey) in new[] { (undoAll, "RETURN;"), ("RETURN;", undoAll) })
            {
                Assert.Equal($"A trigger of the database {_target} ended the copy's transaction.", (await WithTriggerAsync(onCreate, onKey)).Refusal);
                Assert.Equal("<null>", await ScalarAsync(_target, "SELECT OBJECT_ID('dbo.t')"));
            }
            foreach (var (onCreate, onKey, rows) in new[] { (commitAll, "RETURN;", "0"), (commitAll, undoAll, "0"), ("RETURN;", "WHILE @@TRANCOUNT > 0 COMMIT;", "3000") })
            {
                var kept = await WithTriggerAsync(onCreate, onKey);
                Assert.Contains($"trigger of the database {_target} saved the table", Assert.IsType<ChangesKeptException>(kept.Error).Message);
                Assert.Equal(rows, await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.t"));
            }
        }

        [Fact]
        public async Task Rows_hidden_by_a_security_policy_are_said()
        {
            await RunAsync(_source, $"""
                CREATE TABLE dbo.t (id int PRIMARY KEY); INSERT dbo.t VALUES (1), (2), (3);
                CREATE USER u FOR LOGIN {SqlServerAppFixture.LimitedUser}; GRANT SELECT ON dbo.t TO u;
                GO
                CREATE FUNCTION dbo.visible (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE @id = 1 OR USER_NAME() = 'dbo';
                GO
                CREATE SECURITY POLICY dbo.policy ADD FILTER PREDICATE dbo.visible(id) ON dbo.t;
                """);

            var limited = From("t") with { User = SqlServerAppFixture.LimitedUser, Password = SqlServerAppFixture.LimitedPassword };
            Assert.Equal("Copied 1 of the 3 rows that the source's catalog counts. If the table has a row-level security policy, the source login sees only some of them.", (await CopyAsync(limited, To("t"))).Completed.Notes[^1]);
            Assert.Equal("The source has a row-level security policy: only the rows its login may see were copied.", (await CopyAsync(From("t"), To("t2"))).Completed.Notes[^1]);
        }

        // ---- While others write ----

        // The sum of all rows never changes, so a copy that isn't one moment's picture has another sum.
        [Fact]
        public async Task A_source_that_allows_snapshots_is_copied_as_it_was_at_one_moment()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int PRIMARY KEY, v int, pad char(500) DEFAULT 'x'); INSERT dbo.t (id, v) SELECT value, 100 FROM GENERATE_SERIES(1, 60000);");
            using var stop = new CancellationTokenSource();
            var started = new TaskCompletionSource();
            var writer = Task.Run(async () =>
            {
                await using var connection = Connection(_source);
                await connection.OpenAsync();
                for (var i = 0; !stop.IsCancellationRequested; i++)
                {
                    await using var move = new SqlCommand($"UPDATE dbo.t SET v = v + CASE id WHEN {1 + i % 100} THEN -1 ELSE 1 END WHERE id IN ({1 + i % 100}, {60000 - i % 100})", connection);
                    await move.ExecuteNonQueryAsync();
                    started.TrySetResult();
                }
            });
            // A writer that failed never says that it started. Its error then ends the test, which would wait for ever.
            await await Task.WhenAny(started.Task, writer);

            TableCopyResult result;
            await using (var target = await ConnectAsync(To("t")))
            await using (var source = await ConnectAsync(From("t")))
            {
                result = await target.TableCopy.CopyFrom(source, new TableCopySpec { SourceSchema = "dbo", SourceTable = "t", TargetSchema = "dbo", TargetTable = "t", Mode = TableCopyMode.Create },
                    _ => Task.CompletedTask, _ => Task.CompletedTask);
            }
            await stop.CancelAsync();
            await writer;

            Assert.Empty(result.Notes);
            Assert.Equal("60000|6000000", await ScalarAsync(_target, "SELECT COUNT(*), SUM(v) FROM dbo.t"));
        }

        [Fact]
        public async Task Without_snapshots_the_result_says_what_is_not_sure()
        {
            await RunAsync(_source, $"ALTER DATABASE {_source} SET ALLOW_SNAPSHOT_ISOLATION OFF;\nGO\nCREATE TABLE dbo.t (id int); INSERT dbo.t VALUES (1), (2);");

            Assert.StartsWith("The source database doesn't allow snapshot isolation", Assert.Single((await CreateAsync(From("t"), To("t"))).Notes));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_table_that_is_changed_during_the_copy_is_not_copied_half(bool snapshot)
        {
            await RunAsync(_source, $"ALTER DATABASE {_source} SET ALLOW_SNAPSHOT_ISOLATION {(snapshot ? "ON" : "OFF")};\nGO\nCREATE TABLE dbo.t (id int, v int); INSERT dbo.t VALUES (1, 2);");
            await RunAsync(_target, "CREATE TABLE dbo.t (id int, v int);");

            // Not through CopyAsync: the source is changed here, on purpose.
            async Task<Exception> ErrorAsync(string database, string sql, string table, TableCopyMode mode)
            {
                await using var target = await ConnectAsync(To(table));
                await using var source = await ConnectAsync(From("t"));
                return await Assert.ThrowsAnyAsync<Exception>(() => target.TableCopy.CopyFrom(source, new TableCopySpec { SourceSchema = "dbo", SourceTable = "t", TargetSchema = "dbo", TargetTable = table, Mode = mode },
                    _ => RunAsync(database, sql), _ => Task.CompletedTask));
            }

            Assert.Contains("changed the definition", (await ErrorAsync(_source, "ALTER TABLE dbo.t ADD w int", "new", TableCopyMode.Create)).Message);
            Assert.Contains("changed the definition", (await ErrorAsync(_target, "EXEC ('CREATE TRIGGER dbo.tr ON dbo.t AFTER INSERT AS RETURN')", "t", TableCopyMode.Append)).Message);
            Assert.Equal("0|<null>", await ScalarAsync(_target, "SELECT COUNT(*), OBJECT_ID('dbo.new') FROM dbo.t"));
        }

        // ---- Lost connections ----

        // The connection breaks at the first message of the copy, then at the second, and so on until a copy gets through; with
        // and without the server still receiving that message. Whenever it happens, the answer has to be true.
        [Theory]
        [InlineData(true, false, TableCopyMode.Create)]
        [InlineData(true, true, TableCopyMode.Create)]
        [InlineData(true, true, TableCopyMode.Append)]
        [InlineData(false, true, TableCopyMode.Create)]
        public async Task A_connection_that_breaks_at_any_moment(bool atTarget, bool deliver, TableCopyMode mode)
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20)); INSERT dbo.t SELECT value, N'x' FROM GENERATE_SERIES(1, 50);");
            if (mode == TableCopyMode.Append)
            {
                await RunAsync(_target, "CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20)); INSERT dbo.t VALUES (1000, N'old');");
            }
            var rowsBefore = mode == TableCopyMode.Append ? "1" : "<null>";
            var rowsAfter = mode == TableCopyMode.Append ? "51" : "50";
            var messages = new List<string>();
            var unknown = 0;
            var copies = 0;

            for (var moment = 1; ; moment++)
            {
                Assert.True(++copies < 100, "The copies don't end.");
                await using var proxy = new TcpProxy(_fixture.Host, _fixture.Port);
                var from = atTarget ? From("t") : From("t") with { Port = proxy.Port };
                var to = atTarget ? To("t") with { Port = proxy.Port } : To("t");

                // Checks that nothing was written when the copy says it failed (CopyAsync).
                var outcome = await CopyAsync(from, to, mode, proxy: proxy, arm: p => p.Arm(moment, deliver));

                var rows = await ScalarAsync(_target, "IF OBJECT_ID('dbo.t') IS NULL SELECT NULL ELSE EXEC ('SELECT COUNT(*) FROM dbo.t')");
                if (!proxy.HasBroken)
                {
                    Assert.Equal(50, outcome.Completed.RowsCopied);
                    Assert.Equal(rowsAfter, rows);
                    if (!atTarget || unknown > 0)
                    {
                        break;
                    }
                    // The number of messages differs by one or two between copies, so the commit may have been missed.
                    moment -= 4;
                }
                else if (outcome.Error is ChangesKeptException kept)
                {
                    unknown++;
                    Assert.Contains("so it isn't known whether it was", kept.Message);
                    Assert.Equal(deliver ? rowsAfter : rowsBefore, rows);
                }
                else if (outcome.Error is null)
                {
                    // The source broke when its rows had arrived and been checked.
                    Assert.False(atTarget);
                    Assert.Equal(rowsAfter, rows);
                }
                else
                {
                    messages.Add(outcome.Error.Message);
                    Assert.StartsWith($"The connection to the {(atTarget ? "target" : "source")} server broke during the copy.", outcome.Error.Message);
                    Assert.Equal(rowsBefore, rows);
                }
                await RunAsync(_target, mode == TableCopyMode.Append ? "DELETE dbo.t WHERE id < 1000" : "DROP TABLE IF EXISTS dbo.t");
            }

            Assert.True(messages.Count > 3, $"Only {messages.Count} moments");
            Assert.True(atTarget || unknown == 0);
        }

        // Nothing of a copy may stay on a connection that the next request gets from the pool.
        [Fact]
        public async Task The_connections_go_back_to_the_pool_as_they_came()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int PRIMARY KEY, v nvarchar(20)); INSERT dbo.t VALUES (1, N'a'), (2, LEFT(N'🙂', 1));");
            async Task CheckAsync(Place place)
            {
                await using var client = (SqlServerClient)await ConnectAsync(place);
                var session = (SqlConnection)typeof(SqlServerClient).GetField("_connection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(client)!;
                await using var command = new SqlCommand("SELECT CONCAT(@@TRANCOUNT, ' ', transaction_isolation_level, ' ', OBJECT_ID('tempdb..#mdbnavigator_copy')) FROM sys.dm_exec_sessions WHERE session_id = @@SPID", session);
                Assert.Equal("0 2 ", await command.ExecuteScalarAsync());
            }

            Assert.NotNull((await CopyAsync(From("t"), To("t"))).Error);
            await CheckAsync(From("t"));
            await CheckAsync(To("t"));
            await RunAsync(_source, "DELETE dbo.t WHERE id = 2");
            Assert.Null((await CopyAsync(From("t"), To("t"))).Error);
            await CheckAsync(From("t"));
            await CheckAsync(To("t"));
        }

        [Fact]
        public async Task A_full_log_undoes_everything()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int, pad char(1000) COLLATE Polish_CS_AS DEFAULT 'x'); INSERT dbo.t (id) SELECT value FROM GENERATE_SERIES(1, 30000);");
            await RunAsync(_target, "CREATE TABLE dbo.t (id int PRIMARY KEY, pad char(1000)); INSERT dbo.t VALUES (-1, 'old');");
            await RunAsync("master", $"ALTER DATABASE {_target} MODIFY FILE (NAME = '{_target}_log', FILEGROWTH = 1MB);\nGO\nALTER DATABASE {_target} MODIFY FILE (NAME = '{_target}_log', MAXSIZE = 12MB);");

            Assert.Contains("transaction log for database", (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Refusal);
        }

        // ---- Stop ----

        [Fact]
        public async Task Stop_ends_the_copy_in_time_wherever_it_is()
        {
            await RunAsync(_source, """
                CREATE TABLE dbo.many (id int, pad char(500) DEFAULT 'x'); INSERT dbo.many (id) SELECT value FROM GENERATE_SERIES(1, 300000);
                CREATE TABLE dbo.long (id int, v varchar(max)); INSERT dbo.long VALUES (1, REPLICATE(CONVERT(varchar(max), 'x'), 150000000));
                """);
            await RunAsync(_target, "CREATE TABLE dbo.many (id int);");

            // Without CopyAsync, whose comparison of these tables would take minutes.
            async Task<TimeSpan> StopAsync(string table, int afterMs, TableCopyMode mode = TableCopyMode.Create)
            {
                using var stop = new CancellationTokenSource();
                var watch = new Stopwatch();
                // Not disposed after a failure: that would wait for the copy, which may be waiting for a lock of this test's.
                var target = await ConnectAsync(To(table));
                var source = await ConnectAsync(From(table));
                var copy = target.TableCopy.CopyFrom(source, new TableCopySpec { SourceSchema = "dbo", SourceTable = table, TargetSchema = "dbo", TargetTable = table, Mode = mode },
                    _ =>
                    {
                        stop.CancelAfter(afterMs);
                        return Task.CompletedTask;
                    }, _ => Task.CompletedTask, stop.Token);
                var stopped = new TaskCompletionSource();
                stop.Token.Register(() => stopped.TrySetResult());
                Assert.True(await Task.WhenAny(copy, stopped.Task) == stopped.Task, $"The copy ended before the stop: {copy.Exception}");
                watch.Start();
                Assert.True(await Task.WhenAny(copy, Task.Delay(TimeSpan.FromSeconds(20))) == copy, "Stop didn't end the copy.");
                await Assert.ThrowsAnyAsync<Exception>(() => copy);
                await target.DisposeAsync();
                await source.DisposeAsync();
                return watch.Elapsed;
            }
            async Task NothingLeftAsync(string table)
            {
                var deadline = DateTime.UtcNow.AddSeconds(60);
                while (await ScalarAsync("master", $"SELECT COUNT(*) FROM sys.dm_tran_session_transactions t JOIN sys.dm_exec_sessions s ON s.session_id = t.session_id WHERE s.database_id = DB_ID('{_target}')") != "0")
                {
                    Assert.True(DateTime.UtcNow < deadline, "The stopped copy didn't end.");
                    await Task.Delay(200);
                }
                Assert.Equal("<null>", await ScalarAsync(_target, $"SELECT OBJECT_ID('dbo.{table}')"));
            }

            Assert.InRange(await StopAsync("many", 300, TableCopyMode.Append), TimeSpan.Zero, TimeSpan.FromSeconds(6));
            Assert.Equal("0", await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.many"));
            // While the target waits for somebody's lock.
            await using (var other = Connection(_target))
            {
                await other.OpenAsync();
                await using var locks = new SqlCommand("BEGIN TRANSACTION; SELECT * FROM dbo.many WITH (TABLOCKX, HOLDLOCK)", other);
                await locks.ExecuteNonQueryAsync();
                Assert.InRange(await StopAsync("many", 300, TableCopyMode.Append), TimeSpan.Zero, TimeSpan.FromSeconds(6));
            }
            Assert.Equal("0", await ScalarAsync(_target, "SELECT COUNT(*) FROM dbo.many"));
            await RunAsync(_target, "DROP TABLE dbo.many");
            Assert.InRange(await StopAsync("many", 300), TimeSpan.Zero, TimeSpan.FromSeconds(6));
            await NothingLeftAsync("many");
            // SqlClient goes on until the value ends; the user doesn't wait for that.
            Assert.InRange(await StopAsync("long", 700), TimeSpan.Zero, TimeSpan.FromSeconds(6));
            await NothingLeftAsync("long");
        }

        // A trigger may have saved the rows, so Stop waits for the copy's end when the target has triggers. Not for ever: another
        // session's lock can hold the copy as long as it likes, and with it one of the two copy slots.
        [Fact]
        public async Task Stop_is_answered_in_the_end_also_when_the_targets_trigger_waits_for_a_lock()
        {
            await RunAsync(_source, "CREATE TABLE dbo.t (id int); INSERT dbo.t VALUES (1), (2);");
            // The trigger only reads the table, so it waits for the lock below; nothing it does can matter.
            await RunAsync(_target, """
                CREATE TABLE dbo.t (id int); INSERT dbo.t VALUES (-1);
                GO
                CREATE TRIGGER dbo.t_after ON dbo.t AFTER INSERT AS BEGIN DECLARE @n int = (SELECT COUNT(*) FROM dbo.t); END;
                """);
            var before = SqlServerTableCopier.TriggerPatience;
            SqlServerTableCopier.TriggerPatience = TimeSpan.FromSeconds(2);
            try
            {
                await using var other = Connection(_target);
                await other.OpenAsync();
                await using (var locks = new SqlCommand("BEGIN TRANSACTION; UPDATE dbo.t SET id = id WHERE id = -1", other))
                {
                    await locks.ExecuteNonQueryAsync();
                }

                using var stop = new CancellationTokenSource();
                var target = await ConnectAsync(To("t"));
                var source = await ConnectAsync(From("t"));
                var copy = target.TableCopy.CopyFrom(source, new TableCopySpec { SourceSchema = "dbo", SourceTable = "t", TargetSchema = "dbo", TargetTable = "t", Mode = TableCopyMode.Append },
                    _ =>
                    {
                        stop.CancelAfter(300);
                        return Task.CompletedTask;
                    }, _ => Task.CompletedTask, stop.Token);
                var stopped = new TaskCompletionSource();
                stop.Token.Register(() => stopped.TrySetResult());
                Assert.True(await Task.WhenAny(copy, stopped.Task) == stopped.Task, $"The copy ended before the stop: {copy.Exception}");
                var watch = Stopwatch.StartNew();
                Assert.True(await Task.WhenAny(copy, Task.Delay(TimeSpan.FromSeconds(30))) == copy, "Stop didn't end the copy.");
                var error = await Assert.ThrowsAsync<ChangesKeptException>(() => copy);
                // Three seconds of patience, and the shortened wait for the trigger.
                Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(12));
                Assert.Contains("hasn't ended it yet", error.Message);
                await target.DisposeAsync();
                await source.DisposeAsync();

                // The copy goes on by itself when the lock ends, and undoes everything. Its connections end after it.
                await using (var release = new SqlCommand("ROLLBACK", other))
                {
                    await release.ExecuteNonQueryAsync();
                }
                var deadline = DateTime.UtcNow.AddSeconds(60);
                while (await ScalarAsync("master", $"SELECT COUNT(*) FROM sys.dm_tran_session_transactions t JOIN sys.dm_exec_sessions s ON s.session_id = t.session_id WHERE s.database_id = DB_ID('{_target}')") != "0")
                {
                    Assert.True(DateTime.UtcNow < deadline, "The stopped copy didn't end.");
                    await Task.Delay(200);
                }
                Assert.Equal(["-1"], await RowsAsync(_target, "SELECT id FROM dbo.t"));
            }
            finally
            {
                SqlServerTableCopier.TriggerPatience = before;
            }
        }
    }
}
