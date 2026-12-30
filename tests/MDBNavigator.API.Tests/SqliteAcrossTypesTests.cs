using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using System.Net;
using System.Net.Http.Json;
using static MDBNavigator.API.Tests.Infrastructure.SqliteCopyApp;

namespace MDBNavigator.API.Tests
{
    // A type of the other server: the new column's in SQLite, the one it gets on the way back, and the ordinary, the smallest and the largest value.
    public sealed record SqliteTypeCase(string Name, string Type, string InSqlite, string Back, params string[] Values);

    // A table copied from another server to SQLite and back, and its review, through the endpoints and the hub: the same facts for every server
    // (SqlitePostgresCopyTests, SqliteMySqlCopyTests, SqliteToSqlServerCopyTests). What SQLite's two halves do by themselves is in the provider's unit tests
    // (SqliteTransferTests).
    public abstract class SqliteAcrossTypesTests : IAsyncLifetime
    {
        private SqliteCopyApp _app = null!;
        private CopyEnd _server = null!;

        // ---- What each server says ----

        protected abstract string Product { get; }
        // Its types for a whole number, a text without a limit and one of 20 characters.
        protected abstract (string Whole, string Text, string Text20) Names { get; }
        protected abstract IReadOnlyList<SqliteTypeCase> Types { get; }
        // Where SQLite's own types go: bool, real, decimal(10,2), blob, date, datetime.
        protected abstract string[] TypesOfAFile { get; }
        // What else can stop a text of this server on its way into a file, before "a value is NULL".
        protected virtual string TextStopsIf => "";
        // Of a whole number that numbers itself, with the key.
        protected abstract string Numbered { get; }

        // Makes the test's own database or schema.
        protected abstract Task MakeAsync();
        protected abstract Task DropAsync();
        protected abstract Task ExecAsync(string sql);
        // The body of the app's connect request, the database and the schema.
        protected abstract (object Connect, string Database, string Schema) End { get; }
        // The provider's own client, to read what is stored.
        protected abstract Task<IDatabaseClient> ClientAsync();

        public async Task InitializeAsync()
        {
            await MakeAsync();
            _app = await StartAsync();
            _server = new CopyEnd(await _app.ConnectAsync(End.Connect), End.Database, End.Schema);
        }

        public async Task DisposeAsync()
        {
            await _app.DisposeAsync();
            await DropAsync();
        }

        private CopyEnd Sqlite => _app.Sqlite;

