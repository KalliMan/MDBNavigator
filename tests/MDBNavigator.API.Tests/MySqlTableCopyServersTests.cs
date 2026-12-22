using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions.TableCopy;
using static MDBNavigator.API.Tests.Infrastructure.MySqlCopyServer;

namespace MDBNavigator.API.Tests
{
    // A table copy from MySQL to MariaDB and back: what only one of the two has. Within one server: MySqlTableCopyTests.
    [Collection(MySqlPairCollection.Name)]
    public sealed class MySqlTableCopyServersTests : IAsyncLifetime
    {
        private readonly MySqlCopyServer _mySql;
        private readonly MySqlCopyServer _mariaDb;
        // The same name on both, as with a copy of a whole server.
        private readonly string _database = $"copy_{Guid.NewGuid():N}";

        public MySqlTableCopyServersTests(MySqlPairFixture fixture)
        {
            _mySql = fixture.MySql;
            _mariaDb = fixture.MariaDb;
        }

        public Task InitializeAsync() => Task.WhenAll(_mySql.ExecAsync("", $"CREATE DATABASE {_database}"), _mariaDb.ExecAsync("", $"CREATE DATABASE {_database}"));

        public Task DisposeAsync() => Task.WhenAll(_mySql.ExecAsync("", $"DROP DATABASE {_database}"), _mariaDb.ExecAsync("", $"DROP DATABASE {_database}"));

        private Place In(MySqlCopyServer server, string table) => new(server, _database, table);

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Every_type_that_both_have_arrives_exactly(bool toMariaDb)
        {
            var (from, to) = toMariaDb ? (_mySql, _mariaDb) : (_mariaDb, _mySql);
            // Two zones, and neither is the other's.
            await using var fromZone = await from.WithGlobalAsync("time_zone", "Europe/Berlin");
            await using var toZone = await to.WithGlobalAsync("time_zone", "America/New_York");
            await from.ExecAsync(_database, MySqlTableCopyTests.TypesTable);

            var result = (await CopyAsync(In(from, "types"), In(to, "types"))).Completed;

            Assert.Equal(toMariaDb ? 0 : 2, result.Notes.Count);
            Assert.Equal(await from.ContentAsync(_database, "types"), await to.ContentAsync(_database, "types"));

            // And back: every type fits the one it came from, but MySQL's json, which would sort a text's members.
            await from.ExecAsync(_database, "CREATE TABLE back LIKE types");
            if (toMariaDb)
            {
                Assert.StartsWith("Some values could change on the way: `js` longtext (utf8mb4) into json.", (await CopyAsync(In(to, "types"), In(from, "back"), TableCopyMode.Append)).Refusal);
                await from.ExecAsync(_database, "ALTER TABLE types DROP js; ALTER TABLE back DROP js");
            }
            Assert.Empty((await CopyAsync(In(to, "types"), In(from, "back"), TableCopyMode.Append)).Completed.Notes);
            Assert.Equal(await from.ContentAsync(_database, "types"), await from.ContentAsync(_database, "back"));
        }

        [Fact]
        public async Task From_MySql_to_MariaDb()
        {
            await _mySql.ExecAsync(_database, """
                CREATE TABLE t (id int PRIMARY KEY, a varchar(20) COLLATE utf8mb4_0900_ai_ci, b varchar(20) COLLATE utf8mb4_ja_0900_as_cs, p point NOT NULL SRID 4326, j json NOT NULL,
                    u char(36) DEFAULT (uuid()), n int NOT NULL DEFAULT (abs(-3)), g int GENERATED ALWAYS AS (id + 1) VIRTUAL NOT NULL, c geomcollection, h int INVISIBLE);
                INSERT INTO t (id, a, b, p, j, h) VALUES (1, 'A', 'あ', ST_GeomFromText('POINT(10 20)', 4326), '{"b": 1, "a": [1.5, "ü"]}', 7);
                CREATE TABLE g (v varchar(5) CHARACTER SET gb18030);
                """);

            var result = (await CopyAsync(In(_mySql, "t"), In(_mariaDb, "t"))).Completed;

            Assert.Equal("""
                The target server doesn't have the collation of `b` (utf8mb4_ja_0900_as_cs): there the new table uses its character set's default, and may sort and compare differently.
                MariaDB can't fix the SRID of `p` in the column. The values keep theirs.
                The generated column `g` is not marked NOT NULL in the new table, which MariaDB doesn't allow.
                The new table computes the generated column `g` itself, and MySQL and MariaDB can compute some expressions differently.
                """.ReplaceLineEndings(), string.Join(Environment.NewLine, result.Notes));
            Assert.Equal(await _mySql.ContentAsync(_database, "t"), await _mariaDb.ContentAsync(_database, "t"));
            var definition = await _mariaDb.DefinitionAsync(_database, "t");
            // MariaDB's name for it.
            Assert.Matches("`a` varchar\\(20\\)( CHARACTER SET utf8mb4)? COLLATE utf8mb4_(0900_ai_ci|uca1400_ai_ci|uca1400_nopad_ai_ci)|COLLATE=utf8mb4_0900_ai_ci", definition);
            Assert.Contains("CHECK (json_valid(`j`))", definition);
            Assert.Contains("INVISIBLE", definition);
            await _mariaDb.ExecAsync(_database, "INSERT INTO t (id, p, j) VALUES (2, POINT(1, 2), '1')");
            Assert.Equal("36|3|3", await _mariaDb.TextAsync(_database, "SELECT LENGTH(u), n, g FROM t WHERE id = 2"));

            Assert.Equal("The column `v` has the character set gb18030, which the target server doesn't have.", (await CopyAsync(In(_mySql, "g"), In(_mariaDb, "g"))).Refusal);
        }

