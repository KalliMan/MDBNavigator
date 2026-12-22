using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.MySql;
using MySqlConnector;
using System.Diagnostics;
using System.Globalization;
using static MDBNavigator.API.Tests.Infrastructure.MySqlCopyServer;

namespace MDBNavigator.API.Tests
{
    // MySQL's and MariaDB's table copy, directly against the fixture's server (the way through the API is in MySqlTableCopyApiTests,
    // from one server to the other in MySqlTableCopyServersTests). Written once, run against both. Each test makes its own two
    // databases and drops them. Every copy goes through MySqlCopyServer.CopyAsync, which compares both whole databases before and
    // after it, through a connection of its own: nothing but the target table may ever differ.
    // The servers run in UTC, which hides every mistake with a time zone, so the tests with times give the server another one.
    public abstract class MySqlTableCopyTests : IAsyncLifetime
    {
        private const string Zone = "Europe/Berlin";
        private const string UserPassword = "Copy-table-1";

        private readonly MySqlCopyServer _server;
        private readonly string _source = $"copy_source_{Guid.NewGuid():N}";
        private readonly string _target = $"copy_target_{Guid.NewGuid():N}";
        private readonly string _user = $"copy_{Guid.NewGuid():N}"[..16];

        protected MySqlTableCopyTests(MySqlServerFixture fixture) => _server = new MySqlCopyServer(fixture.Host, fixture.Port, fixture.IsMariaDb);

        public Task InitializeAsync()
            // Another character set in the target: a column that forgot its own would get this one.
            => _server.ExecAsync("", $"CREATE DATABASE {_source}; CREATE DATABASE {_target} CHARACTER SET latin1 COLLATE latin1_bin;"
                + $"CREATE TABLE {_target}.neighbour (id int PRIMARY KEY, v varchar(10)); INSERT {_target}.neighbour VALUES (1, 'a'), (2, NULL)");

        public Task DisposeAsync() => _server.ExecAsync("", $"DROP DATABASE {_source}; DROP DATABASE {_target}");

        private Place From(string table) => new(_server, _source, table);
        private Place To(string table) => new(_server, _target, table);

        private Task SourceAsync(string sql) => _server.ExecAsync(_source, sql);
        private Task TargetAsync(string sql) => _server.ExecAsync(_target, sql);

        private async Task AssertSameContentAsync(string table, string? targetTable = null)
        {
            var source = await _server.ContentAsync(_source, table);
            Assert.NotEmpty(source);
            Assert.Equal(source, await _server.ContentAsync(_target, targetTable ?? table));
        }

        // Every type both servers have. A row of ordinary values, one of the ends of the ranges, one of what only a session without
        // strict mode saves, one of NULLs.
        internal const string TypesTable = """
            CREATE TABLE types (id int NOT NULL AUTO_INCREMENT PRIMARY KEY, ti tinyint, tu tinyint unsigned, bo tinyint(1), si smallint, mi mediumint, bi bigint, bu bigint unsigned, zf int(8) unsigned zerofill,
              de decimal(65,30), dn decimal(10,0), fl float, fm float(7,3), db double, dm double(15,4), b1 bit(1), b64 bit(64),
              ch char(10) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin, vc varchar(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci, l1 varchar(50) CHARACTER SET latin1 COLLATE latin1_general_cs,
              cp varchar(50) CHARACTER SET cp932, sj text CHARACTER SET sjis, u16 varchar(20) CHARACTER SET utf16, u2 varchar(20) CHARACTER SET ucs2, u3 varchar(20) CHARACTER SET utf8mb3,
              tt tinytext, tx text, mt mediumtext, lt longtext, bn binary(5), vb varbinary(300), tb tinyblob, bl blob, mb mediumblob, lb longblob,
              en enum('','a','b''c','d\\e','ü') CHARACTER SET utf8mb4, st set('x','y','z z'), da date, dt datetime, d6 datetime(6), ts timestamp NULL, t6 timestamp(6) NULL, ti0 time, t3 time(3), yr year,
              js json, ge geometry, pt point, mp multipolygon);
            SET sql_mode = 'NO_AUTO_VALUE_ON_ZERO,ALLOW_INVALID_DATES';
            INSERT INTO types VALUES
              (0, -5, 5, 1, 300, -70000, 12345678901, 5, 42, 1.5, 7, 0.1, 1.234, 0.1, 1.61, b'1', 0x0102030405060708, 'a b', 'it''s \\ "x" \0\n ünï 漢 😀  ', 0xE4F6FCDF80, 0x8140E0408750, 0x815F8160, '漢😀', '漢', '漢',
               'tiny', 'text  ', 'medium', 'long', 0x01, 0x000102275C22FF, '', 'blob', 0x00, 0x27275C5C, 'b''c', 'x,z z', '2026-02-28', '2026-12-31 23:59:59', '2026-01-02 03:04:05.678901', '2026-06-15 10:00:00', '2026-06-15 10:00:00.123456',
               '10:11:12', '-838:59:59.000', 2026, '{"b": [1, 2.5, "ü"], "a": null}', ST_GeomFromText('GEOMETRYCOLLECTION(POINT(1 2),LINESTRING(0 0,1 1))', 0), ST_GeomFromText('POINT(1.1 -2.2)', 4326), ST_GeomFromText('MULTIPOLYGON(((0 0,0 1,1 1,0 0)))', 0)),
              (5, -128, 255, 2, 32767, 8388607, -9223372036854775808, 18446744073709551615, 99999999, -99999999999999999999999999999999999.999999999999999999999999999999, -9999999999, 3.4028234e38, -9999.999, 1.7976931348623157e308, 12345678901.2345, b'0', 0xFFFFFFFFFFFFFFFF,
               '', '', '', '', '', '', '', '', '', '', '', '', 0x2020, 0x20, 0x00, '', 0xFF, '', '', '', '9999-12-31', '1000-01-01', '9999-12-31 23:59:59.999999', '1970-01-01 00:00:01', '2038-01-19 03:14:07.999999',
               '-00:00:01', '838:59:59.000', 1901, '"text"', NULL, NULL, NULL),
              (6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1.17549435e-38, 0, 2.2250738585072014e-308, -1.005, b'1', 1, ' a', ' ', ' ', ' ', ' ', ' ', ' ', ' ', ' ', ' ', ' ', ' ', 0x0000000000, 0x00, ' ', ' ', ' ', ' ', 'ü', 'y', '0000-00-00', '0000-00-00 00:00:00',
               '2026-02-31 01:02:03.000004', '0000-00-00 00:00:00', '0000-00-00 00:00:00', '00:00:00', '00:00:00.001', 0, '[]', NULL, ST_GeomFromText('POINT(0 0)', 0), NULL),
              (7, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, 16777216, NULL, 0.30000000000000004, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
               '2026-00-00', '2026-05-00 10:00:00', NULL, '2026-10-25 00:30:00', '2026-10-25 01:30:00', NULL, NULL, 2155, 'null', NULL, NULL, NULL),
              (8, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
               NULL, NULL, NULL, '2026-03-29 01:00:00', NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL);
            """;

        [Fact]
        public async Task Every_type_arrives_exactly_in_a_new_table_and_an_existing_one()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", Zone);
            await SourceAsync(TypesTable);
            if (_server.IsMariaDb)
            {
                await SourceAsync("ALTER TABLE types ADD u uuid, ADD i4 inet4, ADD i6 inet6, ADD ve vector(3), ADD vz varchar(100) COMPRESSED; UPDATE types SET u = '123e4567-e89b-12d3-a456-426655440000', i4 = '1.2.3.4', i6 = '::ffff:1.2.3.4', ve = VEC_FromText('[1.5,-2,0.1]'), vz = 'packed ' WHERE id = 0");
            }

            var created = (await CopyAsync(From("types"), To("types"))).Completed;
            Assert.Equal(5, created.RowsCopied);
            Assert.Empty(created.SkippedColumns);
            await AssertSameContentAsync("types");

            await TargetAsync($"CREATE TABLE again LIKE {_source}.types");
            var added = (await CopyAsync(From("types"), To("again"), TableCopyMode.Append)).Completed;
            Assert.Equal(5, added.RowsCopied);
            Assert.Empty(added.Notes);
            await AssertSameContentAsync("types", "again");
        }

