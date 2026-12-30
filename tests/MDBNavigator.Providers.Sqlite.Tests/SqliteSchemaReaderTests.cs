using MDBNavigator.Providers.Abstractions.Schema;
using Microsoft.Data.Sqlite;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public sealed class SqliteSchemaReaderTests : IDisposable
    {
        private readonly SqliteTestFiles _files = new();
        private readonly SqliteConnection _connection;
        private readonly SqliteSchemaReader _reader;

        public SqliteSchemaReaderTests()
        {
            _files.Create("a.db", """
                create table zeta (id integer primary key autoincrement, note);
                create table Alpha (code text primary key, strict_code text not null unique, n int, twice as (n * 2) virtual, kept as (n * 3) stored);
                create index ix_n on Alpha(n);
                create unique index ix_unique_n on Alpha(n, code);
                create table copy as select code, n from Alpha;
                create virtual table search using fts5(body);
                create view v as select code from Alpha;
                create table dropped (x);
                create view broken as select x from dropped;
                drop table dropped;
                """);
            _connection = _files.Open().Open("a.db");
            _reader = new SqliteSchemaReader(_files.Open(), _connection, new SqliteWorkReads(new SqliteWorkPlaces(new SqliteOptions()), _files.Open(), "a.db"));
        }

        public void Dispose()
        {
            _connection.Dispose();
            _files.Dispose();
        }

        private static string Text(TableColumn column) => $"{column.ColumnName}|{column.DataType}|{column.IsNullable}";

        [Fact]
        public async Task Tables_are_in_order_with_SQLites_own_last()
        {
            var tables = (await _reader.GetTables()).ToList();

            Assert.Equal(
                ["Alpha", "copy", "search", "search_config", "search_content", "search_data", "search_docsize", "search_idx", "zeta", "sqlite_sequence"],
                tables.Select(table => table.Name));
            Assert.All(tables, table => Assert.Equal("main", table.DatabaseSchema));
            Assert.Equal(["broken", "v"], (await _reader.GetViews()).Select(view => view.Name));
        }

        [Fact]
        public async Task Columns_have_the_declared_type_and_whether_they_take_null()
        {
            var alpha = await _reader.GetTableDefinition("main", "Alpha");
            var zeta = await _reader.GetTableDefinition("main", "zeta");

            // A primary key that isn't the row's number takes null unless it is declared NOT NULL.
            Assert.Equal(
                ["code|TEXT|True", "strict_code|TEXT|False", "n|INT|True", "twice||True", "kept||True"],
                alpha.Columns.Select(Text));
            Assert.Equal(["id|INTEGER|False", "note||True"], zeta.Columns.Select(Text));
        }

        [Fact]
        public async Task A_virtual_tables_helper_columns_are_left_out()
        {
            var search = await _reader.GetTableDefinition("main", "search");

            Assert.Equal(["body"], search.Columns.Select(column => column.ColumnName));
        }

        private static string Text(IndexKey key) => $"{key.Schema}.{key.Table}|{key.Name}|{key.Kind}|{key.Key ?? "?"}|{key.Condition ?? "whole"}";

        // broken can't be looked into, search is virtual, and nosuch isn't there: they are left out, and the others still come.
        [Fact]
        public async Task Index_keys_are_those_of_the_ordinary_tables()
        {
            var keys = await _reader.GetIndexKeys(["zeta", "broken", "v", "search", "nosuch", "copy", "Alpha"]);

            Assert.Equal([
                "main.zeta|rowid|primary key|id|whole",
                "main.Alpha|sqlite_autoindex_Alpha_1|primary key|code|whole",
                "main.Alpha|ix_n|index|n|whole",
                "main.Alpha|ix_unique_n|unique index|n|whole",
                "main.Alpha|ix_unique_n|unique index|code|whole",
                "main.Alpha|sqlite_autoindex_Alpha_2|unique index|strict_code|whole"], keys.Select(Text));
            Assert.Empty(await _reader.GetIndexKeys([]));
        }

        // What looks like a table can be anything there, as for the diagram.
        [Fact]
        public async Task A_file_with_odd_names_is_not_asked_for_index_keys()
        {
            _files.Create("odd.db", """
                create table t (id integer primary key);
                create table u (x);
                pragma writable_schema = on;
                update sqlite_schema set name = name || char(0) || 'x' where name = 'u';
                """);
            using var connection = _files.Open().Open("odd.db");

            Assert.Empty(await new SqliteSchemaReader(_files.Open(), connection).GetIndexKeys(["t"]));
        }

        [Fact]
        public async Task Indexes_have_their_kind()
        {
            var indexes = (await _reader.GetTableDefinition("main", "Alpha")).Indexes!.ToList();

            Assert.Equal(
                [IndexType.PrimaryKey, IndexType.UniqueConstraint, IndexType.Unique, IndexType.Regular],
                indexes.Select(index => index.IndexType));
            Assert.Equal(["ix_unique_n", "ix_n"], indexes.Skip(2).Select(index => index.IndexName));
            Assert.Equal([true, true, true, false], indexes.Select(index => index.IsUnique));
        }

        [Theory]
        [InlineData("main", "v")]
        [InlineData("main", "broken")]
        [InlineData("main", "nosuch")]
        [InlineData("temp", "Alpha")]
        [InlineData("main", "alpha")]
        public async Task What_is_not_a_table_of_the_file_has_an_empty_definition(string schema, string name)
        {
            var definition = await _reader.GetTableDefinition(schema, name);

            Assert.Empty(definition.Columns);
            Assert.Empty(definition.Indexes!);
            Assert.Empty(definition.Constraints!);
        }

        [Fact]
        public async Task A_cancelled_read_ends()
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => _reader.GetTables(new CancellationToken(canceled: true)));
        }

        [Fact]
        public async Task Without_a_file_there_are_only_the_databases()
        {
            var reader = new SqliteSchemaReader(_files.Open(), null);

            Assert.Equal(["a.db"], (await reader.GetDatabases()).Select(database => database.Name));
            var error = await Assert.ThrowsAsync<ArgumentException>(() => reader.GetTables());
            Assert.Equal("No database is chosen.", error.Message);
        }
    }
}