        [Fact]
        public async Task From_MariaDb_to_MySql()
        {
            await _mariaDb.ExecAsync(_database, """
                CREATE TABLE t (id int PRIMARY KEY, a varchar(20) COLLATE utf8mb4_uca1400_ai_ci, u char(36) DEFAULT uuid(), n int NOT NULL DEFAULT (abs(-3)), tx text DEFAULT 'it''s', e varchar(9) DEFAULT 'x)',
                    d datetime NOT NULL DEFAULT current_timestamp() ON UPDATE current_timestamp(), j json, i double DEFAULT 1.5e10, z varchar(9) DEFAULT NULL, da date DEFAULT curdate());
                INSERT INTO t (id, a, j) VALUES (1, 'A', '{"b":1,"a":2}');
                CREATE TABLE x1 (v uuid); CREATE TABLE x2 (v inet6); CREATE TABLE x3 (v vector(2));
                """);

            var result = (await CopyAsync(In(_mariaDb, "t"), In(_mySql, "t"))).Completed;

            Assert.Equal("""
                The target server doesn't have the collation of `a` (utf8mb4_uca1400_ai_ci), `u` (utf8mb4_uca1400_ai_ci), `tx` (utf8mb4_uca1400_ai_ci), `e` (utf8mb4_uca1400_ai_ci), `z` (utf8mb4_uca1400_ai_ci): there the new table uses its character set's default, and may sort and compare differently.
                MariaDB keeps json as text, so `j` is longtext in the new table.
                """.ReplaceLineEndings(), string.Join(Environment.NewLine, result.Notes));
            Assert.Equal(await _mariaDb.ContentAsync(_database, "t"), await _mySql.ContentAsync(_database, "t"));
            await _mySql.ExecAsync(_database, "INSERT INTO t (id) VALUES (2)");
            Assert.Equal("36|3|it's|x)|1|15000000000|<null>|1", await _mySql.TextAsync(_database, "SELECT LENGTH(u), n, tx, e, d > '2026-01-01', i, z, da > '2026-01-01' FROM t WHERE id = 2"));

            Assert.Equal("The column `v` has the type uuid, which MySQL 8.4 doesn't have.", (await CopyAsync(In(_mariaDb, "x1"), In(_mySql, "x"))).Refusal);
            Assert.Equal("The column `v` has the type inet6, which MySQL 8.4 doesn't have.", (await CopyAsync(In(_mariaDb, "x2"), In(_mySql, "x"))).Refusal);
            Assert.Equal("The column `v` has the type vector, which MySQL 8.4 doesn't have.", (await CopyAsync(In(_mariaDb, "x3"), In(_mySql, "x"))).Refusal);
        }

        // The texts in expressions that MariaDB wouldn't read as MySQL writes them (_utf8mb4'…', \'), and the other way around.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task The_texts_in_expressions_keep_their_values(bool toMariaDb)
        {
            var (from, to) = toMariaDb ? (_mySql, _mariaDb) : (_mariaDb, _mySql);
            await from.ExecAsync(_database, """
                CREATE TABLE t (id int PRIMARY KEY, a varchar(20),
                    s varchar(60) GENERATED ALWAYS AS (concat(a, ' o''clock ', 'a\\b', 'line\nbreak', 'é€')) STORED,
                    v varchar(60) GENERATED ALWAYS AS (concat(a, 'q"d', '\\''', '\0', '\Z', '100\\%', 'cr\rtab\t')) VIRTUAL,
                    c varchar(20) GENERATED ALWAYS AS (case a when 'o''k' then 'y''es' else 'no' end) STORED,
                    d varchar(60) DEFAULT (concat('it''s ', 'a\\b\né')));
                INSERT INTO t (id, a) VALUES (1, 'five'), (2, 'o''k');
                """);

            var created = (await CopyAsync(In(from, "t"), In(to, "t"))).Completed;

            Assert.Equal(["The new table computes the generated column `s`, `v`, `c` itself, and MySQL and MariaDB can compute some expressions differently."], created.Notes.Where(note => note.Contains("computes")));
            Assert.Equal(await from.ContentAsync(_database, "t", asText: true), await to.ContentAsync(_database, "t", asText: true));
            // What the new table works out and fills in itself, later.
            await from.ExecAsync(_database, "INSERT INTO t (id, a) VALUES (3, 'o''k')");
            await to.ExecAsync(_database, "INSERT INTO t (id, a) VALUES (3, 'o''k')");
            Assert.Equal(await from.ContentAsync(_database, "t", asText: true), await to.ContentAsync(_database, "t", asText: true));
        }

