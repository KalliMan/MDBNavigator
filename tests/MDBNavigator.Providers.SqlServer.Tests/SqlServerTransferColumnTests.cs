using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // A shared text on its way into a column of SQL Server: what the import's code gets, and what doesn't go further.
    public class SqlServerTransferColumnTests
    {
        private static SqlServerTransferColumn Pair(string shared, string target, bool nullable = true)
            => new(SqlServerTransferSqlTests.Column("c", SqlServerTransferSqlTests.Shared(shared)), SqlServerTransferSqlTests.Target(target, nullable));

        // expected: the literal that stores the value.
        [Theory]
        [InlineData("Boolean", "bit", "true", "1")]
        [InlineData("Boolean", "tinyint", "true", "1")]
        [InlineData("Boolean", "int", "false", "0")]
        [InlineData("Boolean", "nvarchar(5)", "false", "false")]
        [InlineData("Float64", "bigint", "1E+17", "100000000000000000")]
        [InlineData("Float64", "decimal(10,3)", "1.5E-02", "0.015")]
        [InlineData("Float64", "float", "-0", "-0")]
        [InlineData("Decimal", "decimal(38,10)", "-0.5", "-0.5000000000")]
        [InlineData("Binary", "varbinary(max)", "00FF", "0x00FF")]
        [InlineData("Binary", "varbinary(max)", "", "0x")]
        [InlineData("Text", "nvarchar(max)", " a ", " a ")]
        [InlineData("Text", "nvarchar(max)", "NULL", "NULL")]
        [InlineData("Text", "nvarchar(max)", "", "")]
        [InlineData("Text", "int", "-7", "-7")]
        [InlineData("Text", "bit", "false", "0")]
        [InlineData("Instant(6)", "datetimeoffset(7)", "2026-12-23 13:45:07.5+02:00", "2026-12-23 13:45:07.5000000 +02:00")]
        [InlineData("Instant(6)", "nvarchar(40)", "2026-12-23 13:45:07.5+02:00", "2026-12-23 13:45:07.5+02:00")]
        [InlineData("Text", "datetimeoffset(7)", "2026-12-23 13:45:07.5+02:00", "2026-12-23 13:45:07.5000000 +02:00")]
        public void A_value_is_read_by_the_rules_of_the_import(string shared, string target, string value, string expected)
        {
            var column = Pair(shared, target);

            var (text, problem) = column.ToImport(value);

            Assert.Null(problem);
            Assert.Equal((expected, null), column.Import.Read(text));
        }

        [Theory]
        [InlineData("int", "007")]
        [InlineData("int", " 7")]
        [InlineData("int", "+7")]
        [InlineData("decimal(5,2)", "1.50")]
        [InlineData("float", "1.0")]
        [InlineData("bit", "1")]
        [InlineData("bit", "TRUE")]
        [InlineData("date", "2026-1-2")]
        [InlineData("datetime2(7)", "2026-01-02T03:04:05")]
        [InlineData("datetimeoffset(7)", "2026-01-02 03:04:05Z")]
        [InlineData("uniqueidentifier", "6F9619FF-8B86-D011-B42D-00C04FC964FF")]
        [InlineData("int", "")]
        public void A_text_that_would_come_back_as_another_one_is_refused(string target, string value)
            => Assert.Equal((null, $"the text isn't written exactly as a value of the target's type {target} is"), Pair("Text", target).ToImport(value));

        // What the import's code gets. The last two are the first and the last moment that a shared text can say.
        [Theory]
        [InlineData("2026-12-23 13:45:07.1234567+02:00", "2026-12-23 11:45:07.1234567")]
        [InlineData("2026-12-23 13:45:07+00:00", "2026-12-23 13:45:07")]
        [InlineData("2026-12-31 20:15:00.5-05:30", "2027-01-01 01:45:00.5")]
        [InlineData("2026-03-29 02:30:00+01:00", "2026-03-29 01:30:00")]
        [InlineData("0001-01-01 14:00:00+14:00", "0001-01-01 00:00:00")]
        [InlineData("9999-12-31 09:59:59.9999999-14:00", "9999-12-31 23:59:59.9999999")]
        public void An_instant_goes_into_a_column_without_offset_as_its_time_in_UTC(string value, string expected)
        {
            Assert.Equal(value, SharedValue.Read(SharedType.Instant(7), value).Text);
            foreach (var target in new[] { "datetime2(7)", "datetime", "smalldatetime" })
            {
                Assert.Equal((expected, null), Pair("Instant(7)", target).ToImport(value));
            }
            Assert.Equal(expected, SharedValue.Read(SharedType.DateTime(7), expected).Text);
        }

        [Fact]
        public void NULL_goes_only_where_it_may()
        {
            Assert.Equal((null, null), Pair("Text", "int").ToImport(null));
            Assert.Equal((null, "the target's column takes no NULL"), Pair("Text", "int", nullable: false).ToImport(null));
        }
    }
}
