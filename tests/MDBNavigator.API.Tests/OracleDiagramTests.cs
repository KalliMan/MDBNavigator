using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Oracle's side of DiagramTests; mirrors MySqlDiagramTests. Written once, run against Oracle Free and XE. A fact that needs objects of
    // its own makes them in schemas of its own (DIAGRAM_...) as SYSTEM and drops them again, also when it fails: the other tests expect
    // SMOKE as the fixture made it.
    public abstract class OracleDiagramTests
    {
        private readonly OracleServerFixture _fixture;

        protected OracleDiagramTests(OracleServerFixture fixture) => _fixture = fixture;

        private async Task<JsonElement> GetDiagramAsync(string schema = "SMOKE", string user = OracleServerFixture.User, string password = OracleServerFixture.Password)
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(user, password));
            var response = await session.Client.GetAsync($"/api/databaseSchema/diagram/{connectionId}?database={Uri.EscapeDataString(schema)}")
                .ShouldBeAsync(HttpStatusCode.OK);
            return await response.JsonAsync();
        }

        // Makes the users, who can't sign in, runs create, reads, and drops them whatever happens.
        private async Task<T> WithSchemasAsync<T>(string[] schemas, string create, Func<Task<T>> read)
        {
            try
            {
                await _fixture.RunAsSystemAsync(string.Join('\n', schemas.Select(schema => $"create user {schema} no authentication quota unlimited on users;")) + "\n" + create);
                return await read();
            }
            finally
            {
                await _fixture.RunAsSystemAsync(string.Join('\n', schemas.Select(schema =>
                    $"begin execute immediate 'drop user {schema} cascade'; exception when others then if sqlcode <> -1918 then raise; end if; end;\n/")));
            }
        }

        private Task<JsonElement> AsSystemAsync(string schema) => GetDiagramAsync(schema, OracleServerFixture.SystemUser);

        private static JsonElement Table(JsonElement diagram, string name)
            => diagram.GetProperty("tables").EnumerateArray().Single(table => table.GetProperty("name").GetString() == name);

        private static string[] Flags(JsonElement table, string flag)
            => table.GetProperty("columns").EnumerateArray().Where(c => c.GetProperty(flag).GetBoolean()).Select(c => c.GetProperty("name").GetString()!).ToArray();

        // "SCHEMA.TABLE(COLUMNS) > SCHEMA.TABLE(COLUMNS)" by the key's name.
        private static Dictionary<string, string> Keys(JsonElement diagram)
            => diagram.GetProperty("foreignKeys").EnumerateArray()
                .ToDictionary(key => key.GetProperty("name").GetString()!, key => $"{End(key, "from")} > {End(key, "to")}");

        private static string End(JsonElement key, string end)
            => $"{key.GetProperty(end + "Schema").GetString()}.{key.GetProperty(end + "Table").GetString()}"
                + $"({string.Join(",", key.GetProperty(end + "Columns").EnumerateArray().Select(c => c.GetString()))})";

        // The tree's tables, so without views, materialized views and a nested table's storage.
        [Fact]
        public async Task The_sample_tables_come_with_their_columns_and_keys()
        {
            var diagram = await GetDiagramAsync();

            Assert.Equal(["Mixed Case", "SCHEMA_IOT", "SCHEMA_NESTED", "SCHEMA_TEMP", "SCHEMA_TYPES", "SMOKE_ITEMS"], diagram.GetProperty("tables").Strings("name"));
            Assert.All(diagram.GetProperty("tables").EnumerateArray(), table => Assert.Equal("SMOKE", table.GetProperty("schema").GetString()));

            var items = Table(diagram, "SMOKE_ITEMS");
            Assert.Equal(["ID", "NAME", "NOTE"], items.GetProperty("columns").Strings("name"));
            Assert.Equal(["NUMBER(10)", "VARCHAR2(50 CHAR)", "CLOB"], items.GetProperty("columns").Strings("dataType"));
            Assert.Equal(["ID"], Flags(items, "isPrimaryKey"));
            Assert.Equal(["NOTE"], Flags(items, "isNullable"));

            // An invisible column is last; a unique key is no primary key.
            var types = Table(diagram, "SCHEMA_TYPES");
            Assert.Equal(["UPPER_CODE", "ITEM_ID", "NN", "HIDDEN"], types.GetProperty("columns").Strings("name").TakeLast(4));
            Assert.Equal(["ID"], Flags(types, "isPrimaryKey"));
            Assert.Equal(["Order Id", "Größe"], Table(diagram, "Mixed Case").GetProperty("columns").Strings("name"));

            Assert.Equal(new Dictionary<string, string> { ["FK_ITEM"] = "SMOKE.SCHEMA_TYPES(ITEM_ID) > SMOKE.SMOKE_ITEMS(ID)" }, Keys(diagram));
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
            Assert.Equal("SMOKE", diagram.GetProperty("databaseName").GetString());
        }

        // Also a key that is switched off, and one whose table and column were renamed later.
        [Fact]
        public async Task Keys_over_one_or_two_columns_to_a_primary_or_unique_key_or_to_their_own_table()
        {
            var diagram = await WithSchemasAsync(["diagram_keys"],
                """
                create table diagram_keys.parent (id number(10) primary key, code varchar2(10) not null constraint uq_code unique);
                create table diagram_keys.child (id number primary key, parent_id number(10) not null, other_parent number(10), pcode varchar2(10),
                  constraint fk_parent foreign key (parent_id) references diagram_keys.parent on delete cascade,
                  constraint fk_off foreign key (other_parent) references diagram_keys.parent disable,
                  constraint fk_code foreign key (pcode) references diagram_keys.parent (code) deferrable initially deferred);
                create table diagram_keys.pair (a number, b number, primary key (b, a));
                create table diagram_keys.pair_user (y number, x number, constraint fk_pair foreign key (x, y) references diagram_keys.pair (b, a));
                create table diagram_keys.node (id number primary key, parent_id number constraint fk_node references diagram_keys.node);
                create table diagram_keys.film (id number primary key);
                create table diagram_keys."Film" (id number primary key, "id" number constraint "fk film" references diagram_keys.film);
                create table diagram_keys.old_name (id number primary key);
                create table diagram_keys.uses_it (r number constraint fk_renamed references diagram_keys.old_name);
                alter table diagram_keys.old_name rename column id to new_id;
                alter table diagram_keys.old_name rename to new_name;
                """,
                () => AsSystemAsync("DIAGRAM_KEYS"));

            Assert.Equal(["A", "B"], Flags(Table(diagram, "PAIR"), "isPrimaryKey"));
            Assert.Equal(["OTHER_PARENT", "PCODE"], Flags(Table(diagram, "CHILD"), "isNullable"));
            Assert.Equal(["ID"], Flags(Table(diagram, "Film"), "isPrimaryKey"));
            Assert.Equal(new Dictionary<string, string>
            {
                ["FK_PARENT"] = "DIAGRAM_KEYS.CHILD(PARENT_ID) > DIAGRAM_KEYS.PARENT(ID)",
                ["FK_OFF"] = "DIAGRAM_KEYS.CHILD(OTHER_PARENT) > DIAGRAM_KEYS.PARENT(ID)",
                ["FK_CODE"] = "DIAGRAM_KEYS.CHILD(PCODE) > DIAGRAM_KEYS.PARENT(CODE)",
                ["FK_PAIR"] = "DIAGRAM_KEYS.PAIR_USER(X,Y) > DIAGRAM_KEYS.PAIR(B,A)",
                ["FK_NODE"] = "DIAGRAM_KEYS.NODE(PARENT_ID) > DIAGRAM_KEYS.NODE(ID)",
                ["fk film"] = "DIAGRAM_KEYS.Film(id) > DIAGRAM_KEYS.FILM(ID)",
                ["FK_RENAMED"] = "DIAGRAM_KEYS.USES_IT(R) > DIAGRAM_KEYS.NEW_NAME(NEW_ID)",
            }, Keys(diagram));
        }

        // Each schema has a table PARENT with a key PK_PARENT. A view and a materialized view can have keys too, and the tree has both under
        // Views. The table in the recycle bin keeps its primary key.
        [Fact]
        public async Task Keys_that_cannot_be_drawn_are_left_out()
        {
            var diagram = await WithSchemasAsync(["diagram_gone", "diagram_other"],
                """
                create type diagram_gone.address as object (street number, city varchar2(20));
                /
                create table diagram_gone.parent (id number constraint pk_parent primary key);
                create table diagram_other.parent (id number constraint pk_parent primary key);
                grant references on diagram_other.parent to diagram_gone;
                grant references on diagram_gone.parent to diagram_other;
                create table diagram_gone.elsewhere (r number references diagram_other.parent);
                create table diagram_other.into_gone (r number references diagram_gone.parent);
                create view diagram_gone.a_view (id primary key rely disable novalidate) as select id from diagram_gone.parent;
                create table diagram_gone.to_view (v number references diagram_gone.a_view disable novalidate);
                -- Its owner needs the right, also when SYSTEM makes it.
                grant create table to diagram_gone;
                create materialized view diagram_gone.an_mv as select id from diagram_gone.parent;
                create table diagram_gone.to_mv (m number references diagram_gone.an_mv);
                create table diagram_gone.home (home diagram_gone.address, primary key (home.street));
                create table diagram_gone.to_home (street number references diagram_gone.home (home.street));
                create table diagram_gone.dropped (id number primary key, p number references diagram_gone.parent);
                drop table diagram_gone.dropped;
                """,
                () => AsSystemAsync("DIAGRAM_GONE"));

            Assert.Equal(["ELSEWHERE", "HOME", "PARENT", "TO_HOME", "TO_MV", "TO_VIEW"], diagram.GetProperty("tables").Strings("name"));
            Assert.Empty(Keys(diagram));
        }

        // A right on a table, or on one column of it, shows all its columns and keys; a key to a table without one isn't drawn.
        [Fact]
        public async Task A_user_sees_the_tables_they_have_a_right_on_and_the_keys_between_them()
        {
            var diagram = await WithSchemasAsync(["diagram_rights"],
                """
                create table diagram_rights.parent (id number primary key, code varchar2(10));
                create table diagram_rights.hidden (id number primary key);
                create table diagram_rights.child (id number primary key, p number constraint fk_parent references diagram_rights.parent,
                  h number constraint fk_hidden references diagram_rights.hidden);
                grant select on diagram_rights.child to schema_reader;
                grant update (code) on diagram_rights.parent to schema_reader;
                """,
                () => GetDiagramAsync("DIAGRAM_RIGHTS", OracleServerFixture.ReaderUser, OracleServerFixture.UserPassword));

            Assert.Equal(["CHILD", "PARENT"], diagram.GetProperty("tables").Strings("name"));
            Assert.Equal(["ID", "CODE"], Table(diagram, "PARENT").GetProperty("columns").Strings("name"));
            Assert.Equal(["ID"], Flags(Table(diagram, "PARENT"), "isPrimaryKey"));
            Assert.Equal(new Dictionary<string, string> { ["FK_PARENT"] = "DIAGRAM_RIGHTS.CHILD(P) > DIAGRAM_RIGHTS.PARENT(ID)" }, Keys(diagram));
        }

        // 201 tables: the first 200 by name stay, with the keys between them; a key from or to the 201st is left out.
        [Fact]
        public async Task The_table_limit_keeps_the_first_200_by_name_with_the_keys_between_them()
        {
            var diagram = await WithSchemasAsync(["diagram_many"],
                """
                begin
                  for i in 1..201 loop
                    execute immediate 'create table diagram_many.t' || to_char(i, 'fm000') || ' (id number primary key, p number)';
                  end loop;
                end;
                /
                alter table diagram_many.t200 add constraint fk_200 foreign key (p) references diagram_many.t001;
                alter table diagram_many.t201 add constraint fk_201 foreign key (p) references diagram_many.t001;
                alter table diagram_many.t001 add constraint fk_001 foreign key (p) references diagram_many.t201;
                """,
                () => AsSystemAsync("DIAGRAM_MANY"));

            var names = diagram.GetProperty("tables").Strings("name");
            Assert.Equal(200, names.Length);
            Assert.Equal("T001", names[0]);
            Assert.Equal("T200", names[^1]);
            Assert.Equal(new Dictionary<string, string> { ["FK_200"] = "DIAGRAM_MANY.T200(P) > DIAGRAM_MANY.T001(ID)" }, Keys(diagram));
            Assert.True(diagram.GetProperty("truncated").GetBoolean());
        }

        // 21 tables of 1,000 columns: the query reads one row more than the limit, which is how the app knows that there are more.
        [Fact]
        public async Task The_column_limit_leaves_out_the_table_it_cuts_whole()
        {
            var diagram = await WithSchemasAsync(["diagram_wide"],
                """
                declare
                  names clob;
                begin
                  for i in 1..1000 loop names := names || case when i > 1 then ', ' end || 'c' || i || ' number'; end loop;
                  for i in 1..21 loop execute immediate 'create table diagram_wide.wide' || to_char(i, 'fm00') || ' (' || names || ')'; end loop;
                end;
                /
                """,
                () => AsSystemAsync("DIAGRAM_WIDE"));

            var tables = diagram.GetProperty("tables").EnumerateArray().ToList();
            Assert.Equal(20, tables.Count);
            Assert.All(tables, table => Assert.Equal(1_000, table.GetProperty("columns").GetArrayLength()));
            Assert.True(diagram.GetProperty("truncated").GetBoolean());
        }

        [Fact]
        public async Task A_schema_without_tables_has_an_empty_diagram()
        {
            var diagram = await GetDiagramAsync("SCHEMA_READER", OracleServerFixture.ReaderUser, OracleServerFixture.UserPassword);

            Assert.Empty(diagram.GetProperty("tables").EnumerateArray());
            Assert.Empty(diagram.GetProperty("foreignKeys").EnumerateArray());
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleDiagramTestsOnFree : OracleDiagramTests
    {
        public OracleDiagramTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleDiagramTestsOnXe : OracleDiagramTests
    {
        public OracleDiagramTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