        [Fact]
        public async Task An_expression_that_the_other_server_would_not_read_the_same_is_refused()
        {
            await _mySql.ExecAsync(_database, "CREATE TABLE b (a varchar(9), x varbinary(20) GENERATED ALWAYS AS (concat(a, _binary'a\\\\b')) STORED); CREATE TABLE f (a varchar(9), y int GENERATED ALWAYS AS (is_uuid(a)) STORED, z int GENERATED ALWAYS AS (length(a)) STORED);");
            // MariaDB reads it wrongly itself, and shows it wrongly.
            await _mariaDb.ExecAsync(_database, "CREATE TABLE i (a varchar(9), x varchar(20) GENERATED ALWAYS AS (concat(a, _utf8mb4'é')) STORED)");

            Assert.StartsWith("MariaDB wouldn't read a text in the definition of the column `x` as MySQL does", (await CopyAsync(In(_mySql, "b"), In(_mariaDb, "b"))).Refusal);
            Assert.StartsWith("MariaDB doesn't show the definition of the column `x` as it is", (await CopyAsync(In(_mariaDb, "i"), In(_mySql, "i"))).Refusal);
            Assert.StartsWith("MariaDB doesn't show the definition of the column `x` as it is", (await CopyAsync(In(_mariaDb, "i"), In(_mariaDb, "i2"))).Refusal);
            // MariaDB takes no is_uuid in a generated column, and its words name no column.
            var refusal = (await CopyAsync(In(_mySql, "f"), In(_mariaDb, "f"))).Refusal;
            Assert.StartsWith("The target server doesn't take the definition of the new table. It may be an expression of `y`, `z`", refusal);
        }

        // A server with binlog_format = STATEMENT warns that it can't log such an INSERT safely, which is about no value.
        [Fact]
        public async Task A_server_that_logs_statements_can_be_copied_into()
        {
            await _mySql.ExecAsync(_database, "CREATE TABLE s (id int PRIMARY KEY); INSERT INTO s VALUES (1), (2); CREATE TABLE t (id int PRIMARY KEY); CREATE TABLE seen (n int AUTO_INCREMENT PRIMARY KEY, id int);"
                + " CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW INSERT INTO seen (id) VALUES (NEW.id)");
            await using var format = await _mySql.WithGlobalAsync("binlog_format", "STATEMENT");

            Assert.Equal(2, (await CopyAsync(In(_mySql, "s"), In(_mySql, "t"), TableCopyMode.Append, compares: false)).Completed.RowsCopied);
            Assert.Equal("2", await _mySql.TextAsync(_database, "SELECT COUNT(*) FROM seen"));
        }

        // The same names on both servers are two tables, and only one of the servers has the rows.
        [Fact]
        public async Task The_same_name_on_another_server_is_another_table()
        {
            const string table = "CREATE TABLE t (id int PRIMARY KEY, v varchar(5));";
            await _mySql.ExecAsync(_database, table + "INSERT INTO t VALUES (1, 'a')");
            await _mariaDb.ExecAsync(_database, table);
            Assert.Equal(1, (await CopyAsync(In(_mySql, "t"), In(_mariaDb, "t"), TableCopyMode.Append)).Completed.RowsCopied);
            Assert.Equal(["31|61"], await _mariaDb.ContentAsync(_database, "t"));
        }

        // The connection breaks at any moment, and the next one reaches another server with the same name and port. There the
        // unfinished table is missing, which says nothing about the first server.
        [Fact]
        public async Task Another_server_behind_the_same_address_settles_nothing()
        {
            await _mySql.ExecAsync(_database, "CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1)");
            Assert.Equal(await _mySql.TextAsync("", "SELECT CONCAT(@@hostname, @@port)"), await _mariaDb.TextAsync("", "SELECT CONCAT(@@hostname, @@port)"));
            var stayed = 0;
            for (var piece = 1; ; piece++)
            {
                using var proxy = new MySqlBreakingProxy(_mariaDb.Host, _mariaDb.Port, deliver: false, staysBroken: false) { Then = (_mySql.Host, _mySql.Port) };
                var outcome = await CopyAsync(In(_mySql, "t"), In(_mariaDb, "made") with { Port = proxy.Port, IsPlain = true }, onConnected: () => proxy.Arm(piece), compares: false);
                var tables = await _mariaDb.RowsAsync(_database, "SHOW TABLES");
                if (!proxy.HasBroken)
                {
                    Assert.Equal(1, outcome.Completed.RowsCopied);
                    Assert.Equal(["made"], tables);
                    break;
                }
                Assert.NotNull(outcome.Error);
                foreach (var table in tables)
                {
                    stayed++;
                    Assert.Contains(table, outcome.Kept);
                    await _mariaDb.ExecAsync(_database, $"DROP TABLE `{table}`");
                }
            }
            // After the CREATE TABLE: at an INSERT and at the RENAME, at least.
            Assert.True(stayed >= 2, $"{stayed} tables stayed.");
        }
    }
}
