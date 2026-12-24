using MDBNavigator.Providers.Abstractions.TableImport;

namespace MDBNavigator.Providers.Sqlite.Tests
{
    // Which value a text of the file becomes in which column, and what is refused.
    public class SqliteImportColumnTests
    {
        private static string Read(SqliteImportColumn column, string? text)
        {
            var (value, problem) = column.Read(text);
            Assert.True(value is null || problem is null);
            return problem ?? value?.Literal ?? "NULL";
        }

        private static SqliteImportColumn Existing(string type, bool isStrict = false) => new(new SqliteEditColumn("c", type, SqliteEditValue.AffinityOf(type, isStrict)));

        private const string Kept = ". Choose text for the column to keep its values as they are";
        private const string Loses = "a number doesn't keep the 0 at the beginning";

        [Theory]
        [InlineData(ImportColumnType.Text, "text")]
        [InlineData(ImportColumnType.Integer, "integer")]
        [InlineData(ImportColumnType.BigInt, "integer")]
        [InlineData(ImportColumnType.Numeric, "real")]
        [InlineData(ImportColumnType.Boolean, "boolean")]
        [InlineData(ImportColumnType.Date, "text")]
        [InlineData(ImportColumnType.Timestamp, "text")]
        [InlineData(ImportColumnType.TimestampTz, "text")]
        [InlineData(ImportColumnType.Uuid, "text")]
        [InlineData(ImportColumnType.Jsonb, "text")]
        public void Each_type_has_a_name(ImportColumnType type, string name)
        {
            Assert.Equal(name, new SqliteImportColumn("c", type).NewType);
            Assert.Equal("NULL", Read(new SqliteImportColumn("c", type), null));
        }

        [Theory]
        [InlineData(ImportColumnType.Integer, "42", "42")]
        [InlineData(ImportColumnType.Integer, " -7 ", "-7")]
        [InlineData(ImportColumnType.Integer, "+5", "5")]
        [InlineData(ImportColumnType.Integer, "5.00", "5")]
        [InlineData(ImportColumnType.Integer, "+1500000", "1500000")]
        [InlineData(ImportColumnType.Numeric, "+1500000", "1500000.0")]
        [InlineData(ImportColumnType.BigInt, "9223372036854775807", "9223372036854775807")]
        [InlineData(ImportColumnType.Numeric, "5.10", "5.1")]
        [InlineData(ImportColumnType.Numeric, "5", "5.0")]
        [InlineData(ImportColumnType.Numeric, "0.30000000000000004", "0.30000000000000004")]
        [InlineData(ImportColumnType.Numeric, "1.5E-7", "1.5E-07")]
        [InlineData(ImportColumnType.Boolean, "Yes", "1")]
        [InlineData(ImportColumnType.Boolean, "f", "0")]
        [InlineData(ImportColumnType.Boolean, "0", "0")]
        [InlineData(ImportColumnType.Text, "007", "'007'")]
        [InlineData(ImportColumnType.Text, "", "''")]
        [InlineData(ImportColumnType.Text, " x'00' ", "' x''00'' '")]
        [InlineData(ImportColumnType.Date, "2024-01-31", "'2024-01-31'")]
        [InlineData(ImportColumnType.TimestampTz, "2024-01-31T10:00:00+02:00", "'2024-01-31T10:00:00+02:00'")]
        public void A_new_column_keeps_the_value(ImportColumnType type, string text, string literal)
            => Assert.Equal(literal, Read(new SqliteImportColumn("c", type), text));

        [Theory]
        [InlineData(ImportColumnType.Integer, "9223372036854775808", "SQLite keeps whole numbers up to 9223372036854775807 exactly, larger ones with about 16 digits, and the value has more")]
        [InlineData(ImportColumnType.Integer, "9223372036854775809", "SQLite keeps whole numbers up to 9223372036854775807 exactly, larger ones with about 16 digits, and the value has more")]
        [InlineData(ImportColumnType.Integer, "12.5", "it isn't a whole number")]
        [InlineData(ImportColumnType.Integer, "", "it is empty, and the column takes numbers")]
        [InlineData(ImportColumnType.Integer, "abc", "it isn't a number")]
        [InlineData(ImportColumnType.Integer, "007", Loses)]
        [InlineData(ImportColumnType.Integer, "+007", Loses)]
        [InlineData(ImportColumnType.Numeric, "00.5", Loses)]
        [InlineData(ImportColumnType.Numeric, "9007199254740993", "SQLite keeps about 16 significant digits, and the value has more")]
        [InlineData(ImportColumnType.Numeric, "0.12345678901234567890", "SQLite keeps about 16 significant digits, and the value has more")]
        [InlineData(ImportColumnType.Numeric, "1e400", "the number is too large")]
        [InlineData(ImportColumnType.Numeric, "1,5", "it isn't a number")]
        [InlineData(ImportColumnType.Numeric, "NaN", "it isn't a number")]
        [InlineData(ImportColumnType.Boolean, "2", "boolean takes true or false, yes or no, on or off, 1 or 0")]
        [InlineData(ImportColumnType.Boolean, "", "boolean takes true or false, yes or no, on or off, 1 or 0")]
        public void A_new_column_refuses_what_would_change(ImportColumnType type, string text, string problem)
            => Assert.Equal(problem + Kept, Read(new SqliteImportColumn("c", type), text));

