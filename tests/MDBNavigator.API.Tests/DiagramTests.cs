using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Each fact creates its own diagram_ tables through the execute endpoint, reads the diagram, and drops them again, so the
    // other tests' tables are never touched. The facts run one after the other (one collection), so the names never clash.
    [Collection(ApiCollection.Name)]
    public class DiagramTests
    {
        private readonly AppFixture _fixture;

        public DiagramTests(AppFixture fixture) => _fixture = fixture;

        // Runs the create script, reads the diagram, and drops the tables whatever happens.
        private async Task<JsonElement> DiagramWithAsync(string createScript, string dropScript)
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();
            await using var hub = await session.ListenAsync();

            try
            {
                var create = await session.RunAsync(connectionId, createScript, hub);
                Assert.Equal("Completed", create.Finished.GetProperty("status").GetString());

                var response = await session.Client.GetAsync($"/api/databaseSchema/diagram/{connectionId}?database=postgres").ShouldBeAsync(HttpStatusCode.OK);
                return await response.JsonAsync();
            }
            finally
            {
                await session.RunAsync(connectionId, dropScript, hub);
            }
        }

        private static JsonElement Table(JsonElement diagram, string name, string schema = "public")
            => diagram.GetProperty("tables").EnumerateArray().Single(table =>
                table.GetProperty("schema").GetString() == schema && table.GetProperty("name").GetString() == name);

        private static JsonElement[] KeysFrom(JsonElement diagram, string table)
            => diagram.GetProperty("foreignKeys").EnumerateArray()
                .Where(key => key.GetProperty("fromTable").GetString() == table).ToArray();

        [Fact]
        public async Task Tables_come_with_their_columns_and_foreign_keys()
        {
            var diagram = await DiagramWithAsync(
                """
                create table diagram_parent (id int primary key, code text);
                create table diagram_child (id int primary key, parent_id int not null references diagram_parent(id), other_parent_id int references diagram_parent(id));
                """,
                "drop table if exists diagram_child, diagram_parent cascade;");

            var parent = Table(diagram, "diagram_parent");
            Assert.Equal(["id", "code"], parent.GetProperty("columns").Strings("name"));

            var child = Table(diagram, "diagram_child");
            var columns = child.GetProperty("columns").EnumerateArray().ToArray();
            Assert.Equal(["id", "parent_id", "other_parent_id"], columns.Select(c => c.GetProperty("name").GetString()));
            Assert.Equal([true, false, false], columns.Select(c => c.GetProperty("isPrimaryKey").GetBoolean()));
            Assert.Equal([false, false, true], columns.Select(c => c.GetProperty("isNullable").GetBoolean()));
            Assert.Equal("integer", columns[0].GetProperty("dataType").GetString());

            var keys = KeysFrom(diagram, "diagram_child");
            Assert.Equal(2, keys.Length);
            Assert.All(keys, key =>
            {
                Assert.Equal("public", key.GetProperty("fromSchema").GetString());
                Assert.Equal("diagram_parent", key.GetProperty("toTable").GetString());
                Assert.Equal(["id"], key.GetProperty("toColumns").EnumerateArray().Select(c => c.GetString()));
            });
            Assert.Equal(["other_parent_id", "parent_id"],
                keys.Select(key => key.GetProperty("fromColumns")[0].GetString()!).Order());
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
        }

        [Fact]
        public async Task A_key_over_two_columns_is_one_key_with_both_columns_in_order()
        {
            var diagram = await DiagramWithAsync(
                """
                create table diagram_pair (a int, b int, primary key (a, b));
                create table diagram_pair_user (id int primary key, y int, x int, foreign key (x, y) references diagram_pair (a, b));
                """,
                "drop table if exists diagram_pair_user, diagram_pair cascade;");

            var key = Assert.Single(KeysFrom(diagram, "diagram_pair_user"));
            Assert.Equal(["x", "y"], key.GetProperty("fromColumns").EnumerateArray().Select(c => c.GetString()));
            Assert.Equal(["a", "b"], key.GetProperty("toColumns").EnumerateArray().Select(c => c.GetString()));
            Assert.Equal([true, true], Table(diagram, "diagram_pair").GetProperty("columns").EnumerateArray()
                .Select(c => c.GetProperty("isPrimaryKey").GetBoolean()));
        }

        [Fact]
        public async Task A_table_can_reference_itself()
        {
            var diagram = await DiagramWithAsync(
                "create table diagram_node (id int primary key, parent_id int references diagram_node(id));",
                "drop table if exists diagram_node cascade;");

            var key = Assert.Single(KeysFrom(diagram, "diagram_node"));
            Assert.Equal("diagram_node", key.GetProperty("toTable").GetString());
            Assert.Equal(key.GetProperty("fromSchema").GetString(), key.GetProperty("toSchema").GetString());
            Assert.Equal(["parent_id"], key.GetProperty("fromColumns").EnumerateArray().Select(c => c.GetString()));
            Assert.Equal(["id"], key.GetProperty("toColumns").EnumerateArray().Select(c => c.GetString()));
        }

        [Fact]
        public async Task Keys_declared_on_partitions_are_one_key_of_the_partitioned_table()
        {
            var diagram = await DiagramWithAsync(
                """
                create table diagram_parent (id int primary key, code text);
                create table diagram_part (id int, parent_id int, created date) partition by range (created);
                create table diagram_part_a partition of diagram_part for values from ('2020-01-01') to ('2021-01-01');
                create table diagram_part_b partition of diagram_part for values from ('2021-01-01') to ('2022-01-01');
                alter table diagram_part_b add constraint diagram_part_b_parent_fk foreign key (parent_id) references diagram_parent(id);
                alter table diagram_part_a add constraint diagram_part_a_parent_fk foreign key (parent_id) references diagram_parent(id);
                """,
                "drop table if exists diagram_part, diagram_parent cascade;");

            // The partitions are not tables of the diagram, and both declared the same key: one, named by the first name.
            var names = diagram.GetProperty("tables").Strings("name");
            Assert.Contains("diagram_part", names);
            Assert.DoesNotContain("diagram_part_a", names);
            Assert.DoesNotContain("diagram_part_b", names);
            var key = Assert.Single(KeysFrom(diagram, "diagram_part"));
            Assert.Equal("diagram_part_a_parent_fk", key.GetProperty("name").GetString());
            Assert.Equal("diagram_parent", key.GetProperty("toTable").GetString());
            Assert.Equal(["parent_id"], key.GetProperty("fromColumns").EnumerateArray().Select(c => c.GetString()));
            Assert.Empty(KeysFrom(diagram, "diagram_part_a"));
            Assert.Empty(KeysFrom(diagram, "diagram_part_b"));
        }

        [Fact]
        public async Task A_key_declared_on_the_partitioned_table_is_not_doubled_by_its_partitions()
        {
            var diagram = await DiagramWithAsync(
                """
                create table diagram_parent (id int primary key, code text);
                create table diagram_part (id int, parent_id int references diagram_parent(id), created date) partition by range (created);
                create table diagram_part_a partition of diagram_part for values from ('2020-01-01') to ('2021-01-01');
                create table diagram_part_b partition of diagram_part for values from ('2021-01-01') to ('2022-01-01');
                """,
                "drop table if exists diagram_part, diagram_parent cascade;");

            Assert.Single(KeysFrom(diagram, "diagram_part"));
            Assert.Empty(KeysFrom(diagram, "diagram_part_a"));
            Assert.DoesNotContain(diagram.GetProperty("tables").Strings("name"), name => name.StartsWith("diagram_part_"));
        }

        [Fact]
        public async Task A_key_that_points_at_a_partition_points_at_its_partitioned_table()
        {
            var diagram = await DiagramWithAsync(
                """
                create table diagram_ptarget (id int, created date, primary key (id, created)) partition by range (created);
                create table diagram_ptarget_a partition of diagram_ptarget for values from ('2020-01-01') to ('2021-01-01');
                create table diagram_ref (id int primary key, created date, foreign key (id, created) references diagram_ptarget_a (id, created));
                """,
                "drop table if exists diagram_ref, diagram_ptarget cascade;");

            var key = Assert.Single(KeysFrom(diagram, "diagram_ref"));
            Assert.Equal("diagram_ptarget", key.GetProperty("toTable").GetString());
            Assert.Equal(["id", "created"], key.GetProperty("toColumns").EnumerateArray().Select(c => c.GetString()));
        }

        [Fact]
        public async Task The_sample_tables_are_there_and_views_are_not()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;
            var connectionId = await session.ConnectAsync();

            var response = await session.Client.GetAsync($"/api/databaseSchema/diagram/{connectionId}?database=postgres").ShouldBeAsync(HttpStatusCode.OK);
            var diagram = await response.JsonAsync();

            Assert.Equal(["id", "name", "note"], Table(diagram, "smoke_items").GetProperty("columns").Strings("name"));
            Assert.Empty(KeysFrom(diagram, "smoke_items"));
            Assert.DoesNotContain(diagram.GetProperty("tables").Strings("name"), name => name == "smoke_items_view");
            // A name with capitals, spaces and quotes, in a schema of its own.
            Assert.Equal(["Order Id", "Note"], Table(diagram, "Mixed Case", "Smoke \"Quoted\"").GetProperty("columns").Strings("name"));
            Assert.False(diagram.GetProperty("truncated").GetBoolean());
            Assert.Equal("postgres", diagram.GetProperty("databaseName").GetString());
        }

        [Fact]
        public async Task An_unknown_connection_is_refused()
        {
            var (session, _, _) = await _fixture.NewUserAsync();
            using var signedIn = session;

            var response = await session.Client.GetAsync($"/api/databaseSchema/diagram/{Guid.NewGuid()}?database=postgres").ShouldBeAsync(HttpStatusCode.BadRequest);

            Assert.Contains("Not Connected", await response.ErrorMessageAsync());
        }
    }
}
