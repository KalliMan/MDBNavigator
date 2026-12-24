using Microsoft.Data.Sqlite;
using SQLitePCL;
using System.Text;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    public sealed class SqliteEditValueTests
    {
        private static SqliteEditColumn Column(string type, bool strict = false) => new("c", type, SqliteEditValue.AffinityOf(type, strict));

        [Theory]
        [InlineData("INTEGER", SqliteAffinity.Integer)]
        [InlineData("tinyint(1)", SqliteAffinity.Integer)]
        [InlineData("CHARINT", SqliteAffinity.Integer)]
        [InlineData("FLOATING POINT", SqliteAffinity.Integer)]
        [InlineData("varchar(20)", SqliteAffinity.Text)]
        [InlineData("CLOB", SqliteAffinity.Text)]
        [InlineData("", SqliteAffinity.None)]
        [InlineData("BLOB", SqliteAffinity.None)]
        [InlineData("double precision", SqliteAffinity.Real)]
        [InlineData("DATE", SqliteAffinity.Integer)]
        [InlineData("decimal(10,2)", SqliteAffinity.Integer)]
        [InlineData("ANY", SqliteAffinity.Integer)]
        public void The_declared_type_decides(string type, object affinity) => Assert.Equal((SqliteAffinity)affinity, SqliteEditValue.AffinityOf(type, false));

        // The value as SQL shows its type.
        [Theory]
        [InlineData("INTEGER", "5", "5")]
        [InlineData("INTEGER", "0", "0")]
        [InlineData("INTEGER", "0.5", "0.5")]
        [InlineData("INTEGER", "5.0", "5")]
        [InlineData("INTEGER", "1e3", "1000")]
        [InlineData("INTEGER", "5.5", "5.5")]
        [InlineData("INTEGER", "9223372036854775807", "9223372036854775807")]
        [InlineData("INTEGER", "10000000000000000000", "1E+19")]
        [InlineData("INTEGER", "abc", "'abc'")]
        [InlineData("INTEGER", "", "''")]
        [InlineData("DATE", "2026-12-24", "'2026-12-24'")]
        [InlineData("REAL", "5", "5.0")]
        [InlineData("REAL", "0.1", "0.1")]
        [InlineData("REAL", "-0.0", "0.0")]
        [InlineData("REAL", "9e999", "9e999")]
        [InlineData("REAL", "-9e999", "-9e999")]
        [InlineData("TEXT", "5", "'5'")]
        [InlineData("TEXT", "'5'", "'''5'''")]
        [InlineData("TEXT", "'tis'", "'''tis'''")]
        [InlineData("TEXT", "''", "''''''")]
        [InlineData("TEXT", "'x''00'''", "'x''00'''")]
        [InlineData("INTEGER", "'tis'", "'''tis'''")]
        [InlineData("STRING", "501", "501")]
        [InlineData("STRING", "5.5", "5.5")]
        [InlineData("DATE", "1E+20", "1E+20")]
        [InlineData("money", "x'00'", "x'00'")]
        [InlineData("TEXT", "it's", "'it''s'")]
        [InlineData("TEXT", "x'00Ff'", "x'00FF'")]
        [InlineData("TEXT", "x'0'", "'x''0'''")]
        [InlineData("TEXT", "CAST(x'61E9' AS TEXT)", "CAST(x'61E9' AS TEXT)")]
        [InlineData("TEXT", "a\r\nb", "('a' || char(13, 10) || 'b')")]
        [InlineData("", "5", "5")]
        [InlineData("", "5.0", "5.0")]
        [InlineData("", "1E+20", "1E+20")]
        [InlineData("", "'5'", "'5'")]
        [InlineData("", "'007'", "'007'")]
        [InlineData("", "abc", "'abc'")]
        [InlineData("BLOB", "x''", "x''")]
        public void A_typed_text_is_a_value(string type, string text, string sql)
        {
            var (value, problem) = SqliteEditValue.Read(Column(type), text);
            Assert.Null(problem);
            Assert.Equal(sql, value!.Literal);
        }

        [Theory]
        [InlineData("INTEGER", "12345678901234567890")]
        [InlineData("INTEGER", "0.1234567890123456789")]
        [InlineData("REAL", "9007199254740993")]
        [InlineData("REAL", "1e400")]
        [InlineData("REAL", "1e99999999999999999999")]
        [InlineData("REAL", "1e-400")]
        [InlineData("INTEGER", " 5 ")]
        [InlineData("INTEGER", "5\0")]
        [InlineData("INTEGER", "5\0abc")]
        [InlineData("INTEGER", "'5'")]
        [InlineData("INTEGER", "007")]
        [InlineData("REAL", "-00.5")]
        [InlineData("DECIMAL(10,2)", "00501")]
        [InlineData("STRING", "00501")]
        [InlineData("STRING", "'00501'")]
        [InlineData("STRING", "5.10")]
        [InlineData("DATE", "+5")]
        [InlineData("DATETIME", "1e5")]
        [InlineData("MONEY", "5.0")]
        [InlineData("INTEGER", "CAST(x'35' AS TEXT)")]
        [InlineData("", "007")]
        [InlineData("", "+5")]
        [InlineData("", "5.10")]
        [InlineData("", "1e5")]
        [InlineData("", "12345678901234567890")]
        public void What_SQLite_would_change_or_could_be_two_things_is_refused(string type, string text)
        {
            var (value, problem) = SqliteEditValue.Read(Column(type), text);
            Assert.Null(value);
            Assert.False(string.IsNullOrEmpty(problem));
        }

        // Such a column shows 5 as 5.0, and the user still types 5.
        [Theory]
        [InlineData("BINARY_DOUBLE")]
        [InlineData("BINARY_FLOAT")]
        [InlineData("DECFLOAT(16)")]
        [InlineData("DOUBLEPRECISION")]
        [InlineData("LONGREAL")]
        public void Every_type_in_which_SQLite_finds_real_numbers_takes_whole_ones(string type)
        {
            foreach (var text in new[] { "5", "100", "1.50" })
            {
                Assert.Equal(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture), SqliteEditValue.Read(Column(type), text).Value!.Real);
            }
        }

        // SQLite finds NUM in ENUM and INT in the others, or doesn't know the word. It keeps a text there, and makes 1 of 1.0: where the type's words
        // don't say that numbers are meant, the user must hear of that.
        [Theory]
        [InlineData("enum('a','b')", false)]
        [InlineData("enum('int','real')", false)]
        [InlineData("point", false)]
        [InlineData("INTERVAL", false)]
        [InlineData("fingerprint", false)]
        [InlineData("blueprint_number", false)]
        [InlineData("decoration", false)]
        [InlineData("boolish", false)]
        [InlineData("int(11) unsigned", true)]
        [InlineData("UNSIGNED BIG INT", true)]
        [InlineData("tinyint(1)", true)]
        [InlineData("uint64", true)]
        [InlineData("Number(10)", true)]
        [InlineData("numeric", true)]
        [InlineData("dec(5,2)", true)]
        [InlineData("boolean", true)]
        [InlineData("float8", true)]
        [InlineData("double precision", true)]
        [InlineData("real", true)]
        public void Only_a_type_whose_words_say_numbers_changes_how_one_is_written(string type, bool isForNumbers)
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            SqliteTestFiles.Run(connection, $"create table t(c {SqliteIdentifier.Quote(type)})");
            foreach (var text in new[] { "a", "ünd so", "1.0.0", "-" })
            {
                var value = SqliteEditValue.Read(Column(type), text).Value!;
                Assert.Equal(new SqliteValue(SqliteValueKind.Text, Text: text), value);
                Assert.Equal(value, StoredValue(connection, value));
                Assert.Equal(text, SqliteEditValue.Show(Column(type), value));
            }
            Assert.Equal(1, SqliteEditValue.Read(Column(type), "1").Value!.Real + SqliteEditValue.Read(Column(type), "1").Value!.Integer);
            // Another way to write what the tab shows as 1.5.
            Assert.Equal(isForNumbers, SqliteEditValue.Read(Column(type), "1.50").Value is not null);
        }

        [Fact]
        public void Half_a_character_is_refused() => Assert.NotNull(SqliteEditValue.Read(Column("TEXT"), "half " + (char)0xD83D).Problem);

        [Fact]
        public void Bytes_that_are_not_UTF_8_can_only_be_written_into_a_file_that_keeps_them()
            => Assert.NotNull(SqliteEditValue.Read(Column("TEXT") with { IsUtf8 = false }, "CAST(x'61E9' AS TEXT)").Problem);

        // Bytes that aren't UTF-8 behind a zero character: SQLite reads the number before it and forgets the rest.
        [Theory]
        [InlineData("3500FF", true)]
        [InlineData("2035200061FF", true)]
        [InlineData("352E3500FF", true)]
        [InlineData("35FF", false)]
        [InlineData("FF0035", false)]
        [InlineData("A035", false)]
        [InlineData("35A0", false)]
        [InlineData("3585", false)]
        public void A_number_in_front_of_other_bytes_is_refused_where_SQLite_keeps_only_it(string bytes, bool isChanged)
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var value = new SqliteValue(SqliteValueKind.InvalidText, Bytes: Convert.FromHexString(bytes));
            foreach (var type in new[] { "INTEGER", "REAL", "STRING", "TEXT", "" })
            {
                SqliteTestFiles.Run(connection, $"drop table if exists t; create table t(c {type})");
                var isRefused = isChanged && type is not ("TEXT" or "");
                Assert.Equal(isRefused, StoredValue(connection, value).Literal != value.Literal);
                var (read, problem) = SqliteEditValue.Read(Column(type), value.Literal);
                Assert.Equal(isRefused ? null : value.Literal, read?.Literal);
                Assert.Equal(isRefused ? $"a column of the type {type} doesn't keep a number as a text" : null, problem);
            }
        }

        // For any text and any type: SQLite keeps the value that Read says, given as a parameter or as SQL; Show gives a text that Read takes for
        // the same value; and when SQLite makes something else of the text itself, it is only what the notation says.
        [Fact]
        public void What_is_read_is_what_SQLite_keeps_and_shows_again()
        {
            var random = new Random(213);
            string[] parts = ["0", "1", "9", "12", "007", ".", "-", "+", "e", "E", "5", " ", "'", "''", "x'", "ab", "x'00'", "9e999", "\0", "\n", "\t", "é", "😀", "\u2028", "'5'", "CAST(x'E9' AS TEXT)", "9223372036854775807", "9007199254740993", "e-5", "1e30", "inf", "0x10"];
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var types = new[] { "INTEGER", "REAL", "TEXT", "", "BLOB", "DECIMAL(10,2)", "ANY", "STRING" };
            foreach (var strict in new[] { false, true })
            {
                foreach (var type in types.Where(type => !strict || type is "INTEGER" or "REAL" or "TEXT" or "BLOB" or "ANY"))
                {
                    var column = Column(type, strict);
                    SqliteTestFiles.Run(connection, $"drop table if exists t; create table t(c {type}){(strict ? " strict" : "")}");
                    for (var n = 0; n < 6000; n++)
                    {
                        var text = string.Concat(Enumerable.Range(0, random.Next(1, 5)).Select(_ => parts[random.Next(parts.Length)]));
                        var (value, problem) = SqliteEditValue.Read(column, text);
                        if (problem is not null)
                        {
                            continue;
                        }
                        string stored;
                        try
                        {
                            stored = Stored(connection, value!);
                        }
                        // A STRICT table refuses a value of another type itself.
                        catch (SqliteException ex) when (strict && ex.SqliteErrorCode == 19)
                        {
                            continue;
                        }
                        Assert.Equal(value!.Literal, stored);
                        Assert.Equal(value.Literal, SqliteEditValue.Read(column, SqliteEditValue.Show(column, value)).Value!.Literal);
                    }
                }
            }
        }

        // Every value of a column comes back the same from the tab.
        [Fact]
        public void What_a_column_holds_can_be_shown_and_read_again()
        {
            string[] texts = ["", "5", "5.0", " 5 ", "007", "'5'", "'''5'''", "'tis'", "'x''00'''", "'CAST(x''E9'' AS TEXT)'", "'", "''", "x'00'", "X'00'", "CAST(x'E9' AS TEXT)", "CAST(x'41' AS TEXT)", "9e999", "NULL", "a\0b", "\0", "it's", "'a'b'"];
            var values = texts.Select(text => new SqliteValue(SqliteValueKind.Text, Text: text))
                .Concat([new(SqliteValueKind.Integer, Integer: 5), new(SqliteValueKind.Integer, Integer: long.MinValue), new(SqliteValueKind.Integer, Integer: 9007199254740993),
                    new(SqliteValueKind.Real, Real: 5), new(SqliteValueKind.Real, Real: 0.1 + 0.2), new(SqliteValueKind.Real, Real: Math.Pow(2, 63)), new(SqliteValueKind.Real, Real: double.Epsilon),
                    new(SqliteValueKind.Real, Real: double.NegativeInfinity), new(SqliteValueKind.Real, Real: double.MaxValue),
                    new(SqliteValueKind.Blob, Bytes: []), new(SqliteValueKind.Blob, Bytes: [0, 255]), new(SqliteValueKind.InvalidText, Bytes: [0x61, 0xE9])]).ToList();
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            foreach (var type in new[] { "INTEGER", "REAL", "TEXT", "", "NUMERIC", "STRING", "DATE", "BLOB" })
            {
                SqliteTestFiles.Run(connection, $"drop table if exists t; create table t(c {type})");
                foreach (var value in values)
                {
                    // What SQLite made of it when it was stored.
                    var stored = StoredValue(connection, value);
                    var shown = SqliteEditValue.Show(Column(type), stored);
                    Assert.Equal(stored.Literal, SqliteEditValue.Read(Column(type), shown).Value?.Literal);
                }
            }
        }

        // The reason tells what to do, and never the value: it goes into an error message.
        [Fact]
        public void The_refusal_of_a_code_says_how_to_go_on()
        {
            Assert.Equal("SQLite would keep it as a number, without the zeros in front. If a number is meant, write it without them; SQLite can't keep digits as a text in a column of the type STRING",
                SqliteEditValue.Read(Column("STRING"), "00501").Problem);
            Assert.Equal("SQLite would keep it as a number, written in another way. If a number is meant, write it as this tab shows it (5, 5.5, 1E+20); SQLite can't keep digits as a text in a column of the type DATE",
                SqliteEditValue.Read(Column("DATE"), "5.10").Problem);
        }

        private static string Stored(SqliteConnection connection, SqliteValue value) => StoredValue(connection, value).Literal;

        // As a literal and as a parameter: both are the same.
        private static SqliteValue StoredValue(SqliteConnection connection, SqliteValue value)
        {
            var literal = Insert(value.Literal, null);
            Assert.Equal(literal.Literal, Insert("?1", value).Literal);
            return literal;

            SqliteValue Insert(string sql, SqliteValue? parameter)
            {
                var database = connection.Handle!;
                SqliteTestFiles.Run(connection, "delete from t");
                SqliteException.ThrowExceptionForRC(raw.sqlite3_prepare_v2(database, "insert into t values (" + sql.Replace("\0", "") + ")", out var insert), database);
                using (insert)
                {
                    if (parameter is not null)
                    {
                        Assert.Equal(0, SqliteTableEditor.Bind(insert, 1, parameter));
                    }
                    if (raw.sqlite3_step(insert) != raw.SQLITE_DONE)
                    {
                        SqliteException.ThrowExceptionForRC(raw.sqlite3_errcode(database), database);
                    }
                }
                raw.sqlite3_prepare_v2(database, "select c from t", out var select);
                using (select)
                {
                    raw.sqlite3_step(select);
                    return SqliteTableEditor.ValueOf(select, 0)!;
                }
            }
        }
    }
}