        // The server's rows in shared texts, by its reading half, ordered by the first column.
        private async Task<List<string?[]>> RowsAsync(string table)
        {
            await using var client = await ClientAsync();
            await using var source = await client.TransferReader.Open(End.Schema, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return [.. rows.OrderBy(row => long.Parse(row[0]!))];
        }

        // ---- There and back ----

        [Fact]
        public async Task Every_type_arrives_as_the_review_said_and_comes_back_as_it_was()
        {
            await ExecAsync($"create table typed (id {Names.Whole} primary key, {string.Join(", ", Types.Select(type => $"{type.Name} {type.Type}"))})");
            for (var row = 0; row < 3; row++)
            {
                await ExecAsync($"insert into typed values ({row + 1}, {string.Join(", ", Types.Select(type => type.Values[row]))})");
            }
            await ExecAsync("insert into typed (id) values (4)");
            var expected = await RowsAsync("typed");

            var review = await _app.ReviewAsync(_server, "typed", Sqlite, "typed");
            var finished = await _app.CopyAsync(_server, "typed", Sqlite, "typed");

            Assert.Null(Text(review, "blocker"));
            Assert.Equal(["integer", .. Types.Select(type => type.InSqlite)], review.GetProperty("columns").Strings("targetType"));
            Assert.Equal(4, finished.GetProperty("rowsCopied").GetInt64());
            // The script makes the same table.
            var definition = _app.Ask("select sql from sqlite_schema where name = 'typed'");
            var script = Text(review, "script")!;
            Assert.StartsWith($"-- The table {End.Schema}.typed of {Product}", script);
            _app.Exec(script.Replace("\"typed\"", "\"by_script\""));
            Assert.Equal(definition.Replace("\"typed\"", "\"by_script\""), _app.Ask("select sql from sqlite_schema where name = 'by_script'"));

            var back = await _app.ReviewAsync(Sqlite, "typed", _server, "back");
            await _app.CopyAsync(Sqlite, "typed", _server, "back");

            Assert.Null(Text(back, "blocker"));
            Assert.Equal(Types.Select(type => type.Back), back.GetProperty("columns").Strings("targetType").Skip(1));
            var stored = await RowsAsync("back");
            Assert.Equal(expected.Count, stored.Count);
            Assert.All(expected.Zip(stored), row => Assert.Equal(row.First.Select(Known), row.Second.Select(Known)));
        }

        // MySQL's type for true and false is a number in the shared types.
        private static string? Known(string? text) => text switch { "true" => "1", "false" => "0", _ => text };

        // ---- Replacing the rows ----

        // Between two types the rehearsal goes through the other writer: each way round it has to end, and leave nothing behind.
        [Fact]
        public async Task The_rows_of_a_table_are_replaced_each_way()
        {
            await ExecAsync($"create table r (id {Names.Whole} primary key)");
            await ExecAsync("insert into r values (1)");
            _app.Exec("create table r(id integer primary key); insert into r values (9);");

            await ReplaceAsync(_server, Sqlite);

            Assert.Equal("1", _app.Ask("select group_concat(id) from r"));

            _app.Exec("update r set id = 2");
            await ReplaceAsync(Sqlite, _server);

            Assert.Equal("2", Assert.Single(await RowsAsync("r"))[0]);

            async Task ReplaceAsync(CopyEnd from, CopyEnd to)
            {
                var copyId = Guid.NewGuid().ToString();
                await _app.Client.PostAsJsonAsync("/api/tableCopy/batch", new
                {
                    copyId, sourceConnectionId = from.ConnectionId, sourceDatabase = from.Database, sourceSchema = from.Schema,
                    targetConnectionId = to.ConnectionId, targetDatabase = to.Database, targetSchema = to.Schema, tables = new[] { "r" }, mode = "Replace"
                }).ShouldBeAsync(HttpStatusCode.Accepted);

                var finished = await _app.Hub.WaitForCopyBatchFinishedAsync(copyId, TimeSpan.FromSeconds(60));
                Assert.True(Text(finished, "status") == "Completed", finished.ToString());
            }
        }

        // ---- A file's own table ----

        // Without a type, with one of its own words, with dates in the forms that SQLite's functions take, and a whole number as a price.
        [Fact]
        public async Task A_files_own_table_arrives()
        {
            _app.Exec("""
                create table own(id integer primary key, any_value, word thing, done bool, price real, amount decimal(10,2), data blob, day date, at datetime, name varchar(20) unique, twice generated always as (id * 2));
                insert into own values (1, 5, 1.5, 1, 5, 7, x'00ff', '2024-02-29', '2024-02-29T13:45', 'ü'), (2, 'x', 'y', 'false', 0.1, 0.25, x'', '2024-03-01 00:00', '2024-03-01', null), (9223372036854775807, null, null, null, null, null, null, null, null, '😀');
                """);

            var review = await _app.ReviewAsync(Sqlite, "own", _server, "own");
            var finished = await _app.CopyAsync(Sqlite, "own", _server, "own");

            Assert.Null(Text(review, "blocker"));
            Assert.Equal([Names.Text, Names.Text, .. TypesOfAFile, Names.Text20], review.GetProperty("columns").Strings("targetType").Skip(1).Take(9));
            Assert.Contains("Loss: The column has no type, so a number in it becomes its text.", Remarks(Column(review, "any_value")));
            var rows = await RowsAsync("own");
            Assert.Equal(["1", "5", "1.5", "1", "5", "7", "00FF", "2024-02-29", "2024-02-29 13:45:00", "ü"], rows[0].Take(10).Select(Known));
            Assert.Equal(["2", "x", "y", "0", "0.1", "0.25", "", "2024-03-01", "2024-03-01 00:00:00", null], rows[1].Take(10).Select(Known));
            Assert.Equal(["9223372036854775807", null, null, null, null, null, null, null, null, "😀"], rows[2].Take(10));
            Assert.Contains("Column at: Some of the values were dates without a time. It is 00:00:00 now.", finished.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));
        }

