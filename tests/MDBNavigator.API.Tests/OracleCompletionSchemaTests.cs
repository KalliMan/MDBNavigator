using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // Oracle's side of CompletionSchemaTests; mirrors MySqlCompletionSchemaTests. The sample objects come from OracleServerFixture. Written
    // once, run against Oracle Free and XE.
    public abstract class OracleCompletionSchemaTests
    {
        private readonly OracleServerFixture _fixture;

        protected OracleCompletionSchemaTests(OracleServerFixture fixture) => _fixture = fixture;

        private async Task<JsonElement> GetCompletionAsync(object? connectBody = null, string schema = "SMOKE")
        {
            var (session, _, _) = await _fixture.App.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, connectBody);
            var response = await session.Client.GetAsync($"/api/databaseSchema/completion/{connectionId}?database={Uri.EscapeDataString(schema)}")
                .ShouldBeAsync(HttpStatusCode.OK);
            return await response.JsonAsync();
        }

        private static List<string?> Texts(JsonElement completion, string list)
            => completion.GetProperty(list).EnumerateArray().Select(item => item.GetString()).ToList();

        private static JsonElement Named(JsonElement completion, string list, string name)
            => completion.GetProperty(list).EnumerateArray().Single(item => item.GetProperty("name").GetString() == name);

        // What the tree lists, so without a nested table's storage and the like.
        [Fact]
        public async Task Tables_and_views_are_those_of_the_tree()
        {
            var completion = await GetCompletionAsync();

            Assert.Equal(
                ["Mixed Case table", "SCHEMA_IOT table", "SCHEMA_NESTED table", "SCHEMA_TEMP table", "SCHEMA_TYPES table", "SMOKE_ITEMS table", "SMOKE_ITEMS_MV view",
                    "SMOKE_ITEMS_VIEW view"],
                completion.GetProperty("relations").EnumerateArray().Select(relation => $"{relation.GetProperty("name").GetString()} {relation.GetProperty("kind").GetString()}"));
            Assert.All(completion.GetProperty("relations").EnumerateArray(), relation => Assert.Equal("SMOKE", relation.GetProperty("schema").GetString()));
        }

        [Fact]
        public async Task Columns_come_in_order_with_their_types_as_Oracle_writes_them()
        {
            var completion = await GetCompletionAsync();

            var items = Named(completion, "relations", "SMOKE_ITEMS").GetProperty("columns");
            Assert.Equal(["ID", "NAME", "NOTE"], items.Strings("name"));
            Assert.Equal(["NUMBER(10)", "VARCHAR2(50 CHAR)", "CLOB"], items.Strings("dataType"));
            Assert.Equal(["ID", "NAME"], Named(completion, "relations", "SMOKE_ITEMS_VIEW").GetProperty("columns").Strings("name"));
            Assert.Equal(["ID", "NAME"], Named(completion, "relations", "SMOKE_ITEMS_MV").GetProperty("columns").Strings("name"));
            // An invisible column is last, and those that Oracle makes for itself aren't there.
            Assert.Equal(["ITEM_ID", "NN", "HIDDEN"], Named(completion, "relations", "SCHEMA_TYPES").GetProperty("columns").Strings("name").TakeLast(3));
        }

        [Fact]
        public async Task The_open_schema_is_the_only_one_and_names_are_case_sensitive()
        {
            var completion = await GetCompletionAsync();

            Assert.Equal(["SMOKE"], Texts(completion, "searchPath"));
            Assert.Equal(["SMOKE"], Texts(completion, "schemas"));
            Assert.True(completion.GetProperty("caseSensitive").GetBoolean());
            Assert.False(completion.GetProperty("truncated").GetBoolean());
        }

        // The editor has no rule of its own for it.
        [Fact]
        public async Task The_names_that_need_quotes_are_named()
        {
            var completion = await GetCompletionAsync();

            Assert.Equal(["Größe", "Mixed Case", "Order Id"], Texts(completion, "namesInQuotes").Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task Procedures_functions_and_packages_are_listed()
        {
            var completion = await GetCompletionAsync();

            Assert.Equal(["SMOKE_ADD function", "SMOKE_BROKEN procedure", "SMOKE_NOOP procedure", "SMOKE_PACK package"],
                completion.GetProperty("functions").EnumerateArray().Select(routine => $"{routine.GetProperty("name").GetString()} {routine.GetProperty("kind").GetString()}"));
            Assert.Equal(["INSIDE"], Named(completion, "functions", "SMOKE_PACK").GetProperty("members").Strings("name"));
            Assert.False(Named(completion, "functions", "SMOKE_ADD").TryGetProperty("members", out _));
        }

        [Fact]
        public async Task A_package_has_what_can_be_called_from_outside()
        {
            await _fixture.RunAsSystemAsync("""
                create package schema_runner.completion_pack as
                  type pair is record (a number, b number);
                  procedure nothing;
                  procedure one(a number);
                  function plain return number;
                  function a_record return pair;
                  procedure twice(a number);
                  function twice(a varchar2) return number;
                  procedure "Order"(a number);
                end;
                /
                create package body schema_runner.completion_pack as
                  procedure hidden is begin null; end;
                  procedure nothing is begin hidden; end;
                  procedure one(a number) is begin null; end;
                  function plain return number is begin return 1; end;
                  function a_record return pair is p pair; begin return p; end;
                  procedure twice(a number) is begin null; end;
                  function twice(a varchar2) return number is begin return 1; end;
                  procedure "Order"(a number) is begin null; end;
                end;
                /
                """);
            try
            {
                var completion = await GetCompletionAsync(_fixture.ConnectBody(OracleServerFixture.RunnerUser, OracleServerFixture.UserPassword), OracleServerFixture.RunnerSchema);

                var members = Named(completion, "functions", "COMPLETION_PACK").GetProperty("members").EnumerateArray()
                    .Select(member => $"{member.GetProperty("name").GetString()} {member.GetProperty("kind").GetString()}");
                Assert.Equal(["A_RECORD function", "NOTHING procedure", "ONE procedure", "Order procedure", "PLAIN function", "TWICE function"], members.Order(StringComparer.Ordinal));
                Assert.Contains("Order", Texts(completion, "namesInQuotes"));
            }
            finally
            {
                await _fixture.RunAsSystemAsync("drop package schema_runner.completion_pack;");
            }
        }

        // The mistake is in the specification, and then Oracle doesn't say what it declares.
        [Fact]
        public async Task A_package_with_a_mistake_is_there_without_members()
        {
            await _fixture.RunAsSystemAsync("""
                create package schema_runner.completion_broken as procedure one(a nosuch); end;
                /
                """);
            try
            {
                var completion = await GetCompletionAsync(_fixture.ConnectBody(OracleServerFixture.RunnerUser, OracleServerFixture.UserPassword), OracleServerFixture.RunnerSchema);

                Assert.Empty(Named(completion, "functions", "COMPLETION_BROKEN").GetProperty("members").EnumerateArray());
            }
            finally
            {
                await _fixture.RunAsSystemAsync("drop package schema_runner.completion_broken;");
            }
        }

        [Fact]
        public async Task A_user_sees_only_what_they_have_a_right_on()
        {
            await _fixture.RunScriptAsync("grant select on smoke_items to schema_reader;\ngrant execute on smoke_pack to schema_reader;");
            try
            {
                var completion = await GetCompletionAsync(_fixture.ConnectBody(OracleServerFixture.ReaderUser, OracleServerFixture.UserPassword));

                Assert.Equal(["SMOKE_ITEMS"], completion.GetProperty("relations").Strings("name"));
                Assert.Equal(["ID", "NAME", "NOTE"], Named(completion, "relations", "SMOKE_ITEMS").GetProperty("columns").Strings("name"));
                Assert.Equal(["SMOKE_PACK"], completion.GetProperty("functions").Strings("name"));
                Assert.Equal(["INSIDE"], Named(completion, "functions", "SMOKE_PACK").GetProperty("members").Strings("name"));
            }
            finally
            {
                await _fixture.RunScriptAsync("revoke select on smoke_items from schema_reader;\nrevoke execute on smoke_pack from schema_reader;");
            }
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleCompletionSchemaTestsOnFree : OracleCompletionSchemaTests
    {
        public OracleCompletionSchemaTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleCompletionSchemaTestsOnXe : OracleCompletionSchemaTests
    {
        public OracleCompletionSchemaTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
