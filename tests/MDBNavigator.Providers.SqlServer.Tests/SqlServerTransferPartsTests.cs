using MDBNavigator.Providers.Abstractions;

namespace MDBNavigator.Providers.SqlServer.Tests
{
    // The half of a copy between database types that isn't built yet. The step that builds it removes this file.
    public class SqlServerTransferPartsTests
    {
        [Fact]
        public async Task The_reading_half_is_not_available()
        {
            var reader = new SqlServerTransferReader();

            AssertNotAvailable(DatabaseFeature.CopyToOtherTypes,
                await Assert.ThrowsAsync<FeatureNotAvailableException>(() => reader.Describe("s", "t")));
            AssertNotAvailable(DatabaseFeature.CopyToOtherTypes,
                await Assert.ThrowsAsync<FeatureNotAvailableException>(() => reader.Open("s", "t")));
        }

        private static void AssertNotAvailable(DatabaseFeature feature, FeatureNotAvailableException exception)
        {
            Assert.Equal(ServerType.MSSQLServer, exception.ServerType);
            Assert.Equal(feature, exception.Feature);
            Assert.Equal("Not available for MS SQL Server.", exception.Message);
        }
    }
}