        [Theory]
        // Numbers, with a type that says so.
        [InlineData("INTEGER", "7", "7")]
        [InlineData("int", "12.5", "12.5")]
        [InlineData("DECIMAL(10,2)", "5.10", "5.1")]
        [InlineData("double precision", "5", "5.0")]
        [InlineData("INTEGER", "007", Loses)]
        [InlineData("INTEGER", "n/a", "it isn't a number")]
        [InlineData("NUMERIC", "12345678901234567890", "SQLite keeps whole numbers up to 9223372036854775807 exactly, larger ones with about 16 digits, and the value has more")]
        [InlineData("BOOLEAN", "true", "1")]
        [InlineData("BOOLEAN", "2", "2")]
        [InlineData("BOOLEAN", "maybe", "it isn't a number")]
        [InlineData("INTEGER", "+1500000", "1500000")]
        [InlineData("REAL", "+1500000", "1500000.0")]
        [InlineData("NUMERIC", "+1500000.5", "1500000.5")]
        [InlineData("MONEY", "5.50", "5.5")]
        [InlineData("currency", "1200", "1200")]
        [InlineData("money", "007", Loses)]
        [InlineData("money", "EUR 5", "it isn't a number")]
        [InlineData("bit", "true", "1")]
        [InlineData("BIT", "0", "0")]
        [InlineData("smallmoney", "5.50", "5.5")]
        // Numbers to SQLite only.
        [InlineData("ENUM('a', 'b')", "a", "'a'")]
        [InlineData("enum('int', 'bit')", "true", "'true'")]
        [InlineData("enum('money')", "5.50", "SQLite makes a number of it in a column of the type enum('money'), and the number would be written in another way")]
        [InlineData("DATE", "2024-01-31", "'2024-01-31'")]
        [InlineData("DATE", "20240131", "20240131")]
        [InlineData("DATE", "x'00'", "'x''00'''")]
        [InlineData("STRING", "'5'", "'''5'''")]
        [InlineData("STRING", "00501", "SQLite makes a number of it in a column of the type STRING, and the number would be written in another way")]
        [InlineData("STRING", "5.10", "SQLite makes a number of it in a column of the type STRING, and the number would be written in another way")]
        [InlineData("STRING", " 5", "SQLite makes a number of it in a column of the type STRING, and the number would be written in another way")]
        [InlineData("INTERVAL", "1 day", "'1 day'")]
        [InlineData("POINT", "1,2", "'1,2'")]
        // The text as it is.
        [InlineData("varchar(10)", "007", "'007'")]
        [InlineData("text", "'5'", "'''5'''")]
        [InlineData("", "5", "'5'")]
        [InlineData("BLOB", "0x00fF", "x'00FF'")]
        [InlineData("BLOB", "x'00ff'", "x'00FF'")]
        [InlineData("BLOB", "x''", "x''")]
        [InlineData("BLOB", "", "a value for a blob is written in hexadecimal digits, as 0x00FF or x'00FF'")]
        [InlineData("BLOB", "0x0", "a value for a blob is written in hexadecimal digits, as 0x00FF or x'00FF'")]
        public void An_existing_column(string type, string text, string expected) => Assert.Equal(expected, Read(Existing(type), text));

        [Fact]
        public void A_strict_tables_any_keeps_the_text() => Assert.Equal("'5'", Read(Existing("ANY", isStrict: true), "5"));

        [Fact]
        public void NULL_is_refused_where_SQLite_would_put_something_else_or_keep_it_in_a_key()
        {
            const string noNull = "the column takes no NULL, and the file has no value here";
            var column = new SqliteEditColumn("c", "integer", SqliteAffinity.Integer);
            Assert.Equal("NULL", Read(new(column), null));
            Assert.Equal(noNull, Read(new(column with { KeyPosition = 1, IsRowNumber = true }), null));
            Assert.Equal(noNull, Read(new(column with { KeyPosition = 2 }), null));
            Assert.Equal(noNull, Read(new(column with { IsNullable = false }), null));
        }
    }
}
