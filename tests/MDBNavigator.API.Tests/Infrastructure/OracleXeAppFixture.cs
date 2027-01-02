namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class OracleXeCollection : ICollectionFixture<OracleXeAppFixture>
    {
        public const string Name = "API with Oracle XE";
    }

    // One Oracle XE container for every test of it.
    public sealed class OracleXeAppFixture : OracleServerFixture
    {
        public OracleXeAppFixture() : base("gvenzl/oracle-xe:21-slim-faststart", "XEPDB1")
        {
        }
    }
}
