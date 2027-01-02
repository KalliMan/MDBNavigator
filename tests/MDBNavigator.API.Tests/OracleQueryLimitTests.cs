using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions.Queries;
using MDBNavigator.Providers.Oracle;
using System.Text.Json;

namespace MDBNavigator.API.Tests
{
    // The run limits a public demo sets (QueryExecution:MaxRowBytes, MaxRunSeconds, MaxRowsPerRun, MaxRowsPerResultSet), scaled down in
    // LimitsAppFixture, on Oracle: the fixture's Limits app; mirrors MySqlQueryLimitTests. Written once, run against Oracle Free and XE.
    public abstract class OracleQueryLimitTests
    {
        private const string HeavyQuery = "select count(*) from run_big a, run_big b where a.id + b.id = 0";

        private readonly OracleServerFixture _fixture;

        protected OracleQueryLimitTests(OracleServerFixture fixture) => _fixture = fixture;

        private async Task<QueryRun> RunAsync(string sql)
        {
            var (session, _, _) = await _fixture.Limits.NewUserAsync();
            using var signedIn = session;
            var connectionId = await _fixture.ConnectAsync(session, _fixture.ConnectBody(OracleServerFixture.RunnerUser, OracleServerFixture.UserPassword));
            await using var hub = await session.ListenAsync();
            return await OracleServerFixture.RunAsync(session, connectionId, sql, hub);
        }

        private static string? Status(QueryRun run) => run.Finished.GetProperty("status").GetString();

        private static string? Error(QueryRun run) => run.Finished.GetProperty("error").GetString();

        private static List<JsonElement[]> Rows(QueryRun run) => run.Batches
            .SelectMany(batch => batch.GetProperty("rows").EnumerateArray())
            .Select(row => row.EnumerateArray().ToArray())
            .ToList();

        private static JsonElement LastBatch(QueryRun run, int resultSetIndex)
            => run.Batches.Last(batch => batch.GetProperty("resultSetIndex").GetInt32() == resultSetIndex);

        [Theory]
        [InlineData(61, true)]
        [InlineData(60, false)]
        public async Task A_result_set_is_cut_at_the_limit_and_the_script_goes_on(int rows, bool isCut)
        {
            var run = await RunAsync($"select id from run_big where rownum <= {rows};\nselect 1 from dual");

            Assert.Equal("Completed", Status(run));
            Assert.Equal(isCut, LastBatch(run, 0).GetProperty("truncated").GetBoolean());
            Assert.Equal(2, run.StatementResults!.Count);
        }

        // The test of QueryNotice.IsOutcome: after a limit of the run no other notice goes out.
        [Fact]
        public async Task The_row_limit_of_a_run_still_says_what_became_of_the_changes()
        {
            var id = _fixture.NextId();

            var run = await RunAsync($"insert into run_rows values ({id}, 'x');\nsavepoint a;\n"
                + "select id from run_big where rownum <= 60;\nselect id from run_big where rownum <= 60");

            Assert.Equal("Failed", Status(run));
            Assert.Contains("Stopped after more than 100 rows in total, this server's row limit for one run", Error(run));
            var notice = Assert.Single(run.Notices!);
            Assert.Equal("WARNING", notice.GetProperty("severity").GetString());
            Assert.Equal(OracleQueryRunner.RolledBack, notice.GetProperty("message").GetString());
            Assert.Equal(0, await _fixture.ScalarAsync($"select count(*) from schema_runner.run_rows where id = {id}"));
        }

        [Fact]
        public async Task The_time_limit_of_a_run_stops_it()
        {
            var run = await RunAsync(HeavyQuery);

            Assert.Equal("Failed", Status(run));
            Assert.Contains("Stopped after 3 seconds, this server's time limit for one run.", Error(run));
        }

        // rpad is called once: twenty calls took more than the 3 seconds that this app allows a run.
        [Fact]
        public async Task Large_values_are_cut()
        {
            var run = await RunAsync("""
                declare
                  part varchar2(20000) := rpad('x', 20000, 'x'); bytes raw(20000) := utl_raw.copies('ab', 20000); c clob; b blob;
                begin
                  dbms_lob.createtemporary(c, true); dbms_lob.createtemporary(b, true);
                  for i in 1 .. 10 loop dbms_lob.writeappend(c, 20000, part); dbms_lob.writeappend(b, 20000, bytes); end loop;
                  insert into schema_runner.run_values values (1, c, b, rpad('l', 4000, 'l'));
                end;
                /
                select c, b, l from schema_runner.run_values where id = 1;
                rollback;
                """);

            Assert.True(Status(run) == "Completed", Error(run));
            var row = Assert.Single(Rows(run));
            Assert.Equal(new string('x', 1000) + "… [cut: 196 KB in total]", row[0].GetString());
            Assert.Equal("[too large to show: 196 KB]", row[1].GetString());
            Assert.Equal(new string('l', 4000), row[2].GetString());
        }

        // The app's own limit for a LONG is higher than any LONG that a test can write in one literal, so this asks the provider.
        [Fact]
        public async Task A_long_beyond_the_limit_keeps_its_beginning_without_a_size()
        {
            await using var client = await _fixture.OpenAsync();
            var rows = new List<object?[]>();

            await foreach (var item in client.Queries.StreamQuery("insert into run_values (id, l) values (2, rpad('l', 4000, 'l'));\n"
                + "select l from run_values where id = 2;\nrollback", 100, maxRowBytes: 1500))
            {
                if (item is QueryBatch batch)
                {
                    rows.AddRange(batch.Rows);
                }
            }

            Assert.Equal(new string('l', 1000) + "… [cut]", Assert.Single(rows)[0]);
        }
    }

    [Collection(OracleFreeCollection.Name)]
    public sealed class OracleQueryLimitTestsOnFree : OracleQueryLimitTests
    {
        public OracleQueryLimitTestsOnFree(OracleFreeAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(OracleXeCollection.Name)]
    public sealed class OracleQueryLimitTestsOnXe : OracleQueryLimitTests
    {
        public OracleQueryLimitTestsOnXe(OracleXeAppFixture fixture) : base(fixture)
        {
        }
    }
}
