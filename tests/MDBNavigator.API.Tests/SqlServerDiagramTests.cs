using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // SQL Server's side of DiagramTests. Each fact makes its own objects through the execute endpoint, reads the diagram, and
    // drops them again, so the other tests' tables are never touched.
    [Collection(SqlServerCollection.Name)]
    public class SqlServerDiagramTests
    {
        private readonly SqlServerAppFixture _fixture;

        public SqlServerDiagramTests(SqlServerAppFixture fixture) => _fixture = fixture;

        private async Task<JsonElement> GetDiagramAsync(object? connectBody = null, string database = SqlServerAppFixture.Database)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, connectBody);
            var response = await session.Client.GetAsync($"/api/databaseSchema/diagram/{connectionId}?database={database}").ShouldBeAsync(HttpStatusCode.OK);
            return await response.JsonAsync();
        }

        // Runs the create script, reads the diagram, and runs the drop script whatever happens.
        private async Task<JsonElement> DiagramWithAsync(string createScript, string dropScript, object? connectBody = null, string database = SqlServerAppFixture.Database)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var admin = await _fixture.ConnectAsync(session);
            await using var hub = await session.ListenAsync();

            try
            {
                var create = await SqlServerAppFixture.RunAsync(session, admin, createScript, hub);
                Assert.Equal("Completed", create.Finished.GetProperty("status").GetString());

                return await GetDiagramAsync(connectBody, database);
            }
            finally
            {
                await SqlServerAppFixture.RunAsync(session, admin, dropScript, hub);
            }
        }

        private static JsonElement Table(JsonElement diagram, string name, string schema = "dbo")
            => diagram.GetProperty("tables").EnumerateArray().Single(table =>
                table.GetProperty("schema").GetString() == schema && table.GetProperty("name").GetString() == name);

        // "schema.table(columns) > schema.table(columns)" by the key's name.
        private static Dictionary<string, string> KeysFrom(JsonElement diagram, string table)
            => diagram.GetProperty("foreignKeys").EnumerateArray()
                .Where(key => key.GetProperty("fromTable").GetString() == table)
                .ToDictionary(key => key.GetProperty("name").GetString()!, key => $"{End(key, "from")} > {End(key, "to")}");

        private static string End(JsonElement key, string end)
            => $"{key.GetProperty(end + "Schema").GetString()}.{key.GetProperty(end + "Table").GetString()}"
                + $"({string.Join(",", key.GetProperty(end + "Columns").EnumerateArray().Select(c => c.GetString()))})";

        private static List<string> Flags(JsonElement table, string flag)
            => table.GetProperty("columns").EnumerateArray().Where(c => c.GetProperty(flag).GetBoolean()).Select(c => c.GetProperty("name").GetString()!).ToList();

        [Fact]
        public async Task Tables_come_with_their_columns_and_foreign_keys()
        {
            var diagram = await DiagramWithAsync(
                """
                create table diagram_parent (id int not null primary key, code varchar(10) not null unique);
                create table diagram_child (
                    id int not null primary key,
                    parent_id int not null constraint diagram_fk_parent references diagram_parent(id),
                    other_parent_id int constraint diagram_fk_other references diagram_parent(id),
                    parent_code varchar(10) constraint diagram_fk_code references diagram_parent(code),
                    twice as (id * 2));
                -- Switched off, but it still says how the tables belong together.
                alter table diagram_child nocheck constraint diagram_fk_other;
                """,
                "drop table if exists diagram_child, diagram_parent;");

            var child = Table(diagram, "diagram_child");
            Assert.Equal(["id", "parent_id", "other_parent_id", "parent_code", "twice"], child.GetProperty("columns").Strings("name"));
            Assert.Equal(["int", "int", "int", "varchar(10)", "int"], child.GetProperty("columns").Strings("dataType"));
            Assert.Equal(["id"], Flags(child, "isPrimaryKey"));
            Assert.Equal(["other_parent_id", "parent_code", "twice"], Flags(child, "isNullable"));
            // A unique constraint is no primary key.
            Assert.Equal(["id"], Flags(Table(diagram, "diagram_parent"), "isPrimaryKey"));

            Assert.Equal(new Dictionary<string, string>
            {
                ["diagram_fk_parent"] = "dbo.diagram_child(parent_id) > dbo.diagram_parent(id)",
                ["diagram_fk_other"] = "dbo.diagram_child(other_parent_id) > dbo.diagram_parent(id)",
                ["diagram_fk_code"] = "dbo.diagram_child(parent_code) > dbo.diagram_parent(code)",
            }, KeysFrom(diagram, "diagram_child"));
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
        }

        [Fact]
        public async Task A_key_over_two_columns_is_one_key_with_both_columns_in_order()
        {
            var diagram = await DiagramWithAsync(
                """
                create table diagram_pair (a int not null, b int not null, primary key (b, a));
                create table diagram_pair_user (id int primary key, y int, x int, constraint diagram_fk_pair foreign key (x, y) references diagram_pair (b, a));
                """,
                "drop table if exists diagram_pair_user, diagram_pair;");

            Assert.Equal("dbo.diagram_pair_user(x,y) > dbo.diagram_pair(b,a)", Assert.Single(KeysFrom(diagram, "diagram_pair_user")).Value);
            Assert.Equal(["a", "b"], Flags(Table(diagram, "diagram_pair"), "isPrimaryKey"));
        }

        [Fact]
        public async Task A_table_can_reference_itself()
        {
            var diagram = await DiagramWithAsync(
                "create table diagram_node (id int primary key, parent_id int references diagram_node(id));",
                "drop table if exists diagram_node;");

            Assert.Equal("dbo.diagram_node(parent_id) > dbo.diagram_node(id)", Assert.Single(KeysFrom(diagram, "diagram_node")).Value);
        }

        [Fact]
        public async Task The_sample_tables_are_there_and_views_are_not()
        {
            var diagram = await GetDiagramAsync();

            Assert.Equal(["id", "name", "note"], Table(diagram, "smoke_items").GetProperty("columns").Strings("name"));
            Assert.Empty(KeysFrom(diagram, "smoke_items"));
            Assert.DoesNotContain(diagram.GetProperty("tables").Strings("name"), name => name == "smoke_items_view");
            // A name with capitals, spaces, a quote and a bracket, in a schema of its own.
            Assert.Equal(["Order Id", "Note"], Table(diagram, SqlServerAppFixture.QuotedTable, SqlServerAppFixture.QuotedSchema).GetProperty("columns").Strings("name"));
            Assert.Equal(
                ["int", "nvarchar(20)", "varchar(10)", "nvarchar(max)", "varbinary(max)", "decimal(10,2)", "datetime2(3)", "schema_phone", "sysname", "int"],
                Table(diagram, "schema_types").GetProperty("columns").Strings("dataType"));
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
            Assert.Equal("smoke", diagram.GetProperty("databaseName").GetString());
        }

        // A case-sensitive database of its own, with the same name in two cases and in two schemas, and the kinds of table
        // PostgreSQL doesn't have: graph tables, of which an edge can have no columns of its own, and a temporal table with
        // its history.
        [Fact]
        public async Task Names_that_differ_in_case_or_schema_and_graph_and_temporal_tables()
        {
            var diagram = await DiagramWithAsync(
                """
                create database diagram_exact collate Latin1_General_CS_AS;
                go
                use diagram_exact;
                go
                create schema sales;
                go
                create table dbo.film (id int not null primary key);
                create table dbo.Film (Id int not null primary key, film_id int constraint fk_film references dbo.film (id));
                create table sales.film (id int not null primary key, film_id int constraint fk_film references dbo.Film (Id));
                create table dbo.person (id int not null primary key, film_id int constraint fk_person references dbo.film (id)) as node;
                create table dbo.likes as edge;
                create table dbo.price (id int not null primary key, film_id int not null constraint fk_price references sales.film (id),
                    valid_from datetime2(0) generated always as row start hidden not null, valid_to datetime2(0) generated always as row end hidden not null,
                    period for system_time (valid_from, valid_to)) with (system_versioning = on (history_table = dbo.price_history));
                """,
                """
                use master;
                if db_id(N'diagram_exact') is not null alter database diagram_exact set single_user with rollback immediate;
                drop database if exists diagram_exact;
                """,
                database: "diagram_exact");

            // Sorted: where film and Film stand to each other is the collation's matter.
            Assert.Equal(["dbo.Film", "dbo.film", "dbo.likes", "dbo.person", "dbo.price", "dbo.price_history", "sales.film"],
                diagram.GetProperty("tables").EnumerateArray().Select(t => $"{t.GetProperty("schema").GetString()}.{t.GetProperty("name").GetString()}").Order(StringComparer.Ordinal));
            Assert.Equal(["Id", "film_id"], Table(diagram, "Film").GetProperty("columns").Strings("name"));
            Assert.Equal(["id", "film_id"], Table(diagram, "person").GetProperty("columns").Strings("name"));
            Assert.Empty(Table(diagram, "likes").GetProperty("columns").EnumerateArray());
            Assert.Equal(["id", "film_id", "valid_from", "valid_to"], Table(diagram, "price").GetProperty("columns").Strings("name"));

            // A key's name is unique in its schema only.
            Assert.Equal(
                ["dbo.Film(film_id) > dbo.film(id)", "dbo.person(film_id) > dbo.film(id)", "dbo.price(film_id) > sales.film(id)", "sales.film(film_id) > dbo.Film(Id)"],
                diagram.GetProperty("foreignKeys").EnumerateArray().Select(key => $"{End(key, "from")} > {End(key, "to")}").Order(StringComparer.Ordinal));
        }

        // The 200-table limit cuts the temporal history tables first, though a history table can sort first by name (an
        // unnamed one is MSSQL_TemporalHistoryFor_<id>). A database of its own, with exactly 200 tables besides the history
        // tables: sorted by name alone, the last of them would be cut instead.
        [Fact]
        public async Task The_table_limit_cuts_the_temporal_history_tables_first()
        {
            var diagram = await DiagramWithAsync(
                """
                create database diagram_history;
                go
                use diagram_history;
                go
                create table dbo.price (id int not null primary key,
                    valid_from datetime2(0) generated always as row start hidden not null, valid_to datetime2(0) generated always as row end hidden not null,
                    period for system_time (valid_from, valid_to)) with (system_versioning = on (history_table = dbo.a_history));
                create table dbo.cost (id int not null primary key,
                    valid_from datetime2(0) generated always as row start hidden not null, valid_to datetime2(0) generated always as row end hidden not null,
                    period for system_time (valid_from, valid_to)) with (system_versioning = on);
                declare @i int = 0, @sql nvarchar(max);
                while @i < 198
                begin
                    set @sql = N'create table dbo.t' + right(N'000' + cast(@i as nvarchar(3)), 3) + N' (id int not null)';
                    exec (@sql);
                    set @i += 1;
                end
                """,
                """
                use master;
                if db_id(N'diagram_history') is not null alter database diagram_history set single_user with rollback immediate;
                drop database if exists diagram_history;
                """,
                database: "diagram_history");

            var names = diagram.GetProperty("tables").Strings("name");
            Assert.Equal(200, names.Length);
            Assert.Contains("price", names);
            Assert.Contains("cost", names);
            Assert.Contains("t197", names);
            Assert.DoesNotContain("a_history", names);
            Assert.DoesNotContain(names, name => name.StartsWith("MSSQL_TemporalHistoryFor_", StringComparison.Ordinal));
            Assert.True(diagram.GetProperty("truncated").GetBoolean());
        }

        // 21 tables of 1,000 columns: the query reads one row more than the limit, which is how it knows that there are
        // more. Without that row the 20 tables that fit would be taken for the whole database.
        [Fact]
        public async Task The_column_limit_leaves_out_the_table_it_cuts_whole()
        {
            var diagram = await DiagramWithAsync(
                """
                create database diagram_columns;
                go
                use diagram_columns;
                go
                declare @columns nvarchar(max) = (select string_agg(cast(N'c' + cast(n as nvarchar(4)) + N' int' as nvarchar(max)), N',')
                    from (select top (1000) row_number() over (order by (select null)) as n from sys.all_objects a cross join sys.all_objects b) numbers);
                declare @i int = 1, @sql nvarchar(max);
                while @i <= 21
                begin
                    set @sql = N'create table dbo.wide' + right(N'00' + cast(@i as nvarchar(2)), 2) + N' (' + @columns + N')';
                    exec (@sql);
                    set @i += 1;
                end
                """,
                """
                use master;
                if db_id(N'diagram_columns') is not null alter database diagram_columns set single_user with rollback immediate;
                drop database if exists diagram_columns;
                """,
                database: "diagram_columns");

            var tables = diagram.GetProperty("tables").EnumerateArray().ToList();
            Assert.Equal(20, tables.Count);
            Assert.All(tables, table => Assert.Equal(1_000, table.GetProperty("columns").GetArrayLength()));
            Assert.True(diagram.GetProperty("truncated").GetBoolean());
        }

        // A login sees the tables it has a permission on, the hidden type's base type, and no key to a table it may not see.
        [Fact]
        public async Task A_login_sees_its_own_tables_and_the_keys_between_them()
        {
            const string password = "Keys-only-28";
            var diagram = await DiagramWithAsync(
                $"""
                create table diagram_seen (id int not null primary key);
                create table diagram_hidden (id int not null primary key);
                create table diagram_mine (id int not null primary key, phone dbo.schema_phone,
                    seen_id int constraint diagram_fk_seen references diagram_seen(id),
                    hidden_id int constraint diagram_fk_hidden references diagram_hidden(id));
                create login diagram_login with password = N'{password}', default_database = smoke;
                create user diagram_login for login diagram_login;
                grant select on diagram_mine to diagram_login;
                grant select on diagram_seen to diagram_login;
                """,
                """
                declare @kill nvarchar(max) = N'';
                select @kill += N'kill ' + cast(session_id as nvarchar(10)) + N';' from sys.dm_exec_sessions where login_name = N'diagram_login';
                exec (@kill);
                go
                drop table if exists diagram_mine, diagram_hidden, diagram_seen;
                drop user if exists diagram_login;
                drop login diagram_login;
                """,
                _fixture.ConnectBody("diagram_login", password));

            Assert.Equal(["diagram_mine", "diagram_seen"], diagram.GetProperty("tables").Strings("name"));
            Assert.Equal(["int", "nvarchar(25)", "int", "int"], Table(diagram, "diagram_mine").GetProperty("columns").Strings("dataType"));
            Assert.Equal(["id"], Flags(Table(diagram, "diagram_mine"), "isPrimaryKey"));
            Assert.Equal("dbo.diagram_mine(seen_id) > dbo.diagram_seen(id)", Assert.Single(KeysFrom(diagram, "diagram_mine")).Value);
        }

        // msdb has hundreds of tables and keys, all shipped with SQL Server; the tree leaves them out too.
        [Fact]
        public async Task The_tables_SQL_Server_ships_are_left_out()
        {
            var diagram = await GetDiagramAsync(database: "msdb");

            Assert.Empty(diagram.GetProperty("tables").EnumerateArray());
            Assert.Empty(diagram.GetProperty("foreignKeys").EnumerateArray());
        }

        [Fact]
        public async Task An_unknown_connection_is_refused()
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.GetAsync($"/api/databaseSchema/diagram/{Guid.NewGuid()}?database=smoke").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("Not Connected", await response.ErrorMessageAsync());
        }
    }
}
