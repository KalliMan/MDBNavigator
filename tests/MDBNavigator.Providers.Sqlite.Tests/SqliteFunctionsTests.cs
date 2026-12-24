using MDBNavigator.Providers.Abstractions.Queries;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public sealed class SqliteFunctionsTests
    {
        // The bytes of a value: letters and digits, characters of two to four bytes, and pieces that aren't UTF-8 or have a zero character.
        private static readonly string[] Pieces = ["61", "62", "20", "C3A9", "31", "32", "41", "6161", "E282AC", "F09F9880",
            "C3", "A9", "F0", "82", "AC", "00", "2D", "FF", "EDA080", "EFBFBF", "EFBFBE", "C080"];

        private static readonly string[] Others = ["null", "''", "x''", "7", "-12", "12.5", "1e999", "-0.0"];

        private static SqliteConnection Open(bool own, bool utf16)
        {
            var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
            connection.Open();
            Run(connection, $"pragma encoding = '{(utf16 ? "UTF-16le" : "UTF-8")}'; create table t(x);");
            if (own)
            {
                SqliteFunctions.Register(connection.Handle!, () => false);
            }
            return connection;
        }

        private static string Run(SqliteConnection connection, string sql)
        {
            try
            {
                return $"{SqliteTestFiles.Run(connection, sql)}";
            }
            catch (SqliteException ex)
            {
                return ex.Message;
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void The_apps_own_functions_answer_as_SQLites(bool utf16)
        {
            using var own = Open(true, utf16);
            using var builtIn = Open(false, utf16);
            var random = new Random(1);
            for (var i = 0; i < 60_000; i++)
            {
                // A blob of an odd length isn't a text in UTF-16, and SQLite's instr then answers with a place behind the end. The app's doesn't.
                var blobs = !(utf16 && i % 6 == 0);
                var (x, y, z) = (Value(blobs), Value(blobs), Value(blobs));
                var call = (i % 6) switch
                {
                    0 => $"instr({x}, {y})",
                    1 => $"replace({x}, {y}, {z})",
                    2 => $"trim({x}, {y})",
                    3 => $"ltrim({x}, {y})",
                    4 => $"rtrim({x}, {y})",
                    _ => $"unhex({x}, {y})"
                };
                var sql = $"select typeof(v) || ' ' || ifnull(hex(v), 'null') || ' ' || ifnull(length(v), '') from (select {call} as v)";
                Assert.Equal($"{call}: {Run(builtIn, sql)}", $"{call}: {Run(own, sql)}");
            }

            string Value(bool blobs)
            {
                if (random.Next(8) == 0)
                {
                    return Others[random.Next(Others.Length)];
                }
                // Mostly the first few pieces, so that the values have something in common.
                var hex = string.Concat(Enumerable.Range(0, random.Next(1, 9)).Select(_ => Pieces[random.Next(random.Next(3) == 0 ? Pieces.Length : 7)]));
                return blobs && random.Next(4) == 0 ? $"x'{hex}'" : $"cast(x'{hex}' as text)";
            }
        }

        [Theory]
        [InlineData(79, 1, 80)]
        [InlineData(16, 5, 80)]
        [InlineData(17, 5, 80)]
        [InlineData(20, 0, 80)]
        public void Replace_keeps_the_limit_of_a_value(int count, int by, int limit)
        {
            using var own = Open(true, false);
            using var builtIn = Open(false, false);
            raw.sqlite3_limit(own.Handle!, raw.SQLITE_LIMIT_LENGTH, limit);
            raw.sqlite3_limit(builtIn.Handle!, raw.SQLITE_LIMIT_LENGTH, limit);
            var sql = $"select replace(printf('%.*c', {count}, 'a'), 'a', '{new string('b', by)}')";
            Assert.Equal(Run(builtIn, sql), Run(own, sql));
            Assert.Equal(count * by > limit, Run(own, sql).Contains("too big"));
        }

        // A file whose index, generated column or view uses one of them must stay readable.
        [Fact]
        public async Task A_file_that_uses_them_can_be_read()
        {
            using var files = new SqliteTestFiles();
            files.Create("a.db", "create table t(a, g as (trim(a, 'x'))); create index i on t(instr(a, 'b')); create view v as select replace(a, 'b', 'c') as r from t; insert into t values ('xabx');");
            var rows = new List<object?[]>();
            await foreach (var item in new SqliteQueryRunner(files.Open(), new SqliteWorkPlaces(new SqliteOptions()), "a.db")
                .StreamQuery("select g, r from t, v where instr(a, 'b') = 3", 10))
            {
                rows.AddRange((item as QueryBatch)?.Rows ?? []);
            }
            Assert.Equal([["ab", "xacx"]], rows);
        }

        // Each would take minutes to hours as SQLite's own.
        [Theory]
        [InlineData("select instr(printf('%.*c', 9000000, 'a'), printf('%.*c', 4000000, 'a') || 'b')")]
        [InlineData("select replace(printf('%.*c', 9000000, 'a'), printf('%.*c', 4000000, 'a') || 'b', '')")]
        [InlineData("select trim(printf('%.*c', 9000000, 'a'), printf('%.*c', 4000000, 'b') || 'a')")]
        [InlineData("select unhex(printf('%.*c', 9000000, '-'), printf('%.*c', 4000000, '+') || '-')")]
        // The first of the characters is 4 MB long.
        [InlineData("select length(trim(printf('%.*c', 9000000, 'a'), cast(x'c3' || unhex(replace(hex(zeroblob(4000000)), '00', '80')) as text) || 'a'))")]
        [InlineData("select unhex(printf('%.*c', 9000000, '-'), cast(x'c3' || unhex(replace(hex(zeroblob(4000000)), '00', '80')) as text) || '-')")]
        public async Task They_stop_on_Stop(string sql)
        {
            using var files = new SqliteTestFiles();
            files.Create("a.db", "create table t(x);");
            using var stop = new CancellationTokenSource();
            // A run that doesn't stop within 10 seconds ends with another exception.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var _ in new SqliteQueryRunner(files.Open(), new SqliteWorkPlaces(new SqliteOptions()), "a.db").StreamQuery(sql, 10, ct: stop.Token))
                {
                    stop.CancelAfter(300);
                }
            });
        }
    }
}
