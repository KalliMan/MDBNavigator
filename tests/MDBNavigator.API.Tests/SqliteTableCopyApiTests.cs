using MDBNavigator.API.Tests.Infrastructure;
using System.Net;
using static MDBNavigator.API.Tests.Infrastructure.SqliteCopyApp;

namespace MDBNavigator.API.Tests
{
    // A table copied within a SQLite file and from one file to another, through the endpoints and the hub. What becomes of definitions and values, locks,
    // limits and Stop are in the provider's unit tests (SqliteTableCopierTests). Copies to and from the other server types: SqliteAcrossTypesTests.
    // No container.
    public sealed class SqliteTableCopyApiTests : IAsyncLifetime
    {
        private const string Item = "create table item(id integer primary key autoincrement, name varchar(20) not null unique, price real check (price > 0)); insert into item values (1, 'one', 5), (7, 'two', null);";

        private SqliteCopyApp _app = null!;

        public async Task InitializeAsync() => _app = await StartAsync(setup: Item);

        public async Task DisposeAsync() => await _app.DisposeAsync();

        private CopyEnd Here => _app.Sqlite;
        private CopyEnd There => _app.Sqlite with { Database = "other.db" };

        [Fact]
        public async Task A_table_is_copied_within_a_file_and_into_another_one()
        {
            _app.Exec("create table x(a)", "other.db");

            var finished = await _app.CopyAsync(Here, "item", Here, "item 2");
            await _app.CopyAsync(Here, "item 2", There, "item");

            Assert.Equal(2, finished.GetProperty("rowsCopied").GetInt64());
            Assert.Equal("item,item 2", _app.Tables());
            Assert.Equal(_app.Values("item"), _app.Values("item 2"));
            Assert.Equal(_app.Values("item"), _app.Values("item", "other.db"));
            Assert.Equal("CREATE TABLE \"item\"(id integer primary key autoincrement, name varchar(20) not null unique, price real check (price > 0))", _app.Ask("select sql from sqlite_schema where name = 'item'", "other.db"));
        }

        [Fact]
        public async Task Rows_are_added_to_an_existing_table()
        {
            _app.Exec("create table old(ID integer primary key, name text, more int default 3); insert into old values (2, 'x', 4);", "other.db");

            var finished = await _app.CopyAsync(Here, "item", There, "old", "Append");

            Assert.Equal("integer 1|text 'one'|integer 3\ninteger 2|text 'x'|integer 4\ninteger 7|text 'two'|integer 3", _app.Values("old", "other.db"));
            Assert.Equal(["price"], finished.GetProperty("skippedColumns").EnumerateArray().Select(column => column.GetString()));
        }

        // SQLite's words can name the value's column, and the log has neither those nor a value.
        [Fact]
        public async Task A_row_that_the_target_refuses_undoes_all_and_is_not_logged()
        {
            _app.Exec("create table old(id integer primary key, name text check (name <> 'two'));", "other.db");

            var copyId = await _app.StartCopyAsync(Here, "item", There, "old", "Append");
            var error = Text(await _app.FinishAsync(copyId), "error");

            Assert.StartsWith("Row 2: ", error);
            Assert.Contains("name <> 'two'", error);
            Assert.Equal("0", _app.Ask("select count(*) from old", "other.db"));
            Assert.NotEmpty(_app.Factory.Log.With($"Table copy {copyId}"));
            Assert.Empty(_app.Factory.Log.With("'two'"));
        }

        [Fact]
        public async Task Stop_ends_a_running_copy_and_leaves_no_table()
        {
            _app.Exec("create table big(id integer primary key, v text); with recursive n(i) as (select 1 union all select i + 1 from n where i < 3000000) insert into big select i, printf('%050d', i) from n;");
            var before = _app.Ask("pragma schema_version");

            Assert.Equal("Cancelled", Text(await _app.StopAsync(await _app.StartCopyAsync(Here, "big", Here, "big2")), "status"));

            Assert.Equal("big,item", _app.Tables());
            Assert.Equal(before, _app.Ask("pragma schema_version"));
            _app.Exec("insert into item values (8, 'free again', 1)");
        }

        [Fact]
        public async Task Without_the_right_to_write_there_is_no_copy_into_a_file()
        {
            await using var app = await StartAsync(allowWrites: false, setup: Item);

            Assert.Equal("Not available for SQLite.", await app.FailAsync(app.Sqlite, "item", app.Sqlite, "item2"));
            Assert.Equal("item", app.Tables());
        }

        // A review is for a copy to another type.
        [Fact]
        public async Task A_copy_between_files_has_no_review()
            => await _app.PostReviewAsync(Here, "item", There, "item").ShouldBeAsync(HttpStatusCode.BadRequest);
    }
}