        // The review looks at the rows of a small table. One that is changed after it stops the copy, and the log doesn't have the value.
        [Fact]
        public async Task A_value_that_the_type_does_not_promise_stops_the_copy()
        {
            var secret = $"secret-{Guid.NewGuid():N}";
            _app.Exec($"create table t(id integer primary key, day date); insert into t values (1, '2024-01-31'), (2, '{secret}');");

            var review = await _app.ReviewAsync(Sqlite, "t", _server, "t");
            var copyId = await _app.StartCopyAsync(Sqlite, "t", _server, "t");
            var error = Text(await _app.FinishAsync(copyId), "error");

            Assert.Equal("Column day: Row 2 has a value that stops the copy: it isn't a date written as 2024-01-31.", Text(review, "blocker"));
            Assert.Equal($"The row with id = 2, column day: it isn't a date written as 2024-01-31. The value is \"{secret}\".", error);
            Assert.NotEmpty(_app.Factory.Log.With($"Table copy {copyId}"));
            Assert.Empty(_app.Factory.Log.With(secret));
            // Nothing stayed.
            _app.Exec("delete from t where id = 2");
            await _app.CopyAsync(Sqlite, "t", _server, "t");
            Assert.Single(await RowsAsync("t"));
        }

        // ---- Numbering ----

        [Fact]
        public async Task A_table_goes_on_numbering_in_both_directions()
        {
            await ExecAsync($"create table n (id {Numbered}, v {Names.Whole})");
            await ExecAsync("insert into n (v) values (1), (2)");

            await _app.CopyAsync(_server, "n", Sqlite, "n");
            _app.Exec("insert into n(v) values (3)");
            await _app.CopyAsync(Sqlite, "n", _server, "again");
            await ExecAsync("insert into again (v) values (4)");

            Assert.Equal([["1", "1"], ["2", "2"], ["3", "3"], ["4", "4"]], await RowsAsync("again"));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Rows_are_added_to_an_existing_table()
        {
            await ExecAsync($"create table t (id {Names.Whole} primary key, name {Names.Text20}, extra {Names.Whole})");
            await ExecAsync("insert into t values (1, 'a', 5), (2, '007', null)");
            _app.Exec("create table t(ID integer primary key, Name text not null collate nocase, more int default 3); insert into t values (0, 'z', 0);");

            var review = await _app.ReviewAsync(_server, "t", Sqlite, "t", "Append");
            var finished = await _app.CopyAsync(_server, "t", Sqlite, "t", "Append");
            // And back, into the table that it came from.
            await ExecAsync("delete from t");
            await _app.CopyAsync(Sqlite, "t", _server, "t", "Append");

            Assert.Equal("integer 0|text 'z'|integer 0\ninteger 1|text 'a'|integer 3\ninteger 2|text '007'|integer 3", _app.Values("t"));
            Assert.Null(Text(review, "script"));
            Assert.Equal($"The copy stops if {TextStopsIf}a value is NULL.", Text(Column(review, "name"), "canStop"));
            Assert.Equal(["Loss: Not copied: the target has no column of that name."], Remarks(Column(review, "extra")));
            Assert.Equal(["extra"], finished.GetProperty("skippedColumns").EnumerateArray().Select(column => column.GetString()));
            Assert.Equal([["0", "z", null], ["1", "a", null], ["2", "007", null]], await RowsAsync("t"));
        }

        // ---- Stop ----

        [Fact]
        public async Task Stop_ends_a_copy_in_both_directions_and_leaves_no_table()
        {
            _app.Exec("create table big(id integer primary key, v varchar(20)); with recursive n(i) as (select 1 union all select i + 1 from n where i < 3000000) insert into big select i, printf('%020d', i) from n;");

            Assert.Equal("Cancelled", Text(await _app.StopAsync(await _app.StartCopyAsync(Sqlite, "big", _server, "big")), "status"));

            // Nothing holds the file, and the server has no table of that name.
            _app.Exec("delete from big where id > 1000000");
            await _app.CopyAsync(Sqlite, "big", _server, "big");
            _app.Exec("drop table big");
            Assert.Equal("Cancelled", Text(await _app.StopAsync(await _app.StartCopyAsync(_server, "big", Sqlite, "big")), "status"));
            Assert.Equal("", _app.Tables());
            await ExecAsync("drop table big");
        }
    }
}
