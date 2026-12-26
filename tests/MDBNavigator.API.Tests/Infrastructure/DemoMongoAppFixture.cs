namespace MDBNavigator.API.Tests.Infrastructure
{
    // The demo for a guest who tries to write (MongoGuestWriteTests): the last of the refused commands ends the session, which proves that
    // each of them was counted.
    public sealed class DemoMongoAppFixture : DemoAppFixture
    {
        protected override IReadOnlyDictionary<string, string> AppSettings() => new Dictionary<string, string>(base.AppSettings())
        {
            ["Demo:ViolationsBeforeBlock"] = MongoGuestWriteTests.Writes.Length.ToString(),
            ["RateLimiting:QueriesPerMinute"] = "1000",
        };
    }
}
