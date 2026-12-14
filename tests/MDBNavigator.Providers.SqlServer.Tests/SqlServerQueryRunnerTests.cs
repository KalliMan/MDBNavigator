using MDBNavigator.Providers.Abstractions.Queries;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The runner's pure parts: how a column is read, its category and type name, and how a large value is cut. The
    // streaming itself is tested against SQL Server in the API tests (SqlServerQueryTests, SqlServerQueryLimitTests).
    public class SqlServerQueryRunnerTests
    {
        [Theory]
        [InlineData("varchar", 8000, "Text", 1, true)]
        [InlineData("varchar", 1024, "Text", 1, false)]
        [InlineData("char", 10, "Text", 1, false)]
        [InlineData("nvarchar", 512, "Text", 2, false)]
        [InlineData("nvarchar", 513, "Text", 2, true)]
        [InlineData("ntext", 1073741823, "Text", 2, true)]
        [InlineData("xml", 2147483647, "Xml", 2, true)]
        [InlineData("varbinary", 2147483647, "Binary", 1, true)]
        [InlineData("binary", 16, "Binary", 1, false)]
        [InlineData("decimal", 17, "Decimal", 1, false)]
        [InlineData("money", 8, "Money", 1, false)]
        [InlineData("date", 3, "Date", 1, false)]
        [InlineData("sql_variant", 8016, "Variant", 1, false)]
        [InlineData("timestamp", 8, "Value", 1, false)]
        [InlineData("int", 4, "Value", 1, false)]
        public void Each_type_has_its_reader(string typeName, int columnSize, string kind, int bytesPerChar, bool canBeLarge)
        {
            var reader = SqlServerQueryRunner.ColumnReaderFor(typeof(object), typeName, columnSize);

            Assert.Equal(kind, reader.Kind.ToString());
            Assert.Equal(bytesPerChar, reader.BytesPerChar);
            Assert.Equal(canBeLarge, reader.CanBeLarge);
        }

        [Fact]
        public void A_CLR_type_is_read_as_bytes()
        {
            // hierarchyid, geometry, geography: SqlClient knows no .NET type for them without Microsoft.SqlServer.Types.
            Assert.Equal(
                new SqlServerQueryRunner.ColumnReader(SqlServerQueryRunner.ValueKind.Binary, 1, true),
                SqlServerQueryRunner.ColumnReaderFor(null, "smoke.sys.geometry", 2147483647));
            Assert.Equal(
                new SqlServerQueryRunner.ColumnReader(SqlServerQueryRunner.ValueKind.Binary, 1, false),
                SqlServerQueryRunner.ColumnReaderFor(null, "smoke.sys.hierarchyid", 892));
        }

        [Theory]
        [InlineData(typeof(int), "int", "Number")]
        [InlineData(typeof(long), "bigint", "Number")]
        [InlineData(typeof(decimal), "money", "Number")]
        [InlineData(typeof(bool), "bit", "Boolean")]
        [InlineData(typeof(DateTime), "datetime2", "DateTime")]
        [InlineData(typeof(DateTimeOffset), "datetimeoffset", "DateTime")]
        [InlineData(typeof(TimeSpan), "time", "DateTime")]
        [InlineData(typeof(Guid), "uniqueidentifier", "Other")]
        [InlineData(typeof(string), "nvarchar", "Text")]
        [InlineData(typeof(string), "xml", "Text")]
        [InlineData(typeof(byte[]), "varbinary", "Binary")]
        [InlineData(typeof(byte[]), "timestamp", "Binary")]
        [InlineData(typeof(object), "sql_variant", "Other")]
        [InlineData(typeof(string), "json", "Json")]
        [InlineData(typeof(object), "vector", "Other")]
        [InlineData(null, "smoke.sys.geography", "Binary")]
        public void Each_type_has_its_category(Type? clrType, string typeName, string category)
        {
            Assert.Equal(category, SqlServerQueryRunner.CategoryOf(clrType, typeName).ToString());
        }

        [Theory]
        [InlineData("nvarchar", "nvarchar")]
        [InlineData("smoke.sys.hierarchyid", "hierarchyid")]
        [InlineData("smoke.dbo.my_type", "my_type")]
        public void A_CLR_type_shows_its_own_name(string typeName, string shown)
        {
            Assert.Equal(shown, SqlServerQueryRunner.DisplayTypeName(typeName));
        }

        [Fact]
        public async Task Text_under_the_limit_is_kept_whole()
        {
            var (value, bytes) = await SqlServerQueryRunner.ReadTextAsync(Chars(new string('x', 5000)), 1, 5000, CancellationToken.None);

            Assert.Equal(new string('x', 5000), value);
            Assert.Equal(5000, bytes);
        }

        [Fact]
        public async Task Text_over_the_limit_keeps_its_beginning_and_its_size()
        {
            var (value, bytes) = await SqlServerQueryRunner.ReadTextAsync(Chars(new string('x', 200_000)), 1, 65_536, CancellationToken.None);

            var expected = new string('x', CutCellText.PreviewChars) + "… [cut: 196 KB in total]";
            Assert.Equal(expected, value);
            Assert.Equal(expected.Length, bytes);
        }

        [Fact]
        public async Task Unicode_text_counts_two_bytes_a_character()
        {
            var (value, _) = await SqlServerQueryRunner.ReadTextAsync(Chars(new string('я', 40_000)), 2, 65_536, CancellationToken.None);

            Assert.Equal(new string('я', CutCellText.PreviewChars) + "… [cut: 79 KB in total]", value);
        }

        [Fact]
        public async Task A_cut_never_splits_a_surrogate_pair()
        {
            var text = new string('x', CutCellText.PreviewChars - 1) + "😀" + new string('y', 100_000);

            var (value, _) = await SqlServerQueryRunner.ReadTextAsync(Chars(text), 2, 65_536, CancellationToken.None);

            Assert.StartsWith(new string('x', CutCellText.PreviewChars - 1) + "…", (string)value!);
        }

        [Fact]
        public async Task Binary_under_the_limit_is_hex()
        {
            var (value, bytes) = await SqlServerQueryRunner.ReadBinaryAsync(Bytes(new byte[] { 0x0A, 0x1B }), long.MaxValue, CancellationToken.None);

            Assert.Equal("0x0A1B", value);
            Assert.Equal(2, bytes);
        }

        [Fact]
        public async Task Binary_over_the_limit_shows_only_its_size()
        {
            var (value, bytes) = await SqlServerQueryRunner.ReadBinaryAsync(Bytes(new byte[100_000]), 65_536, CancellationToken.None);

            Assert.Equal("[too large to show: 98 KB]", value);
            Assert.Equal("[too large to show: 98 KB]".Length, bytes);
        }

        private static Func<char[], ValueTask<int>> Chars(string text)
        {
            var reader = new StringReader(text);
            return buffer => ValueTask.FromResult(reader.Read(buffer, 0, buffer.Length));
        }

        private static Func<byte[], ValueTask<int>> Bytes(byte[] data)
        {
            var stream = new MemoryStream(data);
            return buffer => ValueTask.FromResult(stream.Read(buffer, 0, buffer.Length));
        }
    }
}
