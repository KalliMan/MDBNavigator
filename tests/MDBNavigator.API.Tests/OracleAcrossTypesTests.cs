using MDBNavigator.API.Tests.Infrastructure;
using MDBNavigator.Providers.Abstractions;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using static MDBNavigator.API.Tests.Infrastructure.SqliteCopyApp;

namespace MDBNavigator.API.Tests
{
    // A type of the other server: the new column's in Oracle (on 21, when it differs, behind a bar), the one it gets on the way back (the same), and the ordinary, the
    // smallest and the largest value.
    public sealed record OracleTypeCase(string Name, string Type, string InOracle, string Back, params string[] Values);

    // A table copied from another server to Oracle and back, and its review, through the endpoints and the hub: the same facts for every server
    // (OracleAcrossTypesTestsWith…). What Oracle's two halves do by themselves is in OracleTransferReaderTests and OracleTransferWriterTests.
    // The app is SqliteCopyApp for each of them: it can change a file, and connects to the other servers as well.
    public abstract class OracleAcrossTypesTests : IAsyncLifetime
    {
        private readonly OracleServerFixture _fixture;
        private OracleTestSchema _schema = null!;
        private CopyEnd _oracle = null!;
        private CopyEnd _other = null!;

        protected OracleAcrossTypesTests(OracleServerFixture fixture) => _fixture = fixture;

        private protected SqliteCopyApp App { get; private set; } = null!;
        private bool Has23 => _fixture is OracleFreeAppFixture;

        // ---- What each server says ----

        protected abstract string Product { get; }
        // Its types for a whole number of 32 bits and a text of 20 characters.
        protected abstract (string Whole, string Text20) Names { get; }
        protected abstract IReadOnlyList<OracleTypeCase> Types { get; }
        // Where the columns of MakeOwnAsync go.
        protected abstract string[] TypesOfOracle { get; }
        // Of a whole number that numbers itself, with the key.
        protected abstract string Numbered { get; }
        // Whether such a column numbers itself again when it comes back.
        protected virtual bool IsNumberedAgain => true;

        // Makes the test's own database or schema.
        protected abstract Task MakeAsync();
        protected abstract Task DropAsync();
        protected abstract Task ExecAsync(string sql);
        protected abstract (object Connect, string Database, string Schema) End { get; }
        // The provider's own client, to read what is stored.
        protected abstract Task<IDatabaseClient> ClientAsync();

        public async Task InitializeAsync()
        {
            App = await StartAsync();
            await MakeAsync();
            _schema = await OracleTestSchema.CreateAsync(_fixture);
            _oracle = new CopyEnd(await App.ConnectAsync(_fixture.ConnectBody(_schema.User, OracleTestSchema.Password)), _schema.User, _schema.User);
            _other = new CopyEnd(await App.ConnectAsync(End.Connect), End.Database, End.Schema);
        }

        public async Task DisposeAsync()
        {
            await App.DisposeAsync();
            await DropAsync();
            await _schema.DisposeAsync();
        }

        // A table's rows in shared texts, by its server's reading half, ordered by the first column.
        private async Task<List<string?[]>> RowsAsync(CopyEnd end, string table)
        {
            await using var client = end == _oracle ? await _schema.ClientAsync() : await ClientAsync();
            await using var source = await client.TransferReader.Open(end.Schema, table);
            var rows = new List<string?[]>();
            await foreach (var row in source.ReadRows(source.Table.Columns))
            {
                rows.Add(row);
            }
            return [.. rows.OrderBy(row => long.Parse(row[0]!))];
        }

        private string OnThis(string text) => text.Split('|') is [var new23, var old] ? Has23 ? new23 : old : text;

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
            var expected = await RowsAsync(_other, "typed");

            var review = await App.ReviewAsync(_other, "typed", _oracle, "typed");
            var finished = await App.CopyAsync(_other, "typed", _oracle, "typed");

            Assert.Null(Text(review, "blocker"));
            Assert.Equal(Types.Select(type => $"{type.Name} {OnThis(type.InOracle)}"), review.GetProperty("columns").Strings("targetType").Skip(1).Zip(Types, (type, column) => $"{column.Name} {type}"));
            Assert.Equal(4, finished.GetProperty("rowsCopied").GetInt64());
            // The script makes the same table.
            var script = Text(review, "script")!;
            Assert.StartsWith($"-- The table {End.Schema}.typed of {Product}", script);
            await _schema.RunScriptAsync(script.Replace("\"typed\"", "\"by_script\""));
            Assert.Equal(await _schema.ColumnsAsync("typed"), await _schema.ColumnsAsync("by_script"));

            var back = await App.ReviewAsync(_oracle, "typed", _other, "back");
            await App.CopyAsync(_oracle, "typed", _other, "back");

            Assert.Null(Text(back, "blocker"));
            Assert.Equal(Types.Select(type => $"{type.Name} {OnThis(type.Back)}"), back.GetProperty("columns").Strings("targetType").Skip(1).Zip(Types, (type, column) => $"{column.Name} {type}"));
            var stored = await RowsAsync(_other, "back");
            Assert.Equal(expected.Count, stored.Count);
            Assert.All(expected.Zip(stored), row => Assert.Equal(row.First.Select(Known), row.Second.Select(Known)));
        }

