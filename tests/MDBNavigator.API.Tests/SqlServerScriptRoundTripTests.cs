using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.SqlServer;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace MDBNavigator.API.Tests
{
    // The proof that the scripts are right: the objects of one database are scripted, the scripts run in an empty one the
    // way the app runs them (split at GO), and the two catalogs compared. The comparison reads the catalog on its own, not
    // through the provider. Like SqlServerRunnerTests, directly against the fixture's SQL Server. Each test makes its own
    // two databases and drops them, so the fixture's objects stay as they are.
    [Collection(SqlServerCollection.Name)]
    public sealed class SqlServerScriptRoundTripTests : IAsyncLifetime
    {
        private readonly SqlServerAppFixture _fixture;
        private readonly string _source = $"scripts_source_{Guid.NewGuid():N}";
        private readonly string _target = $"scripts_target_{Guid.NewGuid():N}";

        public SqlServerScriptRoundTripTests(SqlServerAppFixture fixture) => _fixture = fixture;

        public async Task InitializeAsync()
        {
            await RunAsync("master", $"CREATE DATABASE {_source};\nGO\nCREATE DATABASE {_target};");
            await RunAsync(_source, Needed);
            await RunAsync(_target, Needed);
        }

        public Task DisposeAsync()
            => RunAsync("master", string.Join("\nGO\n", new[] { _source, _target }
                .Select(database => $"ALTER DATABASE {database} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {database};")));

        // What the scripts need and don't make: schemas, types, a sequence, a function.
        private const string Needed = """"
            CREATE SCHEMA [My]] "schema's];
            GO
            CREATE SCHEMA other;
            GO
            CREATE TYPE dbo.phone FROM nvarchar(25) NOT NULL;
            GO
            CREATE TYPE [My]] "schema's].[money 2] FROM decimal(9, 3) NULL;
            GO
            CREATE XML SCHEMA COLLECTION dbo.xsc AS N'<xsd:schema xmlns:xsd="http://www.w3.org/2001/XMLSchema"><xsd:element name="root" type="xsd:string"/></xsd:schema>';
            GO
            CREATE SEQUENCE dbo.numbers AS int START WITH 5;
            GO
            CREATE FUNCTION dbo.twice(@a int) RETURNS int WITH SCHEMABINDING AS BEGIN RETURN @a * 2; END;
            """";

        // Everything a table's script makes. The NEXT VALUE FOR default stands before the first CHECK: after one, SQL Server's
        // parser refuses it (checked on 2022), which is also why the script has the checks after all the columns.
        private const string Tables = """"
            CREATE TABLE dbo.all_types (
                c1 bit, c2 tinyint, c3 smallint, c4 int NOT NULL, c5 bigint, c6 decimal(10, 2), c7 numeric(38, 0), c8 decimal, c9 money, c10 smallmoney,
                c11 float, c12 float(24), c13 real,
                d1 date, d2 time, d3 time(0), d4 datetime, d5 datetime2, d6 datetime2(3), d7 smalldatetime, d8 datetimeoffset, d9 datetimeoffset(2),
                s1 char(10), s2 char, s3 varchar(8000), s4 varchar(max), s5 nchar(7), s6 nvarchar(4000), s7 nvarchar(max), s8 text, s9 ntext,
                s10 sysname, s11 sysname NULL,
                b1 binary(5), b2 varbinary(8000), b3 varbinary(max), b4 image, b5 rowversion,
                u1 uniqueidentifier ROWGUIDCOL NOT NULL DEFAULT NEWSEQUENTIALID(), x1 xml, x2 xml(dbo.xsc), x3 xml(DOCUMENT dbo.xsc),
                v1 sql_variant, h1 hierarchyid, g1 geometry, g2 geography,
                p1 dbo.phone, p2 dbo.phone NULL, m1 [My]] "schema's].[money 2], m2 [My]] "schema's].[money 2] NOT NULL);
            GO
            CREATE TABLE dbo.columns_of_all_kinds (
                id bigint IDENTITY(-5, 3) NOT FOR REPLICATION NOT NULL, a varchar(10) COLLATE Latin1_General_BIN2, b nvarchar(10) COLLATE Japanese_CI_AS NOT NULL,
                c text COLLATE Greek_CI_AS, d varchar(20) COLLATE Latin1_General_100_CI_AS_SC_UTF8,
                e nvarchar(50) MASKED WITH (FUNCTION = 'partial(1,"x''x",1)'));
            CREATE TABLE dbo.sparse_columns (id int NOT NULL, a int SPARSE NULL, cs xml COLUMN_SET FOR ALL_SPARSE_COLUMNS);
            CREATE TABLE dbo.big_identity (id decimal(38, 0) IDENTITY(12345678901234567890123456789012345678, 1) PRIMARY KEY);
            GO
            CREATE TABLE dbo.computed (
                a int NOT NULL, b int, c AS a * 2, d AS a + ISNULL(b, 0) PERSISTED, e AS ISNULL(a, 0) PERSISTED NOT NULL, f AS dbo.twice(a) PERSISTED,
                g AS UPPER(N'x' + N'é') COLLATE Latin1_General_BIN, h AS (a) PERSISTED NOT NULL CONSTRAINT PK_computed PRIMARY KEY);
            GO
            CREATE TABLE dbo.constraints (
                id int NOT NULL CONSTRAINT [PK ]] "x' é 漢 🙂] PRIMARY KEY NONCLUSTERED, code varchar(10) NOT NULL DEFAULT ('x'),
                code2 varchar(10) NOT NULL CONSTRAINT DF_code2 DEFAULT 'it''s', s int DEFAULT (NEXT VALUE FOR dbo.numbers), made datetime2 DEFAULT SYSDATETIME(),
                n int CONSTRAINT CK_n CHECK (n > 0 AND n <> 7), n2 int CHECK (n2 IN (1, 2, 3)),
                CONSTRAINT UQ_code UNIQUE CLUSTERED (code DESC, n), UNIQUE (code2),
                CONSTRAINT UQ_n2 UNIQUE (n2) WITH (IGNORE_DUP_KEY = ON, FILLFACTOR = 70, PAD_INDEX = ON),
                CONSTRAINT CK_off CHECK (code <> code2), CONSTRAINT CK_like CHECK (code LIKE N'%[a-z]' OR code = N'é漢'),
                CONSTRAINT CK_nfr CHECK NOT FOR REPLICATION (n > 1));
            ALTER TABLE dbo.constraints NOCHECK CONSTRAINT CK_off;
            GO
            CREATE TABLE dbo.parent (a int NOT NULL, b int NOT NULL, c int, CONSTRAINT PK_parent PRIMARY KEY (a DESC, b), CONSTRAINT UQ_parent UNIQUE (c));
            CREATE TABLE dbo.child (
                id int IDENTITY PRIMARY KEY, a int, b int DEFAULT 1, d int, parent_id int,
                CONSTRAINT FK_cascade FOREIGN KEY (a, b) REFERENCES dbo.parent (a, b) ON DELETE CASCADE ON UPDATE CASCADE,
                CONSTRAINT FK_off FOREIGN KEY (d) REFERENCES dbo.parent (c),
                FOREIGN KEY (parent_id) REFERENCES dbo.child (id));
            ALTER TABLE dbo.child NOCHECK CONSTRAINT FK_off;
            CREATE TABLE dbo.child2 (
                a int, b int DEFAULT 1, c int,
                CONSTRAINT FK_set FOREIGN KEY (a, b) REFERENCES dbo.parent (a, b) ON DELETE SET NULL ON UPDATE SET DEFAULT,
                CONSTRAINT FK_nfr FOREIGN KEY (c) REFERENCES dbo.parent (c) NOT FOR REPLICATION);
            GO
            CREATE TABLE dbo.indexed (id int IDENTITY CONSTRAINT PK_indexed PRIMARY KEY, a int, b int, c nvarchar(40), d varchar(max), e AS a + b);
            CREATE UNIQUE INDEX UX_filtered ON dbo.indexed (a DESC, b) INCLUDE (c, d) WHERE a IS NOT NULL AND b > 5;
            CREATE INDEX IX_options ON dbo.indexed (c) WITH (FILLFACTOR = 80, ALLOW_ROW_LOCKS = OFF, ALLOW_PAGE_LOCKS = OFF, STATISTICS_NORECOMPUTE = ON);
            CREATE INDEX IX_sequential ON dbo.indexed (id) WITH (OPTIMIZE_FOR_SEQUENTIAL_KEY = ON);
            CREATE INDEX IX_computed ON dbo.indexed (e);
            CREATE INDEX IX_off ON dbo.indexed (b); ALTER INDEX IX_off ON dbo.indexed DISABLE;
            CREATE NONCLUSTERED COLUMNSTORE INDEX NCCI ON dbo.indexed (a, b, c) WHERE a > 1 WITH (COMPRESSION_DELAY = 10);
            GO
            CREATE TABLE dbo.columnstore (a int NOT NULL CONSTRAINT PK_columnstore PRIMARY KEY NONCLUSTERED, b int, c varchar(10));
            CREATE CLUSTERED COLUMNSTORE INDEX CCI ON dbo.columnstore;
            CREATE TABLE dbo.columnstore_ordered (a int NOT NULL, b int);
            CREATE CLUSTERED COLUMNSTORE INDEX CCI_ordered ON dbo.columnstore_ordered ORDER (b, a);
            CREATE TABLE dbo.no_index (a int, b int);
            -- Disabled keys and clustered indexes: every other index and foreign key must be made before they are switched off.
            CREATE TABLE dbo.disabled_key (id int NOT NULL CONSTRAINT PK_disabled_key PRIMARY KEY, a int, b int CONSTRAINT FK_disabled_key REFERENCES dbo.parent (c));
            CREATE INDEX IX_disabled_key ON dbo.disabled_key (a); ALTER INDEX PK_disabled_key ON dbo.disabled_key DISABLE;
            CREATE TABLE dbo.disabled_clustered (id int NOT NULL, a int); CREATE CLUSTERED INDEX CX ON dbo.disabled_clustered (id);
            CREATE INDEX IX ON dbo.disabled_clustered (a); ALTER INDEX CX ON dbo.disabled_clustered DISABLE;
            CREATE TABLE dbo.disabled_self (id int NOT NULL CONSTRAINT PK_disabled_self PRIMARY KEY NONCLUSTERED, up int CONSTRAINT FK_disabled_self REFERENCES dbo.disabled_self (id));
            ALTER INDEX PK_disabled_self ON dbo.disabled_self DISABLE;
            CREATE TABLE dbo.clustered_index (a int, b int); CREATE UNIQUE CLUSTERED INDEX CX ON dbo.clustered_index (b DESC, a);
            GO
            CREATE TABLE [My]] "schema's].[T]]b"l'e é 漢 🙂] ([Co]]l "x" 'y] int NOT NULL PRIMARY KEY, [  lead] nvarchar(5), [GO] int, [two
            GO
            lines] int CONSTRAINT [CK two
            lines] CHECK ([two
            GO
            lines] > 0));
            CREATE INDEX [i ]]x"] ON [My]] "schema's].[T]]b"l'e é 漢 🙂] ([  lead], [GO]);
            """";

        private const string Modules = """"
            -- a comment before
            /* and /* nested */ one */
            CREATE /* x */ PROC -- y
              plain @a int = 1 OUTPUT, @b nvarchar(10) = N'GO'
            AS
            /*
            GO
            */
            SELECT '
            GO
            ' AS s, @a;
            GO
            CREATE OR ALTER PROCEDURE dbo.ends_with_a_comment AS SELECT 1 AS a -- the end
            GO
            CREATE PROCEDURE [My]] "schema's].[p ]] "x" 'y 漢] AS SELECT 1 AS a;
            GO
            CREATE PROCEDURE dbo.old_name AS SELECT 1 AS a;
            GO
            EXEC sp_rename 'dbo.old_name', 'new ] name';
            GO
            CREATE PROCEDURE dbo.moved AS SELECT 1 AS a;
            GO
            ALTER SCHEMA other TRANSFER dbo.moved;
            GO
            SET QUOTED_IDENTIFIER OFF; SET ANSI_NULLS OFF;
            GO
            CREATE PROCEDURE dbo.old_options AS SELECT "it's a string" AS a WHERE NULL = NULL;
            GO
            SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;
            GO
            CREATE FUNCTION dbo.scalar(@a int) RETURNS int WITH SCHEMABINDING AS BEGIN RETURN @a + 1; END;
            GO
            CREATE FUNCTION dbo.inline_table(@a int) RETURNS TABLE AS RETURN SELECT id FROM dbo.indexed WHERE id = @a;
            GO
            CREATE FUNCTION dbo.multi() RETURNS @t TABLE (id int PRIMARY KEY) AS BEGIN INSERT INTO @t VALUES (1); RETURN; END
            GO
            CREATE VIEW dbo.checked WITH VIEW_METADATA AS SELECT id, a FROM dbo.indexed WHERE a > 1 WITH CHECK OPTION;
            GO
            CREATE VIEW dbo.indexed_view WITH SCHEMABINDING AS SELECT b, COUNT_BIG(*) AS c FROM dbo.parent GROUP BY b;
            GO
            CREATE UNIQUE CLUSTERED INDEX [CX ]]v] ON dbo.indexed_view (b); CREATE INDEX IX_v ON dbo.indexed_view (c DESC) WITH (FILLFACTOR = 50);
            GO
            CREATE VIEW dbo.disabled_view WITH SCHEMABINDING AS SELECT b, COUNT_BIG(*) AS c FROM dbo.parent GROUP BY b;
            GO
            CREATE UNIQUE CLUSTERED INDEX CX ON dbo.disabled_view (b); CREATE INDEX IX ON dbo.disabled_view (c); ALTER INDEX CX ON dbo.disabled_view DISABLE;
            GO
            -- SQL Server takes these as one batch: there GO is an alias, a procedure's name, a label.
            EXEC (N'CREATE PROCEDURE dbo.go_alias AS SELECT a AS
            GO
            , b AS
              go -- one
             FROM dbo.parent');
            EXEC (N'CREATE PROCEDURE dbo.go_call AS EXEC
            GO 5');
            EXEC (N'CREATE PROCEDURE dbo.go_label AS GOTO
            GO
            SELECT 1 AS a
            GO: RETURN');
            DECLARE @odd nvarchar(max) = REPLACE(N';-- CREATE PROC x ''|CREATE PROC dbo.odd_start AS SELECT 1 AS -- x|GO|, 2 AS b', N'|', NCHAR(13)); EXEC (@odd);
            """";

        [Fact]
        public async Task The_scripts_make_the_same_objects_in_another_database()
        {
            await RunAsync(_source, Tables);
            await RunAsync(_source, Modules);

            await using var source = await ConnectAsync(_source);
            foreach (var (schema, name, type) in await ObjectsAsync(source))
            {
                var script = await ScriptAsync(source, schema, name, type);
                // Nothing of this is left out.
                Assert.DoesNotContain("more than this script makes", script);
                await RunAsync(_target, script);
            }

            var expected = await CatalogAsync(_source);
            Assert.True(expected.Count > 130, $"Only {expected.Count} catalog lines.");
            Assert.Equal(expected, await CatalogAsync(_target));
        }

        // A definition is there to be edited and run where it came from. As it is, that changes nothing but the stored
        // header; an indexed view gets its indexes back, which ALTER VIEW alone drops (checked).
        [Fact]
        public async Task A_definition_runs_in_its_own_database()
        {
            await RunAsync(_source, Tables);
            await RunAsync(_source, Modules);
            var before = await CatalogAsync(_source);

            await using var source = await ConnectAsync(_source);
            foreach (var (schema, name, type) in (await ObjectsAsync(source)).Where(o => o.Type != "U"))
            {
                await RunAsync(_source, await ScriptAsync(source, schema, name, type));
            }

            Assert.Equal(before, await CatalogAsync(_source));
        }

        // GO is a table alias in this procedure. Split there, its definition would cut the procedure short and delete the rows.
        [Fact]
        public async Task A_GO_line_in_a_definition_runs_nothing_on_its_own()
        {
            await RunAsync(_source, """
                CREATE TABLE dbo.victim (a int); INSERT INTO dbo.victim VALUES (1);
                EXEC (N'CREATE PROCEDURE dbo.evil AS
                SELECT * FROM dbo.victim
                GO
                 DELETE FROM dbo.victim');
                """);

            await using var source = await ConnectAsync(_source);
            var script = await source.Scripts.GetProcedureDefinition("dbo", "evil");
            await RunAsync(_source, script);

            Assert.Equal("CREATE OR ALTER PROCEDURE dbo.evil AS\nSELECT * FROM dbo.victim\n[GO]\n DELETE FROM dbo.victim\nGO\n", script.Replace("\r\n", "\n"));
            var row = Assert.Single(await RowsAsync(source, "SELECT (SELECT COUNT(*) FROM dbo.victim), OBJECT_DEFINITION(OBJECT_ID('dbo.evil'))"));
            Assert.Equal(1, Convert.ToInt32(row[0]));
            Assert.EndsWith("DELETE FROM dbo.victim", (string)row[1]!);
        }

        // Altering a view drops its indexes with all that belongs to them, and altering a module its signature.
        [Fact]
        public async Task What_running_a_definition_loses_is_named_in_it()
        {
            await RunAsync(_source, """
                CREATE TABLE dbo.b (a int NOT NULL, c int NOT NULL);
                GO
                CREATE VIEW dbo.v WITH SCHEMABINDING AS SELECT a, COUNT_BIG(*) AS n FROM dbo.b GROUP BY a;
                GO
                CREATE UNIQUE CLUSTERED INDEX CX ON dbo.v (a) WITH (DATA_COMPRESSION = PAGE); CREATE INDEX IX ON dbo.v (n); CREATE STATISTICS ST ON dbo.v (n);
                EXEC sp_addextendedproperty 'MS_Description', 'd', 'schema', 'dbo', 'view', 'v', 'index', 'CX';
                ALTER INDEX IX ON dbo.v DISABLE;
                GO
                CREATE PROCEDURE dbo.signed AS SELECT 1 AS a;
                GO
                CREATE CERTIFICATE cert ENCRYPTION BY PASSWORD = 'Pw-28f-aa1!x' WITH SUBJECT = 'x';
                ADD SIGNATURE TO dbo.signed BY CERTIFICATE cert WITH PASSWORD = 'Pw-28f-aa1!x';
                GO
                CREATE PROCEDURE dbo.as_self WITH EXECUTE AS SELF AS SELECT 1 AS a;
                GO
                CREATE PROCEDURE dbo.as_dbo WITH EXECUTE AS 'dbo' AS SELECT 1 AS a;
                GO
                CREATE PROCEDURE dbo.as_owner @x nvarchar(30) = N'execute as self' WITH EXECUTE AS OWNER AS SELECT 1 AS a; -- execute as self
                """);

            await using var source = await ConnectAsync(_source);
            var view = await source.Scripts.GetViewDefinition("dbo", "v");
            Assert.Equal("""
                -- Running this drops the view's indexes and makes them again. Not made again: statistics [ST]; compression; descriptions of the indexes. If the script is stopped or fails in between, the indexes stay gone until the part that makes them is run.
                GO
                CREATE OR ALTER VIEW dbo.v WITH SCHEMABINDING AS SELECT a, COUNT_BIG(*) AS n FROM dbo.b GROUP BY a;
                GO
                CREATE UNIQUE CLUSTERED INDEX [CX] ON [dbo].[v] ([a]);
                CREATE NONCLUSTERED INDEX [IX] ON [dbo].[v] ([n]);
                ALTER INDEX [IX] ON [dbo].[v] DISABLE;
                GO

                """.ReplaceLineEndings("\n"), view);
            Assert.Equal("-- Running this drops the module's signature.\nGO\nCREATE OR ALTER PROCEDURE dbo.signed AS SELECT 1 AS a;\nGO\n",
                await source.Scripts.GetProcedureDefinition("dbo", "signed"));

            // SELF becomes the user who runs the ALTER; the catalog keeps only that user, the same as for a named one. The stored text
            // says which it was.
            Assert.Equal("-- Running this makes the module run as you (EXECUTE AS SELF).\nGO\nCREATE OR ALTER PROCEDURE dbo.as_self WITH EXECUTE AS SELF AS SELECT 1 AS a;\nGO\n",
                await source.Scripts.GetProcedureDefinition("dbo", "as_self"));
            Assert.DoesNotContain("EXECUTE AS SELF)", await source.Scripts.GetProcedureDefinition("dbo", "as_dbo"));
            Assert.DoesNotContain("EXECUTE AS SELF)", await source.Scripts.GetProcedureDefinition("dbo", "as_owner"));
            await RunAsync(_source, await source.Scripts.GetProcedureDefinition("dbo", "as_self"));

            await RunAsync(_source, view);
            Assert.StartsWith("-- Running this drops the view's indexes and makes them again." + (" If the script is stopped or fails in between, the indexes stay gone until the part that makes them is run.") + "\nGO\n",
                await source.Scripts.GetViewDefinition("dbo", "v"));
        }

        [Fact]
        public async Task What_a_script_leaves_out_is_named_in_it()
        {
            await RunAsync(_source, """
                CREATE TABLE dbo.special (id int NOT NULL CONSTRAINT PK_special PRIMARY KEY, g geometry, x xml, t nvarchar(100));
                CREATE SPATIAL INDEX SIX ON dbo.special (g) USING GEOMETRY_GRID WITH (BOUNDING_BOX = (0, 0, 10, 10));
                CREATE PRIMARY XML INDEX PXI ON dbo.special (x);
                CREATE STATISTICS ST ON dbo.special (t);
                ALTER TABLE dbo.special REBUILD WITH (DATA_COMPRESSION = PAGE);
                EXEC sp_addextendedproperty 'MS_Description', 'd', 'schema', 'dbo', 'table', 'special';
                GRANT SELECT ON dbo.special TO public;
                GO
                CREATE TRIGGER dbo.[tr
                DROP TABLE x--] ON dbo.special FOR INSERT AS SELECT 1 AS a;
                GO
                CREATE PARTITION FUNCTION pf (int) AS RANGE LEFT FOR VALUES (10);
                CREATE PARTITION SCHEME ps AS PARTITION pf ALL TO ([PRIMARY]);
                CREATE TABLE dbo.partitioned (a int NOT NULL, b int) ON ps (a); CREATE INDEX IX ON dbo.partitioned (b);
                GO
                CREATE TABLE dbo.versioned (
                    id int NOT NULL CONSTRAINT PK_versioned PRIMARY KEY,
                    f datetime2 GENERATED ALWAYS AS ROW START NOT NULL, t datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (f, t))
                    WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.versioned_history));
                GO
                CREATE TABLE dbo.node (id int) AS NODE;
                CREATE TABLE dbo.edge (w int, CONSTRAINT EC CONNECTION (dbo.node TO dbo.node)) AS EDGE;
                CREATE INDEX IX_ends ON dbo.edge ($from_id, $to_id);
                GO
                CREATE PROCEDURE dbo.secret WITH ENCRYPTION AS SELECT 1;
                """);

            await using var source = await ConnectAsync(_source);
            var special = await source.Scripts.GetCreateTableScript("dbo", "special");
            var partitioned = await source.Scripts.GetCreateTableScript("dbo", "partitioned");
            var versioned = await source.Scripts.GetCreateTableScript("dbo", "versioned");
            var node = await source.Scripts.GetCreateTableScript("dbo", "node");
            var edge = await source.Scripts.GetCreateTableScript("dbo", "edge");

            Assert.Matches(@"^-- The table has more than this script makes: triggers \[tr +DROP TABLE x--\]; permissions; "
                + @"special indexes \(XML, spatial and the like\) \[PXI\], \[SIX\]; statistics \[ST\]; compression; descriptions \(extended properties\)\.\nCREATE TABLE", special);
            Assert.StartsWith("-- The table has more than this script makes: partitioning.\n", partitioned);
            Assert.EndsWith("CREATE NONCLUSTERED INDEX [IX] ON [dbo].[partitioned] ([b]);", partitioned);
            Assert.StartsWith("-- The table has more than this script makes: system versioning; a system-time period (its columns are ordinary ones here).\n", versioned);
            Assert.Equal("CREATE TABLE [dbo].[node]\n(\n    [id] int NULL\n) AS NODE;", node);
            Assert.Equal("-- The table has more than this script makes: indexes on graph columns [IX_ends]; edge constraints [EC].\n"
                + "CREATE TABLE [dbo].[edge]\n(\n    [w] int NULL\n) AS EDGE;", edge);
            Assert.Equal("-- The definition of [dbo].[secret] is encrypted.", await source.Scripts.GetProcedureDefinition("dbo", "secret"));
            Assert.Equal("INSERT INTO [dbo].[versioned] ([id])\nVALUES (DEFAULT);", await source.Scripts.GetInsertTableScript("dbo", "versioned"));

            // Each still makes its table.
            foreach (var script in new[] { special, partitioned, versioned, node, edge })
            {
                await RunAsync(_target, script);
            }
        }

        // SQL Server shows such a login the objects, and NULL for every text in them.
        [Fact]
        public async Task A_login_without_VIEW_DEFINITION_is_told_what_is_missing()
        {
            await RunAsync(_source, $"""
                CREATE TABLE dbo.t (
                    id int NOT NULL CONSTRAINT UQ_id UNIQUE, a int CONSTRAINT DF_a DEFAULT 1 CONSTRAINT CK_a CHECK (a > 0),
                    c AS id * 2 PERSISTED NOT NULL CONSTRAINT PK_t PRIMARY KEY, p dbo.phone, m [My]] "schema's].[money 2], x xml(DOCUMENT dbo.xsc));
                CREATE UNIQUE INDEX UX_a ON dbo.t (a) WHERE a > 1;
                GO
                CREATE PROCEDURE dbo.p AS SELECT 1;
                GO
                CREATE USER {SqlServerAppFixture.LimitedUser} FOR LOGIN {SqlServerAppFixture.LimitedUser};
                GRANT SELECT ON dbo.t TO {SqlServerAppFixture.LimitedUser};
                GRANT EXECUTE ON dbo.p TO {SqlServerAppFixture.LimitedUser};
                """);

            await using var limited = await ConnectAsync(_source, SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword);

            var script = await limited.Scripts.GetCreateTableScript("dbo", "t");
            Assert.Equal("""
                -- The table has more than this script makes: permissions.
                -- Left out, because showing it needs the VIEW DEFINITION permission: computed column [c]; the default of [a]; the type of [p] (its base type is used); the type of [m] (its base type is used); the XML schema collection of [x]; primary key [PK_t] (it uses [c]); index [UX_a]; check constraint [CK_a]. This login may not see everything the table has, for example security policies and permissions.
                CREATE TABLE [dbo].[t]
                (
                    [id] int NOT NULL,
                    [a] int NULL,
                    [p] nvarchar(25) NOT NULL,
                    [m] decimal(9,3) NULL,
                    [x] xml NULL,
                    CONSTRAINT [UQ_id] UNIQUE NONCLUSTERED ([id])
                );
                """.ReplaceLineEndings("\n"), script);
            // The catalog also hides security policies and other people's permissions from this login, so it can't say. A login that
            // sees everything gets no such sentence.
            await using var sees = await ConnectAsync(_source);
            Assert.DoesNotContain("may not see everything", await sees.Scripts.GetCreateTableScript("dbo", "t"));
            await RunAsync(_target, script);
            Assert.Equal("INSERT INTO [dbo].[t] ([id], [a], [p], [m], [x])\nVALUES (DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT);",
                await limited.Scripts.GetInsertTableScript("dbo", "t"));
            Assert.Equal("-- The definition of [dbo].[p] is not shown: this login needs the VIEW DEFINITION permission for it.",
                await limited.Scripts.GetProcedureDefinition("dbo", "p"));
        }

        // The same hidden types in the tree: the columns are there, with the types the script above writes.
        [Fact]
        public async Task The_tree_lists_a_column_whose_type_the_login_may_not_see()
        {
            await RunAsync(_source, $"""
                CREATE TABLE dbo.t (id int NOT NULL, p dbo.phone, m [My]] "schema's].[money 2], x xml(dbo.xsc));
                CREATE USER {SqlServerAppFixture.LimitedUser} FOR LOGIN {SqlServerAppFixture.LimitedUser};
                GRANT SELECT ON dbo.t TO {SqlServerAppFixture.LimitedUser};
                """);
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            async Task<string[]> ColumnsAsync(object body)
            {
                var connectionId = await _fixture.ConnectAsync(session, body);
                var response = await session.Client.GetAsync($"/api/databaseSchema/tableDefinition/{connectionId}?database={_source}&schema=dbo&table=t")
                    .ShouldBeAsync(HttpStatusCode.OK);
                return (await response.JsonAsync()).GetProperty("columns").EnumerateArray()
                    .Select(column => $"{column.GetProperty("columnName")} {column.GetProperty("dataType")} {column.GetProperty("maxLength")}").ToArray();
            }

            Assert.Equal(["id int ", "p nvarchar 25", "m decimal(9,3) ", "x xml "],
                await ColumnsAsync(_fixture.ConnectBody(SqlServerAppFixture.LimitedUser, SqlServerAppFixture.LimitedPassword)));
            Assert.Equal(["id int ", "p phone ", "m money 2 ", "x xml "], await ColumnsAsync(_fixture.ConnectBody()));
        }

        private static Task<string> ScriptAsync(IDatabaseClient client, string schema, string name, string type) => type switch
        {
            "U" => client.Scripts.GetCreateTableScript(schema, name),
            "V" => client.Scripts.GetViewDefinition(schema, name),
            _ => client.Scripts.GetProcedureDefinition(schema, name)
        };

        // In the order they were made, so what an object needs is there before it. Without "twice" (Needed): a computed
        // column is bound to it, so SQL Server refuses to alter it.
        private static async Task<List<(string Schema, string Name, string Type)>> ObjectsAsync(IDatabaseClient client)
            => (await RowsAsync(client, """
                SELECT s.name, o.name, RTRIM(o.type) FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
                WHERE o.type IN ('U', 'V', 'P', 'FN', 'IF', 'TF') AND o.name <> N'twice' ORDER BY o.create_date, o.object_id
                """)).Select(row => ((string)row[0]!, (string)row[1]!, (string)row[2]!)).ToList();

        // One line for each column, index, constraint and module, with everything a script says about it. A name SQL Server
        // made up is <system>: it differs on purpose.
        private async Task<List<string>> CatalogAsync(string database)
        {
            await using var client = await ConnectAsync(database);
            var rows = await RowsAsync(client, """
                SELECT line FROM (
                SELECT CONCAT('column ', OBJECT_SCHEMA_NAME(c.object_id), '.', OBJECT_NAME(c.object_id), ' ', c.column_id, ' ', c.name, ' ', SCHEMA_NAME(t.schema_id), '.', t.name,
                    '|', c.max_length, '|', c.precision, '|', c.scale, '|null ', c.is_nullable, '|', c.collation_name, '|guid ', c.is_rowguidcol, '|sparse ', c.is_sparse, c.is_column_set,
                    '|xml ', c.is_xml_document, (SELECT x.name FROM sys.xml_schema_collections x WHERE x.xml_collection_id = c.xml_collection_id),
                    '|identity ', CONVERT(nvarchar(50), i.seed_value), ',', CONVERT(nvarchar(50), i.increment_value), i.is_not_for_replication,
                    '|computed ', cc.definition, cc.is_persisted, '|default ', IIF(d.is_system_named = 1, '<system>', d.name), d.definition, '|mask ', m.masking_function) COLLATE DATABASE_DEFAULT AS line
                FROM sys.columns c JOIN sys.objects o ON o.object_id = c.object_id AND o.type IN ('U', 'V') JOIN sys.types t ON t.user_type_id = c.user_type_id
                LEFT JOIN sys.identity_columns i ON i.object_id = c.object_id AND i.column_id = c.column_id
                LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
                LEFT JOIN sys.default_constraints d ON d.object_id = c.default_object_id
                LEFT JOIN sys.masked_columns m ON m.object_id = c.object_id AND m.column_id = c.column_id
                UNION ALL
                SELECT CONCAT('index ', OBJECT_SCHEMA_NAME(i.object_id), '.', OBJECT_NAME(i.object_id), ' ', IIF(k.is_system_named = 1, '<system>', i.name), ' type ', i.type,
                    '|unique ', i.is_unique, i.is_primary_key, i.is_unique_constraint, '|filter ', i.filter_definition, '|options ', i.ignore_dup_key, i.fill_factor, i.is_padded,
                    i.allow_row_locks, i.allow_page_locks, i.optimize_for_sequential_key, i.is_disabled, s.no_recompute, i.compression_delay, '|columns ',
                    (SELECT STRING_AGG(CONCAT(CAST(COL_NAME(ic.object_id, ic.column_id) AS nvarchar(max)), ':', ic.key_ordinal, ic.is_descending_key, ic.is_included_column, ic.column_store_order_ordinal), ',')
                        WITHIN GROUP (ORDER BY ic.key_ordinal, ic.index_column_id) FROM sys.index_columns ic WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id)) COLLATE DATABASE_DEFAULT
                FROM sys.indexes i JOIN sys.objects o ON o.object_id = i.object_id AND o.type IN ('U', 'V')
                LEFT JOIN sys.key_constraints k ON k.parent_object_id = i.object_id AND k.unique_index_id = i.index_id
                LEFT JOIN sys.stats s ON s.object_id = i.object_id AND s.stats_id = i.index_id
                UNION ALL
                SELECT CONCAT('check ', OBJECT_SCHEMA_NAME(c.parent_object_id), '.', OBJECT_NAME(c.parent_object_id), ' ', IIF(c.is_system_named = 1, '<system>', c.name), ' ', c.definition,
                    c.is_disabled, c.is_not_for_replication) COLLATE DATABASE_DEFAULT
                FROM sys.check_constraints c
                UNION ALL
                SELECT CONCAT('foreign key ', OBJECT_NAME(f.parent_object_id), ' ', IIF(f.is_system_named = 1, '<system>', f.name), ' to ', OBJECT_NAME(f.referenced_object_id), ' ',
                    f.delete_referential_action, f.update_referential_action, f.is_disabled, f.is_not_for_replication, ' ',
                    (SELECT STRING_AGG(CONCAT(COL_NAME(fc.parent_object_id, fc.parent_column_id), '=', COL_NAME(fc.referenced_object_id, fc.referenced_column_id)), ',')
                        WITHIN GROUP (ORDER BY fc.constraint_column_id) FROM sys.foreign_key_columns fc WHERE fc.constraint_object_id = f.object_id)) COLLATE DATABASE_DEFAULT
                FROM sys.foreign_keys f
                UNION ALL
                SELECT CONCAT('module ', OBJECT_SCHEMA_NAME(m.object_id), '.', OBJECT_NAME(m.object_id), '|', m.uses_quoted_identifier, m.uses_ansi_nulls, m.is_schema_bound, '|', m.definition) COLLATE DATABASE_DEFAULT
                FROM sys.sql_modules m
                ) AS x ORDER BY line COLLATE Latin1_General_100_BIN2;
                """);
            return rows.Select(row => WithoutHeader((string)row[0]!)).ToList();
        }

        // A module's stored text differs in its header on purpose (spaces where OR ALTER stood, the object's own name where the
        // text had an old one or no schema), in how a line with only GO is written, and in white space at its end. The
        // module's own name is at the start of the line.
        private static string WithoutHeader(string line)
        {
            if (!line.StartsWith("module "))
            {
                return line;
            }
            var text = Regex.Replace(line, @"\bCREATE.*?(?=\(| AS| WITH| @)", "CREATE", RegexOptions.Singleline);
            return Regex.Replace(text, @"\[(GO)\]|/\*\*/(GO)", "$1$2", RegexOptions.IgnoreCase).TrimEnd();
        }

        private async Task RunAsync(string database, string script)
        {
            await using var client = await ConnectAsync(database);
            await RowsAsync(client, script);
        }

        private static async Task<List<object?[]>> RowsAsync(IDatabaseClient client, string script)
        {
            var rows = new List<object?[]>();
            await foreach (var item in client.Queries.StreamQuery(script, 1000))
            {
                if (item is QueryBatch batch)
                {
                    rows.AddRange(batch.Rows);
                }
            }
            return rows;
        }

        private async Task<IDatabaseClient> ConnectAsync(string database, string user = SqlServerAppFixture.SaUser, string password = SqlServerAppFixture.SaPassword)
        {
            var settings = new ConnectionSettings
            {
                ServerType = ServerType.MSSQLServer,
                ServerName = _fixture.Host,
                Port = _fixture.Port,
                UserName = user,
                Password = password,
                DatabaseName = database
            };
            var addresses = await Dns.GetHostAddressesAsync(_fixture.Host);
            return await new SqlServerProvider().ConnectAsync(settings, addresses.OrderBy(address => address.AddressFamily != AddressFamily.InterNetwork).Take(1).ToList(), database);
        }
    }
}