        // Random bits as a double and a float: the text on the way must be read back to the same ones.
        [Fact]
        public async Task Doubles_and_floats_arrive_bit_for_bit()
        {
            await SourceAsync("CREATE TABLE f (id int PRIMARY KEY, d double, f float, m double(30,2))");
            var random = new Random(210);
            var rows = Enumerable.Range(0, 3000).Select(id =>
            {
                double d;
                float f;
                do { d = BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)); } while (!double.IsNormal(d));
                // Every other one with 15 to 20 digits before the point: as the text of a double(M,D), which has them all, the driver
                // reads some as the number next to them.
                d = id % 2 == 0 ? d : Math.Pow(10, 14 + random.NextDouble() * 6);
                do { f = BitConverter.Int32BitsToSingle(random.Next(int.MinValue, int.MaxValue)); } while (!float.IsNormal(f));
                return string.Create(CultureInfo.InvariantCulture, $"({id}, '{d:R}', '{(double)f:R}', {(id % 2 == 0 ? 181676157964160384 + 32L * id : d):R})");
            });
            await SourceAsync("INSERT INTO f VALUES " + string.Join(",", rows));

            _ = (await CopyAsync(From("f"), To("f"))).Completed;

            // Compared by the server as numbers, not by a text of them.
            Assert.Equal("3000", await _server.TextAsync("", $"SELECT COUNT(*) FROM {_source}.f a JOIN {_target}.f b ON a.id = b.id AND a.d = b.d AND a.f = b.f AND a.m = b.m"));
        }

        // ---- The new table ----

        [Fact]
        public async Task A_new_table_gets_the_columns_and_the_primary_key_and_the_notes_name_the_rest()
        {
            await SourceAsync("""
                CREATE TABLE parent (id int PRIMARY KEY);
                CREATE TABLE t (
                  `odd ``name` int NOT NULL COMMENT 'it''s, (a) \\ comment',
                  id bigint unsigned NOT NULL AUTO_INCREMENT,
                  v varchar(20) CHARACTER SET latin2 COLLATE latin2_bin NOT NULL DEFAULT 'ä''b, c',
                  n decimal(6,2) NULL DEFAULT 1.50,
                  t0 text NULL DEFAULT ('long'),
                  d datetime(3) NOT NULL DEFAULT CURRENT_TIMESTAMP(3) ON UPDATE CURRENT_TIMESTAMP(3),
                  ts timestamp NOT NULL DEFAULT '2026-01-01 10:00:00',
                  tn timestamp NULL DEFAULT NULL,
                  e int DEFAULT (1 + 2),
                  g int GENERATED ALWAYS AS (`odd ``name` * 2) VIRTUAL,
                  s varchar(30) GENERATED ALWAYS AS (concat(v, ')')) STORED,
                  p int NOT NULL,
                  h int INVISIBLE DEFAULT 5,
                  PRIMARY KEY (p, v(3)),
                  UNIQUE KEY u1 (id),
                  KEY i1 (n),
                  CONSTRAINT f1 FOREIGN KEY (p) REFERENCES parent (id),
                  CONSTRAINT c1 CHECK (n > 0)
                ) COMMENT='about ''t''' AUTO_INCREMENT=77;
                CREATE TRIGGER tr BEFORE INSERT ON t FOR EACH ROW SET NEW.e = 9;
                INSERT INTO parent VALUES (1);
                INSERT INTO t (`odd ``name`, id, v, ts, p, h) VALUES (3, 0, 'ä  ', '2026-02-02 02:02:02', 1, 6);
                """);

            var result = (await CopyAsync(From("t"), To("New `T"))).Completed;

            Assert.Equal(1, result.RowsCopied);
            Assert.Equal("""
                The new table doesn't have these of the source's: unique constraints `u1`; indexes `i1`; foreign keys `f1`; check constraints `c1`; triggers `tr`.
                The new table has an index on `id`, because an auto-increment column needs one.
                """.ReplaceLineEndings(), string.Join(Environment.NewLine, result.Notes));
            await AssertSameContentAsync("t", "New `T");
            // Line by line the source's definition, but for what the note names.
            static IEnumerable<string> Lines(string definition) => definition.Split('\n').Skip(1).Select(line => line.TrimEnd(','));
            var expected = Lines(await _server.DefinitionAsync(_source, "t")).Select(line => line.Replace("UNIQUE KEY `u1`", "KEY `id`"))
                .Where(line => !line.Contains("`i1`") && !line.Contains("`f1`") && !line.Contains("`c1`"));
            Assert.Equal(expected, Lines(await _server.DefinitionAsync(_target, "New `T")));
        }

        [Fact]
        public async Task A_new_table_goes_on_with_the_sources_next_number_and_keeps_a_zero()
        {
            await SourceAsync("SET sql_mode = 'NO_AUTO_VALUE_ON_ZERO'; CREATE TABLE t (id int AUTO_INCREMENT PRIMARY KEY, v int); INSERT INTO t VALUES (0, 1), (-3, 2), (4, 3); INSERT INTO t (v) VALUES (4), (5); DELETE FROM t WHERE v = 5");
            _ = (await CopyAsync(From("t"), To("t"))).Completed;
            await AssertSameContentAsync("t");
            var next = await _server.TextAsync(_source, "SELECT AUTO_INCREMENT FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 't'");
            await SourceAsync("INSERT INTO t (v) VALUES (9)");
            await TargetAsync("INSERT INTO t (v) VALUES (9)");
            Assert.Equal(await _server.TextAsync(_source, "SELECT MAX(id) FROM t"), await _server.TextAsync(_target, "SELECT MAX(id) FROM t"));
            Assert.NotEmpty(next);
        }

        // A partitioned table of an engine without transactions, whose comment looks like an option.
        [Fact]
        public async Task Other_kinds_of_tables_become_ordinary_ones_with_a_note()
        {
            await SourceAsync("CREATE TABLE p (a int NOT NULL, b int, PRIMARY KEY (a)) COMMENT = 'AUTO_INCREMENT=5 PARTITION' PARTITION BY HASH (a) PARTITIONS 3; INSERT INTO p VALUES (1, 1), (2, 2);"
                + " CREATE TABLE m (a int PRIMARY KEY) ENGINE = MyISAM; INSERT INTO m VALUES (1); CREATE TABLE e (a int PRIMARY KEY) ENGINE = MEMORY; INSERT INTO e VALUES (1)");

            Assert.Equal(["The new table doesn't have these of the source's: partitions."], (await CopyAsync(From("p"), To("p"))).Completed.Notes);
            Assert.DoesNotContain("PARTITION BY", await _server.DefinitionAsync(_target, "p"));
            await AssertSameContentAsync("p");
            Assert.Equal(["The new table uses the storage engine InnoDB; the source uses MyISAM."], (await CopyAsync(From("m"), To("m"))).Completed.Notes);
            Assert.Contains("ENGINE=InnoDB", await _server.DefinitionAsync(_target, "m"));
            await AssertSameContentAsync("m");
            Assert.Equal(["The new table uses the storage engine InnoDB; the source uses MEMORY."], (await CopyAsync(From("e"), To("e"))).Completed.Notes);

            if (_server.IsMariaDb)
            {
                await SourceAsync("""
                    CREATE TABLE h (a int PRIMARY KEY, b int) WITH SYSTEM VERSIONING; INSERT INTO h VALUES (1, 1); UPDATE h SET b = 2;
                    CREATE TABLE h2 (a int, b int, s timestamp(6) GENERATED ALWAYS AS ROW START, e timestamp(6) GENERATED ALWAYS AS ROW END, PERIOD FOR SYSTEM_TIME (s, e), PRIMARY KEY (a)) WITH SYSTEM VERSIONING; INSERT INTO h2 (a, b) VALUES (1, 1); UPDATE h2 SET b = 2;
                    CREATE TABLE o (a int NOT NULL, d1 date NOT NULL, d2 date NOT NULL, PERIOD FOR x (d1, d2), PRIMARY KEY (a, x WITHOUT OVERLAPS)); INSERT INTO o VALUES (1, '2026-01-01', '2026-01-02'), (1, '2026-01-02', '2026-01-05');
                    CREATE TABLE a (a int PRIMARY KEY) ENGINE = Aria; INSERT INTO a VALUES (1);
                    CREATE SEQUENCE sq; CREATE TABLE q (a int DEFAULT nextval(sq), b int); INSERT INTO q (b) VALUES (1)
                    """);
                Assert.Equal(["The new table doesn't have these of the source's: the history of its rows (system versioning)."], (await CopyAsync(From("h"), To("h"))).Completed.Notes);
                await AssertSameContentAsync("h");
                Assert.Equal(["The new table doesn't have these of the source's: columns of the row's period `s`, `e`; the history of its rows (system versioning)."], (await CopyAsync(From("h2"), To("h2"))).Completed.Notes);
                Assert.Equal(["31|32"], await _server.ContentAsync(_target, "h2"));
                Assert.Contains("PRIMARY KEY (`a`)", await _server.DefinitionAsync(_target, "h2"));
                Assert.Equal(["The new table doesn't have these of the source's: its period.", "The new table has no primary key: the source's uses a period (WITHOUT OVERLAPS)."], (await CopyAsync(From("o"), To("o"))).Completed.Notes.Order(StringComparer.Ordinal));
                await AssertSameContentAsync("o");
                Assert.Equal(["The new table uses the storage engine InnoDB; the source uses Aria."], (await CopyAsync(From("a"), To("a"))).Completed.Notes);
                Assert.Equal(["`a` takes its default from a sequence, which isn't copied: in the new table it has no default."], (await CopyAsync(From("q"), To("q"))).Completed.Notes);
                Assert.Empty((await CopyAsync(From("q"), From("q2"))).Completed.Notes);
                Assert.Contains("nextval", await _server.DefinitionAsync(_source, "q2"));
            }
        }

        [Fact]
        public async Task A_name_that_is_taken_or_not_allowed_changes_nothing()
        {
            await SourceAsync("CREATE TABLE t (a int); INSERT INTO t VALUES (1)");
            await TargetAsync("CREATE TABLE there (a int); INSERT INTO there VALUES (7); CREATE VIEW v AS SELECT 1 AS a");
            foreach (var name in new[] { "there", "v" })
            {
                Assert.Equal($"Something named {name} already exists in {_target}. Choose another name, or add the rows to it if it is a table.", (await CopyAsync(From("t"), To(name))).Refusal);
            }
            // The server's own limits: 64 characters, no blank at the end, no character outside the basic plane.
            _ = (await CopyAsync(From("t"), To(new string('ä', 64)))).Completed;
            Assert.Contains(_server.IsMariaDb ? "Incorrect table name" : "too long", (await CopyAsync(From("t"), To(new string('x', 65)))).Refusal);
            Assert.Contains("ncorrect table name", (await CopyAsync(From("t"), To("blank "))).Refusal);
            Assert.StartsWith("The new name has a character", (await CopyAsync(From("t"), To("😀"))).Refusal);
            // Where names have a case, this is another one.
            _ = (await CopyAsync(From("t"), To("THERE"))).Completed;
        }

        // Made by someone else while the rows were on their way.
        [Fact]
        public async Task A_table_with_the_new_name_made_during_the_copy_stays_as_it_is()
        {
            await SourceAsync("CREATE TABLE t (a int); INSERT INTO t VALUES (1)");
            var outcome = await CopyAsync(From("t"), To("late"), onStarted: () => TargetAsync("CREATE TABLE late (b int); INSERT INTO late VALUES (42)"), compares: false);
            Assert.Equal($"Something named late was made in {_target} during the copy. Choose another name.", outcome.Refusal);
            Assert.Equal(["3432"], await _server.ContentAsync(_target, "late"));
            Assert.Equal("late,neighbour", await TablesAsync());
        }

        private Task<string> TablesAsync() => _server.TextAsync("", $"SELECT GROUP_CONCAT(TABLE_NAME ORDER BY TABLE_NAME) FROM information_schema.TABLES WHERE TABLE_SCHEMA = '{_target}'");

        // ---- An existing table ----

        [Fact]
        public async Task Append_matches_names_and_leaves_the_rest_to_the_target()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", Zone);
            await SourceAsync("""
                CREATE TABLE t (ID int PRIMARY KEY, name varchar(20), only_here int, g int AS (id * 10) STORED, made timestamp NULL);
                SET sql_mode = 'NO_AUTO_VALUE_ON_ZERO'; INSERT INTO t (ID, name, only_here, made) VALUES (0, 'zero', 1, '2026-10-25 00:30:00'), (2, NULL, 2, '2026-10-25 01:30:00');
                """);
            await TargetAsync("""
                CREATE TABLE t (extra int DEFAULT 4, Name varchar(30), id int AUTO_INCREMENT PRIMARY KEY, g int, made timestamp NULL, own int AS (extra + 1) VIRTUAL,
                    at0 datetime DEFAULT CURRENT_TIMESTAMP, at6 datetime(6) DEFAULT CURRENT_TIMESTAMP(6), ts timestamp DEFAULT CURRENT_TIMESTAMP);
                INSERT INTO t (id, Name) VALUES (1, 'kept');
                """);

            var before = DateTime.UtcNow;
            var result = (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Completed;

            Assert.Equal(["only_here"], result.SkippedColumns);
            Assert.Empty(result.Notes);
            Assert.Equal(["0|zero|0|4|5|2026-10-25 00:30:00", "1|kept|<null>|4|5|<null>", "2|<null>|20|4|5|2026-10-25 01:30:00"],
                await _server.RowsAsync(_target, "SELECT id, Name, g, extra, own, CAST(made AS CHAR) FROM t ORDER BY id"));
            // What the target fills in itself is the server's time, as for every other client, though the copy ran in UTC.
            foreach (var text in await _server.RowsAsync(_target, "SELECT CONCAT(CAST(at0 AS CHAR), ' ', CAST(at6 AS CHAR), ' ', CAST(ts AS CHAR)) FROM t WHERE id <> 1"))
            {
                var parts = text.Split(' ');
                var local = TimeZoneInfo.ConvertTimeFromUtc(before, TimeZoneInfo.FindSystemTimeZoneById(Zone));
                Assert.InRange(DateTime.Parse($"{parts[0]} {parts[1]}", CultureInfo.InvariantCulture), local.AddSeconds(-5), local.AddSeconds(60));
                Assert.InRange(DateTime.Parse($"{parts[2]} {parts[3]}", CultureInfo.InvariantCulture), local.AddSeconds(-5), local.AddSeconds(60));
                Assert.InRange(DateTime.Parse($"{parts[4]} {parts[5]}", CultureInfo.InvariantCulture), before.AddSeconds(-5), before.AddSeconds(60));
            }
        }

        // As a client of the server sees it: in the server's own zone and mode, which the other helpers replace.
        private async Task<string> SeenAsync(string database, string sql)
        {
            await using var connection = _server.Root(database);
            await connection.OpenAsync();
            await using var command = new MySqlCommand(sql, connection);
            return (string)(await command.ExecuteScalarAsync())!;
        }

        // The source works a virtual column out at each read, so the copy reads it in the zone its users have, not in UTC.
        [Fact]
        public async Task Virtual_columns_that_depend_on_the_time_zone_arrive_as_the_sources_users_see_them()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", Zone);
            var virtuals = new List<(string Type, string Expression)>
            {
                ("date", "CAST(ts AS date)"), ("datetime", "from_unixtime(id * 1000)"), ("timestamp", "dt"), ("varchar(30)", "date_format(ts, '%H')"), ("int", "year(ts)")
            };
            virtuals.AddRange(_server.IsMariaDb
                ? [("bigint", "unix_timestamp(dt)"), ("varchar(64)", "date_format(dt, '%Z %z')"), ("varchar(64)", "@@time_zone")]
                // A text with an offset is turned into the reader's time.
                : [("datetime", "CAST(s AS datetime)"), ("int", "hour(s)"), ("varchar(10)", "date_format(s, '%H')")]);
            var names = virtuals.Select((_, i) => $"c{i}").ToList();
            // The last evening of the year in UTC, and already the new year in the server's zone.
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, ts timestamp NULL, dt datetime, s varchar(40), saved date AS (CAST(ts AS date)) STORED, "
                + string.Join(", ", virtuals.Select((v, i) => $"c{i} {v.Type} AS ({v.Expression}) VIRTUAL"))
                + "); INSERT INTO t (id, ts, dt, s) VALUES (1, '2025-12-31 23:30:00', '2026-01-01 10:00:00', '2026-01-01 12:00:00+05:00')");
            await TargetAsync($"CREATE TABLE t (id int PRIMARY KEY, {string.Join(", ", virtuals.Select((v, i) => $"c{i} {v.Type} NULL"))})");

            _ = (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Completed;

            var seen = $"SELECT CONCAT_WS('|', {string.Join(", ", names)}) FROM t";
            var source = await SeenAsync(_source, seen);
            Assert.Equal(source, await SeenAsync(_target, seen));
            // Not what a session in UTC reads.
            Assert.StartsWith("2026-01-01|", source);
            // A new table computes them for whoever reads it. The stored one it computes now, in UTC, and says so.
            var created = (await CopyAsync(From("t"), To("made"), compares: false)).Completed;
            Assert.Equal(["The new table computed the stored generated column `saved` itself, in UTC. It has to do with dates or times: where the result depends on the time zone, it can differ from the source's."],
                created.Notes);
            Assert.Equal(source, await SeenAsync(_target, seen.Replace("FROM t", "FROM made")));
        }

        // A server with summer time: 02:30 comes twice on 2026-10-25. The rows are read in that zone, the timestamps as numbers.
        [Fact]
        public async Task Timestamps_arrive_to_the_microsecond_from_a_server_with_summer_time()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", Zone);
            await SourceAsync("""
                SET sql_mode = '';
                CREATE TABLE t (id int PRIMARY KEY, a timestamp NULL, b timestamp(3) NULL, c timestamp(6) NULL, kept timestamp(6) AS (c) STORED, d datetime(6) AS (c) VIRTUAL);
                INSERT INTO t (id, a, b, c) VALUES
                    (1, '2026-10-25 00:30:00', '2026-10-25 00:30:00.123', '2026-10-25 00:30:00.123456'),
                    (2, '2026-10-25 01:30:00', '2026-10-25 01:30:00.123', '2026-10-25 01:30:00.123456'),
                    (3, '0000-00-00 00:00:00', '0000-00-00 00:00:00', '0000-00-00 00:00:00'),
                    (4, NULL, NULL, NULL),
                    (5, '1970-01-01 00:00:01', '1970-01-01 00:00:01.001', '2038-01-19 03:14:07.999999');
                """);
            if (_server.IsMariaDb)
            {
                // Up to 2106 from MariaDB 11.5 on.
                await SourceAsync("INSERT INTO t (id, a, b, c) VALUES (6, '2050-06-01 12:00:00', '2090-01-01 00:00:00.999', '2106-02-07 06:28:15.999999')");
            }
            await TargetAsync($"CREATE TABLE again LIKE {_source}.t");

            _ = (await CopyAsync(From("t"), To("t"))).Completed;
            _ = (await CopyAsync(From("t"), To("again"), TableCopyMode.Append)).Completed;

            // The moments themselves, which a text in a zone with summer time doesn't give.
            const string moments = "SELECT CONCAT_WS('|', id, UNIX_TIMESTAMP(a), UNIX_TIMESTAMP(b), UNIX_TIMESTAMP(c), UNIX_TIMESTAMP(kept)) FROM t ORDER BY id";
            var source = await _server.RowsAsync(_source, moments);
            Assert.Equal(["1|1792888200|1792888200.123|1792888200.123456|1792888200.123456", "2|1792891800|1792891800.123|1792891800.123456|1792891800.123456"], source.Take(2));
            Assert.Equal(source, await _server.RowsAsync(_target, moments));
            Assert.Equal(source, await _server.RowsAsync(_target, moments.Replace("FROM t ", "FROM again ")));
            await AssertSameContentAsync("t");
            await AssertSameContentAsync("t", "again");
        }

        // What the rows are read in: an unsigned subtraction and a zero date give what the session's mode says, not an empty one.
        // The servers settle these when they open the table, so the tables are closed first, as on a server that just started.
        [Fact]
        public async Task Virtual_columns_are_read_in_the_sessions_own_mode()
        {
            await SourceAsync("SET sql_mode = 'NO_UNSIGNED_SUBTRACTION'; CREATE TABLE t (id int PRIMARY KEY, s varchar(9), x int unsigned, y int unsigned, d date AS (str_to_date(s, '%Y')) VIRTUAL, m bigint AS (x - y) VIRTUAL);"
                + " INSERT INTO t (id, s, x, y) VALUES (1, '2026', 3, 5)");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY, d date, m bigint)");
            await using var mode = await _server.WithGlobalAsync("sql_mode", "STRICT_TRANS_TABLES,NO_ZERO_IN_DATE,NO_ZERO_DATE,NO_UNSIGNED_SUBTRACTION");
            await _server.ExecAsync("", "FLUSH TABLES");
            var seen = await SeenAsync(_source, "SELECT CONCAT_WS('|', IFNULL(d, '<null>'), m) FROM t");
            Assert.Equal("<null>|-2", seen);
            await _server.ExecAsync("", "FLUSH TABLES");

            _ = (await CopyAsync(From("t"), To("t"), TableCopyMode.Append, compares: false)).Completed;

            Assert.Equal(["<null>|-2"], await _server.RowsAsync(_target, "SELECT d, m FROM t"));
        }

        // MySQL parses a table's expressions in the mode of the session that opens it: under NO_BACKSLASH_ESCAPES a quote in a text
        // is a syntax error, and a backslash is two. A new table gets the definition as it is stored.
        [Fact]
        public async Task A_source_in_the_mode_NO_BACKSLASH_ESCAPES_is_read_as_its_clients_read_it()
        {
            if (_server.IsMariaDb)
            {
                return;
            }
            await SourceAsync("""
                CREATE TABLE quoted (v varchar(9), g varchar(20) AS (concat(v, 'a''b')) VIRTUAL); INSERT INTO quoted (v) VALUES ('x');
                CREATE TABLE slashed (v varchar(9), g varchar(20) AS (concat(v, 'a\\b')) VIRTUAL, s varchar(20) AS (concat(v, 'a\\b')) STORED); INSERT INTO slashed (v) VALUES ('x');
                """);
            await TargetAsync("CREATE TABLE quoted (v varchar(9), g varchar(20)); CREATE TABLE slashed (v varchar(9), g varchar(20), s varchar(20))");
            await using var mode = await _server.WithGlobalAsync("sql_mode", "STRICT_TRANS_TABLES,NO_BACKSLASH_ESCAPES");
            async Task<MySqlCopyServer.Outcome> FreshAsync(string from, string to, TableCopyMode way)
            {
                await _server.ExecAsync("", "FLUSH TABLES");
                return await CopyAsync(From(from), To(to), way, compares: false);
            }

            Assert.StartsWith("The source server can't read the table quoted in the sql_mode that it gives a new session", (await FreshAsync("quoted", "quoted", TableCopyMode.Append)).Refusal);
            _ = (await FreshAsync("slashed", "slashed", TableCopyMode.Append)).Completed;
            _ = (await FreshAsync("slashed", "made", TableCopyMode.Create)).Completed;

            // What a client sees, and the saved value.
            Assert.Equal(["xa\\\\b|xa\\b"], await _server.RowsAsync(_target, "SELECT g, s FROM slashed"));
            // Not the doubled backslash of that mode.
            await _server.ExecAsync("", "FLUSH TABLES");
            Assert.Equal(["xa\\b|xa\\b"], await _server.RowsAsync(_target, "SELECT g, s FROM made"));
        }

        // MariaDB's ORACLE mode counts characters with LENGTH. A value longer than the packet would arrive as NULL.
        [Fact]
        public async Task A_rows_size_is_counted_in_bytes_in_every_mode()
        {
            if (!_server.IsMariaDb)
            {
                return;
            }
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, v text CHARACTER SET utf8mb4); INSERT INTO t VALUES (1, REPEAT('ü', 20000))");
            await TargetAsync($"CREATE TABLE t LIKE {_source}.t");
            await using var mode = await _server.WithGlobalAsync("sql_mode", "ORACLE");
            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", "32768");

            Assert.StartsWith("Row 1 is too long: its values have 40,000 bytes", (await CopyAsync(From("t"), To("t"), TableCopyMode.Append, compares: false)).Refusal);
        }

        // The servers may show an emoji as a ?, and the new table would compute another text.
        [Fact]
        public async Task A_generated_column_whose_text_may_hide_a_character_is_refused()
        {
            await SourceAsync("CREATE TABLE q (v varchar(9), g varchar(20) AS (concat(v, '?')) STORED); CREATE TABLE e (v varchar(9), g varchar(20) AS (concat(v, '😀')) VIRTUAL);"
                + " INSERT INTO q (v) VALUES ('a'); INSERT INTO e (v) VALUES ('a')");

            Assert.StartsWith("The definition of the column `g` has a ? inside a text", (await CopyAsync(From("q"), To("q"))).Refusal);

            var emoji = await CopyAsync(From("e"), To("e"));
            // MariaDB shows it as it is, MySQL as question marks.
            if (_server.IsMariaDb)
            {
                _ = emoji.Completed;
                await AssertSameContentAsync("e");
            }
            else
            {
                Assert.StartsWith("The definition of the column `g` has a ? inside a text", emoji.Refusal);
            }
        }

        // The server computes such a default for every row and says when it cuts it, as for a generated column.
        [Fact]
        public async Task Defaults_that_round_are_not_taken_for_changed_values()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, v varchar(9)); INSERT INTO t VALUES (1, 'a'), (2, 'b')");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY, v varchar(3), third decimal(4,2) DEFAULT (1 / 3), d date DEFAULT (now()))");

            Assert.Equal(2, (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Completed.RowsCopied);
            Assert.Equal(["1|a|0.33", "2|b|0.33"], await _server.RowsAsync(_target, "SELECT id, v, third FROM t ORDER BY id"));

            // A value that the copy writes is still seen.
            await SourceAsync("UPDATE t SET v = 'abc  ' WHERE id = 2");
            await TargetAsync("DELETE FROM t");
            Assert.Equal("The server would have changed a value. Data truncated for column 'v' at row 2", (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Refusal);
        }

        // MySQL writes a member that is no text as x'ff', MariaDB as ?, and MySQL's catalog has no character set for the column.
        [Fact]
        public async Task An_enum_of_the_character_set_binary_keeps_its_bytes()
        {
            await SourceAsync("CREATE TABLE one (id int PRIMARY KEY, e enum(x'ff','b') CHARACTER SET binary, s set('x','y') CHARACTER SET binary); INSERT INTO one VALUES (1, x'ff', 'x,y'), (2, 'b', 'y');"
                + " CREATE TABLE two (id int PRIMARY KEY, e enum(x'ff',x'fe','c') CHARACTER SET binary); INSERT INTO two VALUES (1, x'fe'), (2, 'c')");

            var one = await CopyAsync(From("one"), To("one"));
            if (_server.IsMariaDb)
            {
                // The new table can only have the ? that the catalog shows, and the server refuses the value that isn't that.
                Assert.Contains("'e'", one.Refusal);
            }
            else
            {
                _ = one.Completed;
                await AssertSameContentAsync("one");
                Assert.Contains("CHARACTER SET binary", await _server.DefinitionAsync(_target, "one"));
            }

            // Lists that aren't the very same: by their numbers, the second member would have become another.
            await TargetAsync("CREATE TABLE other (id int PRIMARY KEY, e enum('a','b','c') CHARACTER SET binary)");
            Assert.StartsWith("Some values could change on the way: `e` enum(", (await CopyAsync(From("two"), To("other"), TableCopyMode.Append)).Refusal);
            await TargetAsync($"CREATE TABLE two LIKE {_source}.two");
            _ = (await CopyAsync(From("two"), To("two"), TableCopyMode.Append)).Completed;
            await AssertSameContentAsync("two");
        }

        [Fact]
        public async Task An_append_that_makes_no_sense_or_is_not_safe_is_refused()
        {
            await SourceAsync("CREATE TABLE t (a int, b varchar(5)); INSERT INTO t VALUES (1, 'x'); CREATE VIEW v AS SELECT * FROM t");
            await TargetAsync("CREATE TABLE m (a int, b varchar(5)) ENGINE = MyISAM; CREATE TABLE other (x int); CREATE TABLE narrow (a float, b char(5)); CREATE VIEW v AS SELECT * FROM other; CREATE TABLE only_generated (n int, a int AS (n + 1))");

            Assert.Equal("The table m uses the storage engine MyISAM, which can't undo a copy that fails half-way. Copy into a new table instead.", (await CopyAsync(From("t"), To("m"), TableCopyMode.Append)).Refusal);
            Assert.Equal("The two tables have no column names in common, so there is nothing to copy.", (await CopyAsync(From("t"), To("other"), TableCopyMode.Append)).Refusal);
            Assert.Equal("The two tables have no column names in common, so there is nothing to copy.", (await CopyAsync(From("t"), To("only_generated"), TableCopyMode.Append)).Refusal);
            Assert.StartsWith("Some values could change on the way: `a` int", (await CopyAsync(From("t"), To("narrow"), TableCopyMode.Append)).Refusal);
            Assert.Equal($"Table missing was not found in {_target}.", (await CopyAsync(From("t"), To("missing"), TableCopyMode.Append)).Refusal);
            Assert.Equal($"Table v was not found in {_target}.", (await CopyAsync(From("t"), To("v"), TableCopyMode.Append)).Refusal);
            Assert.Equal("Table v was not found.", (await CopyAsync(From("v"), To("new"))).Refusal);
            Assert.Equal("Table T was not found.", (await CopyAsync(From("T"), To("new"))).Refusal);
            Assert.Equal("A table can't be copied into itself.", (await CopyAsync(From("t"), From("t"), TableCopyMode.Append)).Refusal);
            // The same table under another name of the server.
            Assert.Equal("A table can't be copied into itself.", (await CopyAsync(From("t"), From("t") with { Server = _server with { Host = "127.0.0.1" } }, TableCopyMode.Append)).Refusal);
        }

        [Fact]
        public async Task A_row_that_the_target_refuses_undoes_all_of_them()
        {
            // The bad row is the last one, some statements after the first.
            await SourceAsync("CREATE TABLE n (id int PRIMARY KEY); INSERT INTO n WITH RECURSIVE r AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM r WHERE i < 900) SELECT i FROM r;"
                + " CREATE TABLE t (id int PRIMARY KEY, pad mediumtext NOT NULL, v varchar(20)); INSERT INTO t SELECT id, REPEAT('x', 5000), IF(id = 900, 'too long', 'ok') FROM n");
            async Task<string> FailAsync(string column, string? more = null)
            {
                await TargetAsync($"DROP TABLE IF EXISTS t; CREATE TABLE t (id int PRIMARY KEY, pad mediumtext NOT NULL, {column}) {more}; INSERT INTO t (id, pad) VALUES (1000, 'kept')");
                var outcome = await CopyAsync(From("t"), To("t"), TableCopyMode.Append);
                Assert.NotEmpty(outcome.Progress);
                return outcome.Refusal;
            }

            Assert.Contains("Data too long for column 'v' at row 900", await FailAsync("v varchar(5)"));
            await SourceAsync("UPDATE t SET v = 'blanks   ' WHERE id = 900");
            // Only blanks are cut off, for which the server has no error, only a note.
            Assert.Equal("The server would have changed a value. Data truncated for column 'v' at row 900", await FailAsync("v varchar(6)"));
            Assert.Contains("ä", await FailWithAsync("UPDATE t SET v = 'ä' WHERE id = 900; ", "v varchar(5) CHARACTER SET ascii"));
            await TargetAsync("DROP TABLE t; CREATE TABLE t (id int PRIMARY KEY, pad mediumtext, v varchar(20) DEFAULT 'x'); INSERT INTO t (id) VALUES (900)");
            Assert.Contains("Duplicate entry '900'", (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Refusal);
            await SourceAsync("UPDATE t SET v = NULL WHERE id = 900");
            Assert.Equal("The target's column `v` doesn't allow NULL, and row 900 of the source has one there.", await FailAsync("v varchar(20) NOT NULL DEFAULT 'x'"));
            Assert.Contains("constraint", await FailAsync("v varchar(20), CONSTRAINT positive CHECK (id <> 900)"), StringComparison.OrdinalIgnoreCase);

            async Task<string> FailWithAsync(string change, string column)
            {
                await SourceAsync(change);
                return "ä " + await FailAsync(column);
            }
        }

        // Every pair of types the app allows, with the values that could suffer: each must arrive as it was, or be refused by the
        // server. What isn't allowed is refused before the first row.
        [Fact]
        public async Task Values_survive_every_pair_of_types_that_is_allowed()
        {
            await using var zone = await _server.WithGlobalAsync("time_zone", Zone);
            const string text = "'a ', '', 'ü \\0\\'\\\\ x'";
            var types = new Dictionary<string, string>
            {
                ["tinyint"] = "-128, 0, 127", ["int unsigned"] = "0, 255, 4294967295", ["bigint"] = "-9223372036854775808, 0, 9223372036854775807",
                ["decimal(20,0)"] = "18446744073709551615, -5", ["decimal(30,10)"] = "0.0000000001, -12345678901234567890.1234567890, 7", ["decimal(10,2)"] = "1.25, 3",
                ["float"] = "0.1, 16777216, -1.5e-30", ["double"] = "0.1, 0.30000000000000004, -1.7e308", ["double(10,2)"] = "1.61, 0.1, -99999999.99", ["float(6,2)"] = "1.61, 1234.56",
                ["bit(3)"] = "b'101', b'0'", ["bit(64)"] = "0xFFFFFFFFFFFFFFFF, 1", ["year"] = "0, 1901, 2155",
                ["date"] = "'2026-02-28', '1000-01-01', '0000-00-00', '2026-02-31'", ["datetime"] = "'2026-03-29 02:30:00', '0000-00-00 00:00:00', '9999-12-31 23:59:59'",
                ["datetime(3)"] = "'2026-03-29 02:30:00.999'", ["datetime(6)"] = "'2026-03-29 02:30:00.999999'", ["timestamp"] = "'2026-10-25 00:30:00', '2026-10-25 01:30:00', '0000-00-00 00:00:00'",
                ["timestamp(6)"] = "'2026-10-25 01:30:00.000001'", ["time"] = "'-838:59:59', '00:00:01'", ["time(6)"] = "'23:59:59.999999'",
                ["char(20)"] = "'a ', '', 'ü \\' x'", ["varchar(20)"] = text, ["varchar(20) CHARACTER SET latin1"] = text, ["text CHARACTER SET utf8mb4"] = text + ", '漢 😀'", ["varchar(20) CHARACTER SET utf16"] = text,
                ["varchar(20) CHARACTER SET cp932"] = "'a ', '漢'", ["varchar(20) CHARACTER SET utf8mb3"] = text + ", '漢'", ["varchar(20) CHARACTER SET binary"] = "0x00FF20, 0x20",
                ["enum('a','ü')"] = "'a', 'ü'", ["enum('a','ü','c')"] = "'c', 'a'", ["enum('ü','a')"] = "'a', 'ü'", ["set('a','ü')"] = "'', 'a,ü', 'ü'",
                ["binary(3)"] = "0x01, 0x202020", ["varbinary(20)"] = "0x01, X'', 0x2700205C", ["blob"] = "0x01, 0x00FF20", ["json"] = "'{\"a\": [1, 1.5, \"ü\"]}', '[]'",
                ["geometry"] = "ST_GeomFromText('POINT(1 2)', 4326), ST_GeomFromText('LINESTRING(0 0,1 1)', 0)", ["point"] = "ST_GeomFromText('POINT(1.1 2)', 4326)"
            };
            if (_server.IsMariaDb)
            {
                types["uuid"] = "'123e4567-e89b-12d3-a456-426655440000'";
                types["inet6"] = "'::1', 'ff::'";
                types["inet4"] = "'1.2.3.4'";
                types["vector(2)"] = "VEC_FromText('[1,2.5]')";
            }
            var names = types.Keys.ToList();
            await SourceAsync("SET sql_mode = 'ALLOW_INVALID_DATES'; " + string.Join(" ", names.Select((name, i) =>
                $"CREATE TABLE t{i} (v {name} NULL); INSERT INTO t{i} VALUES (NULL), ({string.Join("), (", types[name].Split(", ").Aggregate(new List<string>(), Join))});")));
            await TargetAsync(string.Join(" ", names.Select((name, i) => $"CREATE TABLE t{i} (v {name} NULL);")));
            // One column of every type, so that one refusal names all the types that a source's type may not go into.
            await TargetAsync($"CREATE TABLE every ({string.Join(", ", names.Select((name, i) => $"c{i} {name} NULL"))})");

            var pairs = 0;
            for (var i = 0; i < names.Count; i++)
            {
                await SourceAsync($"CREATE TABLE every{i} ({string.Join(", ", names.Select((_, j) => $"c{j} {names[i]} NULL"))})");
                var refusal = (await CopyAsync(From($"every{i}"), To("every"), TableCopyMode.Append, compares: false)).Refusal;
                Assert.StartsWith("Some values could change on the way: ", refusal);
                Assert.DoesNotContain($"`c{i}`", refusal);
                foreach (var j in Enumerable.Range(0, names.Count).Where(j => !refusal.Contains($"`c{j}`", StringComparison.Ordinal)))
                {
                    pairs++;
                    await TargetAsync($"TRUNCATE TABLE t{j}");
                    var outcome = await CopyAsync(From($"t{i}"), To($"t{j}"), TableCopyMode.Append, compares: false);
                    if (outcome.Error is null)
                    {
                        await AssertSameValuesAsync(i, j);
                    }
                    else
                    {
                        Assert.Equal("0", await _server.TextAsync(_target, $"SELECT COUNT(*) FROM t{j}"));
                        Assert.True(i != j, $"{names[i]}: {outcome.Refusal}");
                    }
                }
            }
            // Neither all nor hardly any: the test itself works.
            Assert.InRange(pairs, names.Count + 60, names.Count * names.Count / 2);

            // Commas inside brackets, quotes and values: a value ends where its brackets and quotes are closed.
            static List<string> Join(List<string> done, string part)
            {
                if (done.Count > 0 && (done[^1].Count(c => c == '(') > done[^1].Count(c => c == ')') || done[^1].Count(c => c == '[') > done[^1].Count(c => c == ']')))
                {
                    done[^1] += ", " + part;
                }
                else
                {
                    done.Add(part);
                }
                return done;
            }

            // Both columns as the target's type would hide what the way changed, so the texts are compared: with the source's own words.
            async Task AssertSameValuesAsync(int i, int j)
            {
                var (from, to) = (names[i], names[j]);
                bool Is(string name, string start) => name.StartsWith(start, StringComparison.Ordinal);
                async Task<IEnumerable<string>> ReadAsync(string database, int table)
                {
                    var name = names[table];
                    var value = Is(name, "float") || Is(name, "double") ? "CAST(CAST(v AS DOUBLE) AS CHAR)" : Is(name, "bit") ? "CAST(v AS UNSIGNED)"
                        : Is(name, "binary") || Is(name, "varbinary") || name.Contains("binary", StringComparison.Ordinal) || Is(name, "blob") || Is(name, "geometry") || Is(name, "point") || Is(name, "vector") ? "HEX(v)"
                        : Is(name, "date") || Is(name, "time") || Is(name, "decimal") || name.Contains("int", StringComparison.Ordinal) || Is(name, "year") || Is(name, "uuid") || Is(name, "inet") ? "CAST(v AS CHAR)" : "HEX(CONVERT(CAST(v AS CHAR) USING utf8mb4))";
                    return (await _server.RowsAsync(database, $"SELECT {value} FROM t{table}")).Select(row => name.Contains("int", StringComparison.Ordinal) || Is(name, "decimal") ? Trim(row) : Is(name, "date") || Is(name, "time") ? Time(row) : row).Order(StringComparer.Ordinal);
                }
                Assert.True((await ReadAsync(_source, i)).SequenceEqual(await ReadAsync(_target, j)),
                    $"{from} into {to}: {string.Join(" ", await ReadAsync(_source, i))} became {string.Join(" ", await ReadAsync(_target, j))}");
            }
            static string Trim(string number) => number.Contains('.') ? number.TrimEnd('0').TrimEnd('.') : number;
            // A date in a datetime column gets a midnight.
            static string Time(string text) => (text.Contains('.') ? text.TrimEnd('0').TrimEnd('.') : text).Replace(" 00:00:00", "");
        }

        [Fact]
        public async Task Triggers_run_and_the_notes_say_so()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, ts timestamp NULL); INSERT INTO t VALUES (1, '2026-01-01 00:00:00'), (2, NULL)");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY, ts timestamp NULL, u char(36) DEFAULT (UUID())); CREATE TABLE seen (id int); CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW INSERT INTO seen VALUES (NEW.id)");

            var result = (await CopyAsync(From("t"), To("t"), TableCopyMode.Append, compares: false)).Completed;

            Assert.Equal("""
                The target's triggers (`tr`) ran for the new rows, and may have changed them or other tables.
                The copy ran in UTC, because it writes timestamps. If the triggers and the columns that the server fills (`u`) use the current time or a timestamp, they have it in UTC.
                """.ReplaceLineEndings(), string.Join(Environment.NewLine, result.Notes));
            Assert.Equal("2", await _server.TextAsync(_target, "SELECT COUNT(*) FROM seen"));

            // What a trigger wrote to a table that can't roll back stays when the copy fails, and the message doesn't say otherwise.
            await TargetAsync("CREATE TABLE isam (id int) ENGINE = MyISAM; DROP TRIGGER tr; CREATE TRIGGER tr BEFORE INSERT ON t FOR EACH ROW INSERT INTO isam VALUES (NEW.id); DELETE FROM t WHERE id = 1");
            var failed = await CopyAsync(From("t"), To("t"), TableCopyMode.Append, compares: false);
            Assert.EndsWith("No rows were added to t, but a trigger also wrote to a table that can't roll back, and what it wrote there stays.", failed.Kept);
            Assert.Contains("Duplicate entry '2'", failed.Kept);
            Assert.Equal("1", await _server.TextAsync(_target, "SELECT COUNT(*) FROM t"));
            Assert.NotEqual("0", await _server.TextAsync(_target, "SELECT COUNT(*) FROM isam"));
        }

        private const string MayHaveWritten = "No rows were added to t, but its triggers may have written to a table that can't undo changes.";

        // A table whose trigger writes to a table without transactions.
        private Task TargetWithTriggerAsync(string columns)
            => TargetAsync($"CREATE TABLE t ({columns}); CREATE TABLE isam (id int) ENGINE = MyISAM; CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW INSERT INTO isam VALUES (NEW.id)");

        // The server rolls a lost transaction back, but not what the trigger wrote to the MyISAM table.
        [Fact]
        public async Task When_the_connection_is_lost_the_triggers_are_not_forgotten()
        {
            await SourceAsync(Numbers + " CREATE TABLE t (id int PRIMARY KEY, pad mediumtext); INSERT INTO t SELECT id, REPEAT('x', 5000) FROM n");
            await TargetWithTriggerAsync("id int PRIMARY KEY, pad mediumtext");
            var killed = false;

            var outcome = await CopyAsync(From("t"), To("t"), TableCopyMode.Append, compares: false, onProgress: async _ =>
            {
                if (!killed)
                {
                    killed = true;
                    foreach (var id in await _server.RowsAsync("", $"SELECT ID FROM information_schema.PROCESSLIST WHERE DB = '{_target}'"))
                    {
                        await _server.ExecAsync("", $"KILL {id}");
                    }
                }
            });

            Assert.EndsWith(" " + MayHaveWritten, outcome.Kept);
            Assert.NotEqual("0", await _server.TextAsync(_target, "SELECT COUNT(*) FROM isam"));
        }

        // Stop, and a ROLLBACK that doesn't answer in time.
        [Fact]
        public async Task When_a_stopped_copys_rollback_is_not_seen_the_triggers_are_not_forgotten()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1), (2)");
            await TargetWithTriggerAsync("id int PRIMARY KEY");
            using var proxy = new MySqlCommitProxy(_server.Host, _server.Port, close: false, statement: "ROLLBACK");
            using var stop = new CancellationTokenSource();

            var outcome = await CopyAsync(From("t"), To("t") with { Port = proxy.Port, IsPlain = true }, TableCopyMode.Append, compares: false, ct: stop.Token,
                onProgress: _ => stop.CancelAsync());

            Assert.Equal(MayHaveWritten, outcome.Kept);
        }

        // The server rolls the whole transaction back by itself, and its warning about the MyISAM table comes with the error.
        [Fact]
        public async Task After_a_deadlock_the_triggers_are_not_forgotten()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1), (2)");
            await TargetWithTriggerAsync("id int PRIMARY KEY");
            await TargetAsync("CREATE TABLE w (id int PRIMARY KEY, v int); INSERT INTO w WITH RECURSIVE r AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM r WHERE i < 500) SELECT i, 0 FROM r");
            await using var other = _server.Root(_target);
            await other.OpenAsync();
            async Task OtherAsync(string sql)
            {
                await using var command = new MySqlCommand(sql, other);
                await command.ExecuteNonQueryAsync();
            }
            // It holds the second row, and has changed so much that the server rolls back the copy and not it.
            await OtherAsync("START TRANSACTION; UPDATE w SET v = 1; INSERT INTO t VALUES (2)");

            var copy = CopyAsync(From("t"), To("t"), TableCopyMode.Append, compares: false);
            await WaitAsync(async () => await _server.TextAsync("", "SELECT COUNT(*) FROM information_schema.INNODB_TRX WHERE trx_state = 'LOCK WAIT'") != "0");
            // The copy has the first row and waits for the second.
            await OtherAsync("UPDATE t SET id = id WHERE id = 1; ROLLBACK");
            var outcome = await copy;

            Assert.Contains("Deadlock", outcome.Kept);
            Assert.EndsWith(" " + MayHaveWritten, outcome.Kept);
        }

        // A COMMIT that the server refuses has saved nothing, but it may have rolled back by itself, without a word about what a
        // trigger wrote to a MyISAM table.
        [Fact]
        public async Task After_a_refused_commit_the_triggers_are_not_forgotten()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1), (2)");
            await TargetWithTriggerAsync("id int PRIMARY KEY");
            // read_only doesn't stop an administrator.
            await _server.ExecAsync("", $"CREATE USER '{_user}'@'%' IDENTIFIED BY '{UserPassword}'; GRANT SELECT ON {_source}.t TO '{_user}'@'%'; GRANT SELECT, INSERT, TRIGGER ON {_target}.* TO '{_user}'@'%'");
            IAsyncDisposable? readOnly = null;
            try
            {
                Place As(Place place) => place with { User = _user, Password = UserPassword };
                // Progress comes after the last INSERT and before the COMMIT.
                var outcome = await CopyAsync(As(From("t")), As(To("t")), TableCopyMode.Append, compares: false, onProgress: async _ => readOnly ??= await _server.WithGlobalAsync("read_only", "1"));

                Assert.EndsWith(" " + MayHaveWritten, outcome.Kept);
                Assert.Equal("0", await _server.TextAsync(_target, "SELECT COUNT(*) FROM t"));
                Assert.Equal("2", await _server.TextAsync(_target, "SELECT COUNT(*) FROM isam"));
            }
            finally
            {
                if (readOnly is not null)
                {
                    await readOnly.DisposeAsync();
                }
                await _server.ExecAsync("", $"DROP USER '{_user}'@'%'");
            }
        }

        // MariaDB's error 1020 undoes the transaction, as a deadlock does.
        [Fact]
        public async Task After_a_row_that_changed_under_the_copy_the_triggers_are_not_forgotten()
        {
            if (!_server.IsMariaDb)
            {
                return;
            }
            // Each row is an INSERT of its own.
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, pad mediumtext); INSERT INTO t VALUES (1, REPEAT('x', 1100000)), (2, REPEAT('x', 1100000))");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY, pad mediumtext); CREATE TABLE isam (id int) ENGINE = MyISAM; CREATE TABLE counted (id int PRIMARY KEY, n int); INSERT INTO counted VALUES (1, 0);"
                + " CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW BEGIN DECLARE seen int; INSERT INTO isam VALUES (NEW.id); SELECT n INTO seen FROM counted WHERE id = 1;"
                + " IF NEW.id > 1 THEN UPDATE counted SET n = n + 1 WHERE id = 1; END IF; END");
            var changed = false;

            var outcome = await CopyAsync(From("t"), To("t"), TableCopyMode.Append, compares: false, onProgress: async _ =>
            {
                if (!changed)
                {
                    changed = true;
                    await TargetAsync("UPDATE counted SET n = 100 WHERE id = 1");
                }
            });

            Assert.Contains("Record has changed", outcome.Kept);
            Assert.EndsWith(" " + MayHaveWritten, outcome.Kept);
            Assert.Equal("0", await _server.TextAsync(_target, "SELECT COUNT(*) FROM t"));
            Assert.NotEqual("0", await _server.TextAsync(_target, "SELECT COUNT(*) FROM isam"));
        }

        // With partial_revokes, a privilege on *.* may have been taken back for one database, which the privilege lists don't show.
        [Fact]
        public async Task With_partial_revokes_a_global_privilege_does_not_prove_that_triggers_are_seen()
        {
            if (_server.IsMariaDb)
            {
                return;
            }
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, v varchar(5)); INSERT INTO t VALUES (1, 'a')");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY, v varchar(5)); CREATE TRIGGER tr BEFORE INSERT ON t FOR EACH ROW SET NEW.v = 'X'");
            await using var partial = await _server.WithGlobalAsync("partial_revokes", "ON");
            await _server.ExecAsync("", $"CREATE USER '{_user}'@'%' IDENTIFIED BY '{UserPassword}'; GRANT ALL ON *.* TO '{_user}'@'%'; REVOKE TRIGGER ON {_target}.* FROM '{_user}'@'%'");
            try
            {
                Place As(Place place) => place with { User = _user, Password = UserPassword };
                var result = (await CopyAsync(As(From("t")), As(To("t")), TableCopyMode.Append, compares: false)).Completed;

                Assert.StartsWith("If t has triggers, they ran for the new rows", Assert.Single(result.Notes));
                Assert.Equal("X", await _server.TextAsync(_target, "SELECT v FROM t"));
            }
            finally
            {
                // Before partial_revokes can be switched off again.
                await _server.ExecAsync("", $"DROP USER '{_user}'@'%'");
            }
        }

        // With partial_revokes, _ and % in the database name of a grant are ordinary characters: a_b says nothing about axb.
        [Fact]
        public async Task With_partial_revokes_a_grant_on_a_database_is_for_its_name_exactly()
        {
            if (_server.IsMariaDb)
            {
                return;
            }
            var (named, other, escaped) = ($"{_target}a_b", $"{_target}axb", $"{_target}c_d");
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (5)");
            await using var partial = await _server.WithGlobalAsync("partial_revokes", "ON");
            try
            {
                await _server.ExecAsync("", $"CREATE USER '{_user}'@'%' IDENTIFIED BY '{UserPassword}'; GRANT SELECT ON {_source}.t TO '{_user}'@'%';"
                    + $" GRANT TRIGGER ON `{named}`.* TO '{_user}'@'%'; GRANT TRIGGER ON `{_target}c\\_d`.* TO '{_user}'@'%'");
                foreach (var database in new[] { named, other, escaped })
                {
                    await _server.ExecAsync("", $"CREATE DATABASE `{database}`; GRANT SELECT, INSERT ON `{database}`.* TO '{_user}'@'%'");
                    // total rounds: the server's note about it is let go only when the user surely sees every trigger.
                    await _server.ExecAsync(database, "CREATE TABLE t (id int PRIMARY KEY); CREATE TABLE r (id int PRIMARY KEY, total decimal(3,1) AS (id / 4) STORED)");
                }
                Place As(Place place) => place with { User = _user, Password = UserPassword };
                Task<MySqlCopyServer.Outcome> IntoAsync(string database, string table) => CopyAsync(As(From("t")), As(To(table) with { Database = database }), TableCopyMode.Append, compares: false);

                foreach (var database in new[] { named, escaped })
                {
                    Assert.Empty((await IntoAsync(database, "t")).Completed.Notes);
                    _ = (await IntoAsync(database, "r")).Completed;
                }
                Assert.StartsWith("If t has triggers, they ran", Assert.Single((await IntoAsync(other, "t")).Completed.Notes));
                Assert.Contains("the app can't be sure that this is about it", (await IntoAsync(other, "r")).Refusal);
            }
            finally
            {
                await _server.ExecAsync("", $"DROP USER '{_user}'@'%'; DROP DATABASE IF EXISTS `{named}`; DROP DATABASE IF EXISTS `{other}`; DROP DATABASE IF EXISTS `{escaped}`");
            }
        }

        [Fact]
        public async Task The_rights_a_copy_needs()
        {
            await SourceAsync("CREATE TABLE t (a int, b int); INSERT INTO t VALUES (1, 2)");
            await TargetAsync("CREATE TABLE t (a int, b int)");
            // A new user for each step: a connection of the pool may keep the rights it was opened with (MariaDB).
            var users = 0;
            async Task<Func<Place, Place>> UserAsync(string rights)
            {
                var user = $"{_user}{++users}";
                await _server.ExecAsync("", $"CREATE USER '{user}'@'%' IDENTIFIED BY '{UserPassword}'; GRANT SELECT ON {_source}.t TO '{user}'@'%'; GRANT {rights} ON {_target}.* TO '{user}'@'%'");
                return place => place with { User = user, Password = UserPassword };
            }

            try
            {
                var As = await UserAsync("SELECT, INSERT");
                Assert.StartsWith("A copy into a new table needs the privileges CREATE, INSERT, ALTER and DROP on the target database.", (await CopyAsync(As(From("t")), As(To("new")))).Refusal);
                As = await UserAsync("SELECT, INSERT, CREATE");
                // Not after the last row, and without a table it couldn't remove.
                Assert.StartsWith("A copy into a new table needs the privileges", (await CopyAsync(As(From("t")), As(To("new")))).Refusal);
                _ = (await CopyAsync(As(From("t")), As(To("t")), TableCopyMode.Append)).Completed;
                As = await UserAsync("SELECT, INSERT, CREATE, ALTER, DROP");
                _ = (await CopyAsync(As(From("t")), As(To("new")))).Completed;
                As = await UserAsync("SELECT");
                Assert.Contains("denied", (await CopyAsync(As(From("t")), As(To("t")), TableCopyMode.Append)).Refusal);
            }
            finally
            {
                await _server.ExecAsync("", string.Join(";", Enumerable.Range(1, users).Select(i => $"DROP USER '{_user}{i}'@'%'")));
            }
        }

        // decimal(10,2) as (price * qty) with four places, a date from a datetime: the server rounds as it did in the source, and says
        // so for every row. 3,000 rows give more notes than a server lists.
        [Fact]
        public async Task Generated_columns_that_round_are_copied()
        {
            await SourceAsync(Numbers + """
                 CREATE TABLE g (id int PRIMARY KEY, price decimal(10,4) NOT NULL, qty int NOT NULL, at_ datetime NOT NULL,
                    total decimal(10,2) GENERATED ALWAYS AS (price * qty) STORED, d date GENERATED ALWAYS AS (at_) STORED, v decimal(10,2) GENERATED ALWAYS AS (price * 3) VIRTUAL);
                INSERT INTO g (id, price, qty, at_) SELECT a.id * 10 + b.id, 1.2345, 3, '2026-01-01 12:34:56' FROM n a JOIN n b ON b.id <= 3;
                """);
            await TargetAsync($"CREATE TABLE g LIKE {_source}.g");

            Assert.Equal(3000, (await CopyAsync(From("g"), To("new"))).Completed.RowsCopied);
            await AssertSameContentAsync("g", "new");

            // A user who may not lengthen the server's list of warnings (MySQL) gets statements of fewer rows.
            await _server.ExecAsync("", $"CREATE USER '{_user}'@'%' IDENTIFIED BY '{UserPassword}'; GRANT SELECT ON {_source}.g TO '{_user}'@'%'; GRANT SELECT, INSERT, TRIGGER ON {_target}.* TO '{_user}'@'%'");
            try
            {
                Place As(Place place) => place with { User = _user, Password = UserPassword };
                Assert.Equal(3000, (await CopyAsync(As(From("g")), As(To("g")), TableCopyMode.Append)).Completed.RowsCopied);
                await AssertSameContentAsync("g");
            }
            finally
            {
                await _server.ExecAsync("", $"DROP USER '{_user}'@'%'");
            }
        }

        // The server's note says which column it is about. Only one about a generated column, which the copy doesn't write, is let go.
        [Fact]
        public async Task A_note_about_a_written_value_is_not_hidden_by_those_about_generated_columns()
        {
            await TargetAsync("CREATE TABLE t (v varchar(3), p decimal(10,4), total decimal(10,2) GENERATED ALWAYS AS (p) STORED)");
            await using var connection = _server.Root(_target);
            await connection.OpenAsync();
            async Task ExecuteAsync(string sql)
            {
                await using var command = new MySqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync();
            }
            await ExecuteAsync("SET SESSION sql_mode = 'STRICT_ALL_TABLES', sql_notes = 1, lc_messages = 'en_US'");
            async Task<long> WriteAsync(string value, int rows = 1, bool areShortNamesSure = true, int listed = 64)
            {
                await ExecuteAsync($"SET SESSION max_error_count = {listed}");
                var writer = new MySqlRowWriter(connection, "`t`", ["`v`", "`p`"], 1 << 24, listed, _server.IsMariaDb, new MySqlComputedColumns(["total"], areShortNamesSure, _target, "t"));
                for (var i = 0; i < rows; i++)
                {
                    writer.BeginRow();
                    writer.Text(value);
                    writer.Value("1.2345");
                    await writer.EndRowAsync(CancellationToken.None);
                }
                await writer.FlushAsync(CancellationToken.None);
                return writer.Written;
            }

            Assert.Equal(1, await WriteAsync("abc"));
            // Every note is seen: a statement never has more rows than the server lists notes.
            Assert.Equal(1000, await WriteAsync("abc", rows: 1000, listed: 40));
            // Two spaces more than the column takes: the server cuts them, and says it next to the note about total.
            Assert.StartsWith("The server would have changed a value. Data truncated for column 'v' at row 1", (await Assert.ThrowsAnyAsync<InvalidScriptException>(() => WriteAsync("abc  "))).Message);
            // With triggers on the target a note could be about another table's column of the same name.
            Assert.EndsWith(" The target computes `total` itself, but the app can't be sure that this is about it: the target has triggers, or a column name with a quote.",
                (await Assert.ThrowsAnyAsync<InvalidScriptException>(() => WriteAsync("abc", areShortNamesSure: false))).Message);
        }

        [Fact]
        public async Task A_refusal_that_names_no_column_points_at_the_generated_ones()
        {
            await SourceAsync("SET sql_mode = ''; CREATE TABLE t (id int PRIMARY KEY, s varchar(9), n int GENERATED ALWAYS AS (s + 0) STORED); INSERT INTO t (id, s) VALUES (1, '12abc')");

            var refusal = (await CopyAsync(From("t"), To("t"))).Refusal;

            Assert.Contains("'12abc'", refusal);
            Assert.EndsWith(". It names no column; a generated column or a default of the target may be the cause.", refusal);
        }

        // Quotes, backslashes, line breaks and letters outside ASCII in the texts of expressions, in a table of the same kind of server.
        [Fact]
        public async Task The_texts_in_expressions_keep_their_values()
        {
            await SourceAsync("""
                CREATE TABLE t (id int PRIMARY KEY, a varchar(20),
                    s varchar(60) GENERATED ALWAYS AS (concat(a, ' o''clock ', 'a\\b', 'line\nbreak', 'é€')) STORED,
                    v varchar(60) GENERATED ALWAYS AS (concat(a, 'q"d', '\\''', '\0', '100\\%')) VIRTUAL,
                    d varchar(60) DEFAULT (concat('it''s ', 'a\\b\né')));
                INSERT INTO t (id, a) VALUES (1, 'five'), (2, 'o''k');
                """);

            _ = (await CopyAsync(From("t"), To("t"))).Completed;

            await AssertSameContentAsync("t");
            await SourceAsync("INSERT INTO t (id, a) VALUES (3, 'x')");
            await TargetAsync("INSERT INTO t (id, a) VALUES (3, 'x')");
            await AssertSameContentAsync("t");
        }

        // What a server's settings do to the values, to the statements the copy writes, or to what its own queries return.
        [Theory]
        [InlineData("sql_mode", "NO_BACKSLASH_ESCAPES,ANSI_QUOTES,PIPES_AS_CONCAT,PAD_CHAR_TO_FULL_LENGTH,IGNORE_SPACE")]
        [InlineData("sql_mode", "")]
        [InlineData("sql_mode", "TRADITIONAL")]
        [InlineData("sql_mode", "EMPTY_STRING_IS_NULL,TIME_ROUND_FRACTIONAL")]
        [InlineData("sql_mode", "ORACLE")]
        [InlineData("max_allowed_packet", "65536")]
        [InlineData("explicit_defaults_for_timestamp", "0")]
        // Cuts every SELECT, those of the catalogs too: rows and columns were missing from a copy that said it was complete.
        [InlineData("sql_select_limit", "1")]
        [InlineData("sql_quote_show_create", "0")]
        public async Task The_servers_settings_change_nothing(string variable, string value)
        {
            if (!_server.IsMariaDb && value is "EMPTY_STRING_IS_NULL,TIME_ROUND_FRACTIONAL" or "ORACLE")
            {
                return;
            }
            await SourceAsync("SET sql_mode = 'ALLOW_INVALID_DATES'; CREATE TABLE t (id int AUTO_INCREMENT PRIMARY KEY, c char(5) NOT NULL DEFAULT '', v varchar(50) NOT NULL DEFAULT '', b blob, d date, ts timestamp NOT NULL DEFAULT '2026-01-01 00:00:00', big mediumtext, js json);"
                + " INSERT INTO t VALUES (1, '', '', 0x5C27, '0000-00-00', '2026-01-01 00:00:00', REPEAT('\\\\\\'x', 9000), '\"a\\\\\\\\b\"'), (2, 'a', 'a\\\\\\'\"\\0', X'', '2026-02-31', '2026-10-25 00:30:00', REPEAT('ü', 8000), '\"\"')");
            await TargetAsync($"CREATE TABLE t LIKE {_source}.t");
            await using var setting = await _server.WithGlobalAsync(variable, value);

            _ = (await CopyAsync(From("t"), To("new"))).Completed;
            _ = (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Completed;

            await AssertSameContentAsync("t", "new");
            await AssertSameContentAsync("t");
            Assert.Equal((await _server.DefinitionAsync(_source, "t")).Split('\n')[1..^1], (await _server.DefinitionAsync(_target, "new")).Split('\n')[1..^1]);
        }

        // The server says "at row 1" for a trigger's own INSERT of one row, and "at row 2" for one of two. Both are about the source's third.
        [Theory]
        [InlineData("INSERT INTO small VALUES (NEW.n)")]
        [InlineData("INSERT INTO small SELECT 1 UNION ALL SELECT NEW.n")]
        public async Task An_error_of_a_trigger_names_no_wrong_row(string statement)
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, n int); INSERT INTO t VALUES (1, 1), (2, 2), (3, 1000)");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY, n int); CREATE TABLE small (n tinyint); CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW " + statement);
            var refusal = (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Refusal;
            Assert.EndsWith("Out of range value for column 'n'. The target has triggers, or may have some that this user can't see, so the row isn't known: this can be about a row that one of them wrote.", refusal);
        }

        // MariaDB ends a session whose transaction waits longer than these: the source's while the target gets ready, and the target's
        // while the source reads.
        [Fact]
        public async Task A_side_may_wait_for_the_other()
        {
            if (!_server.IsMariaDb)
            {
                return;
            }
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1), (2)");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY)");
            await using var any = await _server.WithGlobalAsync("idle_transaction_timeout", "1");
            await using var reading = await _server.WithGlobalAsync("idle_readonly_transaction_timeout", "1");
            MySqlConnection.ClearAllPools();
            Assert.Equal(2, (await CopyAsync(From("t"), To("t"), TableCopyMode.Append, onStarted: () => Task.Delay(2500))).Completed.RowsCopied);
        }

        [Fact]
        public async Task Long_values_arrive_and_too_long_ones_are_refused()
        {
            // Bytes that the driver writes with a backslash each, so that a statement is twice as long as its values.
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, a longblob, b longtext); INSERT INTO t VALUES (1, REPEAT(0x5C2700, 1000000), REPEAT('ü', 1000000)), (2, REPEAT('x', 16384), REPEAT('y', 16385)), (3, '', '')");
            _ = (await CopyAsync(From("t"), To("t"))).Completed;
            await AssertSameContentAsync("t");

            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", (4 * 1024 * 1024).ToString(CultureInfo.InvariantCulture));
            // 5 MB of values: more than either server gives.
            Assert.Equal("Row 1 is too long: its values have 5,000,000 bytes, and the copy takes at most 4,193,280 in a row (the smaller max_allowed_packet of the two servers, at most 32 MB).", (await CopyAsync(From("t"), To("u"))).Refusal);
            await SourceAsync("UPDATE t SET b = '' WHERE id = 1");
            // 3 MB of values, but 5 MB as a statement.
            Assert.Equal("Row 1 is too long: the target server takes at most 4,194,304 bytes in one statement (max_allowed_packet).", (await CopyAsync(From("t"), To("u"))).Refusal);
            await SourceAsync("UPDATE t SET a = REPEAT('x', 3000000) WHERE id = 1");
            _ = (await CopyAsync(From("t"), To("u"))).Completed;
            await AssertSameContentAsync("t", "u");
        }

        [Fact]
        public async Task Values_that_cannot_be_kept_for_sure_are_said()
        {
            await SourceAsync("SET sql_mode = ''; CREATE TABLE e (v enum('a','b')); INSERT INTO e VALUES ('a'), ('none'); CREATE TABLE j (d json, p json); INSERT INTO j VALUES ('{\"a\": 0.1234567890123456789}', '{\"a 1e5\": [1.5, 12]}')");
            Assert.Equal("Row 2 has a value in the enum column `v` that is none of its members (saved without strict mode), and the server doesn't take that again.", (await CopyAsync(From("e"), To("e"))).Refusal);
            var notes = (await CopyAsync(From("j"), To("j"))).Completed.Notes;
            Assert.Equal(_server.IsMariaDb ? [] : ["MySQL reads some numbers with more than 15 digits or an exponent in json as the number next to them, and drops zeros at the end (1.10). `d` has such numbers, so a few may differ in their last digits."], notes);
        }

        // MySQL gives a warning for each CONVERT from these character sets, and lists 1,024: one about a value must not be lost behind them.
        [Theory]
        [InlineData("macroman")]
        [InlineData("dec8")]
        public async Task Warnings_about_an_old_character_set_do_not_hide_a_changed_value(string set)
        {
            await SourceAsync($"CREATE TABLE t (id int PRIMARY KEY, v varchar(20) CHARACTER SET {set}); INSERT INTO t WITH RECURSIVE r AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM r WHERE i < 990) SELECT a.i * 10 + b.i, 'ok' FROM r a JOIN r b ON b.i < 4; INSERT INTO t VALUES (99999, 'blanks   ')");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY, v varchar(6) CHARACTER SET utf8mb4)");
            Assert.Equal("The server would have changed a value. Data truncated for column 'v' at row 2971", (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Refusal);
            await TargetAsync("ALTER TABLE t MODIFY v varchar(20) CHARACTER SET utf8mb4");
            Assert.Equal(2971, (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Completed.RowsCopied);
        }

        // MariaDB gives NULL, and MySQL an empty text for a json, when a value is longer than max_allowed_packet.
        [Fact]
        public async Task A_value_that_the_source_cannot_send_is_refused()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, v text CHARACTER SET latin1); INSERT INTO t VALUES (1, REPEAT('x', 40000)); CREATE TABLE j (id int PRIMARY KEY, v json);"
                + " INSERT INTO j SELECT 1, CONCAT('[', REPEAT('-1.2345678901234e-100, ', 1500), '1]')");
            await TargetAsync("CREATE TABLE j (id int PRIMARY KEY, v longtext CHARACTER SET utf8mb4)");
            await using var packet = await _server.WithGlobalAsync("max_allowed_packet", "32768");
            Assert.StartsWith("Row 1 is too long", (await CopyAsync(From("t"), To("t"))).Refusal);
            Assert.StartsWith("Row 1 is too long", (await CopyAsync(From("j"), To("j"), TableCopyMode.Append)).Refusal);
        }

        // A server's answer to the rename that the table isn't there is no lost answer.
        [Theory]
        [InlineData("DROP TABLE")]
        [InlineData("RENAME TABLE")]
        public async Task When_someone_takes_the_unfinished_table_away_the_copy_did_not_succeed(string statement)
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1)");
            var outcome = await CopyAsync(From("t"), To("t"), compares: false, onProgress: async _ =>
            {
                var name = (await TablesAsync()).Split(',').Single(table => table.StartsWith("_mdbnavigator_", StringComparison.Ordinal));
                await TargetAsync($"{statement} `{name}`{(statement == "RENAME TABLE" ? " TO other" : "")}");
            });
            Assert.StartsWith("Someone renamed or removed the unfinished table _mdbnavigator_", outcome.Kept);
        }

        // The same when the copy fails before the rename: the rows that were there went with the table.
        [Fact]
        public async Task When_the_unfinished_table_is_gone_after_a_failure_the_copy_says_so()
        {
            await SourceAsync(Numbers + " CREATE TABLE t (id int PRIMARY KEY, pad mediumtext); INSERT INTO t SELECT id, REPEAT('x', 5000) FROM n");
            var taken = false;

            var outcome = await CopyAsync(From("t"), To("t"), compares: false, onProgress: async _ =>
            {
                if (!taken)
                {
                    taken = true;
                    var name = (await TablesAsync()).Split(',').Single(table => table.StartsWith("_mdbnavigator_", StringComparison.Ordinal));
                    await TargetAsync($"DROP TABLE `{name}`");
                }
            });

            Assert.Contains("Someone renamed or removed the unfinished table _mdbnavigator_", outcome.Kept);
        }

        [Fact]
        public async Task What_the_catalog_does_not_show_is_said()
        {
            await SourceAsync("CREATE TABLE e (v enum('a','😀') CHARACTER SET utf8mb4); INSERT INTO e VALUES ('a')");
            Assert.Equal(["The definition of `v` has a ?, which the servers also show instead of an emoji and similar characters. If it was one, the new table has a ? there."], (await CopyAsync(From("e"), To("e"))).Completed.Notes);

            await SourceAsync($"CREATE TABLE t (a int PRIMARY KEY, b int); INSERT INTO t VALUES (1, 2); CREATE USER '{_user}'@'%' IDENTIFIED BY '{UserPassword}'; GRANT SELECT ON {_source}.t TO '{_user}'@'%'; GRANT SELECT, INSERT ON {_target}.* TO '{_user}'@'%'");
            await TargetAsync("CREATE TABLE t (a int PRIMARY KEY, b int); CREATE TRIGGER tr BEFORE INSERT ON t FOR EACH ROW SET NEW.b = 99");
            try
            {
                var note = Assert.Single((await CopyAsync(From("t") with { User = _user, Password = UserPassword }, To("t") with { User = _user, Password = UserPassword }, TableCopyMode.Append)).Completed.Notes);
                Assert.StartsWith(_server.IsMariaDb ? "The target's triggers (`tr`) ran" : "If t has triggers, they ran", note);
            }
            finally
            {
                await _server.ExecAsync("", $"DROP USER '{_user}'@'%'");
            }
        }

        // A server that doesn't check by default must check for a copy. unique_checks = 0 only allows InnoDB to save a duplicate, so the
        // trigger shows the setting itself.
        [Fact]
        public async Task An_existing_tables_checks_apply_whatever_the_server_defaults_to()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, v int); INSERT INTO t VALUES (1, 5)");
            await TargetAsync("CREATE TABLE p (id int PRIMARY KEY); CREATE TABLE f (id int PRIMARY KEY, v int, FOREIGN KEY (v) REFERENCES p (id)); CREATE TABLE c (id int PRIMARY KEY, v int CHECK (v < 5));"
                + " CREATE TABLE u (id int PRIMARY KEY, v int); CREATE TRIGGER seen BEFORE INSERT ON u FOR EACH ROW SET NEW.v = @@SESSION.unique_checks");
            await using var foreignKeys = await _server.WithGlobalAsync("foreign_key_checks", "0");
            await using var unique = await _server.WithGlobalAsync("unique_checks", "0");
            await using var checks = _server.IsMariaDb ? await _server.WithGlobalAsync("check_constraint_checks", "0") : null;

            Assert.Contains("foreign key constraint fails", (await CopyAsync(From("t"), To("f"), TableCopyMode.Append)).Refusal);
            Assert.Contains("constraint", (await CopyAsync(From("t"), To("c"), TableCopyMode.Append)).Refusal, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, (await CopyAsync(From("t"), To("u"), TableCopyMode.Append)).Completed.RowsCopied);
            Assert.Equal("1", await _server.TextAsync(_target, "SELECT v FROM u"));
        }

        // What looks like the comment that MariaDB puts after a type.
        [Fact]
        public async Task An_enum_member_may_look_like_a_comment()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, v enum('a /*b','c */','d') , w set('x /*y*/','z')); INSERT INTO t VALUES (1, 'a /*b', 'x /*y*/'), (2, 'c */', 'z')");
            Assert.Equal(2, (await CopyAsync(From("t"), To("t"))).Completed.RowsCopied);
            await AssertSameContentAsync("t");
        }

        // ---- At the same time ----

        // The table as it was when the copy began, and nobody has to wait for it but who changes the table's definition.
        [Fact]
        public async Task Writers_of_the_source_do_not_wait_and_their_changes_are_not_copied()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, v int); INSERT INTO t VALUES (1, 1), (2, 2)");
            var before = await _server.ContentAsync(_source, "t");
            var result = (await CopyAsync(From("t"), To("t"), onStarted: async () =>
            {
                await SourceAsync("SET innodb_lock_wait_timeout = 1; UPDATE t SET v = 9 WHERE id = 1; DELETE FROM t WHERE id = 2; INSERT INTO t VALUES (3, 3)");
                var alter = await Assert.ThrowsAsync<MySqlException>(() => SourceAsync("SET lock_wait_timeout = 1; ALTER TABLE t DROP COLUMN v"));
                Assert.Equal(MySqlErrorCode.LockWaitTimeout, alter.ErrorCode);
            }, compares: false)).Completed;
            Assert.Equal(2, result.RowsCopied);
            Assert.Equal(before, await _server.ContentAsync(_target, "t"));
            // Nothing holds the table once the copy is done, though its connection is still in the pool.
            await SourceAsync("SET lock_wait_timeout = 1; ALTER TABLE t DROP COLUMN v");
        }

        [Fact]
        public async Task The_connections_go_back_to_the_pool_as_they_came()
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY, ts timestamp NULL); INSERT INTO t VALUES (1, '2026-01-01 00:00:00')");
            _ = (await CopyAsync(From("t"), To("t"))).Completed;
            _ = (await CopyAsync(From("t"), To("t"), TableCopyMode.Append)).Refusal;
            const string session = "SELECT CONCAT_WS('|', @@SESSION.sql_mode, @@SESSION.time_zone, @@SESSION.lock_wait_timeout, @@SESSION.wait_timeout, @@SESSION.net_write_timeout, @@SESSION.autocommit, @mdbnav_now)";
            foreach (var database in new[] { _source, _target })
            {
                await using var client = (MySqlClient)await new MySqlProvider().ConnectAsync(new ConnectionSettings
                {
                    ServerType = ServerType.MySQL, ServerName = _server.Host, Port = _server.Port, UserName = MySqlServerFixture.RootUser, Password = MySqlServerFixture.RootPassword, DatabaseName = database
                }, [System.Net.IPAddress.Loopback], database);
                await using var command = new MySqlCommand(session, client.Connection);
                Assert.Equal(await _server.TextAsync("", session.Replace("SESSION", "GLOBAL")), await command.ExecuteScalarAsync());
            }
        }

        // ---- Stop ----

        private const string Numbers = "CREATE TABLE n (id int PRIMARY KEY); INSERT INTO n WITH RECURSIVE r AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM r WHERE i < 1000) SELECT i FROM r;";
        // 120 MB.
        private const string BigTable = Numbers + " CREATE TABLE big (id int PRIMARY KEY, pad varchar(2000) CHARACTER SET latin1 NOT NULL); INSERT INTO big SELECT a.id * 1000 + b.id, REPEAT('x', 2000) FROM n a JOIN n b ON b.id <= 60;";

        [Theory]
        [InlineData(TableCopyMode.Create)]
        [InlineData(TableCopyMode.Append)]
        public async Task Stop_ends_a_running_copy_soon_and_leaves_nothing(TableCopyMode mode)
        {
            await SourceAsync(BigTable);
            if (mode == TableCopyMode.Append)
            {
                await TargetAsync($"CREATE TABLE big LIKE {_source}.big");
            }
            using var stop = new CancellationTokenSource();
            var clock = new Stopwatch();
            var outcome = await CopyAsync(From("big"), To("big"), mode, onProgress: rows =>
            {
                if (rows > 20000 && !stop.IsCancellationRequested)
                {
                    clock.Start();
                    stop.Cancel();
                }
                return Task.CompletedTask;
            }, ct: stop.Token, compares: false);
            Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
            Assert.IsAssignableFrom<OperationCanceledException>(outcome.Error);
            Assert.InRange(outcome.Progress[^1], 20001, 59999);
            // A big rollback goes on without the user.
            await WaitAsync(async () => await _server.TextAsync("", $"SELECT COUNT(*) FROM information_schema.INNODB_TRX") == "0");
            Assert.Equal(mode == TableCopyMode.Append ? "big,neighbour" : "neighbour", await TablesAsync());
            if (mode == TableCopyMode.Append)
            {
                Assert.Equal("0", await _server.TextAsync(_target, "SELECT COUNT(*) FROM big"));
            }
        }

        private static async Task WaitAsync(Func<Task<bool>> isDone)
        {
            for (var clock = Stopwatch.StartNew(); !await isDone(); await Task.Delay(100))
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "It didn't happen in 30 seconds.");
            }
        }

        // Another session has the table, or the row that comes next.
        [Theory]
        [InlineData("LOCK TABLES t WRITE")]
        [InlineData("START TRANSACTION; INSERT INTO t VALUES (1)")]
        public async Task Stop_ends_a_copy_that_waits_for_a_lock(string sql)
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1)");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY)");
            await using var other = _server.Root(_target);
            await other.OpenAsync();
            await using (var command = new MySqlCommand(sql, other))
            {
                await command.ExecuteNonQueryAsync();
            }
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var clock = Stopwatch.StartNew();
            var outcome = await CopyAsync(From("t"), To("t"), TableCopyMode.Append, ct: stop.Token, compares: false);
            Assert.IsAssignableFrom<OperationCanceledException>(outcome.Error);
            Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(7));
        }

        // ---- Broken connections ----

        // At every piece of data the app sends, one after another: before the server has it (deliver: false) or after the server has
        // done it, without its answer. What the copy says must be true. Few rows, so that every statement is one piece, and each run has
        // the same number of them.
        [Theory]
        [InlineData(TableCopyMode.Create, true, true, false)]
        [InlineData(TableCopyMode.Create, true, false, false)]
        [InlineData(TableCopyMode.Create, true, true, true)]
        [InlineData(TableCopyMode.Create, true, false, true)]
        [InlineData(TableCopyMode.Create, false, true, false)]
        [InlineData(TableCopyMode.Append, true, true, false)]
        [InlineData(TableCopyMode.Append, true, false, true)]
        [InlineData(TableCopyMode.Append, false, false, false)]
        public async Task A_connection_that_breaks_at_any_moment(TableCopyMode mode, bool atTarget, bool deliver, bool staysBroken)
        {
            await SourceAsync(Numbers + " CREATE TABLE t (id int PRIMARY KEY, pad varchar(1000) CHARACTER SET latin1); INSERT INTO t SELECT id, REPEAT('x', 1000) FROM n WHERE id <= 10");
            var rows = await _server.ContentAsync(_source, "t");
            var (completed, unclear, failed) = (0, 0, 0);
            for (var piece = 1; ; piece++)
            {
                await TargetAsync("DROP TABLE IF EXISTS t" + (mode == TableCopyMode.Append ? $"; CREATE TABLE t LIKE {_source}.t" : ""));
                using var proxy = new MySqlBreakingProxy(_server.Host, _server.Port, deliver, staysBroken);
                var from = atTarget ? From("t") : From("t") with { Port = proxy.Port, IsPlain = true };
                var to = atTarget ? To("t") with { Port = proxy.Port, IsPlain = true } : To("t");
                var outcome = await CopyAsync(from, to, mode, onConnected: () => proxy.Arm(piece), compares: false);

                var tables = (await TablesAsync()).Split(',');
                var temporary = tables.SingleOrDefault(table => table.StartsWith("_mdbnavigator_", StringComparison.Ordinal));
                // The server needs a moment to undo a lost transaction.
                await WaitAsync(async () => await _server.TextAsync("", "SELECT COUNT(*) FROM information_schema.INNODB_TRX") == "0");
                var content = tables.Contains("t") ? await _server.ContentAsync(_target, "t") : [];
                Assert.True(content.Count == 0 || content.SequenceEqual(rows), $"Half a copy at piece {piece}.");
                if (outcome.Error is null)
                {
                    completed++;
                    Assert.Equal(rows, content);
                    Assert.Null(temporary);
                }
                else if (outcome.Error is ChangesKeptException)
                {
                    unclear++;
                    Assert.True(mode == TableCopyMode.Append ? outcome.Kept.Contains("didn't confirm") : staysBroken && outcome.Kept.Contains("_mdbnavigator_"), outcome.Kept);
                    if (temporary is not null)
                    {
                        Assert.Contains(temporary, outcome.Kept);
                        await TargetAsync($"DROP TABLE `{temporary}`");
                    }
                }
                else
                {
                    failed++;
                    Assert.True(content.Count == 0 && temporary is null, $"Something stayed at piece {piece}, and the copy only said: {outcome.Error}");
                    Assert.StartsWith($"The connection to the {(atTarget ? "target" : "source")} server broke during the copy.", outcome.Refusal);
                }
                if (!proxy.HasBroken)
                {
                    break;
                }
            }
            Assert.True(failed >= 5 && completed >= 1, $"{failed} failed, {completed} completed, {unclear} unclear");
            Assert.True(unclear > 0 || !atTarget || mode == TableCopyMode.Create && !staysBroken, "No unclear end.");
        }

        // The server got the COMMIT, and the app doesn't get the answer: it closes the connection, or stays silent.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_commit_without_an_answer_is_said(bool close)
        {
            await SourceAsync("CREATE TABLE t (id int PRIMARY KEY); INSERT INTO t VALUES (1), (2)");
            await TargetAsync("CREATE TABLE t (id int PRIMARY KEY)");
            using var proxy = new MySqlCommitProxy(_server.Host, _server.Port, close);
            var seconds = MySqlTableFill.CommitSeconds;
            MySqlTableFill.CommitSeconds = 2;
            try
            {
                var outcome = await CopyAsync(From("t"), To("t") with { Port = proxy.Port, IsPlain = true }, TableCopyMode.Append, compares: false);
                Assert.Equal($"The target server didn't confirm that it saved the copy, so it isn't known whether it did. Look at t in {_target}: either all 2 rows were added, or none.", outcome.Kept);
            }
            finally
            {
                MySqlTableFill.CommitSeconds = seconds;
            }
            Assert.Equal("2", await _server.TextAsync(_target, "SELECT COUNT(*) FROM t"));
        }
    }

    [Collection(MySqlCollection.Name)]
    public sealed class MySqlTableCopyTestsOnMySql : MySqlTableCopyTests
    {
        public MySqlTableCopyTestsOnMySql(MySqlAppFixture fixture) : base(fixture)
        {
        }
    }

    [Collection(MariaDbCollection.Name)]
    public sealed class MySqlTableCopyTestsOnMariaDb : MySqlTableCopyTests
    {
        public MySqlTableCopyTestsOnMariaDb(MariaDbAppFixture fixture) : base(fixture)
        {
        }
    }
}