        // What the review said: an empty text is NULL, a date has a time of day, a time is a text. And on some of the servers true is a number, a moment in UTC has no
        // offset, and JSON has blanks.
        private static string? Known(string? text) => text switch
        {
            "" => null,
            "true" => "1",
            "false" => "0",
            _ when text?.StartsWith("{\"", StringComparison.Ordinal) == true => text.Replace(": ", ":").Replace(", ", ","),
            _ when text is not null && Regex.IsMatch(text, @"^\d{4}-\d\d-\d\d( |\z)") => Regex.Replace(text, @"\+00:00\z|( 00:00:00)?(\+00:00)?\z", ""),
            _ => text
        };

        // ---- Oracle's own types ----

        [Fact]
        public async Task A_table_of_Oracles_own_arrives()
        {
            await _schema.ExecAsync("""
                CREATE TABLE own (id NUMBER(9) PRIMARY KEY, n NUMBER, price NUMBER(10,2), whole NUMBER(*,0), about FLOAT(30), made DATE, at TIMESTAMP(9), zoned TIMESTAMP(3) WITH TIME ZONE, span INTERVAL DAY TO SECOND(0), fixed CHAR(5),
                  name VARCHAR2(20 CHAR) UNIQUE, body CLOB, raw16 RAW(16), pic BLOB, doc XMLTYPE, gone BFILE, twice AS (id * 2))
                """, """
                INSERT INTO own (id, n, price, whole, about, made, at, zoned, span, fixed, name, body, raw16, pic, doc) VALUES (1, 0.1, 12.5, 1234567890123456789, 1.5, TO_DATE('2026-02-28 13:45', 'YYYY-MM-DD HH24:MI'), TIMESTAMP '2026-01-02 03:04:05.123456789',
                  TIMESTAMP '2026-10-25 02:30:00 Europe/Berlin CEST', INTERVAL '5 01:02:03' DAY TO SECOND(0), 'ab', 'ü ', 'a' || CHR(10) || 'b', HEXTORAW('00FF'), TO_BLOB(HEXTORAW('00FF')), XMLTYPE('<a>1</a>'))
                """, "INSERT INTO own (id) VALUES (2)");

            var review = await App.ReviewAsync(_oracle, "OWN", _other, "own");
            var finished = await App.CopyAsync(_oracle, "OWN", _other, "own");

            Assert.Null(Text(review, "blocker"));
            Assert.Equal(TypesOfOracle, review.GetProperty("columns").Strings("targetType").Skip(1).Take(14));
            Assert.Contains("Fact: The blanks that fill up a char are left out.", Remarks(Column(review, "FIXED")));
            Assert.Contains("Loss: 7 digits of a second are copied; an eighth and a ninth are cut.", Remarks(Column(review, "AT")));
            Assert.Contains("Column GONE: Not copied: the app can't read its type.", finished.GetProperty("notes").EnumerateArray().Select(note => note.GetString()));
            var rows = await RowsAsync(_other, "own");
            Assert.Equal(["1", "0.1", "12.5", "1234567890123456789", "1.5", "2026-02-28 13:45:00"], rows[0].Take(6));
            Assert.StartsWith("2026-01-02 03:04:05.123456", rows[0][6]);
            Assert.Contains(rows[0][7], (string[])["2026-10-25 02:30:00+02:00", "2026-10-25 00:30:00+00:00", "2026-10-25 00:30:00"]);
            Assert.Equal(["+05 01:02:03", "ab", "ü ", "a\nb", "00FF", "00FF", Has23 ? "<a>1</a>" : "<a>1</a>\n", "2"], rows[0].Skip(8));
            Assert.Equal((string?[])["2", .. new string?[14], "4"], rows[1]);
        }

        // A value that the type doesn't promise stops the copy, and the log doesn't have it.
        [Fact]
        public async Task A_value_without_a_shared_form_stops_the_copy()
        {
            var secret = $"secret-{Guid.NewGuid():N}";
            await _schema.ExecAsync("CREATE TABLE t (id NUMBER(9) PRIMARY KEY, v VARCHAR2(50))", "INSERT INTO t VALUES (1, 'a')", $"INSERT INTO t VALUES (2, UTL_RAW.CAST_TO_VARCHAR2(UTL_RAW.CONCAT(UTL_RAW.CAST_TO_RAW('{secret}'), 'FF')))");

            var copyId = await App.StartCopyAsync(_oracle, "T", _other, "t");
            var error = Text(await App.FinishAsync(copyId), "error")!;

            Assert.StartsWith("The row with ID = 2, column V: it has bytes that are no character of its character set, or it is hidden from this user. The value is \"" + secret, error);
            Assert.NotEmpty(App.Factory.Log.With($"Table copy {copyId}"));
            Assert.Empty(App.Factory.Log.With(secret));
            // Nothing stayed.
            await _schema.ExecAsync("DELETE FROM t WHERE id = 2");
            await App.CopyAsync(_oracle, "T", _other, "t");
            Assert.Single(await RowsAsync(_other, "t"));
        }

