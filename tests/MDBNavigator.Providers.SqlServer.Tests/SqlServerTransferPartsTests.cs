using MDBNavigator.Providers.Abstractions;
using MDBNavigator.Providers.Abstractions.TableCopy;
using MDBNavigator.Providers.Abstractions.TableTransfer;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The halves of a copy between database types that aren't built yet. The step that builds one removes its lines.
    public class SqlServerTransferPartsTests
    {
        private static readonly TableCopySpec Spec = new()
        {
            SourceSchema = "s", SourceTable = "t", TargetSchema = "s", TargetTable = "t", Mode = TableCopyMode.Create
        };

        private static readonly SharedTable Table = new() { Schema = "s", Name = "t", Columns = [] };

        [Fact]
        public async Task The_reading_half_is_not_available()
        {
            var reader = new SqlServerTransferReader();

            AssertNotAvailable(DatabaseFeature.CopyToOtherTypes,
                await Assert.ThrowsAsync<FeatureNotAvailableException>(() => reader.Describe("s", "t")));
            AssertNotAvailable(DatabaseFeature.CopyToOtherTypes,
                await Assert.ThrowsAsync<FeatureNotAvailableException>(() => reader.Open("s", "t")));
        }

        [Fact]
        public async Task The_writing_half_is_not_available()
        {
            var writer = new SqlServerTransferWriter();

            AssertNotAvailable(DatabaseFeature.CopyFromOtherTypes,
                await Assert.ThrowsAsync<FeatureNotAvailableException>(() => writer.Review(Table, Spec)));
            AssertNotAvailable(DatabaseFeature.CopyFromOtherTypes,
                await Assert.ThrowsAsync<FeatureNotAvailableException>(
                    () => writer.Write(null!, Spec, _ => Task.CompletedTask, _ => Task.CompletedTask)));
        }

        private static void AssertNotAvailable(DatabaseFeature feature, FeatureNotAvailableException exception)
        {
            Assert.Equal(ServerType.MSSQLServer, exception.ServerType);
            Assert.Equal(feature, exception.Feature);
            Assert.Equal("Not available for MS SQL Server.", exception.Message);
        }
    }
}
