using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // The words, the kind and the place of an error, from the statement to the describer.
    public sealed class SqliteErrorTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();
        private readonly SqliteWorkPlaces _places = new(new SqliteOptions { MaxConcurrentQueries = 2, MaxValueBytes = 1_000_000, MaxMemoryBytes = 64 * 1024 * 1024 });
        private readonly DatabaseErrorDescribers _describer = new([new SqliteErrorDescriber()]);

        public SqliteErrorTests()
        {
            _files.Create("a.db", "create table t(id integer primary key, a text); create view broken as select nosuch from t; create view bad as select count(count(*)) c from t;");
        }

        public void Dispose() => _files.Dispose();

        private sealed record Failure(Exception Error, string Words, DatabaseErrorKind Kind, int? Offset);

        private async Task<Failure> FailAsync(string script, int? timeout = null, string database = "a.db")
        {
            StatementStarted? started = null;
            var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await foreach (var item in new SqliteQueryRunner(_files.Open(), _places, database).StreamQuery(script, 100, timeout))
                {
                    started = item as StatementStarted ?? started;
                }
            });
            return new Failure(error, _describer.Describe(error), _describer.Classify(error), _describer.OffsetInScript(error, script, started!));
        }

        // The place is where >> stands in the script.
        [Theory]
        [InlineData("select * >>frm t", "near \"frm\": syntax error")]
        [InlineData("select 1;\r\n\r\n-- é\r\nselect 'é漢😀',\r\n  >>nosuch from t; select 2", "no such column: nosuch")]
        [InlineData("select id from t where a = 'nosuch' and >>nosuch > 1", "no such column: nosuch")]
        [InlineData("select >>\"nosuch\" from t", "no such column: \"nosuch\" - should this be a string literal in single-quotes?")]
        [InlineData("select 1, >>nosuch(1)", "no such function: nosuch")]
        [InlineData("select >>'never closed; select 2", "unrecognized token: \"'never closed; select 2\"")]
        [InlineData("explain select * >>frm t", "near \"frm\": syntax error")]
        // A statement only once "EXPLAIN " is in front of it, as it is when its values are counted.
        [InlineData("/* 😀 */ >>query plan select 1", "near \"query\": syntax error")]
        [InlineData(">>frm", "near \"frm\": syntax error")]
        // Ended too early: after the statement's last character.
        [InlineData("select * from>> ; select 1", "incomplete input")]
        [InlineData("select 1;\ncreate temp trigger r after insert on t begin select 1; select 2;>>", "incomplete input")]
        public async Task A_statement_SQLite_can_not_read_is_marked_where_it_is_wrong(string marked, string words)
        {
            var failure = await FailAsync(marked.Replace(">>", ""));
            Assert.Equal((words, DatabaseErrorKind.Other, marked.IndexOf(">>", StringComparison.Ordinal)), (failure.Words, failure.Kind, failure.Offset));
        }

        [Theory]
        // SQLite names no place for these.
        [InlineData("select 'a' < 'b' collate nosuch", "Error 257: no such collation sequence: nosuch")]
        [InlineData("select 1 from t x join t y on x.nosuch = 1", "no such column: x.nosuch")]
        [InlineData("select * from nosuch", "no such table: nosuch")]
        [InlineData("select json('{bad')", "malformed JSON")]
        // The mistake is in the text of a view or a trigger, not in the script.
        [InlineData("select 1, 2, 3, * from broken", "no such column: nosuch")]
        [InlineData("select c from bad", "misuse of aggregate function count()")]
        [InlineData("create temp table n(a); create temp trigger r after insert on n begin select new.nosuch; end; insert into n values (1)", "no such column: new.nosuch")]
        // More than the number 1: SQLite's exact one.
        [InlineData("create temp table n(a unique); insert into n values ('x'), ('x')", "Error 2067: UNIQUE constraint failed: n.a")]
        [InlineData("select 1 limit 'a'", "Error 20: datatype mismatch")]
        // Not counted: it has the number of a mistake.
        [InlineData("insert into sqlite_schema values (1)", "table sqlite_master may not be modified")]
        [InlineData("select a like printf('%.*c', 251, 'x') from (select 'x' a)", "LIKE or GLOB pattern too complex\nHINT: A pattern may have up to 250 bytes on this server.")]
        public async Task Other_errors_have_no_place(string script, string words)
        {
            var failure = await FailAsync(script);
            Assert.Equal((words, DatabaseErrorKind.Other, null), (failure.Words, failure.Kind, failure.Offset));
        }

        // The program that made the file has a function that this app doesn't have. SQLite then names a place in the text of the index.
        [Theory]
        [InlineData("insert into p(a, b) values (1, 2)", "unknown function: myfn()")]
        [InlineData("update p set a = 1 where b = 2 and a > 0", "unknown function: myfn()")]
        [InlineData("delete from p where a = 1 and b = 2", "unknown function: myfn()")]
        [InlineData("pragma integrity_check; select 1, 2, 3, 4, 5", "unknown function: myfn()")]
        [InlineData("select * from p where >>myfn(a) = 1", "no such function: myfn")]
        public async Task A_function_that_is_missing_in_the_file_has_no_place_in_the_script(string marked, string words)
        {
            using (var maker = SqliteTestFiles.Connect(_files["f.db"]))
            {
                maker.CreateFunction("myfn", (long? x) => x, isDeterministic: true);
                SqliteTestFiles.Run(maker, "create table p(a, b); create index pi on p(myfn(a));");
            }
            var failure = await FailAsync(marked.Replace(">>", ""), database: "f.db");
            var place = marked.IndexOf(">>", StringComparison.Ordinal);
            Assert.Equal((words, DatabaseErrorKind.Other, place < 0 ? null : place), (failure.Words, failure.Kind, failure.Offset));
        }

        // What isn't a statement of the script can fail too, as registering the functions does when SQLite has no memory. So the whole thread
        // is covered, not only SqliteWork.Must.
        [Fact]
        public async Task A_drivers_error_anywhere_in_a_run_becomes_one_of_the_file()
        {
            var work = await SqliteWork.StartAsync(_places, _files.Open(), "a.db", write: false, work => SqliteException.ThrowExceptionForRC(raw.SQLITE_NOMEM, work.Database), null, default);
            var error = await Assert.ThrowsAsync<SqliteFileException>(() => work.Done);
            Assert.Equal(("Error 7: out of memory" + SqliteErrorDescriber.MemoryHint, DatabaseErrorKind.LimitReached), (_describer.Describe(error), _describer.Classify(error)));
        }

        // The driver adds a sentence with a link, and has only the extended number, when SQLite's connection doesn't have the error.
        [Fact]
        public void An_error_the_connection_does_not_have_reads_the_same()
        {
            var driver = Assert.Throws<SqliteException>(() => SqliteException.ThrowExceptionForRC(raw.SQLITE_READONLY_ROLLBACK, null));
            Assert.Contains("https://", driver.Message);
            var error = SqliteFileException.From(driver);
            Assert.Equal(("Error 776: attempt to write a readonly database", 8, 776), (error.Message, error.SqliteErrorCode, error.SqliteExtendedErrorCode));
        }

        [Theory]
        [InlineData("insert into t values (1, 'a')", "Error 8: attempt to write a readonly database", SqliteErrorDescriber.ReadOnlyHint)]
        [InlineData("create table n(a)", "Error 8: attempt to write a readonly database", SqliteErrorDescriber.ReadOnlyHint)]
        [InlineData("attach 'b.db' as b", "Error 23: not authorized", SqliteErrorDescriber.DeniedHint)]
        [InlineData("vacuum", "Error 23: authorization denied", SqliteErrorDescriber.DeniedHint)]
        [InlineData("vacuum into 'b.db'", "Error 23: authorization denied", SqliteErrorDescriber.DeniedHint)]
        [InlineData("pragma cache_size = 5", "Error 23: not authorized", SqliteErrorDescriber.DeniedHint)]
        // Mistyped: only the known ones are allowed.
        [InlineData("pragma nosuch", "Error 23: not authorized", SqliteErrorDescriber.DeniedHint)]
        [InlineData("select * from pragma_database_list", "Error 23: not authorized", SqliteErrorDescriber.DeniedHint)]
        [InlineData("create virtual table temp.f using fts5(a)", "Error 23: not authorized", SqliteErrorDescriber.DeniedHint)]
        [InlineData("select load_extension('x')", "not authorized", SqliteErrorDescriber.DeniedHint)]
        public async Task What_this_server_refuses_has_a_hint_and_counts(string script, string words, string hint)
        {
            var failure = await FailAsync(script);
            Assert.Equal((words + hint, DatabaseErrorKind.PermissionDenied, null), (failure.Words, failure.Kind, failure.Offset));
        }

        [Theory]
        [InlineData("select zeroblob(1000001)", null, "Error 18: string or blob too big. A value")]
        [InlineData("with recursive r(x) as (select 1 union all select x + 1 from r) select count(*) from r", 1, "The statement took longer than ")]
        [InlineData("with recursive r(x) as (select 1 union all select x + 1 from r) select x from r order by zeroblob(1000) || x", null, "The SQLite queries running on this server need more than ")]
        public async Task A_limit_says_which_and_counts(string script, int? timeout, string words)
        {
            var failure = await FailAsync(script, timeout);
            Assert.StartsWith(words, failure.Words);
            Assert.Equal((DatabaseErrorKind.LimitReached, null), (failure.Kind, failure.Offset));
        }

        // It fails before the statement's own limit is known, while its values are counted.
        [Theory]
        [InlineData("select length('", "x", "')")]
        [InlineData("select length(x'", "00", "')")]
        public async Task A_value_in_the_script_over_the_limit_says_which_limit(string before, string one, string after)
        {
            var failure = await FailAsync(before + string.Concat(Enumerable.Repeat(one, 1_000_001)) + after);
            Assert.StartsWith("Error 18: string or blob too big. A value", failure.Words);
            Assert.Contains("Sqlite:MaxValueBytes", failure.Words);
            Assert.Equal((DatabaseErrorKind.LimitReached, null), (failure.Kind, failure.Offset));
        }

        [Fact]
        public void A_locked_file_and_an_interrupted_change_have_a_hint_and_do_not_count()
        {
            using var other = SqliteTestFiles.Connect(_files["a.db"]);
            SqliteTestFiles.Run(other, "begin exclusive");
            var locked = Assert.Throws<SqliteFileException>(() => _files.Open().Open("a.db"));
            Assert.Equal("Error 5: database is locked" + SqliteErrorDescriber.LockedHint, _describer.Describe(locked));
            Assert.Equal(DatabaseErrorKind.Other, _describer.Classify(locked));

            var interrupted = SqliteFileException.From(new SqliteException("SQLite Error 8: 'attempt to write a readonly database'.", 8, 776));
            Assert.Equal("Error 776: attempt to write a readonly database" + SqliteErrorDescriber.InterruptedChangeHint, _describer.Describe(interrupted));
            Assert.Equal(DatabaseErrorKind.Other, _describer.Classify(interrupted));
        }

        // The app's own database throws the driver's exception.
        [Fact]
        public void An_error_of_the_apps_own_database_is_not_this_describers()
        {
            var error = new SqliteException("SQLite Error 5: 'database is locked'.", 5);
            Assert.False(new SqliteErrorDescriber().Recognises(error));
            Assert.Equal((error.Message, DatabaseErrorKind.Other), (_describer.Describe(error), _describer.Classify(error)));
        }

        // SQLite quotes the word it doesn't understand, however long.
        [Fact]
        public async Task A_message_that_is_cut_keeps_its_end_and_its_place()
        {
            var failure = await FailAsync("select a frm " + new string('x', 5000));
            Assert.EndsWith("x\": syntax error", failure.Words);
            Assert.InRange(failure.Words.Length, 1500, 2100);
            Assert.Equal(13, failure.Offset);
        }
    }
}
