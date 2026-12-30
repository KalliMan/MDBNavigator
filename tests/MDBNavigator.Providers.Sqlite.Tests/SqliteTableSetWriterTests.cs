using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // The keys of tables that a copy fills and the deletion of their rows, with real files; and the rehearsal of a copy, which must save nothing.
    public sealed class SqliteTableSetWriterTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();

        public SqliteTableSetWriterTests()
        {
            _files.Create("a.db", """
                create table parent(id integer primary key);
                create table child(id integer primary key, up references PARENT(id), self references child(id));
                create table other(id integer primary key, up references child(id));
                create table apart(id integer primary key);
                create view v as select 1 a;
                insert into parent values (1), (2);
                insert into child values (1, 1, null), (2, 2, 1);
                """);
        }

        public void Dispose() => _files.Dispose();

        private static SqliteWorkPlaces Places(bool allowWrites = true) => new(new SqliteOptions { AllowWrites = allowWrites, MaxConcurrentQueries = 2 }) { MinFreeDiskBytes = _ => 0 };

        private SqliteClient Open(SqliteWorkPlaces? places = null) => SqliteClient.Open(_files.Open(allowWrites: true), places ?? Places(), "a.db");

        private string Dump(string sql)
        {
            using var connection = SqliteTestFiles.Connect(_files["a.db"]);
            return SqliteTestFiles.Run(connection, sql)?.ToString() ?? "";
        }

        private string Counts() => Dump("select (select count(*) from parent) || ' ' || (select count(*) from child)");

        [Fact]
        public async Task The_keys_that_begin_or_end_at_the_tables()
        {
            await using var client = Open();
            var keys = await client.TableSets.ReadKeys("main", ["child"]);

            Assert.True(keys.IgnoreCase);
            // PARENT comes back as the file spells the table.
            Assert.Equal(
                [new TableSetKey("main", "child", "main", "child"), new TableSetKey("main", "child", "main", "parent"), new TableSetKey("main", "other", "main", "child")],
                keys.Keys.OrderBy(key => key.FromTable, StringComparer.Ordinal).ThenBy(key => key.ToTable, StringComparer.Ordinal));
            Assert.Empty((await client.TableSets.ReadKeys("main", ["apart"])).Keys);
        }

        [Fact]
        public async Task A_file_with_names_that_cant_be_told_apart()
        {
            // SQLite reads the first of the two and skips the second.
            _files.Create("a.db", "pragma writable_schema = on; insert into sqlite_schema values ('table', 'APART', 'APART', 0, 'CREATE TABLE IF NOT EXISTS APART (x)');");
            await using var client = Open();

            var error = await Assert.ThrowsAsync<InvalidScriptException>(() => client.TableSets.ReadKeys("main", ["parent"]));
            Assert.Equal("The foreign keys of this file can't be read, so its tables can't be filled together.", error.Message);
        }

        [Fact]
        public async Task The_rows_of_all_the_tables_are_deleted()
        {
            await using var client = Open();
            await client.TableSets.Empty("main", ["child", "parent"]);

            Assert.Equal("0 0", Counts());
        }

        [Fact]
        public async Task All_of_them_or_nothing()
        {
            _files.Create("a.db", "create trigger keep before delete on parent when old.id = 2 begin select raise(ignore); end;");
            await using var client = Open();

            var error = await Assert.ThrowsAsync<InvalidScriptException>(() => client.TableSets.Empty("main", ["child", "parent"]));
            Assert.Equal("Rows of parent stayed after they were deleted: a trigger may keep them. Nothing was deleted.", error.Message);
            Assert.Equal("2 2", Counts());

            await Assert.ThrowsAsync<DatabaseObjectNotFoundException>(() => client.TableSets.Empty("main", ["child", "nothing"]));
            Assert.Equal("2 2", Counts());

            // In the wrong order a key stops it, with the child's rows gone and back again.
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => client.TableSets.Empty("main", ["apart", "parent"]));
            Assert.Equal("2 2", Counts());
        }

        [Fact]
        public async Task Only_with_AllowWrites()
        {
            await using var client = Open(Places(allowWrites: false));

            await Assert.ThrowsAsync<FeatureNotAvailableException>(() => client.TableSets.Empty("main", ["child"]));
            Assert.Equal("2 2", Counts());
        }

        [Fact]
        public async Task A_stopped_deletion_deletes_nothing()
        {
            await using var client = Open();
            using var stop = new CancellationTokenSource();
            await stop.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TableSets.Empty("main", ["child", "parent"], stop.Token));
            Assert.Equal("2 2", Counts());
        }

        // The rehearsal of a copy (TableCopyRunner.CheckAsync): one row is soon written, so the copy must wait for onStarted.
        // A cancelled task isn't a faulted one, and the rehearsal throws a cancellation: the work must be stopped for that too.
        [Theory]
        [InlineData(typeof(NotSupportedException))]
        [InlineData(typeof(OperationCanceledException))]
        public async Task A_copy_saves_nothing_when_onStarted_throws(Type thrown)
        {
            _files.Create("b.db", "create table one(a); insert into one values (1);");
            _files.Create("a.db", "create table one(a);");
            var folder = _files.Open(allowWrites: true);
            var places = Places();
            await using var source = SqliteClient.Open(folder, places, "b.db");

            var copy = new SqliteTableCopier(folder, places, "a.db").CopyFrom(source,
                new TableCopySpec { SourceSchema = "main", SourceTable = "one", TargetSchema = "main", TargetTable = "one", Mode = TableCopyMode.Append },
                async _ =>
                {
                    await Task.Delay(500);
                    throw (Exception)Activator.CreateInstance(thrown)!;
                },
                _ => Task.CompletedTask);
            await Assert.ThrowsAsync(thrown, () => copy.WaitAsync(TimeSpan.FromSeconds(30)));

            Assert.Equal("0", Dump("select count(*) from one"));
        }
    }
}
