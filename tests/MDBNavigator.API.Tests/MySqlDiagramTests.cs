using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // MySQL's and MariaDB's side of DiagramTests; mirrors SqlServerDiagramTests. Written once, run against both servers; where
    // they differ, the expected values pick by IsMariaDb. A fact that needs objects of its own makes them in databases of its own
    // (diagram_...) as root and drops them again, also when it fails: the other tests expect smoke and its neighbours as the
    // fixture made them. The containers run with lower_case_table_names 0, so names that differ only in case are two names.
    public abstract class MySqlDiagramTests
    {
        private readonly MySqlServerFixture _fixture;

        protected MySqlDiagramTests(MySqlServerFixture fixture) => _fixture = fixture;

        private async Task<JsonElement> GetDiagramAsync(string database = MySqlServerFixture.Database, object? connectBody = null)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, connectBody);
            var response = await session.Client.GetAsync($"/api/databaseSchema/diagram/{connectionId}?database={Uri.EscapeDataString(database)}")
                .ShouldBeAsync(HttpStatusCode.OK);
            return await response.JsonAsync();
        }

        // Runs drop, then create, reads, and runs drop again whatever happens. SET NAMES: the client in MySQL's container doesn't
        // take the script for UTF-8 by itself. A drop that removes databases with keys between them turns foreign_key_checks off
        // first: MySQL refuses to drop a database another one's key points into (error 3730).
        private async Task<T> WithAsync<T>(string create, string drop, Func<Task<T>> read)
        {
            await _fixture.RunScriptAsync("SET NAMES utf8mb4;\n" + drop);
            try
            {
                await _fixture.RunScriptAsync("SET NAMES utf8mb4;\n" + create);
                return await read();
            }
            finally
            {
                await _fixture.RunScriptAsync("SET NAMES utf8mb4;\n" + drop);
            }
        }

        private static JsonElement Table(JsonElement diagram, string name)
            => diagram.GetProperty("tables").EnumerateArray().Single(table => table.GetProperty("name").GetString() == name);

        private static string[] Flags(JsonElement table, string flag)
            => table.GetProperty("columns").EnumerateArray().Where(c => c.GetProperty(flag).GetBoolean()).Select(c => c.GetProperty("name").GetString()!).ToArray();

        // "schema.table(columns) > schema.table(columns)" by the key's name.
        private static Dictionary<string, string> Keys(JsonElement diagram)
            => diagram.GetProperty("foreignKeys").EnumerateArray()
                .ToDictionary(key => key.GetProperty("name").GetString()!, key => $"{End(key, "from")} > {End(key, "to")}");

        private static string End(JsonElement key, string end)
            => $"{key.GetProperty(end + "Schema").GetString()}.{key.GetProperty(end + "Table").GetString()}"
                + $"({string.Join(",", key.GetProperty(end + "Columns").EnumerateArray().Select(c => c.GetString()))})";

        // MariaDB still writes the display width MySQL 8 dropped.
        private string Int => _fixture.IsMariaDb ? "int(11)" : "int";

        [Fact]
        public async Task The_sample_tables_come_with_their_columns_and_keys_and_views_do_not()
        {
            var diagram = await GetDiagramAsync();

            // MariaDB: the table with history is a table, its sequence is not. MySQL: the table with an index on an expression.
            Assert.Equal(_fixture.IsMariaDb
                    ? ["Mixed `Case`", "schema_same_name", "schema_types", "schema_versioned", "smoke_items"]
                    : ["Mixed `Case`", "schema_functional", "schema_same_name", "schema_types", "smoke_items"],
                diagram.GetProperty("tables").Strings("name"));
            Assert.All(diagram.GetProperty("tables").EnumerateArray(), table => Assert.Equal("smoke", table.GetProperty("schema").GetString()));

            var items = Table(diagram, "smoke_items");
            Assert.Equal(["id", "name", "note"], items.GetProperty("columns").Strings("name"));
            Assert.Equal([Int, "varchar(50)", "text"], items.GetProperty("columns").Strings("dataType"));
            Assert.Equal(["id"], Flags(items, "isPrimaryKey"));
            Assert.Equal(["note"], Flags(items, "isNullable"));

            // The full type as the server writes it; a unique key is no primary key.
            var types = Table(diagram, "schema_types");
            Assert.Equal(_fixture.IsMariaDb
                    ? ["int(10) unsigned", "bigint(20) unsigned", "tinyint(1)", "varchar(10)", "enum('A','b''c')", "decimal(10,2)", "datetime(3)", "longtext", "decimal(12,2)", "int(11)", "int(11)", "int(11)"]
                    : ["int unsigned", "bigint unsigned", "tinyint(1)", "varchar(10)", "enum('A','b''c')", "decimal(10,2)", "datetime(3)", "json", "decimal(12,2)", "int", "int", "int"],
                types.GetProperty("columns").Strings("dataType"));
            Assert.Equal(["id"], Flags(types, "isPrimaryKey"));
            Assert.Equal(["Order Id", "No\"te"], Table(diagram, "Mixed `Case`").GetProperty("columns").Strings("name"));

            // FK_other points to schema_other, another database. x is the name of a unique key and of a foreign key there.
            Assert.Equal(new Dictionary<string, string>
            {
                ["FK_item"] = "smoke.schema_types(item_id) > smoke.smoke_items(id)",
                ["x"] = "smoke.schema_same_name(a) > smoke.smoke_items(id)",
            }, Keys(diagram));
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
            Assert.Equal("smoke", diagram.GetProperty("databaseName").GetString());
        }

        // A key written with other cases than the columns have (parentid, ID): the server gives the columns' own names. ON DELETE
        // and ON UPDATE don't change what is drawn.
        [Fact]
        public async Task Keys_over_one_or_two_columns_to_a_primary_or_unique_key_or_to_their_own_table()
        {
            var diagram = await WithAsync(
                """
                CREATE DATABASE diagram_keys;
                USE diagram_keys;
                CREATE TABLE parent (id int NOT NULL PRIMARY KEY, code varchar(10) NOT NULL, CONSTRAINT uq_code UNIQUE (code));
                CREATE TABLE child (
                    Id int unsigned zerofill NOT NULL AUTO_INCREMENT PRIMARY KEY,
                    ParentId int NOT NULL,
                    other_parent int NULL,
                    pcode varchar(10) NULL,
                    twice int GENERATED ALWAYS AS (ParentId * 2) VIRTUAL,
                    secret int NULL INVISIBLE,
                    CONSTRAINT fk_parent FOREIGN KEY (parentid) REFERENCES parent (ID) ON DELETE CASCADE,
                    CONSTRAINT fk_other FOREIGN KEY (other_parent) REFERENCES parent (id) ON UPDATE CASCADE,
                    CONSTRAINT fk_code FOREIGN KEY (pcode) REFERENCES parent (code));
                CREATE TABLE pair (a int NOT NULL, b int NOT NULL, PRIMARY KEY (b, a));
                CREATE TABLE pair_user (id int NOT NULL PRIMARY KEY, y int NULL, x int NULL, CONSTRAINT fk_pair FOREIGN KEY (x, y) REFERENCES pair (b, a));
                CREATE TABLE node (id int NOT NULL PRIMARY KEY, parent_id int NULL, CONSTRAINT fk_node FOREIGN KEY (parent_id) REFERENCES node (id));
                -- Unique and NOT NULL without a primary key: the server's COLUMN_KEY calls this PRI, the diagram doesn't.
                CREATE TABLE uniq_only (a int NOT NULL, CONSTRAINT uq_a UNIQUE (a));
                """,
                "DROP DATABASE IF EXISTS diagram_keys;",
                () => GetDiagramAsync("diagram_keys"));

            var child = Table(diagram, "child");
            Assert.Equal(["Id", "ParentId", "other_parent", "pcode", "twice", "secret"], child.GetProperty("columns").Strings("name"));
            Assert.Equal(["int(10) unsigned zerofill", Int, Int, "varchar(10)", Int, Int],
                child.GetProperty("columns").Strings("dataType"));
            Assert.Equal(["Id"], Flags(child, "isPrimaryKey"));
            Assert.Equal(["other_parent", "pcode", "twice", "secret"], Flags(child, "isNullable"));
            Assert.Equal(["a", "b"], Flags(Table(diagram, "pair"), "isPrimaryKey"));
            Assert.Empty(Flags(Table(diagram, "uniq_only"), "isPrimaryKey"));

            Assert.Equal(new Dictionary<string, string>
            {
                ["fk_code"] = "diagram_keys.child(pcode) > diagram_keys.parent(code)",
                ["fk_other"] = "diagram_keys.child(other_parent) > diagram_keys.parent(id)",
                ["fk_parent"] = "diagram_keys.child(ParentId) > diagram_keys.parent(id)",
                ["fk_node"] = "diagram_keys.node(parent_id) > diagram_keys.node(id)",
                ["fk_pair"] = "diagram_keys.pair_user(x,y) > diagram_keys.pair(b,a)",
            }, Keys(diagram));
        }

        // Tables without transactions keep no keys: the server takes the clause and drops it without a word. A key made with
        // foreign_key_checks off can point to a table that isn't there. Keys to and from another database aren't drawn.
        [Fact]
        public async Task Keys_that_cant_be_drawn_are_left_out()
        {
            var diagram = await WithAsync(
                """
                CREATE DATABASE diagram_gone;
                CREATE DATABASE diagram_gone_other;
                USE diagram_gone;
                CREATE TABLE parent (id int NOT NULL PRIMARY KEY);
                CREATE TABLE plain_isam (id int NOT NULL PRIMARY KEY, p int NULL, CONSTRAINT fk_isam FOREIGN KEY (p) REFERENCES parent (id)) ENGINE=MyISAM;
                CREATE TABLE in_memory (id int NOT NULL PRIMARY KEY, p int NULL, CONSTRAINT fk_memory FOREIGN KEY (p) REFERENCES parent (id)) ENGINE=MEMORY;
                CREATE TABLE diagram_gone_other.ref_t (id int NOT NULL PRIMARY KEY);
                CREATE TABLE elsewhere (id int NOT NULL PRIMARY KEY, r int NULL, CONSTRAINT fk_elsewhere FOREIGN KEY (r) REFERENCES diagram_gone_other.ref_t (id));
                CREATE TABLE diagram_gone_other.into_gone (id int NOT NULL PRIMARY KEY, p int NULL, CONSTRAINT fk_into FOREIGN KEY (p) REFERENCES diagram_gone.parent (id));
                SET foreign_key_checks = 0;
                CREATE TABLE dangling (id int NOT NULL PRIMARY KEY, g int NULL, CONSTRAINT fk_ghost FOREIGN KEY (g) REFERENCES ghost (id));
                SET foreign_key_checks = 1;
                CREATE VIEW parent_view AS SELECT id FROM parent;
                """,
                "SET foreign_key_checks = 0; DROP DATABASE IF EXISTS diagram_gone; DROP DATABASE IF EXISTS diagram_gone_other;",
                () => GetDiagramAsync("diagram_gone"));

            Assert.Equal(["dangling", "elsewhere", "in_memory", "parent", "plain_isam"], diagram.GetProperty("tables").Strings("name"));
            Assert.Empty(diagram.GetProperty("foreignKeys").EnumerateArray());
        }

        // With lower_case_table_names 0 film and Film are two tables, and on MariaDB cafe and café too; MariaDB's information_schema
        // compares names without case and accents, so a join there by the name alone gave each the other's columns.
        [Fact]
        public async Task Tables_whose_names_differ_only_in_case_or_accent_are_kept_apart()
        {
            var diagram = await WithAsync(
                """
                CREATE DATABASE diagram_names;
                USE diagram_names;
                CREATE TABLE Film (id int NOT NULL PRIMARY KEY);
                CREATE TABLE film (id int NOT NULL PRIMARY KEY, Film_id int NULL, CONSTRAINT fk_film FOREIGN KEY (Film_id) REFERENCES Film (id));
                CREATE TABLE cafe (id int NOT NULL PRIMARY KEY, plain int NULL);
                CREATE TABLE `café` (id int NOT NULL PRIMARY KEY, accent int NULL, c int NULL, CONSTRAINT fk_cafe FOREIGN KEY (c) REFERENCES cafe (id));
                """,
                "DROP DATABASE IF EXISTS diagram_names;",
                () => GetDiagramAsync("diagram_names"));

            Assert.Equal(["Film", "cafe", "café", "film"], diagram.GetProperty("tables").Strings("name").Order(StringComparer.Ordinal));
            Assert.Equal(["id"], Table(diagram, "Film").GetProperty("columns").Strings("name"));
            Assert.Equal(["id", "Film_id"], Table(diagram, "film").GetProperty("columns").Strings("name"));
            Assert.Equal(["id", "plain"], Table(diagram, "cafe").GetProperty("columns").Strings("name"));
            Assert.Equal(["id", "accent", "c"], Table(diagram, "café").GetProperty("columns").Strings("name"));
            Assert.Equal(new Dictionary<string, string>
            {
                ["fk_cafe"] = "diagram_names.café(c) > diagram_names.cafe(id)",
                ["fk_film"] = "diagram_names.film(Film_id) > diagram_names.Film(id)",
            }, Keys(diagram));
        }

        // Each database has a table p. A key to the other one is a key to another database, though MariaDB's information_schema
        // calls the two names equal.
        [Fact]
        public async Task A_key_to_a_database_whose_name_differs_only_in_case_or_accent_is_left_out()
        {
            var (upper, accent) = await WithAsync(
                """
                CREATE DATABASE diagram_case; CREATE DATABASE DIAGRAM_CASE;
                CREATE DATABASE diagram_cafe; CREATE DATABASE `diagram_café`;
                CREATE TABLE diagram_case.p (id int NOT NULL PRIMARY KEY);
                CREATE TABLE DIAGRAM_CASE.p (id int NOT NULL PRIMARY KEY);
                CREATE TABLE DIAGRAM_CASE.to_lower (id int NOT NULL PRIMARY KEY, p int NULL, CONSTRAINT fk_to_lower FOREIGN KEY (p) REFERENCES diagram_case.p (id));
                CREATE TABLE diagram_cafe.p (id int NOT NULL PRIMARY KEY);
                CREATE TABLE `diagram_café`.p (id int NOT NULL PRIMARY KEY);
                CREATE TABLE `diagram_café`.to_plain (id int NOT NULL PRIMARY KEY, p int NULL, CONSTRAINT fk_to_plain FOREIGN KEY (p) REFERENCES diagram_cafe.p (id));
                CREATE TABLE `diagram_café`.own (id int NOT NULL PRIMARY KEY, p int NULL, CONSTRAINT fk_own FOREIGN KEY (p) REFERENCES `diagram_café`.p (id));
                """,
                "SET foreign_key_checks = 0; DROP DATABASE IF EXISTS diagram_case; DROP DATABASE IF EXISTS DIAGRAM_CASE; DROP DATABASE IF EXISTS diagram_cafe; DROP DATABASE IF EXISTS `diagram_café`;",
                async () => (await GetDiagramAsync("DIAGRAM_CASE"), await GetDiagramAsync("diagram_café")));

            Assert.Equal(["p", "to_lower"], upper.GetProperty("tables").Strings("name"));
            Assert.Empty(upper.GetProperty("foreignKeys").EnumerateArray());
            Assert.Equal(["own", "p", "to_plain"], accent.GetProperty("tables").Strings("name"));
            Assert.Equal(new Dictionary<string, string> { ["fk_own"] = "diagram_café.own(p) > diagram_café.p(id)" }, Keys(accent));
        }

        // The server shows a user only the columns it has a right on. A key to a column it may not see isn't drawn. A key over two
        // columns of which it may see one: MySQL lists that part of it, MariaDB nothing. A table with a right on it that gives no
        // column (TRIGGER) is drawn without columns, as the tree lists it.
        [Fact]
        public async Task A_user_sees_its_own_columns_and_no_key_to_a_column_it_may_not_see()
        {
            const string password = "Diagram-rights-1";
            var diagram = await WithAsync(
                $"""
                CREATE DATABASE diagram_rights;
                USE diagram_rights;
                CREATE TABLE parent (id int NOT NULL PRIMARY KEY, code varchar(10) NOT NULL, CONSTRAINT uq_code UNIQUE (code));
                CREATE TABLE child (id int NOT NULL PRIMARY KEY, parent_id int NULL, pcode varchar(10) NULL,
                    CONSTRAINT fk_parent FOREIGN KEY (parent_id) REFERENCES parent (id),
                    CONSTRAINT fk_code FOREIGN KEY (pcode) REFERENCES parent (code));
                CREATE TABLE pair (a int NOT NULL, b int NOT NULL, PRIMARY KEY (b, a));
                CREATE TABLE pair_user (id int NOT NULL PRIMARY KEY, y int NULL, x int NULL, CONSTRAINT fk_pair FOREIGN KEY (x, y) REFERENCES pair (b, a));
                CREATE TABLE hidden (id int NOT NULL PRIMARY KEY);
                CREATE TABLE trigger_only (id int NOT NULL PRIMARY KEY);
                CREATE USER 'diagram_user'@'%' IDENTIFIED BY '{password}';
                GRANT TRIGGER ON diagram_rights.trigger_only TO 'diagram_user'@'%';
                GRANT SELECT ON diagram_rights.child TO 'diagram_user'@'%';
                GRANT SELECT (code) ON diagram_rights.parent TO 'diagram_user'@'%';
                GRANT SELECT (id, x) ON diagram_rights.pair_user TO 'diagram_user'@'%';
                GRANT SELECT (b) ON diagram_rights.pair TO 'diagram_user'@'%';
                """,
                "DROP DATABASE IF EXISTS diagram_rights; DROP USER IF EXISTS 'diagram_user'@'%';",
                () => GetDiagramAsync("diagram_rights", _fixture.ConnectBody("diagram_user", password, "diagram_rights")));

            Assert.Equal(["child", "pair", "pair_user", "parent", "trigger_only"], diagram.GetProperty("tables").Strings("name"));
            Assert.Equal(["code"], Table(diagram, "parent").GetProperty("columns").Strings("name"));
            Assert.Empty(Table(diagram, "trigger_only").GetProperty("columns").EnumerateArray());
            Assert.Equal(["id", "x"], Table(diagram, "pair_user").GetProperty("columns").Strings("name"));
            Assert.Equal(_fixture.IsMariaDb
                ? new Dictionary<string, string> { ["fk_code"] = "diagram_rights.child(pcode) > diagram_rights.parent(code)" }
                : new Dictionary<string, string>
                {
                    ["fk_code"] = "diagram_rights.child(pcode) > diagram_rights.parent(code)",
                    ["fk_pair"] = "diagram_rights.pair_user(x) > diagram_rights.pair(b)",
                }, Keys(diagram));
        }

        // 201 tables: the first 200 by name stay, with the keys between them; a key from or to the 201st is left out.
        [Fact]
        public async Task The_table_limit_keeps_the_first_200_by_name_with_the_keys_between_them()
        {
            var tables = string.Join("\n", Enumerable.Range(1, 201).Select(i => $"CREATE TABLE t{i:000} (id int NOT NULL PRIMARY KEY, p int NULL);"));
            var diagram = await WithAsync(
                $"""
                CREATE DATABASE diagram_many;
                USE diagram_many;
                {tables}
                ALTER TABLE t200 ADD CONSTRAINT fk_200 FOREIGN KEY (p) REFERENCES t001 (id);
                ALTER TABLE t201 ADD CONSTRAINT fk_201 FOREIGN KEY (p) REFERENCES t001 (id);
                ALTER TABLE t001 ADD CONSTRAINT fk_001 FOREIGN KEY (p) REFERENCES t201 (id);
                """,
                "DROP DATABASE IF EXISTS diagram_many;",
                () => GetDiagramAsync("diagram_many"));

            var names = diagram.GetProperty("tables").Strings("name");
            Assert.Equal(200, names.Length);
            Assert.Equal("t001", names[0]);
            Assert.Equal("t200", names[^1]);
            Assert.Equal(new Dictionary<string, string> { ["fk_200"] = "diagram_many.t200(p) > diagram_many.t001(id)" }, Keys(diagram));
            Assert.True(diagram.GetProperty("truncated").GetBoolean());
        }

        // 21 tables of 1,000 columns: the query reads one row more than the limit, which is how it knows that there are more.
        // Without that row the 20 tables that fit would be taken for the whole database.
        [Fact]
        public async Task The_column_limit_leaves_out_the_table_it_cuts_whole()
        {
            var columns = string.Join(", ", Enumerable.Range(1, 1_000).Select(i => $"c{i} int"));
            var tables = string.Join("\n", Enumerable.Range(1, 21).Select(i => $"CREATE TABLE wide{i:00} ({columns});"));
            var diagram = await WithAsync(
                $"""
                CREATE DATABASE diagram_wide;
                USE diagram_wide;
                {tables}
                """,
                "DROP DATABASE IF EXISTS diagram_wide;",
                () => GetDiagramAsync("diagram_wide"));

            var all = diagram.GetProperty("tables").EnumerateArray().ToList();
            Assert.Equal(20, all.Count);
            Assert.All(all, table => Assert.Equal(1_000, table.GetProperty("columns").GetArrayLength()));
            Assert.True(diagram.GetProperty("truncated").GetBoolean());
        }

        // information_schema consists of views.
        [Fact]
        public async Task Information_schema_has_no_tables()
        {
            var diagram = await GetDiagramAsync("information_schema");

            Assert.Empty(diagram.GetProperty("tables").EnumerateArray());
            Assert.Empty(diagram.GetProperty("foreignKeys").EnumerateArray());
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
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

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlDiagramTestsOnMySql : MySqlDiagramTests
    {
        public MySqlDiagramTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlDiagramTestsOnMariaDb : MySqlDiagramTests
    {
        public MySqlDiagramTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