        // ---- Numbering ----

        [Fact]
        public async Task A_table_goes_on_numbering_in_both_directions()
        {
            await ExecAsync($"create table n (id {Numbered}, v {Names.Whole})");
            await ExecAsync("insert into n (v) values (1), (2)");

            await App.CopyAsync(_other, "n", _oracle, "n");
            await _schema.ExecAsync("INSERT INTO \"n\" (\"v\") VALUES (3)");
            var back = await App.ReviewAsync(_oracle, "n", _other, "again");
            await App.CopyAsync(_oracle, "n", _other, "again");
            Assert.Equal(IsNumberedAgain, !Remarks(Column(back, "id")).Any(remark => remark.StartsWith("Loss: The new column is a plain number", StringComparison.Ordinal)));
            if (!IsNumberedAgain)
            {
                Assert.Equal([["1", "1"], ["2", "2"], ["3", "3"]], await RowsAsync(_other, "again"));
                return;
            }
            await ExecAsync("insert into again (v) values (4)");

            Assert.Equal([["1", "1"], ["2", "2"], ["3", "3"], ["4", "4"]], await RowsAsync(_other, "again"));
        }

        // ---- An existing table ----

        [Fact]
        public async Task Rows_are_added_to_an_existing_table_and_replaced_each_way()
        {
            await ExecAsync($"create table t (id {Names.Whole} primary key, name {Names.Text20}, extra {Names.Whole})");
            await ExecAsync("insert into t values (1, 'a', 5), (2, '007', null)");
            await _schema.ExecAsync("CREATE TABLE \"t\" (ID NUMBER PRIMARY KEY, NAME VARCHAR2(20 CHAR) NOT NULL, more NUMBER DEFAULT 3)", "INSERT INTO \"t\" VALUES (0, 'z', 0)");

            var review = await App.ReviewAsync(_other, "t", _oracle, "t", "Append");
            var finished = await App.CopyAsync(_other, "t", _oracle, "t", "Append");

            Assert.Equal("0|z|0,1|a|3,2|007|3", await _schema.LineAsync("SELECT * FROM \"t\" ORDER BY id"));
            Assert.Null(Text(review, "script"));
            Assert.EndsWith(" if a text is empty, which is NULL to Oracle, or if a value is NULL.", Text(Column(review, "name"), "canStop"));
            Assert.Equal(["Loss: Not copied: the target has no column of that name."], Remarks(Column(review, "extra")));
            Assert.Equal(["extra"], finished.GetProperty("skippedColumns").EnumerateArray().Select(column => column.GetString()));

            // And back, in place of the rows that it came from; then the other way.
            await ReplaceAsync(_oracle, _other);
            Assert.Equal([["0", "z", null], ["1", "a", null], ["2", "007", null]], await RowsAsync(_other, "t"));
            await ExecAsync("delete from t where id < 2");
            await ReplaceAsync(_other, _oracle);
            Assert.Equal("2|007|3", await _schema.LineAsync("SELECT * FROM \"t\""));

            async Task ReplaceAsync(CopyEnd from, CopyEnd to)
            {
                var copyId = Guid.NewGuid().ToString();
                await App.Client.PostAsJsonAsync("/api/tableCopy/batch", new
                {
                    copyId, sourceConnectionId = from.ConnectionId, sourceDatabase = from.Database, sourceSchema = from.Schema,
                    targetConnectionId = to.ConnectionId, targetDatabase = to.Database, targetSchema = to.Schema, tables = new[] { "t" }, mode = "Replace"
                }).ShouldBeAsync(HttpStatusCode.Accepted);

                var end = await App.Hub.WaitForCopyBatchFinishedAsync(copyId, TimeSpan.FromSeconds(60));
                Assert.True(Text(end, "status") == "Completed", end.ToString());
            }
        }

        // ---- Stop ----

        [Fact]
        public async Task Stop_ends_a_copy_in_both_directions_and_leaves_no_table()
        {
            await _schema.ExecAsync("CREATE TABLE big NOLOGGING AS SELECT CAST(level AS NUMBER(9)) AS id, RPAD('x', 20, 'x') AS v FROM dual CONNECT BY level <= 1000000");

            Assert.Equal("Cancelled", Text(await App.StopAsync(await App.StartCopyAsync(_oracle, "BIG", _other, "big")), "status"));

            await _schema.ExecAsync("CREATE TABLE less NOLOGGING AS SELECT * FROM big WHERE id <= 200000", "DROP TABLE big PURGE");
            await App.CopyAsync(_oracle, "LESS", _other, "big");
            Assert.Equal("Cancelled", Text(await App.StopAsync(await App.StartCopyAsync(_other, "big", _oracle, "BIG")), "status"));
            Assert.Equal("LESS", await _schema.LineAsync("SELECT table_name FROM user_tables"));
            await ExecAsync("drop table big");
        }
    }
}
