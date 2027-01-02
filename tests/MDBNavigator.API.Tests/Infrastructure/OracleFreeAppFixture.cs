namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class OracleFreeCollection : ICollectionFixture<OracleFreeAppFixture>
    {
        public const string Name = "API with Oracle Free";
    }

    // One Oracle Free container for every test of it.
    public sealed class OracleFreeAppFixture : OracleServerFixture
    {
        public OracleFreeAppFixture() : base("gvenzl/oracle-free:23-slim-faststart", "FREEPDB1")
        {
        }
    }
}
