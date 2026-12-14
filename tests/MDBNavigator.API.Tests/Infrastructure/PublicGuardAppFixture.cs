namespace MDBNavigator.API.Tests.Infrastructure
{
    [CollectionDefinition(Name)]
    public sealed class PublicGuardCollection : ICollectionFixture<PublicGuardAppFixture>
    {
        public const string Name = "API with the guard in Public mode";
    }

    // A second app and PostgreSQL with the connection guard in Public mode, the default with open sign-up. The other
    // fixtures turn the guard off (ApiFactory), because their containers are on this machine, which Public refuses.
    // No SQL Server container: Public refuses SQL Server before any connection is tried (spec decision 8a).
    public sealed class PublicGuardAppFixture : AppFixture
    {
        public PublicGuardAppFixture() : base(new Dictionary<string, string>
        {
            ["ConnectionGuard:Mode"] = "Public",
        })
        {
        }
    }
}
